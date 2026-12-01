using Microsoft.VisualStudio.TestTools.UnitTesting;
using WinBatteryHub.Services.Providers;

namespace WinBatteryHub.Tests;

[TestClass]
public sealed class Xbox360UsbIdentityTests
{
    [TestMethod]
    public void UsesTheVader4UsbDescriptorObservedInXInputMode()
    {
        Assert.AreEqual("飞智黑武士 4 Pro", Xbox360UsbIdentity.ResolveModel(1, ["Flydigi VADER4"]));
        Assert.AreEqual("飞智黑武士 4 Pro", Xbox360UsbIdentity.ResolveModel(1, [" flydigi Vader 4 Pro "]));
    }

    [TestMethod]
    public void AnXboxCompatibilityIdAloneDoesNotIdentifyAFlydigiController()
    {
        Assert.IsNull(Xbox360UsbIdentity.ResolveModel(1, ["Controller"]));
        Assert.IsNull(Xbox360UsbIdentity.ResolveModel(1, ["Flydigi VADER3"]));
        Assert.IsNull(Xbox360UsbIdentity.ResolveModel(1, [null]));
    }

    [TestMethod]
    public void DoesNotRenameControllersWhenTheMatchIsAmbiguous()
    {
        Assert.IsNull(Xbox360UsbIdentity.ResolveModel(0, ["Flydigi VADER4"]));
        Assert.IsNull(Xbox360UsbIdentity.ResolveModel(2, ["Flydigi VADER4"]));
        Assert.IsNull(Xbox360UsbIdentity.ResolveModel(1, ["Flydigi VADER4", "Controller"]));
        Assert.IsNull(Xbox360UsbIdentity.ResolveModel(1, ["Flydigi VADER4", null]));
    }
}
