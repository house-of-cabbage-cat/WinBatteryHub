using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using WinBatteryHub.Models;
using WinBatteryHub.Services;

namespace WinBatteryHub.UI
{
    public class DeviceAliasItem
    {
        public string Id { get; set; } = string.Empty;
        public string OriginalName { get; set; } = string.Empty;
        public string CustomName { get; set; } = string.Empty;
        internal string InitialName { get; init; } = string.Empty;
        internal IReadOnlyList<string> LegacyIds { get; init; } = Array.Empty<string>();
    }

    public partial class SettingsWindow : Window
    {
        private readonly AppConfigManager _configManager;
        private readonly DeviceMonitorService _monitorService;
        private readonly ObservableCollection<DeviceAliasItem> _aliasItems = new();
        private string _initialTheme = "System";
        private bool _isLoading = true;
        private bool _settingsSaved;

        public SettingsWindow(AppConfigManager configManager, DeviceMonitorService monitorService)
        {
            InitializeComponent();
            _configManager = configManager;
            _monitorService = monitorService;

            LoadSettings();
        }

        private void LoadSettings()
        {
            _isLoading = true;
            var cfg = _configManager.Config;

            _initialTheme = string.IsNullOrWhiteSpace(cfg.AppTheme) ? "System" : cfg.AppTheme;

            // Theme
            foreach (ComboBoxItem item in CmbTheme.Items)
            {
                if (item.Tag?.ToString()?.Equals(_initialTheme, StringComparison.OrdinalIgnoreCase) == true)
                {
                    CmbTheme.SelectedItem = item;
                    break;
                }
            }
            if (CmbTheme.SelectedItem == null)
            {
                CmbTheme.SelectedIndex = 0; // Default System
            }

            ChkAutoStart.IsChecked = cfg.StartWithWindows;
            ChkAlertEnabled.IsChecked = cfg.LowBatteryAlertEnabled;
            SliderThreshold.Value = cfg.LowBatteryThreshold;

            // Interval
            foreach (ComboBoxItem item in CmbInterval.Items)
            {
                if (item.Tag != null && int.TryParse(item.Tag.ToString(), out int tagSec) && tagSec == cfg.PollingIntervalSeconds)
                {
                    CmbInterval.SelectedItem = item;
                    break;
                }
            }
            if (CmbInterval.SelectedItem == null)
            {
                CmbInterval.SelectedIndex = 1; // Default 30s
            }

            // Populate Aliases from detected devices
            _aliasItems.Clear();
            foreach (var dev in _monitorService.Devices.Where(device => device.HasStableId))
            {
                string existingAlias = DeviceMonitorService.GetNickname(cfg, dev);
                _aliasItems.Add(new DeviceAliasItem
                {
                    Id = dev.Id,
                    OriginalName = dev.Name,
                    CustomName = existingAlias,
                    InitialName = existingAlias,
                    LegacyIds = dev.LegacyIds
                });
            }
            ItemsDeviceAliases.ItemsSource = _aliasItems;

            _isLoading = false;
        }

        private void CmbTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;

            if (CmbTheme.SelectedItem is ComboBoxItem item && item.Tag != null)
            {
                string themeTag = item.Tag.ToString()!;
                ThemeManager.Instance.ApplyTheme(themeTag);
            }
        }

        private async void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var original = _configManager.Config;
            var cfg = new AppConfig
            {
                AppTheme = (CmbTheme.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? original.AppTheme,
                StartWithWindows = ChkAutoStart.IsChecked == true,
                LowBatteryAlertEnabled = ChkAlertEnabled.IsChecked == true,
                LowBatteryThreshold = (int)SliderThreshold.Value,
                PollingIntervalSeconds = original.PollingIntervalSeconds,
                MinimizeToTrayOnClose = original.MinimizeToTrayOnClose,
                HiddenDevices = original.HiddenDevices.ToList(),
                DeviceNicknames = new Dictionary<string, string>(original.DeviceNicknames, StringComparer.OrdinalIgnoreCase)
            };

            if (CmbInterval.SelectedItem is ComboBoxItem selectedItem &&
                selectedItem.Tag != null &&
                int.TryParse(selectedItem.Tag.ToString(), out int sec))
            {
                cfg.PollingIntervalSeconds = sec;
            }

            foreach (var item in _aliasItems)
            {
                string name = item.CustomName.Trim();
                if (name == item.InitialName) continue;
                foreach (string id in item.LegacyIds) cfg.DeviceNicknames.Remove(id);
                if (name.Length == 0) cfg.DeviceNicknames.Remove(item.Id);
                else cfg.DeviceNicknames[item.Id] = name;
            }

            try { _configManager.SaveConfig(cfg); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                System.Windows.MessageBox.Show(this, $"设置未保存。{Environment.NewLine}{ex.Message}",
                    "WinBatteryHub", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _settingsSaved = true;
            ThemeManager.Instance.SetTheme(cfg.AppTheme);
            _monitorService.UpdatePollingInterval(cfg.PollingIntervalSeconds);
            await _monitorService.ApplySettingsAsync();
            Close();
        }

        private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosed(EventArgs e)
        {
            if (!_settingsSaved) ThemeManager.Instance.ApplyTheme(_initialTheme);
            base.OnClosed(e);
        }
    }
}
