using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using WinBatteryHub.Models;

namespace WinBatteryHub.Services
{
    public class AppConfigManager
    {
        private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppRegistryName = "WinBatteryHub";
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private readonly string _configPath;
        private readonly object _saveLock = new();
        private bool _preserveUnreadableConfig;

        public AppConfig Config { get; private set; }

        public AppConfigManager() : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinBatteryHub", "config.json"))
        {
        }

        internal AppConfigManager(string configPath)
        {
            _configPath = Path.GetFullPath(configPath);
            Config = LoadConfig();
        }

        private AppConfig LoadConfig()
        {
            try
            {
                using var file = File.OpenRead(_configPath);
                var config = JsonSerializer.Deserialize<AppConfig>(file)
                    ?? throw new JsonException("Configuration must contain a JSON object.");
                config.PollingIntervalSeconds = Math.Clamp(config.PollingIntervalSeconds, 10, 86400);
                config.LowBatteryThreshold = Math.Clamp(config.LowBatteryThreshold, 0, 100);
                config.HiddenDevices = (config.HiddenDevices ?? new List<string>())
                    .Where(id => !string.IsNullOrWhiteSpace(id)).Select(NormalizeDeviceId)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                var nicknames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (id, name) in config.DeviceNicknames ?? new Dictionary<string, string>())
                {
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
                    string normalized = NormalizeDeviceId(id);
                    if (normalized == id) nicknames[normalized] = name;
                    else nicknames.TryAdd(normalized, name);
                }
                config.DeviceNicknames = nicknames;
                return config;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return new AppConfig();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _preserveUnreadableConfig = true;
                Trace.TraceWarning($"Failed to load configuration: {ex.Message}");
                return new AppConfig();
            }
        }

        private static string NormalizeDeviceId(string id)
        {
            const string prefix = @"BTHENUM\DEV_";
            int addressEnd = prefix.Length + 12;
            if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && id.Length >= addressEnd &&
                (id.Length == addressEnd || id[addressEnd] == '\\'))
            {
                string address = id[prefix.Length..addressEnd];
                if (address.All(Uri.IsHexDigit)) return $"BLUETOOTH_{address.ToUpperInvariant()}";
            }
            return id;
        }

        public void SaveConfig(AppConfig config)
        {
            lock (_saveLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
                string temporaryPath = _configPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                bool autoStartChanged = config.StartWithWindows != Config.StartWithWindows;

                try
                {
                    using (var file = new FileStream(temporaryPath, FileMode.CreateNew))
                    {
                        JsonSerializer.Serialize(file, config, JsonOptions);
                        file.Flush(flushToDisk: true);
                    }

                    if (autoStartChanged) SetAutoStart(config.StartWithWindows);
                    try
                    {
                        if (_preserveUnreadableConfig && File.Exists(_configPath))
                        {
                            string backupPath = _configPath + ".backup-" + Guid.NewGuid().ToString("N");
                            File.Replace(temporaryPath, _configPath, backupPath);
                        }
                        else
                        {
                            File.Move(temporaryPath, _configPath, overwrite: true);
                        }
                    }
                    catch
                    {
                        if (autoStartChanged) SetAutoStart(Config.StartWithWindows);
                        throw;
                    }

                    _preserveUnreadableConfig = false;
                    Config = config;
                }
                finally
                {
                    try { File.Delete(temporaryPath); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning($"Failed to remove temporary configuration: {ex.Message}");
                    }
                }
            }
        }

        private static void SetAutoStart(bool enable)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunRegistryKey)
                ?? throw new IOException("Could not open the Windows startup registry key.");

            if (enable)
            {
                string executable = Environment.ProcessPath
                    ?? throw new IOException("Could not identify the WinBatteryHub executable.");
                key.SetValue(AppRegistryName, $"\"{executable}\"");
            }
            else
            {
                key.DeleteValue(AppRegistryName, throwOnMissingValue: false);
            }
        }
    }
}
