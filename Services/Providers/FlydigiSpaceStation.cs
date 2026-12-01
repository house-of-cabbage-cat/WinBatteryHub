using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace WinBatteryHub.Services.Providers
{
    internal static class FlydigiSpaceStation
    {
        private const ushort EventFrame = 3;
        private const int Vader4Model = 85;
        private const int DefaultPort = 7777;
        internal const string Vader4Name = "飞智黑武士 4 Pro";

        internal const string Wired = "USB 有线";
        internal const string Receiver = "2.4G 无线接收器";
        internal const string Unconfirmed = "USB（连接方式未确认）";

        internal readonly record struct Reading(string ConnectionType, int BatteryPercentage)
        {
            public string BatteryDescription => BatteryPercentage >= 0 ? string.Empty :
                ConnectionType == Wired ? "有线连接" : "电量未知";
        }

        internal static Reading ResolveReading(Reading? service, string? usbMode)
        {
            // A service reply for the previous transport can linger after a USB change.
            if (usbMode != null && service?.ConnectionType != usbMode)
                return new Reading(usbMode, -1);
            return service ?? new Reading(Unconfirmed, -1);
        }

        internal static async Task<Reading?> ReadVader4Async()
        {
            try
            {
                return await ReadServiceAsync();
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException or UnauthorizedAccessException)
            {
            }

            // The official app owns the reply port while it is open, and the service answers only there.
            return null;
        }

        private static async Task<Reading?> ReadServiceAsync()
        {
            int port = ReadPort();
            using var socket = new UdpClient(AddressFamily.InterNetwork);
            socket.ExclusiveAddressUse = true;
            socket.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));

            var payload = """{"Action":"GetGamepadInfo","ActionNew":24,"ActionParams":0,"ActionData":""}"""u8;
            byte[] request = new byte[4 + payload.Length];
            BinaryPrimitives.WriteUInt16BigEndian(request, EventFrame);
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2), (ushort)payload.Length);
            payload.CopyTo(request.AsSpan(4));
            await socket.SendAsync(request.AsMemory(), new IPEndPoint(IPAddress.Loopback, port + 1), timeout.Token);
            while (true)
            {
                var packet = await socket.ReceiveAsync(timeout.Token);
                if (!IPAddress.IsLoopback(packet.RemoteEndPoint.Address)) continue;
                if (DecodeReply(packet.Buffer) is { } reading) return reading;
            }
        }

        private static int ReadPort()
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "FlydigiSpaceStation", "Service", "port.txt");
            return File.Exists(file) && int.TryParse(File.ReadAllText(file), out int port) && port is >= 1024 and < 65535
                ? port : DefaultPort;
        }

        internal static Reading? DecodeReply(ReadOnlyMemory<byte> frame)
        {
            if (frame.Length < 5 || BinaryPrimitives.ReadUInt16BigEndian(frame.Span) != EventFrame ||
                BinaryPrimitives.ReadUInt16BigEndian(frame.Span[2..]) != frame.Length - 4)
                return null;

            try
            {
                using var message = JsonDocument.Parse(frame[4..]);
                var root = message.RootElement;
                if (ReadInt(root, "ActionNew") is not (0 or 3) ||
                    !root.TryGetProperty("ActionData", out var data) || data.ValueKind != JsonValueKind.String)
                    return null;

                using var devices = JsonDocument.Parse(data.GetString()!);
                return devices.RootElement.ValueKind == JsonValueKind.Object
                    ? DecodeDevices(devices.RootElement) : null;
            }
            catch (JsonException) { return null; }
        }

        private static Reading? DecodeDevices(JsonElement devices)
        {
            Reading? result = null;
            foreach (var item in devices.EnumerateObject())
            {
                if (DecodeDevice(item.Value) is not { } reading) continue;
                if (result != null) return null;
                result = reading;
            }
            return result;
        }

        private static Reading? DecodeDevice(JsonElement device)
        {
            if (ReadInt(device, "DeviceId") != Vader4Model ||
                !device.TryGetProperty("IsConnect", out var connected) || connected.ValueKind != JsonValueKind.True ||
                !device.TryGetProperty("ConnectMode", out var mode) || mode.ValueKind != JsonValueKind.String ||
                !string.Equals(mode.GetString(), "xinput", StringComparison.OrdinalIgnoreCase))
                return null;

            bool dongle = HasDongle(device);
            string connection = ReadInt(device, "ConnectType") switch
            {
                1 => Receiver,
                2 => Wired,
                _ when dongle => Receiver,
                _ => Unconfirmed
            };
            int percentage = ReadInt(device, "BatteryPercent");
            // Space Station 3.x clamps the Vader's raw level to zero on both transports.
            if (percentage is <= 0 or > 100) percentage = -1;
            return new Reading(connection, percentage);
        }

        private static bool HasDongle(JsonElement device)
        {
            if (!device.TryGetProperty("DongleVersion", out var value) || value.ValueKind != JsonValueKind.String)
                return false;
            string? version = value.GetString();
            return !string.IsNullOrWhiteSpace(version) && version is not ("0" or "0.0.0.0");
        }

        private static int ReadInt(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : -1;

    }
}
