using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinBatteryHub.Models;
using WinBatteryHub.Services;
using WinBatteryHub.Services.Providers;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace WinBatteryHub.Tests;

[TestClass]
public sealed class MonitorTests
{
    [TestMethod]
    public async Task RefreshCallsShareAnInProgressScanAndWaitForTheCollection()
    {
        using var folder = new TestFolder();
        var provider = new FakeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var report = new TaskCompletionSource<List<DeviceBatteryInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Read = () =>
        {
            started.SetResult();
            return report.Task;
        };
        using var monitor = new DeviceMonitorService(folder.CreateConfig(), null, provider);

        var first = monitor.RefreshAllDevicesAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = monitor.RefreshAllDevicesAsync();
        Assert.AreSame(first, second);
        Assert.IsFalse(second.IsCompleted);
        report.SetResult([Sample("mouse", 40)]);
        await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.HasCount(1, monitor.Devices);
        Assert.AreEqual(40, monitor.Devices[0].BatteryPercentage);
        Assert.IsNotNull(monitor.LastScanCompletedAt);
    }

    [TestMethod]
    public async Task HiddenDevicesAreRemovedAndStayHiddenThroughRealTimeUpdates()
    {
        using var folder = new TestFolder();
        var config = folder.CreateConfig();
        var provider = new FakeProvider { Read = () => Task.FromResult<List<DeviceBatteryInfo>>([Sample("mouse", 1)]) };
        var notifications = new List<string>();
        using var monitor = new DeviceMonitorService(config, CaptureNotifications(notifications), provider);
        config.Config.LowBatteryAlertEnabled = false;
        await monitor.RefreshAllDevicesAsync();
        Assert.HasCount(1, monitor.Devices);

        config.Config.HiddenDevices.Add("MOUSE");
        config.Config.LowBatteryAlertEnabled = true;
        provider.Emit(Sample("mouse", 0));
        await monitor.RefreshAllDevicesAsync();

        Assert.IsEmpty(monitor.Devices);
        Assert.IsEmpty(notifications);
    }

    [TestMethod]
    public async Task RealTimeZeroPercentWarnsAndAPollDoesNotRepeatIt()
    {
        using var folder = new TestFolder();
        var config = folder.CreateConfig();
        config.Config.DeviceNicknames["mouse"] = "A & B <鼠标>";
        var provider = new FakeProvider { Read = () => Task.FromResult<List<DeviceBatteryInfo>>([Sample("mouse", 0)]) };
        var notifications = new List<string>();
        using var monitor = new DeviceMonitorService(config, CaptureNotifications(notifications), provider);

        provider.Emit(Sample("mouse", 0));
        await monitor.RefreshAllDevicesAsync();

        Assert.HasCount(1, notifications);
        StringAssert.Contains(notifications[0], "A & B <鼠标>");
        StringAssert.Contains(notifications[0], "0%");
    }

    [TestMethod]
    public void VaderModeChangesDiscardThePreviousPlaceholderPercentage()
    {
        using var folder = new TestFolder();
        var provider = new FakeProvider();
        using var monitor = new DeviceMonitorService(folder.CreateConfig(), null, provider);
        provider.Emit(Sample("vader", 0));
        foreach (string mode in new[] { FlydigiSpaceStation.Wired, FlydigiSpaceStation.Receiver })
        {
            var reading = new FlydigiSpaceStation.Reading(mode, -1);
            var observation = Sample("vader", -1);
            observation.ConnectionType = mode;
            observation.BatteryLevelDescription = reading.BatteryDescription;
            provider.Emit(observation);
            var device = monitor.Devices.Single();
            Assert.AreEqual(mode == FlydigiSpaceStation.Wired ? "有线连接" : "电量未知", device.BatteryDisplayText);
            Assert.IsFalse(device.HasBatteryPercentage);
            Assert.IsFalse(device.IsBatteryReadingStale);
        }
    }

    [TestMethod]
    public async Task ADisconnectAndUnknownReadingPreserveTheLastReadingWithoutAnotherAlert()
    {
        using var folder = new TestFolder();
        var provider = new FakeProvider();
        var notifications = new List<string>();
        using var monitor = new DeviceMonitorService(folder.CreateConfig(), CaptureNotifications(notifications), provider);
        provider.Emit(Sample("mouse", 15));
        var device = monitor.Devices.Single();

        await monitor.RefreshAllDevicesAsync();
        Assert.IsFalse(device.IsConnected);
        Assert.AreEqual("已离线", device.BatteryDisplayText);
        await Task.Delay(10);
        provider.Emit(Sample("mouse", -1));

        Assert.AreSame(device, monitor.Devices.Single());
        Assert.IsTrue(device.IsConnected);
        Assert.AreEqual("上次 15%", device.BatteryDisplayText);
        Assert.IsTrue(device.IsBatteryReadingStale);
        Assert.HasCount(1, notifications);
        provider.Emit(Sample("mouse", 30));
        Assert.AreEqual("30%", device.BatteryDisplayText);
        Assert.IsFalse(device.IsBatteryReadingStale);
    }

    [TestMethod]
    public async Task AHiddenLegacyIdStaysHiddenAfterSwitchingReadingSources()
    {
        using var folder = new TestFolder();
        var config = folder.CreateConfig();
        config.Config.HiddenDevices.Add("LOGI_oldGHubId");
        var provider = new FakeProvider();
        using var monitor = new DeviceMonitorService(config, null, provider);

        var reading = Sample("LOGI_UNIT_AABBCCDD", 55);
        reading.LegacyIds = ["LOGI_oldGHubId"];
        provider.Emit(reading);
        provider.Read = () => Task.FromResult<List<DeviceBatteryInfo>>([Sample("LOGI_UNIT_AABBCCDD", 54)]);
        await monitor.RefreshAllDevicesAsync();

        Assert.IsEmpty(monitor.Devices);
    }

    [TestMethod]
    public async Task ProviderFailureMarksItsPreviousReadingStaleWithoutClaimingDisconnection()
    {
        using var folder = new TestFolder();
        var provider = new FakeProvider();
        using var monitor = new DeviceMonitorService(folder.CreateConfig(), null, provider);
        provider.Emit(Sample("mouse", 54));
        provider.Read = () => throw new InvalidOperationException("Provider not available");

        await monitor.RefreshAllDevicesAsync();

        var device = monitor.Devices.Single();
        Assert.IsTrue(device.IsConnectionUnknown);
        Assert.AreEqual("上次 54%", device.BatteryDisplayText);
    }

    [TestMethod]
    public async Task AScanCannotOverwriteANewerRealTimeEvent()
    {
        using var folder = new TestFolder();
        var provider = new FakeProvider();
        using var monitor = new DeviceMonitorService(folder.CreateConfig(), null, provider);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var results = new TaskCompletionSource<List<DeviceBatteryInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldValue = Sample("mouse", 64);
        provider.Read = () =>
        {
            started.SetResult();
            return results.Task;
        };

        var refresh = monitor.RefreshAllDevicesAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        provider.Emit(Sample("mouse", 55));
        results.SetResult([oldValue]);
        await refresh;

        Assert.AreEqual(55, monitor.Devices.Single().BatteryPercentage);
    }

    [TestMethod]
    public async Task SourceSwitchWithVerifiedIdentityKeepsTheCardAndNickname()
    {
        using var folder = new TestFolder();
        var config = folder.CreateConfig();
        config.Config.DeviceNicknames["LOGI_oldGHubId"] = "工作用鼠标";
        var provider = new FakeProvider();
        using var monitor = new DeviceMonitorService(config, null, provider);
        var firstReading = Sample("LOGI_UNIT_AABBCCDD", 56);
        firstReading.ReadingSource = "G HUB";
        firstReading.LegacyIds = ["LOGI_oldGHubId"];
        provider.Read = () => Task.FromResult<List<DeviceBatteryInfo>>([firstReading]);
        await monitor.RefreshAllDevicesAsync();
        var original = monitor.Devices.Single();

        var secondReading = Sample("LOGI_UNIT_AABBCCDD", 55);
        secondReading.ReadingSource = "HID++";
        provider.Read = () => Task.FromResult<List<DeviceBatteryInfo>>([secondReading]);
        await monitor.RefreshAllDevicesAsync();

        Assert.AreSame(original, monitor.Devices.Single());
        Assert.AreEqual("工作用鼠标", original.DisplayName);
        Assert.AreEqual(55, original.BatteryPercentage);
    }

    [TestMethod]
    public async Task ADiscoveredUnitIdUpgradesTheExistingLogitechCard()
    {
        using var folder = new TestFolder();
        var config = folder.CreateConfig();
        config.Config.DeviceNicknames["LOGI_ghub"] = "工作用鼠标";
        var provider = new FakeProvider();
        using var monitor = new DeviceMonitorService(config, null, provider);
        var disconnected = Sample("LOGI_ghub", -1);
        disconnected.ReadingSource = "G HUB";
        disconnected.IsConnected = false;
        provider.Emit(disconnected);
        var original = monitor.Devices.Single();

        var connected = Sample("LOGI_UNIT_AABBCCDD", 40);
        connected.ReadingSource = "G HUB";
        connected.LegacyIds = ["LOGI_ghub"];
        provider.Read = () => Task.FromResult<List<DeviceBatteryInfo>>([connected]);
        await monitor.RefreshAllDevicesAsync();

        Assert.AreSame(original, monitor.Devices.Single());
        Assert.AreEqual("LOGI_UNIT_AABBCCDD", original.Id);
        Assert.AreEqual("工作用鼠标", original.DisplayName);
    }

    [TestMethod]
    public async Task SourceSwitchWithoutVerifiedIdentityRemovesAnObsoleteCardWithoutTransferringItsNickname()
    {
        using var folder = new TestFolder();
        var config = folder.CreateConfig();
        config.Config.DeviceNicknames["LOGI_ghub"] = "工作用鼠标";
        var provider = new FakeProvider();
        using var monitor = new DeviceMonitorService(config, null, provider);
        var firstReading = Sample("LOGI_ghub", 40);
        firstReading.ReadingSource = "G HUB";
        provider.Read = () => Task.FromResult<List<DeviceBatteryInfo>>([firstReading]);
        await monitor.RefreshAllDevicesAsync();

        var secondReading = Sample("LOGI_hid", 37);
        secondReading.ReadingSource = "HID++";
        provider.Read = () => Task.FromResult<List<DeviceBatteryInfo>>([secondReading]);
        await monitor.RefreshAllDevicesAsync();

        var device = monitor.Devices.Single();
        Assert.AreEqual("LOGI_hid", device.Id);
        Assert.AreEqual(string.Empty, device.CustomName);
    }

    [TestMethod]
    public async Task SlotBasedControllersDoNotInheritNicknames()
    {
        using var folder = new TestFolder();
        var config = folder.CreateConfig();
        config.Config.DeviceNicknames["XINPUT_TEMP_0"] = "上一个手柄";
        var provider = new FakeProvider();
        using var monitor = new DeviceMonitorService(config, null, provider);
        provider.Emit(new DeviceBatteryInfo { Id = "XINPUT_TEMP_0", HasStableId = false, Name = "Xbox" });

        Assert.AreEqual("Xbox", monitor.Devices.Single().DisplayName);
        await monitor.RefreshAllDevicesAsync();
        Assert.IsEmpty(monitor.Devices);
    }

    private static DeviceBatteryInfo Sample(string id, int battery) =>
        new() { Id = id, Name = "鼠标", BatteryPercentage = battery };

    private static NotificationService CaptureNotifications(List<string> messages) =>
        new((xml, _) =>
        {
            messages.Add(xml.GetElementsByTagName("text")[1].InnerText);
            return true;
        }, TimeProvider.System);

    private sealed class FakeProvider : IRealtimeBatteryProvider
    {
        public string ProviderName => "Simulated hardware";
        public Func<Task<List<DeviceBatteryInfo>>> Read { get; set; } = () => Task.FromResult(new List<DeviceBatteryInfo>());
        public event EventHandler<DeviceBatteryInfo>? DeviceBatteryUpdated;
        public Task<List<DeviceBatteryInfo>> PollDevicesAsync() => Read();
        public void Emit(DeviceBatteryInfo device) => DeviceBatteryUpdated?.Invoke(this, device);
        public void Dispose() { }
    }
}

internal sealed class TestFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("WinBatteryHub-tests-").FullName;
    public string ConfigPath => System.IO.Path.Combine(Path, "config.json");
    public AppConfigManager CreateConfig() => new(ConfigPath);
    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(Path)) File.Delete(file);
        Directory.Delete(Path);
    }
}

