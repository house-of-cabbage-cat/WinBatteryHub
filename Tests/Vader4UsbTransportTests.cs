using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinBatteryHub.Services.Providers;
using DescriptorRead = WinBatteryHub.Services.Providers.Vader4UsbTransport.DescriptorRead;

namespace WinBatteryHub.Tests;

[TestClass]
public sealed class Vader4UsbTransportTests
{
    private static readonly byte[] Vader = Convert.FromHexString("12010002FFFFFF085E048E02040101020301");

    private static DescriptorRead StringReply(string text, int length)
    {
        byte[] body = Encoding.Unicode.GetBytes(text);
        byte[] descriptor = [(byte)(body.Length + 2), 3, ..body];
        return new(0, descriptor[..Math.Min(length, descriptor.Length)]);
    }

    private static DescriptorRead Reply(byte type, byte index, int length, int errorAt17, int errorAt255)
    {
        if (type == 1) return new(0, Vader);
        if (index == 2) return StringReply("Flydigi VADER4", length);

        int error = length switch { 17 => errorAt17, 255 => errorAt255, _ => 0 };
        return error == 0 ? StringReply("Flydigi", length) : new(error, []);
    }

    [TestMethod]
    [DataRow(0, 0, "2.4G 无线接收器")]
    [DataRow(31, 31, "USB 有线")]
    [DataRow(5, 5, null)]
    [DataRow(1167, 1167, null)]
    [DataRow(0, 31, null)]
    [DataRow(31, 0, null)]
    public void RequiresTheCompleteObservedPattern(int errorAt17, int errorAt255, string? expected)
    {
        var mode = Vader4UsbTransport.Classify((t, i, n) => Reply(t, i, n, errorAt17, errorAt255));
        Assert.AreEqual(expected, mode);
    }

    [TestMethod]
    public void RejectsOtherFirmwareAndIncompleteManufacturerReplies()
    {
        byte[] other = (byte[])Vader.Clone();
        other[12]++;
        Assert.IsNull(Vader4UsbTransport.Classify((t, i, n) =>
            t == 1 ? new(0, other) : Reply(t, i, n, 0, 0)));
        Assert.IsNull(Vader4UsbTransport.Classify((t, i, n) =>
            i == 1 && n == 15 ? StringReply("Flydigi", 5) : Reply(t, i, n, 31, 31)));
    }
}
