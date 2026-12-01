using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using WinBatteryHub.Services;

namespace WinBatteryHub.Models
{
    public enum DeviceCategory
    {
        Mouse,
        Keyboard,
        Headset,
        Earbuds,
        Gamepad,
        Speaker,
        Other
    }

    public enum BatteryStatus
    {
        Discharging,
        Charging,
        Full,
        Unknown
    }

    public class DeviceBatteryInfo : INotifyPropertyChanged
    {
        private string _id = string.Empty;
        private string _name = string.Empty;
        private string _customName = string.Empty;
        private DeviceCategory _category = DeviceCategory.Other;
        private int _batteryPercentage = -1;
        private bool _isBatteryReadingStale;
        private string _batteryLevelDescription = string.Empty;
        private BatteryStatus _status = BatteryStatus.Unknown;
        private bool _isConnected = true;
        private bool _isConnectionUnknown;
        private string _connectionType = "Bluetooth";
        private DateTime _lastUpdated = DateTime.UtcNow;

        public bool HasStableId { get; init; } = true;
        internal IReadOnlyList<string> LegacyIds { get; set; } = Array.Empty<string>();
        internal string ReadingSource { get; set; } = string.Empty;

        public string Id
        {
            get => _id;
            set { if (_id != value) { _id = value; OnPropertyChanged(); } }
        }

        public string Name
        {
            get => _name;
            set { if (_name != value) { _name = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayName)); } }
        }

        public string CustomName
        {
            get => _customName;
            set { if (_customName != value) { _customName = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayName)); } }
        }

        public string DisplayName => string.IsNullOrWhiteSpace(CustomName) ? Name : CustomName;

        public DeviceCategory Category
        {
            get => _category;
            set { if (_category != value) { _category = value; OnPropertyChanged(); OnPropertyChanged(nameof(CategoryIconGlyph)); } }
        }

        public int BatteryPercentage
        {
            get => _batteryPercentage;
            set
            {
                if (_batteryPercentage != value)
                {
                    _batteryPercentage = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(BatteryDisplayText));
                    OnPropertyChanged(nameof(HasBatteryPercentage));
                    OnPropertyChanged(nameof(BatteryColorHex));
                }
            }
        }

        public BatteryStatus Status
        {
            get => _status;
            set
            {
                if (_status != value)
                {
                    _status = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(StatusDisplayText));
                    OnPropertyChanged(nameof(IsCharging));
                    OnPropertyChanged(nameof(BatteryColorHex));
                }
            }
        }

        public bool IsBatteryReadingStale
        {
            get => _isBatteryReadingStale;
            set
            {
                if (_isBatteryReadingStale == value) return;
                _isBatteryReadingStale = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(BatteryDisplayText));
                OnPropertyChanged(nameof(BatteryColorHex));
            }
        }

        public string BatteryLevelDescription
        {
            get => _batteryLevelDescription;
            set
            {
                if (_batteryLevelDescription == value) return;
                _batteryLevelDescription = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(BatteryDisplayText));
            }
        }

        public bool IsCharging => IsConnected && Status == BatteryStatus.Charging;

        public bool IsConnected
        {
            get => _isConnected;
            set
            {
                if (_isConnected != value)
                {
                    _isConnected = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(StatusDisplayText));
                    OnPropertyChanged(nameof(BatteryDisplayText));
                    OnPropertyChanged(nameof(HasBatteryPercentage));
                    OnPropertyChanged(nameof(BatteryColorHex));
                    OnPropertyChanged(nameof(IsCharging));
                }
            }
        }

        public string ConnectionType
        {
            get => _connectionType;
            set { if (_connectionType != value) { _connectionType = value; OnPropertyChanged(); } }
        }

        public bool IsConnectionUnknown
        {
            get => _isConnectionUnknown;
            set
            {
                if (_isConnectionUnknown == value) return;
                _isConnectionUnknown = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusDisplayText));
                OnPropertyChanged(nameof(BatteryDisplayText));
            }
        }

        public DateTime LastUpdated
        {
            get => _lastUpdated;
            set { if (_lastUpdated != value) { _lastUpdated = value; OnPropertyChanged(); } }
        }

        public bool HasBatteryPercentage => IsConnected && BatteryPercentage >= 0;

        public string BatteryDisplayText
        {
            get
            {
                if (!IsConnected && !IsConnectionUnknown) return "已离线";
                if (BatteryPercentage < 0) return string.IsNullOrEmpty(BatteryLevelDescription) ? "电量未知" : BatteryLevelDescription;
                if (IsBatteryReadingStale) return $"上次 {BatteryPercentage}%";
                return $"{BatteryPercentage}%";
            }
        }

        public string StatusDisplayText
        {
            get
            {
                if (IsConnectionUnknown) return "连接状态未知";
                if (!IsConnected) return "已断开";
                return Status switch
                {
                    BatteryStatus.Charging => "⚡ 充电中",
                    BatteryStatus.Full => "已充满",
                    BatteryStatus.Discharging => "使用中",
                    _ => "在线"
                };
            }
        }

        public string BatteryColorHex
        {
            get
            {
                bool isLight = ThemeManager.IsCurrentThemeLight;
                if (!IsConnected) return isLight ? "#777777" : "#888888";
                if (Status == BatteryStatus.Charging) return isLight ? "#089748" : "#00D26A"; // Green charging
                if (BatteryPercentage < 0 || IsBatteryReadingStale) return isLight ? "#777777" : "#888888";
                if (BatteryPercentage <= 20) return isLight ? "#CF1322" : "#FF4D4F"; // Red warning
                if (BatteryPercentage <= 40) return isLight ? "#D48806" : "#FAAD14"; // Yellow/Amber caution
                return isLight ? "#089748" : "#00D26A"; // Green good
            }
        }

        public void RefreshThemeColors()
        {
            OnPropertyChanged(nameof(BatteryColorHex));
        }

        public string CategoryIconGlyph
        {
            get
            {
                return Category switch
                {
                    DeviceCategory.Mouse => "\uE962",       // Segoe MDL2 / Fluent Mouse
                    DeviceCategory.Keyboard => "\uE92E",    // Keyboard
                    DeviceCategory.Headset => "\uE95B",     // Headphone / Headset
                    DeviceCategory.Earbuds => "\uE7F6",     // Earbuds / Audio
                    DeviceCategory.Gamepad => "\uE7FC",     // Game controller
                    DeviceCategory.Speaker => "\uE7F5",     // Speaker
                    _ => "\uE702"                           // Generic Bluetooth/Device
                };
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}

