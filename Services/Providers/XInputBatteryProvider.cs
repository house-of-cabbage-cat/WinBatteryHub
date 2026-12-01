using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Gaming.Input;
using WinBatteryHub.Models;
using WinBatteryStatus = Windows.System.Power.BatteryStatus;

namespace WinBatteryHub.Services.Providers
{
    public class XInputBatteryProvider : IHardwareBatteryProvider
    {
        public string ProviderName => "Windows Gamepad & XInput";
        private const byte BatteryTypeWired = 1;
        private const byte BatteryTypeAlkaline = 2;
        private const byte BatteryTypeNimh = 3;
        private readonly Vader4UsbTransport _vader4Transport = new();

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetBatteryInformation(uint userIndex, byte deviceType, out XInputBatteryInfo battery);

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(uint userIndex, out XInputState state);

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputBatteryInfo
        {
            public byte Type;
            public byte Level;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint PacketNumber;
            public ushort Buttons;
            public byte LeftTrigger;
            public byte RightTrigger;
            public short LeftThumbX;
            public short LeftThumbY;
            public short RightThumbX;
            public short RightThumbY;
        }

        public async Task<List<DeviceBatteryInfo>> PollDevicesAsync()
        {
            var gamepads = ReadWinRtGamepads();
            if (gamepads.Count == 0)
            {
                var slots = ReadXInputSlots();
                await ApplyUsbModelNameAsync(slots);
                await ApplyVader4TelemetryAsync(slots);
                return slots;
            }

            await ApplyUsbModelNameAsync(gamepads);

            if (gamepads.Count == 1 && gamepads[0].BatteryPercentage < 0 && gamepads[0].Name != FlydigiSpaceStation.Vader4Name)
            {
                var slots = ReadXInputSlots();
                if (slots.Count == 1 && gamepads[0].ConnectionType == slots[0].ConnectionType)
                    gamepads[0].BatteryLevelDescription = slots[0].BatteryLevelDescription;
            }

            await ApplyVader4TelemetryAsync(gamepads);
            return gamepads;
        }

        private async Task ApplyVader4TelemetryAsync(List<DeviceBatteryInfo> devices)
        {
            if (devices.Count != 1 || devices[0].Name != FlydigiSpaceStation.Vader4Name) return;

            var device = devices[0];
            // XInput calls the receiver wired, and WinRT can expose a stand-in battery capacity.
            // The optional v1 driver snapshot also survives unplugging and cannot identify this attachment.
            var service = await FlydigiSpaceStation.ReadVader4Async();
            var reading = FlydigiSpaceStation.ResolveReading(service, _vader4Transport.ReadMode());

            device.ConnectionType = reading.ConnectionType;
            device.BatteryPercentage = reading.BatteryPercentage;
            device.BatteryLevelDescription = reading.BatteryDescription;
            device.Status = BatteryStatus.Unknown;
        }

        private static async Task ApplyUsbModelNameAsync(List<DeviceBatteryInfo> devices)
        {
            if (devices.Count != 1) return;

            var device = devices[0];
            if (device.Name != "游戏手柄" && !device.Name.Contains("Xbox 360", StringComparison.OrdinalIgnoreCase) &&
                !device.Name.StartsWith("Xbox 游戏手柄（槽位", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            try
            {
                string? name = Xbox360UsbIdentity.ResolveModel(devices.Count, Xbox360UsbIdentity.ReadPresentUsbDescriptions());
                if (name == null) return;

                // Windows can initialize the raw controller list after the first XInput scan.
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    var controllers = RawGameController.RawGameControllers
                        .Where(controller => Gamepad.FromGameController(controller) != null)
                        .Take(2)
                        .ToArray();
                    if (controllers.Length != 0)
                    {
                        if (controllers.Length == 1 && controllers[0].HardwareVendorId == Xbox360UsbIdentity.VendorId &&
                            controllers[0].HardwareProductId == Xbox360UsbIdentity.ProductId)
                        {
                            device.Name = name;
                        }
                        return;
                    }
                    if (attempt < 3) await Task.Delay(100);
                }
            }
            catch (Exception ex) { Trace.TraceWarning($"USB gamepad model unavailable: {ex.Message}"); }
        }

        private static List<DeviceBatteryInfo> ReadWinRtGamepads()
        {
            var results = new List<DeviceBatteryInfo>();
            try
            {
                var connected = Gamepad.Gamepads;
                for (int i = 0; i < connected.Count; i++)
                {
                    var gamepad = connected[i];
                    var controller = RawGameController.FromGameController(gamepad);
                    string? controllerId = controller?.NonRoamableId;
                    bool stable = !string.IsNullOrWhiteSpace(controllerId);
                    string name = string.IsNullOrWhiteSpace(controller?.DisplayName) ? "游戏手柄" : controller.DisplayName;
                    var device = new DeviceBatteryInfo
                    {
                        Id = stable ? $"GAMEPAD_{controllerId}" : $"GAMEPAD_TEMP_{i}",
                        HasStableId = stable,
                        Name = name,
                        Category = DeviceCategory.Gamepad,
                        ConnectionType = gamepad.IsWireless ? "无线" : "USB 有线"
                    };

                    try
                    {
                        var battery = gamepad.TryGetBatteryReport();
                        if (battery != null)
                        {
                            device.BatteryPercentage = CapacityToPercentage(
                                battery.RemainingCapacityInMilliwattHours, battery.FullChargeCapacityInMilliwattHours);
                            device.Status = battery.Status switch
                            {
                                WinBatteryStatus.Charging => BatteryStatus.Charging,
                                WinBatteryStatus.Discharging => BatteryStatus.Discharging,
                                WinBatteryStatus.Idle when device.BatteryPercentage == 100 => BatteryStatus.Full,
                                _ => BatteryStatus.Unknown
                            };
                        }
                    }
                    catch (Exception ex) { Trace.TraceWarning($"Gamepad battery report unavailable: {ex.Message}"); }

                    results.Add(device);
                }
            }
            catch (Exception ex) { Trace.TraceWarning($"Windows gamepad enumeration failed: {ex.Message}"); }

            return results;
        }

        internal static int CapacityToPercentage(int? remaining, int? full) =>
            remaining is >= 0 && full is > 0 && remaining <= full ? (int)Math.Round(100.0 * remaining.Value / full.Value) : -1;

        private static List<DeviceBatteryInfo> ReadXInputSlots()
        {
            var results = new List<DeviceBatteryInfo>();
            try
            {
                for (uint slot = 0; slot < 4; slot++)
                {
                    if (XInputGetState(slot, out _) != 0) continue;
                    bool reported = XInputGetBatteryInformation(slot, 0, out var battery) == 0;
                    bool knownWireless = reported && battery.Type is BatteryTypeAlkaline or BatteryTypeNimh;
                    bool wired = reported && battery.Type == BatteryTypeWired;
                    results.Add(new DeviceBatteryInfo
                    {
                        Id = $"XINPUT_TEMP_{slot}",
                        HasStableId = false,
                        Name = $"Xbox 游戏手柄（槽位 {slot + 1}）",
                        Category = DeviceCategory.Gamepad,
                        BatteryLevelDescription = knownWireless ? DescribeXInputLevel(battery.Level) : string.Empty,
                        ConnectionType = wired ? "USB 有线" : knownWireless ? "无线" : "XInput"
                    });
                }
            }
            catch (Exception ex) { Trace.TraceWarning($"XInput enumeration failed: {ex.Message}"); }

            return results;
        }

        internal static string DescribeXInputLevel(byte level) => level switch
        {
            0 => "电量极低",
            1 => "电量低",
            2 => "电量中等",
            3 => "电量高",
            _ => string.Empty
        };

        public void Dispose() { }
    }
}
