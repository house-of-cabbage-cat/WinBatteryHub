using System.IO;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinBatteryHub.Models;
using WinBatteryHub.Services;
using WinBatteryHub.Services.Providers;

namespace WinBatteryHub.Tests;

[TestClass]
public sealed class SettingsAndBatteryTests
{
    [TestMethod]
    public void DamagedSettingsAreKeptOnStartupAndBackedUpOnTheFirstExplicitSave()
    {
        using var folder = new TestFolder();
        const string damaged = "{ \"AppTheme\": \"Dark\",";
        File.WriteAllText(folder.ConfigPath, damaged);

        var manager = folder.CreateConfig();
        Assert.AreEqual(damaged, File.ReadAllText(folder.ConfigPath));
        Assert.AreEqual("System", manager.Config.AppTheme);

        manager.SaveConfig(new AppConfig { AppTheme = "Dark" });

        string backup = Directory.GetFiles(folder.Path, "config.json.backup-*").Single();
        Assert.AreEqual(damaged, File.ReadAllText(backup));
        Assert.AreEqual("Dark", folder.CreateConfig().Config.AppTheme);
        Assert.IsEmpty(Directory.GetFiles(folder.Path, "*.tmp"));
    }

    [TestMethod]
    public void LockedSettingsSurviveAFailedSaveAndCanBeRetried()
    {
        using var folder = new TestFolder();
        var manager = folder.CreateConfig();
        manager.SaveConfig(new AppConfig { AppTheme = "Dark" });
        string original = File.ReadAllText(folder.ConfigPath);

        using (File.Open(folder.ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception? failure = null;
            try { manager.SaveConfig(new AppConfig { AppTheme = "Light" }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failure = ex; }
            Assert.IsNotNull(failure);
            Assert.AreEqual(original, File.ReadAllText(folder.ConfigPath));
            Assert.AreEqual("Dark", manager.Config.AppTheme);
        }

        manager.SaveConfig(new AppConfig { AppTheme = "Light" });
        Assert.AreEqual("Light", folder.CreateConfig().Config.AppTheme);
        Assert.IsEmpty(Directory.GetFiles(folder.Path, "*.tmp"));
    }

    [TestMethod]
    public void DeviceSettingsForClassicBluetoothFollowItsHardwareAddress()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.ConfigPath, """
            {"DeviceNicknames":{"BTHENUM\\DEV_112233AABBCC\\7&1":"耳机","disconnected":"旧设备"},
             "HiddenDevices":["BTHENUM\\DEV_FEDCBA098765\\7&1"]}
            """);

        var config = folder.CreateConfig().Config;

        Assert.AreEqual("耳机", config.DeviceNicknames["BLUETOOTH_112233AABBCC"]);
        Assert.AreEqual("旧设备", config.DeviceNicknames["disconnected"]);
        CollectionAssert.AreEqual(new[] { "BLUETOOTH_FEDCBA098765" }, config.HiddenDevices);
    }

    [TestMethod]
    public void NotificationFailureDoesNotStartCooldown()
    {
        var clock = new TestClock();
        int attempts = 0;
        var alerts = new NotificationService((_, _) => ++attempts >= 2, clock);
        var sample = new DeviceBatteryInfo { Id = "sample", Name = "鼠标", BatteryPercentage = 0 };

        alerts.NotifyLowBattery(sample, 20);
        alerts.NotifyLowBattery(sample, 20);
        alerts.NotifyLowBattery(sample, 20);
        Assert.AreEqual(2, attempts);

        clock.Now = clock.Now.AddMinutes(30);
        alerts.NotifyLowBattery(sample, 20);
        Assert.AreEqual(3, attempts);
    }

    [TestMethod]
    public void AFailedDeliveryFromWindowsClearsTheCooldown()
    {
        Action? reportFailure = null;
        int attempts = 0;
        var alerts = new NotificationService((_, onFailure) =>
        {
            reportFailure = onFailure;
            attempts++;
            return true;
        }, new TestClock());
        var sample = new DeviceBatteryInfo { Id = "sample", BatteryPercentage = 5 };

        alerts.NotifyLowBattery(sample, 20);
        Assert.IsNotNull(reportFailure);
        reportFailure();
        alerts.NotifyLowBattery(sample, 20);

        Assert.AreEqual(2, attempts);
    }

    [TestMethod]
    public void ChargingOfflineAndLastKnownBatteryReadingsDoNotSendNotifications()
    {
        int attempts = 0;
        var alerts = new NotificationService((_, _) => ++attempts > 0, TimeProvider.System);
        var sample = new DeviceBatteryInfo { Id = "sample", BatteryPercentage = 5, Status = BatteryStatus.Charging };

        alerts.NotifyLowBattery(sample, 20);
        sample.Status = BatteryStatus.Unknown;
        sample.IsConnected = false;
        alerts.NotifyLowBattery(sample, 20);
        sample.IsConnected = true;
        sample.IsBatteryReadingStale = true;
        alerts.NotifyLowBattery(sample, 20);

        Assert.AreEqual(0, attempts);
    }

    [TestMethod]
    public void InvalidReceiverDataAndControllerEstimatesDoNotBecomeMeasuredPercentages()
    {
        Assert.AreEqual(-1, WirelessKeyboardBatteryProvider.DecodeBattery([0, 1, 100]));
        Assert.AreEqual(-1, WirelessKeyboardBatteryProvider.DecodeBattery([0, 0, 0]));
        Assert.AreEqual(-1, WirelessKeyboardBatteryProvider.DecodeBattery([0, 0, 101]));
        Assert.AreEqual(100, WirelessKeyboardBatteryProvider.DecodeBattery([0, 0, 100]));
        Assert.AreEqual("电量高", XInputBatteryProvider.DescribeXInputLevel(3));
        Assert.AreEqual(-1, XInputBatteryProvider.CapacityToPercentage(50, null));
        Assert.AreEqual(-1, XInputBatteryProvider.CapacityToPercentage(200, 100));
        Assert.AreEqual(0, XInputBatteryProvider.CapacityToPercentage(0, 200));
        Assert.AreEqual(55, XInputBatteryProvider.CapacityToPercentage(110, 200));
    }

    [TestMethod]
    public void LogitechGHubIdentityUsesTheDeviceUnitIdWhenAvailable()
    {
        using var current = JsonDocument.Parse("""{"deviceUnitId":"abcdef09","unitId":"01234567"}""");
        using var earlier = JsonDocument.Parse("""{"deviceUnitId":"","unitId":"01234567"}""");
        using var disconnected = JsonDocument.Parse("""{"deviceUnitId":"","state":"NOT_CONNECTED"}""");

        Assert.AreEqual("LOGI_UNIT_ABCDEF09", LogitechHidBatteryProvider.ReadGHubUnitId(current.RootElement));
        Assert.AreEqual("LOGI_UNIT_01234567", LogitechHidBatteryProvider.ReadGHubUnitId(earlier.RootElement));
        Assert.IsNull(LogitechHidBatteryProvider.ReadGHubUnitId(disconnected.RootElement));
    }

    [TestMethod]
    public void LogitechUnitIdsAreNormalizedAndTheDirectHidPathAcceptsARealZero()
    {
        Assert.AreEqual("LOGI_UNIT_ABCDEF09", LogitechHidBatteryProvider.GetUnitId("abcdef09"));
        Assert.IsNull(LogitechHidBatteryProvider.GetUnitId("FFFFFFFF"));
        Assert.IsNull(LogitechHidBatteryProvider.GetUnitId("G903"));
        Assert.AreEqual((0, BatteryStatus.Discharging), LogitechHidBatteryProvider.DecodeHidBattery([0x11, 1, 7, 6, 0, 0, 0]));
        Assert.AreEqual((-1, BatteryStatus.Unknown), LogitechHidBatteryProvider.DecodeHidBattery([0x11, 1, 7, 6, 255, 0, 0]));
    }

    [STATestMethod]
    public void DesktopShortcutPersistsTheNotificationAppId()
    {
        using var folder = new TestFolder();
        string shortcut = System.IO.Path.Combine(folder.Path, "WinBatteryHub.lnk");
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing test executable.");

        DesktopToastRegistration.WriteShortcut(shortcut, executable);

        Assert.IsTrue(File.Exists(shortcut));
        var shellType = Type.GetTypeFromProgID("Shell.Application")
            ?? throw new InvalidOperationException("Windows Shell is unavailable.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        string appId = shell.NameSpace(folder.Path).ParseName("WinBatteryHub.lnk").ExtendedProperty("System.AppUserModel.ID");
        Assert.AreEqual(DesktopToastRegistration.AppId, appId);
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
