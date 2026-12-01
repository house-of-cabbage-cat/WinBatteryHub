using System.Diagnostics;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Storage.Streams;
using WinBatteryHub.Models;

namespace WinBatteryHub.Services.Providers
{
    public class WinRtBluetoothProvider : IRealtimeBatteryProvider
    {
        private const string AddressProperty = "System.Devices.Aep.DeviceAddress";
        private readonly Dictionary<string, BleConnection> _ble = new(StringComparer.OrdinalIgnoreCase);

        public string ProviderName => "Windows Bluetooth & BLE";
        public event EventHandler<DeviceBatteryInfo>? DeviceBatteryUpdated;

        public async Task<List<DeviceBatteryInfo>> PollDevicesAsync()
        {
            var results = new Dictionary<string, DeviceBatteryInfo>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var connected = await FindConnectedAsync(
                    BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
                var activeIds = connected.Select(device => device.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

                foreach (string id in _ble.Keys.Where(id => !activeIds.Contains(id)).ToArray())
                {
                    _ble[id].Dispose();
                    _ble.Remove(id);
                }

                foreach (var info in connected)
                {
                    var device = await ReadBleBatteryAsync(info);
                    if (device != null) results[device.Id] = device;
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"BLE enumeration failed: {ex.Message}");
            }

            try
            {
                var connected = await FindConnectedAsync(
                    BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
                foreach (var info in connected)
                {
                    if (string.IsNullOrWhiteSpace(info.Name)) continue;
                    string id = GetDeviceId(info);
                    if (results.TryGetValue(id, out var current) && current.IsConnected) continue;
                    results[id] = new DeviceBatteryInfo
                    {
                        Id = id,
                        Name = info.Name,
                        Category = DetermineCategory(info.Name),
                        ConnectionType = "Bluetooth"
                    };
                }
            }
            catch (Exception ex)
            {
                if (results.Count == 0) throw;
                Trace.TraceWarning($"Classic Bluetooth enumeration failed: {ex.Message}");
            }

            return results.Values.ToList();
        }

        private static async Task<DeviceInformationCollection> FindConnectedAsync(string selector)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            return await DeviceInformation.FindAllAsync(
                selector, new[] { AddressProperty }, DeviceInformationKind.AssociationEndpoint).AsTask(timeout.Token);
        }

        private static string GetDeviceId(DeviceInformation info)
        {
            if (info.Properties.TryGetValue(AddressProperty, out var value) && value is string address)
            {
                address = address.Replace(":", "").Replace("-", "");
                if (address.Length == 12 && address.All(Uri.IsHexDigit))
                    return $"BLUETOOTH_{address.ToUpperInvariant()}";
            }

            return info.Id;
        }

        private async Task<DeviceBatteryInfo?> ReadBleBatteryAsync(DeviceInformation info)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            int battery = -1;
            var observedAt = DateTime.UtcNow;
            _ble.TryGetValue(info.Id, out var connection);

            try
            {
                if (connection?.DisconnectObserved == true)
                {
                    connection.Dispose();
                    _ble.Remove(info.Id);
                    connection = null;
                }

                if (connection == null)
                {
                    var device = await BluetoothLEDevice.FromIdAsync(info.Id).AsTask(timeout.Token);
                    if (device != null)
                    {
                        connection = new BleConnection(device);
                        _ble[info.Id] = connection;
                    }
                }

                if (connection?.Device.ConnectionStatus == BluetoothConnectionStatus.Connected)
                {
                    var characteristic = await connection.GetBatteryCharacteristicAsync(timeout.Token);
                    if (characteristic != null)
                    {
                        var reading = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(timeout.Token);
                        observedAt = DateTime.UtcNow;
                        if (reading.Status == GattCommunicationStatus.Success) battery = DecodeBattery(reading.Value);
                        await TrySubscribeAsync(info, connection, characteristic, timeout.Token);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"BLE battery reading failed: {ex.Message}");
            }

            if (connection == null)
            {
                return string.IsNullOrWhiteSpace(info.Name) ? null : new DeviceBatteryInfo
                {
                    Id = GetDeviceId(info),
                    Name = info.Name,
                    Category = DetermineCategory(info.Name),
                    ConnectionType = "Bluetooth LE",
                    LastUpdated = observedAt
                };
            }

            if (string.IsNullOrWhiteSpace(info.Name) && string.IsNullOrWhiteSpace(connection.Device.Name)) return null;

            return CreateBleObservation(info, connection.Device, battery, observedAt);
        }

        private async Task TrySubscribeAsync(DeviceInformation info, BleConnection connection,
            GattCharacteristic characteristic, CancellationToken cancellationToken)
        {
            if (connection.Handler != null || !characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify))
                return;

            TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs> handler = (_, args) =>
            {
                try
                {
                    int battery = DecodeBattery(args.CharacteristicValue);
                    if (battery >= 0 && connection.Device.ConnectionStatus == BluetoothConnectionStatus.Connected)
                        DeviceBatteryUpdated?.Invoke(this, CreateBleObservation(info, connection.Device, battery, args.Timestamp.UtcDateTime));
                }
                catch (Exception ex) { Trace.TraceWarning($"BLE battery event failed: {ex.Message}"); }
            };

            characteristic.ValueChanged += handler;
            try
            {
                var status = await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(cancellationToken);
                if (status == GattCommunicationStatus.Success) connection.Handler = handler;
            }
            finally
            {
                if (connection.Handler == null) characteristic.ValueChanged -= handler;
            }
        }

        private static DeviceBatteryInfo CreateBleObservation(DeviceInformation info, BluetoothLEDevice device,
            int battery, DateTime observedAt)
        {
            string name = string.IsNullOrWhiteSpace(info.Name) ? device.Name : info.Name;
            return new DeviceBatteryInfo
            {
                Id = GetDeviceId(info),
                Name = name,
                Category = DetermineCategory(name),
                BatteryPercentage = battery,
                Status = battery == 100 ? BatteryStatus.Full : BatteryStatus.Unknown,
                IsConnected = device.ConnectionStatus == BluetoothConnectionStatus.Connected,
                ConnectionType = "Bluetooth LE",
                LastUpdated = observedAt
            };
        }

        private static int DecodeBattery(IBuffer value)
        {
            if (value.Length == 0) return -1;
            using var reader = DataReader.FromBuffer(value);
            int battery = reader.ReadByte();
            return battery <= 100 ? battery : -1;
        }

        private static DeviceCategory DetermineCategory(string name)
        {
            string lower = name.ToLowerInvariant();
            if (lower.Contains("mouse") || lower.Contains("g903") || lower.Contains("g502") || lower.Contains("g304"))
                return DeviceCategory.Mouse;
            if (lower.Contains("keyboard") || lower.Contains("k310") || lower.Contains("keychron") || lower.Contains("durgod") || lower.Contains("昔涟") || lower.Contains("腹灵") || lower.Contains("flesports"))
                return DeviceCategory.Keyboard;
            if (lower.Contains("wh-1000xm") || lower.Contains("headset") || lower.Contains("g933") || lower.Contains("bose") || lower.Contains("headphones"))
                return DeviceCategory.Headset;
            if (lower.Contains("airpods") || lower.Contains("earbuds") || lower.Contains("buds") || lower.Contains("wf-1000xm"))
                return DeviceCategory.Earbuds;
            if (lower.Contains("speaker") || lower.Contains("soundbar") || lower.Contains("s45") || lower.Contains("s-45"))
                return DeviceCategory.Speaker;
            if (lower.Contains("controller") || lower.Contains("gamepad") || lower.Contains("xbox") || lower.Contains("flydigi") || lower.Contains("vader") || lower.Contains("feizhi") || lower.Contains("手柄"))
                return DeviceCategory.Gamepad;

            return DeviceCategory.Other;
        }

        public void Dispose()
        {
            foreach (var connection in _ble.Values) connection.Dispose();
            _ble.Clear();
        }

        private sealed class BleConnection : IDisposable
        {
            public BluetoothLEDevice Device { get; }
            public bool DisconnectObserved => _disconnectObserved;
            public TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs>? Handler { get; set; }
            private GattDeviceService? _service;
            private GattCharacteristic? _characteristic;
            private bool _checkedService;
            private volatile bool _disconnectObserved;

            public BleConnection(BluetoothLEDevice device)
            {
                Device = device;
                Device.ConnectionStatusChanged += OnConnectionStatusChanged;
            }

            private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
            {
                if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected) _disconnectObserved = true;
            }

            public async Task<GattCharacteristic?> GetBatteryCharacteristicAsync(CancellationToken cancellationToken)
            {
                if (_checkedService) return _characteristic;
                if (_service == null)
                {
                    var services = await Device.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Cached)
                        .AsTask(cancellationToken);
                    if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
                    {
                        foreach (var service in services.Services) service.Dispose();
                        services = await Device.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Uncached)
                            .AsTask(cancellationToken);
                    }

                    if (services.Status != GattCommunicationStatus.Success)
                    {
                        foreach (var service in services.Services) service.Dispose();
                        return null;
                    }
                    _service = services.Services.FirstOrDefault();
                    foreach (var service in services.Services.Skip(1)) service.Dispose();
                    if (_service == null)
                    {
                        _checkedService = true;
                        return null;
                    }
                }

                var characteristics = await _service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Cached)
                    .AsTask(cancellationToken);
                if (characteristics.Status == GattCommunicationStatus.Success)
                {
                    _characteristic = characteristics.Characteristics.FirstOrDefault();
                    _checkedService = true;
                }
                return _characteristic;
            }

            public void Dispose()
            {
                Device.ConnectionStatusChanged -= OnConnectionStatusChanged;
                if (_characteristic != null && Handler != null) _characteristic.ValueChanged -= Handler;
                _service?.Dispose();
                Device.Dispose();
            }
        }
    }
}
