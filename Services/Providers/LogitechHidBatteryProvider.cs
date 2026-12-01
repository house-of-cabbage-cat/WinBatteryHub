using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using WinBatteryHub.Models;

namespace WinBatteryHub.Services.Providers
{
    public class LogitechHidBatteryProvider : IHardwareBatteryProvider
    {
        private const string GHubUri = "ws://localhost:9010";
        private const string GHubSource = "G HUB";
        private const string HidSource = "HID++";
        private const byte SoftwareId = 6;
        private readonly Dictionary<string, string> _knownGHubUnits = new(StringComparer.OrdinalIgnoreCase);

        public string ProviderName => "Logitech G HUB & HID++";

        public async Task<List<DeviceBatteryInfo>> PollDevicesAsync()
        {
            try
            {
                var gHubDevices = await TryQueryFromGHubAsync();
                if (gHubDevices.Count > 0)
                {
                    AddG903LegacyId(gHubDevices);
                    return gHubDevices;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"G HUB unavailable, trying direct HID: {ex.Message}");
            }

            var devices = new Dictionary<string, DeviceBatteryInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in WindowsHid.EnumeratePaths(0x046D, 0xC539))
            {
                var device = TryQueryDirectHidBattery(path);
                if (device != null) devices.TryAdd(device.Id, device);
            }

            var results = devices.Values.ToList();
            AddG903LegacyId(results);
            return results;
        }

        private static void AddG903LegacyId(List<DeviceBatteryInfo> devices)
        {
            var matches = devices.Where(device => device.Name.Contains("G903", StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 1)
                matches[0].LegacyIds = [.. matches[0].LegacyIds, "LOGI_DIRECT_G903"];
        }

        private async Task<List<DeviceBatteryInfo>> TryQueryFromGHubAsync()
        {
            using var socket = new ClientWebSocket();
            socket.Options.AddSubProtocol("json");
            socket.Options.SetRequestHeader("Origin", "file://");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var cancellationToken = timeout.Token;
            await socket.ConnectAsync(new Uri(GHubUri), cancellationToken);
            var list = await RequestPayloadAsync(socket, "/devices/list", cancellationToken);
            if (list is not { } payload ||
                !payload.TryGetProperty("deviceInfos", out var entries) || entries.ValueKind != JsonValueKind.Array)
            {
                return new List<DeviceBatteryInfo>();
            }

            var results = new List<DeviceBatteryInfo>();
            foreach (var entry in entries.EnumerateArray())
            {
                string? id = ReadString(entry, "id");
                string? name = ReadString(entry, "displayName");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
                string? state = ReadString(entry, "state");
                bool online = string.Equals(state, "ACTIVE", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(state, "CONNECTED", StringComparison.OrdinalIgnoreCase);
                string legacyId = $"LOGI_{id}";
                string? unitId = ReadGHubUnitId(entry);
                if (unitId != null) _knownGHubUnits[legacyId] = unitId;
                else _knownGHubUnits.TryGetValue(legacyId, out unitId);

                var device = new DeviceBatteryInfo
                {
                    Id = unitId ?? legacyId,
                    LegacyIds = [legacyId],
                    Name = name,
                    Category = Classify(name, ReadString(entry, "deviceType")),
                    IsConnected = online,
                    ConnectionType = ReadGHubConnectionType(entry),
                    ReadingSource = GHubSource
                };

                if (online && !cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        var battery = await RequestPayloadAsync(socket, $"/battery/{id}/state", cancellationToken);
                        if (battery is { } reading)
                        {
                            if (reading.TryGetProperty("percentage", out var percentage) &&
                                percentage.ValueKind == JsonValueKind.Number && percentage.TryGetInt32(out int number) &&
                                number is >= 0 and <= 100)
                            {
                                device.BatteryPercentage = number;
                            }

                            if (reading.TryGetProperty("charging", out var charging))
                            {
                                device.Status = charging.ValueKind switch
                                {
                                    JsonValueKind.True => BatteryStatus.Charging,
                                    JsonValueKind.False => BatteryStatus.Discharging,
                                    _ => BatteryStatus.Unknown
                                };
                            }
                            device.LastUpdated = DateTime.UtcNow;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"G HUB battery read failed: {ex.Message}");
                    }
                }

                results.Add(device);
            }

            return results;
        }

        private static async Task<JsonElement?> RequestPayloadAsync(ClientWebSocket socket, string path,
            CancellationToken cancellationToken)
        {
            if (socket.State != WebSocketState.Open) return null;
            byte[] request = JsonSerializer.SerializeToUtf8Bytes(new { path, verb = "GET" });
            await socket.SendAsync(new ArraySegment<byte>(request), WebSocketMessageType.Text, true, cancellationToken);

            var buffer = new byte[8192];
            for (int attempt = 0; attempt < 12; attempt++)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult frame;
                do
                {
                    frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                    if (frame.MessageType == WebSocketMessageType.Close) return null;
                    message.Write(buffer, 0, frame.Count);
                    if (message.Length > 1024 * 1024) throw new InvalidDataException("G HUB response was too large.");
                } while (!frame.EndOfMessage);

                if (frame.MessageType != WebSocketMessageType.Text) continue;
                message.Position = 0;
                using var document = JsonDocument.Parse(message);
                var root = document.RootElement;
                if (ReadString(root, "path") == path && root.TryGetProperty("payload", out var payload) &&
                    payload.ValueKind == JsonValueKind.Object)
                {
                    return payload.Clone();
                }
            }

            return null;
        }

        private static string? ReadString(JsonElement entry, string key) =>
            entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(key, out var field) &&
            field.ValueKind == JsonValueKind.String ? field.GetString() : null;

        internal static string? GetUnitId(string? unitId) =>
            unitId is { Length: 8 } && unitId.All(Uri.IsHexDigit) && unitId != "00000000" &&
            !unitId.Equals("FFFFFFFF", StringComparison.OrdinalIgnoreCase) ? $"LOGI_UNIT_{unitId.ToUpperInvariant()}" : null;

        internal static string? ReadGHubUnitId(JsonElement entry) =>
            GetUnitId(ReadString(entry, "deviceUnitId")) ?? GetUnitId(ReadString(entry, "unitId"));

        private static string ReadGHubConnectionType(JsonElement entry)
        {
            string? reported = ReadString(entry, "displayConnectionType");
            if (string.IsNullOrWhiteSpace(reported)) reported = ReadString(entry, "connectionType");

            return reported?.Trim().ToUpperInvariant() switch
            {
                "USB" => "USB 有线",
                "BLUETOOTH" => "Bluetooth",
                "BLE" or "BLUETOOTH_LE" => "Bluetooth LE",
                "LIGHTSPEED" => "LIGHTSPEED 2.4G",
                "WIRELESS" => "无线",
                _ => "G HUB"
            };
        }

        private static DeviceCategory Classify(string name, string? type)
        {
            string description = $"{name} {type}";
            if (description.Contains("mouse", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Mouse;
            if (description.Contains("headset", StringComparison.OrdinalIgnoreCase) ||
                description.Contains("g933", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Headset;
            if (description.Contains("keyboard", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Keyboard;
            return DeviceCategory.Other;
        }

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_SetOutputReport(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, int reportBufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetInputReport(SafeFileHandle hidDeviceObject, byte[] lpReportBuffer, int reportBufferLength);

        private static DeviceBatteryInfo? TryQueryDirectHidBattery(string path)
        {
            using var handle = WindowsHid.OpenReadWrite(path, asynchronous: false);
            if (handle.IsInvalid) return null;

            var feature = RequestFeature(handle, 0x1000);
            if (feature == null) return null;

            var identityFeature = RequestFeature(handle, 0x0003);
            var information = identityFeature is { } index ? Query(handle, index, 0) : null;
            var unitId = information == null ? null : GetUnitId(Convert.ToHexString(information.AsSpan(5, 4)));
            string name = ReadHidName(handle) ?? "Logitech LIGHTSPEED";
            var response = Query(handle, feature.Value, 0);
            var (battery, status) = DecodeHidBattery(response);

            return new DeviceBatteryInfo
            {
                Id = unitId ?? $"LOGI_HID_{path}",
                HasStableId = unitId != null,
                Name = name,
                Category = DeviceCategory.Mouse,
                BatteryPercentage = battery,
                Status = status,
                ConnectionType = "LIGHTSPEED 2.4G",
                ReadingSource = HidSource
            };
        }

        internal static (int Percentage, BatteryStatus Status) DecodeHidBattery(byte[]? response)
        {
            if (response is not { Length: >= 7 } || response[4] > 100 || response[6] > 3)
                return (-1, BatteryStatus.Unknown);

            var status = response[6] switch
            {
                0 => BatteryStatus.Discharging,
                1 or 2 => BatteryStatus.Charging,
                3 => BatteryStatus.Full,
                _ => BatteryStatus.Unknown
            };
            return (response[4], status);
        }

        private static string? ReadHidName(SafeFileHandle handle)
        {
            if (RequestFeature(handle, 0x0005) is not { } feature ||
                Query(handle, feature, 0) is not { } lengthResponse || lengthResponse[4] is 0 or > 64)
            {
                return null;
            }

            var name = new byte[lengthResponse[4]];
            for (int offset = 0; offset < name.Length;)
            {
                var response = Query(handle, feature, 1, (byte)offset);
                if (response == null) return null;
                int count = Math.Min(response.Length - 4, name.Length - offset);
                response.AsSpan(4, count).CopyTo(name.AsSpan(offset));
                offset += count;
            }
            return Encoding.UTF8.GetString(name).TrimEnd('\0');
        }

        private static byte? RequestFeature(SafeFileHandle handle, ushort feature)
        {
            var response = Query(handle, 0, 0, (byte)(feature >> 8), (byte)feature);
            return response is { } && response[4] != 0 ? response[4] : null;
        }

        private static byte[]? Query(SafeFileHandle handle, byte feature, byte function, byte first = 0, byte second = 0)
        {
            var request = new byte[20];
            request[0] = 0x11;
            request[1] = 0x01;
            request[2] = feature;
            request[3] = (byte)((function << 4) | SoftwareId);
            request[4] = first;
            request[5] = second;
            if (!HidD_SetOutputReport(handle, request, request.Length)) return null;

            var response = new byte[request.Length];
            response[0] = request[0];
            return HidD_GetInputReport(handle, response, response.Length) &&
                response.AsSpan(0, 4).SequenceEqual(request.AsSpan(0, 4)) ? response : null;
        }

        public void Dispose() { }
    }
}
