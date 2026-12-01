using System;
using System.Windows;
using Microsoft.Win32;
using WinBatteryHub.Models;
using WpfApplication = System.Windows.Application;

namespace WinBatteryHub.Services
{
    public class ThemeManager
    {
        public static ThemeManager Instance { get; } = new ThemeManager();

        public static bool IsCurrentThemeLight { get; private set; } = false;

        public event Action<bool>? ThemeChanged;

        private string _configuredTheme = "System"; // "System", "Light", "Dark"

        public string ConfiguredTheme => _configuredTheme;

        public void Initialize(AppConfig config)
        {
            _configuredTheme = string.IsNullOrWhiteSpace(config.AppTheme) ? "System" : config.AppTheme;

            // Listen to Windows system theme changes (Light/Dark mode changes)
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

            ApplyTheme(_configuredTheme);
        }

        public void SetTheme(string themeMode)
        {
            _configuredTheme = string.IsNullOrWhiteSpace(themeMode) ? "System" : themeMode;
            ApplyTheme(_configuredTheme);
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (_configuredTheme.Equals("System", StringComparison.OrdinalIgnoreCase))
            {
                WpfApplication.Current?.Dispatcher?.Invoke(() =>
                {
                    ApplyTheme("System");
                });
            }
        }

        public void ApplyTheme(string themeMode)
        {
            bool isLight = false;
            if (themeMode.Equals("Light", StringComparison.OrdinalIgnoreCase))
            {
                isLight = true;
            }
            else if (themeMode.Equals("Dark", StringComparison.OrdinalIgnoreCase))
            {
                isLight = false;
            }
            else // "System"
            {
                isLight = IsSystemInLightMode();
            }

            IsCurrentThemeLight = isLight;

            // Load appropriate ResourceDictionary
            var themeUri = isLight
                ? new Uri("/Themes/LightTheme.xaml", UriKind.Relative)
                : new Uri("/Themes/DarkTheme.xaml", UriKind.Relative);

            try
            {
                var dict = new ResourceDictionary { Source = themeUri };

                var appResources = WpfApplication.Current?.Resources;
                if (appResources != null)
                {
                    appResources.MergedDictionaries.Clear();
                    appResources.MergedDictionaries.Add(dict);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load theme dictionary: {ex.Message}");
            }

            ThemeChanged?.Invoke(isLight);
        }

        public static bool IsSystemInLightMode()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                var val = key?.GetValue("AppsUseLightTheme");
                if (val is int intVal)
                {
                    return intVal != 0;
                }
            }
            catch { }
            return false;
        }
    }
}
