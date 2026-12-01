using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using WinBatteryHub.Services;

namespace WinBatteryHub.UI
{
    public class TrayIconManager : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly DeviceMonitorService _monitorService;
        private readonly Action _toggleFlyout;
        private readonly Action _showSettings;
        private readonly Action _exitApp;

        public TrayIconManager(
            DeviceMonitorService monitorService,
            Action toggleFlyout,
            Action showSettings,
            Action exitApp)
        {
            _monitorService = monitorService;
            _toggleFlyout = toggleFlyout;
            _showSettings = showSettings;
            _exitApp = exitApp;

            _notifyIcon = new NotifyIcon
            {
                Icon = CreateBatteryIcon(),
                Visible = true,
                Text = "WinBatteryHub - 电脑无线设备电量管家"
            };

            // Left Click toggles flyout
            _notifyIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    _toggleFlyout();
                }
            };

            // Double Click opens settings
            _notifyIcon.DoubleClick += (s, e) =>
            {
                _showSettings();
            };

            // Context Menu
            var contextMenu = new ContextMenuStrip();
            contextMenu.Items.Add("⚡ 显示电量浮窗", null, (s, e) => _toggleFlyout());
            contextMenu.Items.Add("🔄 立即刷新电量", null, async (s, e) => await _monitorService.RefreshAllDevicesAsync());
            contextMenu.Items.Add(new ToolStripSeparator());
            contextMenu.Items.Add("⚙️ 软件设置", null, (s, e) => _showSettings());
            contextMenu.Items.Add("❌ 退出软件", null, (s, e) => _exitApp());

            _notifyIcon.ContextMenuStrip = contextMenu;

            // Subscribe to device updates to update tooltip summary
            _monitorService.DevicesUpdated += OnDevicesUpdated;
            UpdateTooltip();
        }

        private void OnDevicesUpdated(object? sender, EventArgs e)
        {
            UpdateTooltip();
        }

        internal bool ShowLowBatteryAlert(string title, string message)
        {
            if (!_notifyIcon.Visible) return false;
            _notifyIcon.ShowBalloonTip(5000, title, message, ToolTipIcon.Warning);
            return true;
        }

        private void UpdateTooltip()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("WinBatteryHub 电量管家");

                var connectedDevices = _monitorService.Devices
                    .Where(d => d.IsConnected)
                    .ToList();

                if (connectedDevices.Count == 0)
                {
                    sb.AppendLine("未检测到在线设备");
                }
                else
                {
                    foreach (var dev in connectedDevices.Take(4))
                    {
                        var status = dev.IsCharging ? "⚡充电" : dev.BatteryDisplayText;
                        sb.AppendLine($"{Truncate(dev.DisplayName, 12)}: {status}");
                    }
                }

                string text = sb.ToString().TrimEnd();
                // Windows NotifyIcon.Text max length is 63 or 127 characters
                if (text.Length >= 64)
                {
                    text = text.Substring(0, 60) + "...";
                }
                _notifyIcon.Text = text;
            }
            catch
            {
                _notifyIcon.Text = "WinBatteryHub 电量管家";
            }
        }

        private static string Truncate(string value, int maxChars)
        {
            return value.Length <= maxChars ? value : value.Substring(0, maxChars - 1) + "…";
        }

        private static Icon CreateBatteryIcon()
        {
            using var bitmap = new Bitmap(32, 32);
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            // Battery body outline (Green accent)
            using (var pen = new Pen(Color.FromArgb(240, 240, 240), 2.2f))
            {
                // Rounded rectangle for battery body
                g.DrawRoundedRectangle(pen, new RectangleF(4, 8, 22, 16), 3);
            }

            // Battery positive nipple
            using (var brush = new SolidBrush(Color.FromArgb(200, 200, 200)))
            {
                g.FillRoundedRectangle(brush, new RectangleF(26, 12, 3, 8), 1);
            }

            // Battery fill (75% green charge)
            using (var fillBrush = new SolidBrush(Color.FromArgb(0, 210, 106)))
            {
                g.FillRoundedRectangle(fillBrush, new RectangleF(6.5f, 10.5f, 13, 11), 2);
            }

            // Draw small lightning bolt inside
            using (var boltBrush = new SolidBrush(Color.White))
            {
                PointF[] bolt = new PointF[]
                {
                    new PointF(14, 11),
                    new PointF(11, 16),
                    new PointF(13.5f, 16),
                    new PointF(12, 21),
                    new PointF(17, 15),
                    new PointF(14.5f, 15)
                };
                g.FillPolygon(boltBrush, bolt);
            }

            IntPtr hIcon = bitmap.GetHicon();
            return Icon.FromHandle(hIcon);
        }

        public void Dispose()
        {
            _monitorService.DevicesUpdated -= OnDevicesUpdated;
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
    }

    internal static class GraphicsExtensions
    {
        public static void DrawRoundedRectangle(this Graphics g, Pen pen, RectangleF rect, float radius)
        {
            using var path = CreateRoundedRectanglePath(rect, radius);
            g.DrawPath(pen, path);
        }

        public static void FillRoundedRectangle(this Graphics g, Brush brush, RectangleF rect, float radius)
        {
            using var path = CreateRoundedRectanglePath(rect, radius);
            g.FillPath(brush, path);
        }

        private static GraphicsPath CreateRoundedRectanglePath(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
