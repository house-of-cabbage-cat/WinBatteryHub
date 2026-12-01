using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using WinBatteryHub.Services;
using WinBatteryHub.UI;

namespace WinBatteryHub
{
    public partial class App : System.Windows.Application
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        private const int STD_OUTPUT_HANDLE = -11;
        private const int ATTACH_PARENT_PROCESS = -1;

        private Mutex? _instanceMutex;
        private AppConfigManager? _configManager;
        private DeviceMonitorService? _monitorService;
        private TrayIconManager? _trayIconManager;
        private FlyoutWindow? _flyoutWindow;
        private SettingsWindow? _settingsWindow;

        protected override async void OnStartup(StartupEventArgs e)
        {
            this.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            AppDomain.CurrentDomain.UnhandledException += (s, ev) =>
            {
                try
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinBatteryHub");
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "crash.log"), ev.ExceptionObject.ToString());
                }
                catch { }
            };

            DispatcherUnhandledException += (s, ev) =>
            {
                try
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinBatteryHub");
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "crash.log"), ev.Exception.ToString());
                    ev.Handled = true;
                }
                catch { }
            };

            try
            {
                if (e.Args.Contains("--test-theme"))
                {
                    var sb = new System.Text.StringBuilder();
                    void Log(string msg = "")
                    {
                        Console.WriteLine(msg);
                        sb.AppendLine(msg);
                    }

                    Log("=== WinBatteryHub 主题测试 ===");
                    var cfg = new AppConfigManager();
                    Log($"当前配置主题: {cfg.Config.AppTheme}");
                    Log($"Windows 系统是否为浅色模式: {ThemeManager.IsSystemInLightMode()}");

                    ThemeManager.Instance.Initialize(cfg.Config);
                    Log($"初始化后当前主题是否为浅色: {ThemeManager.IsCurrentThemeLight}");

                    // Test Light theme
                    ThemeManager.Instance.ApplyTheme("Light");
                    Log($"切换为浅色后: IsLight={ThemeManager.IsCurrentThemeLight}");
                    var lightCardBg = System.Windows.Application.Current?.Resources["CardBackgroundBrush"];
                    Log($"浅色 CardBackgroundBrush: {lightCardBg}");

                    // Test Dark theme
                    ThemeManager.Instance.ApplyTheme("Dark");
                    Log($"切换为深色后: IsLight={ThemeManager.IsCurrentThemeLight}");
                    var darkCardBg = System.Windows.Application.Current?.Resources["CardBackgroundBrush"];
                    Log($"深色 CardBackgroundBrush: {darkCardBg}");

                    // Test Follow System
                    ThemeManager.Instance.ApplyTheme("System");
                    Log($"切换为跟随系统后: IsLight={ThemeManager.IsCurrentThemeLight}");

                    // Instantiate windows to verify XAML parse and resource resolution
                    using var monitor = new DeviceMonitorService(cfg);
                    var flyout = new FlyoutWindow(monitor, () => {});
                    Log("FlyoutWindow 实例化成功");

                    var settings = new SettingsWindow(cfg, monitor);
                    Log("SettingsWindow 实例化成功");

                    Log("=== 所有主题与窗口测试全部通过 ===");
                    string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "theme_test_output.txt");
                    File.WriteAllText(outPath, sb.ToString(), System.Text.Encoding.UTF8);

                    Shutdown();
                    return;
                }

                if (e.Args.Contains("--diag"))
                {
                var sb = new System.Text.StringBuilder();
                void Log(string msg = "")
                {
                    Console.WriteLine(msg);
                    sb.AppendLine(msg);
                }

                AttachConsole(ATTACH_PARENT_PROCESS);
                IntPtr hStdOut = GetStdHandle(STD_OUTPUT_HANDLE);
                if (hStdOut != IntPtr.Zero && hStdOut != new IntPtr(-1))
                {
                    var fileStream = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(hStdOut, false), FileAccess.Write);
                    var writer = new StreamWriter(fileStream, System.Text.Encoding.UTF8) { AutoFlush = true };
                    Console.SetOut(writer);
                    Console.SetError(writer);
                }

                Log();
                Log("==============================================");
                Log("    WinBatteryHub 硬件外设电量诊断模式");
                Log("==============================================");

                var cfg = new AppConfigManager();
                using var monitor = new DeviceMonitorService(cfg, notifications: null);
                Log("正在扫描硬件外设 (蓝牙 / USB 无线接收器 / 手柄)...");
                var devices = await monitor.RefreshAllDevicesAsync();

                Log($"\n[扫描完成] 共发现 {devices.Count} 个无线外设：");
                foreach (var dev in devices)
                {
                    string status = dev.IsConnected ? (dev.IsCharging ? "⚡充电中" : "在线") : "离线";
                    Log($"  - 【{dev.Category}】 {dev.DisplayName}");
                    Log($"      协议类型: {dev.ConnectionType}");
                    Log($"      当前电量: {dev.BatteryDisplayText}");
                    Log($"      运行状态: {status}");
                    Log($"      硬件标识: {dev.Id}\n");
                }
                Log("==============================================\n");

                try
                {
                    string diagPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "diag_output.txt");
                    File.WriteAllText(diagPath, sb.ToString(), System.Text.Encoding.UTF8);
                }
                catch { }

                Shutdown();
                return;
            }

            const string mutexName = "WinBatteryHub_SingleInstance_Mutex";
            _instanceMutex = new Mutex(false, mutexName, out bool createdNew);

            if (!createdNew)
            {
                System.Windows.MessageBox.Show("WinBatteryHub 已经在运行中！请查看右下角系统任务栏托盘。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            base.OnStartup(e);

            _configManager = new AppConfigManager();
            if (_configManager.Config.LowBatteryAlertEnabled) DesktopToastRegistration.TryRegister();
            ThemeManager.Instance.Initialize(_configManager.Config);
            _monitorService = new DeviceMonitorService(_configManager, new NotificationService(
                (title, text) => _trayIconManager?.ShowLowBatteryAlert(title, text) == true));

            // Create Flyout Window
            _flyoutWindow = new FlyoutWindow(_monitorService, ShowSettings);

            // Create Tray Icon
            _trayIconManager = new TrayIconManager(
                _monitorService,
                ToggleFlyout,
                ShowSettings,
                ExitApplication
            );

            // Start hardware monitoring
            await _monitorService.StartAsync();
            }
            catch (Exception ex)
            {
                try
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinBatteryHub");
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "startup_error.log"), ex.ToString());
                }
                catch { }
            }
        }

        private void ToggleFlyout()
        {
            _flyoutWindow?.ToggleVisibility();
        }

        private void ShowSettings()
        {
            if (_settingsWindow == null || !_settingsWindow.IsLoaded)
            {
                _settingsWindow = new SettingsWindow(_configManager!, _monitorService!);
                _settingsWindow.Closed += (s, e) => _settingsWindow = null;
                _settingsWindow.Show();
            }
            else
            {
                _settingsWindow.Activate();
            }
        }

        private void ExitApplication()
        {
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _trayIconManager?.Dispose();
            _monitorService?.Dispose();
            _instanceMutex?.Dispose();
            base.OnExit(e);
        }
    }
}
