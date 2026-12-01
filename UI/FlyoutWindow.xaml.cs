using System;
using System.Linq;
using System.Windows;
using WinBatteryHub.Services;
using WpfSize = System.Windows.Size;

namespace WinBatteryHub.UI
{
    public partial class FlyoutWindow : Window
    {
        private readonly DeviceMonitorService _monitorService;
        private readonly Action _openSettings;
        private bool _isRefreshing;

        public FlyoutWindow(DeviceMonitorService monitorService, Action openSettings)
        {
            InitializeComponent();
            _monitorService = monitorService;
            _openSettings = openSettings;

            ItemsDevices.ItemsSource = _monitorService.Devices;

            _monitorService.DevicesUpdated += OnDevicesUpdated;

            // Auto-hide when focus is lost (clicking outside)
            Deactivated += (s, e) =>
            {
                Hide();
            };

            // Dynamically re-anchor to bottom-right tray if window size changes due to content
            SizeChanged += (s, e) =>
            {
                if (IsVisible)
                {
                    PositionAtTray();
                }
            };

            UpdateUIState();
        }

        public void ToggleVisibility()
        {
            if (IsVisible)
            {
                Hide();
            }
            else
            {
                UpdateUIState();
                Measure(new WpfSize(Width, double.PositiveInfinity));
                Arrange(new Rect(0, 0, Width, DesiredSize.Height));
                PositionAtTray();
                Show();
                Activate();
            }
        }

        private void PositionAtTray()
        {
            // Position near bottom-right of primary screen
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Right - Width - 12;

            double h = ActualHeight;
            if (h <= 0 || double.IsNaN(h))
            {
                Measure(new WpfSize(Width, double.PositiveInfinity));
                h = DesiredSize.Height;
            }

            if (h <= 0 || double.IsNaN(h))
            {
                h = 200; // safe fallback
            }

            Top = workArea.Bottom - h - 12;
        }

        private void OnDevicesUpdated(object? sender, EventArgs e)
        {
            Dispatcher.Invoke(UpdateUIState);
        }

        private void UpdateUIState()
        {
            int count = _monitorService.Devices.Count(d => d.IsConnected);
            TxtStatusSummary.Text = _isRefreshing ? "正在扫描硬件设备..." :
                count > 0 ? $"已连接 {count} 个设备" : "未检测到在线设备";

            bool hasDevices = _monitorService.Devices.Count > 0;
            PanelEmptyState.Visibility = hasDevices ? Visibility.Collapsed : Visibility.Visible;
            ScrollDevices.Visibility = hasDevices ? Visibility.Visible : Visibility.Collapsed;

            TxtLastUpdate.Text = _monitorService.LastScanCompletedAt is { } completed
                ? $"扫描于 {completed.ToLocalTime():HH:mm:ss}" : "等待首次扫描";
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            if (_isRefreshing) return;
            _isRefreshing = true;
            UpdateUIState();
            try { await _monitorService.RefreshAllDevicesAsync(); }
            finally
            {
                _isRefreshing = false;
                UpdateUIState();
            }
        }

        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            _openSettings();
        }
    }
}
