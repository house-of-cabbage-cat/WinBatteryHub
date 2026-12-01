using System.Collections.Generic;

namespace WinBatteryHub.Models
{
    public class AppConfig
    {
        public int PollingIntervalSeconds { get; set; } = 30;
        public int LowBatteryThreshold { get; set; } = 20;
        public bool LowBatteryAlertEnabled { get; set; } = true;
        public bool StartWithWindows { get; set; } = false;
        public bool MinimizeToTrayOnClose { get; set; } = true;
        public string AppTheme { get; set; } = "System";
        public Dictionary<string, string> DeviceNicknames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> HiddenDevices { get; set; } = new();
    }
}
