using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinBatteryHub.Services.Providers;

namespace WinBatteryHub.Tests;

[TestClass]
public sealed class FlydigiSpaceStationTests
{
    [TestMethod]
    public void UsesTheVendorConnectionEnumAndBattery()
    {
        var receiver = FlydigiSpaceStation.DecodeReply(Frame("""{"0":{"DeviceId":85,"IsConnect":true,"ConnectMode":"xinput","ConnectType":1,"BatteryPercent":37}}"""));
        Assert.AreEqual("2.4G 无线接收器", receiver?.ConnectionType);
        Assert.AreEqual(37, receiver?.BatteryPercentage);

        var wired = FlydigiSpaceStation.DecodeReply(Frame("""{"0":{"DeviceId":85,"IsConnect":true,"ConnectMode":"XInput","ConnectType":2,"DongleVersion":"0.4.5.6","BatteryPercent":0}}"""));
        Assert.AreEqual("USB 有线", wired?.ConnectionType);
        Assert.AreEqual(-1, wired?.BatteryPercentage);
        Assert.AreEqual("有线连接", wired?.BatteryDescription);
    }

    [TestMethod]
    public void ReadsTheConnectedReceiverReportedByTheLocalService()
    {
        const string devices = """{"21":{"BatteryPercent":0,"DeviceId":85,"DongleVersion":"0.4.5.6","ConnectType":1,"ConnectMode":"XInput","IsConnect":true}}""";
        var reading = FlydigiSpaceStation.DecodeReply(Frame(devices));
        Assert.AreEqual("2.4G 无线接收器", reading?.ConnectionType);
        Assert.AreEqual(-1, reading?.BatteryPercentage);

        Assert.AreEqual("电量未知", reading?.BatteryDescription);
    }

    [TestMethod]
    public void AChangedTransportDiscardsThePreviousTransportsBattery()
    {
        var old = new FlydigiSpaceStation.Reading(FlydigiSpaceStation.Receiver, 37);
        var wired = FlydigiSpaceStation.ResolveReading(old, FlydigiSpaceStation.Wired);
        Assert.AreEqual("有线连接", wired.BatteryDescription);
        Assert.AreEqual(-1, wired.BatteryPercentage);
        Assert.AreEqual(old, FlydigiSpaceStation.ResolveReading(old, null));
        Assert.AreEqual(old, FlydigiSpaceStation.ResolveReading(old, FlydigiSpaceStation.Receiver));
    }

    [TestMethod]
    public void IgnoresUnmatchedOfflineAndAmbiguousDevices()
    {
        Assert.IsNull(FlydigiSpaceStation.DecodeReply(Frame("""{"0":{"DeviceId":84,"IsConnect":true,"ConnectMode":"xinput","BatteryPercent":37}}""")));
        Assert.IsNull(FlydigiSpaceStation.DecodeReply(Frame("""{"0":{"DeviceId":85,"IsConnect":false,"ConnectMode":"xinput","BatteryPercent":37}}""")));
        Assert.IsNull(FlydigiSpaceStation.DecodeReply(Frame("""{"0":{"DeviceId":85,"IsConnect":true,"ConnectMode":"xinput"},"1":{"DeviceId":85,"IsConnect":true,"ConnectMode":"xinput"}}""")));
    }

    [TestMethod]
    public void KernelBatteryIoctlMatchesTheDriverContract()
    {
        Assert.AreEqual(0x00226000u, Vader4KernelBattery.IoctlGetBattery);
        Assert.AreEqual(12, System.Runtime.InteropServices.Marshal.SizeOf<Vader4KernelBattery.Info>());
        Vader4KernelBattery.TryRead();
    }

    [TestMethod]
    public void DoesNotInterpretInvalidOrUnframedDataAsBattery()
    {
        var reading = FlydigiSpaceStation.DecodeReply(Frame("""{"0":{"DeviceId":85,"IsConnect":true,"ConnectMode":"xinput","ConnectType":1,"BatteryPercent":255}}"""));
        Assert.AreEqual(-1, reading?.BatteryPercentage);
        Assert.IsNull(FlydigiSpaceStation.DecodeReply(new byte[] { 0, 3, 0, 8, 1 }));
    }

    private static byte[] Frame(string data)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new { ActionNew = 0, ActionData = data });
        byte[] packet = new byte[json.Length + 4];
        BinaryPrimitives.WriteUInt16BigEndian(packet, 3);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)json.Length);
        json.CopyTo(packet, 4);
        return packet;
    }
}
