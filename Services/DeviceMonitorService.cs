using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using WinBatteryHub.Models;
using WinBatteryHub.Services.Providers;
using WpfApplication = System.Windows.Application;

namespace WinBatteryHub.Services
{
    public class DeviceMonitorService : IDisposable
    {
        private readonly IHardwareBatteryProvider[] _providers;
        private readonly AppConfigManager _configManager;
        private readonly NotificationService? _notificationService;
        private readonly Dispatcher? _dispatcher = WpfApplication.Current?.Dispatcher;
        private readonly object _lifecycleLock = new();
        private readonly object _headlessLock = new();
        private readonly Dictionary<string, IHardwareBatteryProvider> _deviceOwners = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IReadOnlyList<string>> _knownLegacyIds = new(StringComparer.OrdinalIgnoreCase);
        private System.Threading.Timer? _pollTimer;
        private Task<List<DeviceBatteryInfo>>? _activeRefresh;
        private volatile bool _disposed;

        public ObservableCollection<DeviceBatteryInfo> Devices { get; } = new();
        public DateTime? LastScanCompletedAt { get; private set; }
        public event EventHandler? DevicesUpdated;

        public DeviceMonitorService(AppConfigManager configManager) : this(configManager, new NotificationService()) { }

        internal DeviceMonitorService(AppConfigManager configManager, NotificationService? notifications) : this(configManager,
            notifications,
            new LogitechHidBatteryProvider(), new WinRtBluetoothProvider(),
            new XInputBatteryProvider(), new WirelessKeyboardBatteryProvider(), new AusdomG03ProBatteryProvider())
        {
        }

        internal DeviceMonitorService(AppConfigManager configManager, NotificationService? notifications,
            params IHardwareBatteryProvider[] providers)
        {
            _configManager = configManager;
            _notificationService = notifications;
            _providers = providers;

            foreach (var provider in _providers.OfType<IRealtimeBatteryProvider>())
                provider.DeviceBatteryUpdated += OnDeviceBatteryUpdated;

            ThemeManager.Instance.ThemeChanged += OnThemeChanged;
        }

        public async Task StartAsync()
        {
            await RefreshAllDevicesAsync();

            lock (_lifecycleLock)
            {
                if (_disposed || _pollTimer != null) return;
                var interval = GetInterval(_configManager.Config.PollingIntervalSeconds);
                _pollTimer = new System.Threading.Timer(PollOnTimer, null, interval, interval);
            }
        }

        public void UpdatePollingInterval(int seconds)
        {
            var interval = GetInterval(seconds);
            lock (_lifecycleLock) _pollTimer?.Change(interval, interval);
        }

        private static TimeSpan GetInterval(int seconds) => TimeSpan.FromSeconds(Math.Clamp(seconds, 10, 86400));

        private async void PollOnTimer(object? state)
        {
            try { await RefreshAllDevicesAsync(); }
            catch (Exception ex) { Trace.TraceWarning($"Device refresh failed: {ex.Message}"); }
        }

        public Task<List<DeviceBatteryInfo>> RefreshAllDevicesAsync()
        {
            lock (_lifecycleLock)
            {
                if (_disposed) return Task.FromResult(new List<DeviceBatteryInfo>());
                if (_activeRefresh is { IsCompleted: false }) return _activeRefresh;

                _activeRefresh = Task.Run(PollProvidersAsync);
                return _activeRefresh;
            }
        }

        private async Task<List<DeviceBatteryInfo>> PollProvidersAsync()
        {
            var scanStarted = DateTime.UtcNow;
            var discovered = new List<DeviceBatteryInfo>();
            var scans = new List<(IHardwareBatteryProvider Provider, List<DeviceBatteryInfo>? Devices)>();

            foreach (var provider in _providers)
            {
                if (_disposed) break;

                try
                {
                    var results = await provider.PollDevicesAsync();
                    scans.Add((provider, results));
                    discovered.AddRange(results);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"Failed to scan {provider.ProviderName}: {ex.Message}");
                    scans.Add((provider, null));
                }
            }

            await DispatchAsync(() =>
            {
                var config = _configManager.Config;
                RemoveHiddenDevices(config);
                foreach (var (provider, devices) in scans)
                {
                    if (devices == null)
                    {
                        foreach (var device in Devices.Where(device =>
                            _deviceOwners.TryGetValue(device.Id, out var owner) && owner == provider && device.LastUpdated <= scanStarted))
                        {
                            device.IsConnected = false;
                            device.IsConnectionUnknown = true;
                            device.Status = BatteryStatus.Unknown;
                            device.IsBatteryReadingStale = device.BatteryPercentage >= 0;
                        }
                        continue;
                    }

                    foreach (var device in devices) ApplyObservation(provider, device, config);

                    var seen = devices.Select(device => device.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var sources = devices.Select(device => device.ReadingSource).Where(source => source.Length > 0).ToHashSet();
                    foreach (var existing in Devices.ToArray())
                    {
                        if (!_deviceOwners.TryGetValue(existing.Id, out var owner) || owner != provider || seen.Contains(existing.Id) ||
                            existing.LastUpdated > scanStarted)
                        {
                            continue;
                        }

                        bool sourceChanged = sources.Count > 0 && existing.ReadingSource.Length > 0 &&
                            !sources.Contains(existing.ReadingSource);
                        if (!existing.HasStableId || sourceChanged)
                        {
                            RemoveDevice(existing);
                        }
                        else
                        {
                            existing.IsConnected = false;
                            existing.IsConnectionUnknown = false;
                            existing.Status = BatteryStatus.Unknown;
                            existing.IsBatteryReadingStale = existing.BatteryPercentage >= 0;
                            existing.LastUpdated = scanStarted;
                        }
                    }
                }

                LastScanCompletedAt = DateTime.UtcNow;
                DevicesUpdated?.Invoke(this, EventArgs.Empty);
            });

            return discovered;
        }

        private async void OnDeviceBatteryUpdated(object? sender, DeviceBatteryInfo observation)
        {
            if (sender is not IHardwareBatteryProvider provider) return;
            try
            {
                await DispatchAsync(() =>
                {
                    var config = _configManager.Config;
                    RemoveHiddenDevices(config);
                    ApplyObservation(provider, observation, config);
                    DevicesUpdated?.Invoke(this, EventArgs.Empty);
                });
            }
            catch (Exception ex) { Trace.TraceWarning($"Device update failed: {ex.Message}"); }
        }

        public Task ApplySettingsAsync() => DispatchAsync(() =>
        {
            var config = _configManager.Config;
            RemoveHiddenDevices(config);
            foreach (var device in Devices) device.CustomName = GetNickname(config, device);
            DevicesUpdated?.Invoke(this, EventArgs.Empty);
        });

        private void ApplyObservation(IHardwareBatteryProvider provider, DeviceBatteryInfo observation, AppConfig config)
        {
            if (string.IsNullOrWhiteSpace(observation.Id)) return;

            _knownLegacyIds.TryGetValue(observation.Id, out var aliases);
            if (observation.LegacyIds.Count > 0)
            {
                aliases = (aliases ?? Array.Empty<string>()).Concat(observation.LegacyIds)
                    .Where(id => !id.Equals(observation.Id, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                _knownLegacyIds[observation.Id] = aliases;
            }
            aliases ??= Array.Empty<string>();
            if (IsHidden(config, observation.Id, aliases)) return;

            var existing = Devices.FirstOrDefault(device => string.Equals(device.Id, observation.Id, StringComparison.OrdinalIgnoreCase));
            if (existing == null && observation.ReadingSource.Length > 0)
            {
                existing = Devices.FirstOrDefault(device => aliases.Contains(device.Id, StringComparer.OrdinalIgnoreCase) &&
                    device.ReadingSource == observation.ReadingSource &&
                    _deviceOwners.TryGetValue(device.Id, out var owner) && owner == provider);
            }
            if (existing is not null && existing.LastUpdated > observation.LastUpdated) return;

            var device = existing ?? new DeviceBatteryInfo { Id = observation.Id, HasStableId = observation.HasStableId };
            if (existing != null && !string.Equals(device.Id, observation.Id, StringComparison.OrdinalIgnoreCase))
            {
                _deviceOwners.Remove(device.Id);
                device.Id = observation.Id;
            }
            device.LegacyIds = aliases;
            device.ReadingSource = observation.ReadingSource;
            device.Name = observation.Name;
            device.CustomName = GetNickname(config, device);
            device.Category = observation.Category;
            device.ConnectionType = observation.ConnectionType;
            device.IsConnected = observation.IsConnected;
            device.IsConnectionUnknown = observation.IsConnectionUnknown;
            device.Status = observation.Status;
            device.LastUpdated = observation.LastUpdated;
            device.BatteryLevelDescription = observation.BatteryLevelDescription;

            bool hasPercentage = observation.BatteryPercentage is >= 0 and <= 100;
            bool keepPrevious = !hasPercentage && device.BatteryPercentage >= 0 &&
                string.IsNullOrEmpty(observation.BatteryLevelDescription);
            device.IsBatteryReadingStale = observation.IsBatteryReadingStale || keepPrevious ||
                (hasPercentage && !observation.IsConnected);
            if (!keepPrevious) device.BatteryPercentage = hasPercentage ? observation.BatteryPercentage : -1;

            _deviceOwners[device.Id] = provider;
            if (existing is null) Devices.Add(device);
            if (config.LowBatteryAlertEnabled) _notificationService?.NotifyLowBattery(device, config.LowBatteryThreshold);
        }

        private static bool IsHidden(AppConfig config, string id, IReadOnlyList<string> aliases) =>
            config.HiddenDevices.Contains(id, StringComparer.OrdinalIgnoreCase) ||
            aliases.Any(alias => config.HiddenDevices.Contains(alias, StringComparer.OrdinalIgnoreCase));

        internal static string GetNickname(AppConfig config, DeviceBatteryInfo device)
        {
            if (!device.HasStableId) return string.Empty;
            if (config.DeviceNicknames.TryGetValue(device.Id, out var name)) return name;
            foreach (string id in device.LegacyIds)
                if (config.DeviceNicknames.TryGetValue(id, out name)) return name;
            return string.Empty;
        }

        private void RemoveHiddenDevices(AppConfig config)
        {
            foreach (var device in Devices.Where(device => IsHidden(config, device.Id, device.LegacyIds)).ToArray())
                RemoveDevice(device);
        }

        private void RemoveDevice(DeviceBatteryInfo device)
        {
            Devices.Remove(device);
            _deviceOwners.Remove(device.Id);
            _notificationService?.ForgetDevice(device.Id);
        }

        private async void OnThemeChanged(bool isLight)
        {
            try
            {
                await DispatchAsync(() =>
                {
                    foreach (var device in Devices) device.RefreshThemeColors();
                });
            }
            catch (Exception ex) { Trace.TraceWarning($"Could not update device colors: {ex.Message}"); }
        }

        private Task DispatchAsync(Action action)
        {
            void Update()
            {
                if (!_disposed) action();
            }

            if (_dispatcher != null)
            {
                if (_dispatcher.HasShutdownStarted) return Task.CompletedTask;
                if (!_dispatcher.CheckAccess()) return _dispatcher.InvokeAsync(Update).Task;
                Update();
            }
            else
            {
                lock (_headlessLock) Update();
            }

            return Task.CompletedTask;
        }

        public void Dispose()
        {
            Task? activeRefresh;
            lock (_lifecycleLock)
            {
                if (_disposed) return;
                _disposed = true;
                _pollTimer?.Dispose();
                activeRefresh = _activeRefresh;
            }

            ThemeManager.Instance.ThemeChanged -= OnThemeChanged;
            foreach (var provider in _providers.OfType<IRealtimeBatteryProvider>()) provider.DeviceBatteryUpdated -= OnDeviceBatteryUpdated;

            if (activeRefresh is { IsCompleted: false })
                _ = activeRefresh.ContinueWith(_ => DisposeProviders(), TaskScheduler.Default);
            else
                DisposeProviders();
        }

        private void DisposeProviders()
        {
            foreach (var provider in _providers) provider.Dispose();
        }
    }
}


