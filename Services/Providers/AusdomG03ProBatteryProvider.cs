using System.Diagnostics;
using System.IO;
using WinBatteryHub.Models;

namespace WinBatteryHub.Services.Providers
{
    internal sealed class AusdomG03ProBatteryProvider : IHardwareBatteryProvider
    {
        private const ushort VendorId = 0x363C;
        private const ushort ReceiverProductId = 0xFF99;
        private const ushort VendorUsagePage = 0xFFA0;
        private const ushort DeviceUsage = 2;
        private const byte OutputReportId = 0x0B;
        private const byte InputReportId = 0x0A;
        private const byte MouseInfoCommand = 0x13;
        private const byte AwakeStateCommand = 0x14;
        private const int MouseInfoLength = 21;
        private const int AwakeStateLength = 5;
        private const int HubOutputReportLength = 64;
        private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(1);

        public string ProviderName => "AUSDOM G03 PRO 8K receiver";

        public async Task<List<DeviceBatteryInfo>> PollDevicesAsync()
        {
            var devices = new List<DeviceBatteryInfo>();
            foreach (string path in WindowsHid.EnumeratePaths(VendorId, ReceiverProductId))
            {
                using var metadata = WindowsHid.OpenMetadata(path);
                if (WindowsHid.ReadCapabilities(metadata) is not { } capabilities ||
                    capabilities.UsagePage != VendorUsagePage || capabilities.Usage != DeviceUsage)
                {
                    continue;
                }

                var (info, awake) = await ReadReceiverAsync(path, capabilities);
                devices.Add(CreateObservation(path, info, awake));
            }

            return devices;
        }

        private static async Task<(MouseInfo? Info, bool? Awake)> ReadReceiverAsync(
            string path, WindowsHid.ReportCapabilities capabilities)
        {
            if (capabilities.InputReportLength < MouseInfoLength || capabilities.OutputReportLength < HubOutputReportLength)
                return (null, null);

            try
            {
                using var handle = WindowsHid.OpenReadWrite(path, asynchronous: true);
                if (handle.IsInvalid) return (null, null);

                using var stream = new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
                var info = await QueryAsync(stream, capabilities, MouseInfoCommand);
                var state = await QueryAsync(stream, capabilities, AwakeStateCommand);
                return (DecodeMouseInfo(info), DecodeAwakeState(state));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"AUSDOM G03 PRO battery query failed: {ex.Message}");
                return (null, null);
            }
        }

        private static async Task<byte[]?> QueryAsync(FileStream stream, WindowsHid.ReportCapabilities capabilities, byte command)
        {
            using var timeout = new CancellationTokenSource(ReplyTimeout);
            byte[] request = new byte[capabilities.OutputReportLength];
            request[0] = OutputReportId;
            request[1] = command;

            // A HUB sends 63 payload bytes. Windows also requires padding up to the collection's output report size.
            try
            {
                await stream.WriteAsync(request, timeout.Token);
                byte[] response = new byte[capabilities.InputReportLength];
                while (true)
                {
                    int count = await stream.ReadAsync(response, timeout.Token);
                    if (count == 0) return null;
                    if (count >= 2 && response[0] == InputReportId && response[1] == command)
                        return count == response.Length ? response : response[..count];
                }
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return null;
            }
        }

        // The A HUB JUXING protocol counts from the payload. The Windows buffer includes the report ID first.
        internal static MouseInfo? DecodeMouseInfo(ReadOnlySpan<byte> report)
        {
            if (!IsSuccessfulReply(report, MouseInfoCommand, MouseInfoLength)) return null;

            int battery = report[18] <= 100 ? report[18] : -1;
            return new MouseInfo(battery, report[20] == 1);
        }

        internal static bool? DecodeAwakeState(ReadOnlySpan<byte> report) =>
            IsSuccessfulReply(report, AwakeStateCommand, AwakeStateLength) ? report[4] != 0 : null;

        private static bool IsSuccessfulReply(ReadOnlySpan<byte> report, byte command, int minimumLength) =>
            report.Length >= minimumLength && report[0] == InputReportId && report[1] == command && report[3] == 0;

        internal static DeviceBatteryInfo CreateObservation(string path, MouseInfo? info, bool? awake)
        {
            bool connected = awake == true && info?.WirelessLink != false;
            int battery = connected ? info?.Percentage ?? -1 : -1;
            return new DeviceBatteryInfo
            {
                Id = $"AUSDOM_G03_PRO_{path}",
                Name = "AUSDOM G03 PRO",
                Category = DeviceCategory.Mouse,
                ConnectionType = "8K 无线接收器",
                IsConnected = connected,
                IsConnectionUnknown = awake == null || (awake == true && !connected),
                BatteryPercentage = battery,
                Status = battery == 100 ? BatteryStatus.Full : BatteryStatus.Unknown
            };
        }

        internal readonly record struct MouseInfo(int Percentage, bool WirelessLink);

        public void Dispose() { }
    }
}
