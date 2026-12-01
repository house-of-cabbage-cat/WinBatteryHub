using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinBatteryHub.Models;
using WinBatteryHub.Services.Providers;

namespace WinBatteryHub.Tests;

[TestClass]
public sealed class AusdomG03ProTests
{
    [TestMethod]
    public void DecodesTheObservedG03ProReceiverLayout()
    {
        var info = AusdomG03ProBatteryProvider.DecodeMouseInfo(MouseInfoReport(31, wireless: true));
        var awake = AusdomG03ProBatteryProvider.DecodeAwakeState([0x0A, 0x14, 0, 0, 1]);
        var device = AusdomG03ProBatteryProvider.CreateObservation("receiver", info, awake);

        Assert.IsTrue(device.IsConnected);
        Assert.AreEqual(DeviceCategory.Mouse, device.Category);
        Assert.AreEqual("AUSDOM G03 PRO", device.Name);
        Assert.AreEqual("31%", device.BatteryDisplayText);
    }

    [TestMethod]
    public void ZeroAndFullAreValidBatteryReadings()
    {
        foreach (byte battery in new byte[] { 0, 100 })
        {
            var info = AusdomG03ProBatteryProvider.DecodeMouseInfo(MouseInfoReport(battery, wireless: true));
            var device = AusdomG03ProBatteryProvider.CreateObservation("receiver", info, awake: true);
            Assert.AreEqual((int)battery, device.BatteryPercentage);
            Assert.AreEqual(battery == 100 ? BatteryStatus.Full : BatteryStatus.Unknown, device.Status);
        }
    }

    [TestMethod]
    public void InvalidAndUnrelatedReportsDoNotSupplyBatteryValues()
    {
        Assert.IsNull(AusdomG03ProBatteryProvider.DecodeMouseInfo([0x0A, 0x13, 0, 0]));
        Assert.IsNull(AusdomG03ProBatteryProvider.DecodeAwakeState([0x0B, 0x14, 0, 0, 1]));
        Assert.IsNull(AusdomG03ProBatteryProvider.DecodeAwakeState([0x0A, 0x12, 0, 0, 1]));
        Assert.IsNull(AusdomG03ProBatteryProvider.DecodeAwakeState([0x0A, 0x14, 0, 1, 1]));

        var info = AusdomG03ProBatteryProvider.DecodeMouseInfo(MouseInfoReport(255, wireless: true));
        var device = AusdomG03ProBatteryProvider.CreateObservation("receiver", info, awake: true);
        Assert.IsTrue(device.IsConnected);
        Assert.AreEqual("电量未知", device.BatteryDisplayText);
    }

    [TestMethod]
    public void SleepingMouseDoesNotReportTheReceiversCachedBattery()
    {
        var info = AusdomG03ProBatteryProvider.DecodeMouseInfo(MouseInfoReport(31, wireless: true));
        var awake = AusdomG03ProBatteryProvider.DecodeAwakeState([0x0A, 0x14, 0, 0, 0]);
        var device = AusdomG03ProBatteryProvider.CreateObservation("receiver", info, awake);

        Assert.IsFalse(device.IsConnected);
        Assert.IsFalse(device.IsConnectionUnknown);
        Assert.AreEqual(-1, device.BatteryPercentage);
    }

    [TestMethod]
    public void UnresponsiveReceiverAndMissingWirelessLinkNeverClaimTheMouseIsOnline()
    {
        var noReply = AusdomG03ProBatteryProvider.CreateObservation("receiver", null, null);
        Assert.IsTrue(noReply.IsConnectionUnknown);
        Assert.IsFalse(noReply.IsConnected);
        Assert.AreEqual(-1, noReply.BatteryPercentage);

        var info = AusdomG03ProBatteryProvider.DecodeMouseInfo(MouseInfoReport(31, wireless: false));
        var noLink = AusdomG03ProBatteryProvider.CreateObservation("receiver", info, awake: true);
        Assert.IsTrue(noLink.IsConnectionUnknown);
        Assert.IsFalse(noLink.IsConnected);
        Assert.AreEqual(-1, noLink.BatteryPercentage);
        Assert.AreEqual(noReply.Id, noLink.Id);
    }

    private static byte[] MouseInfoReport(byte battery, bool wireless)
    {
        var report = new byte[64];
        report[0] = 0x0A;
        report[1] = 0x13;
        report[18] = battery;
        report[20] = wireless ? (byte)1 : (byte)0;
        return report;
    }
}
