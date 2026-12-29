using Bunit;
using ControlMenu.Components.Pages;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Components.Pages.Setup;
using ControlMenu.Components.Shared.Scanner;
using ControlMenu.Data.Entities;
using ControlMenu.Modules.AndroidDevices.Services;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Components.Pages;

/// <summary>The two pages with a Quick Scan for Android devices, when that scan fails.</summary>
public class QuickScanFailureTests : BunitContext
{
    private readonly Mock<IDeviceService> _devices = new();

    public QuickScanFailureTests()
    {
        ComponentFactories.AddStub<DiscoveredPanel>();
        _devices.Setup(d => d.GetAllDevicesAsync()).ReturnsAsync([]);
        var scan = new Mock<IDeviceQuickScanService>();
        scan.Setup(s => s.RunMdnsAndMergeAsync(It.IsAny<IReadOnlyList<Device>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("adb is gone"));
        Services.AddSingleton(_devices.Object);
        Services.AddSingleton(scan.Object);
        Services.AddSingleton(Mock.Of<IDeviceChangeNotifier>());
        Services.AddSingleton(Mock.Of<IConfigurationService>());
        Services.AddSingleton(Mock.Of<IDeviceRegistrationService>());
        Services.AddSingleton(Mock.Of<IScanLifecycleHandler>(h => h.Discovered == Array.Empty<DiscoveredDevice>()));
        Services.AddSingleton(new IntervalChangeSignal());
    }

    [Fact]
    public void DeviceSettings_SaySo_AndTheButtonWorksAgain() => AssertSaysSo(Render<DeviceManagement>(), "Quick Scan…");

    [Fact]
    public void DeviceSettings_SayWhatTheTwoScansDo() => Assert.Contains(
        "Register and manage Android devices. Quick Scan… looks for Android devices that announce themselves on your network: "
        + "it updates the ones in your list and shows new ones. Scan Network… searches the range of addresses you give it, using ws-scrcpy-web.",
        PageText.Of(Render<DeviceManagement>()));

    [Fact]
    public void TheWizard_SaysSo_AndTheButtonWorksAgain() =>
        AssertSaysSo(Render<WizardDevices>(p => p.Add(w => w.State, new SetupWizard.WizardState())), "Scan Network");

    private void AssertSaysSo<T>(IRenderedComponent<T> cut, string button) where T : IComponent
    {
        AngleSharp.Dom.IElement Button() => cut.FindAll(".toolbar button").Single(b => b.TextContent.Trim() == button);
        _devices.Invocations.Clear();

        Button().Click();

        cut.WaitForStateOrHung(() => cut.FindAll(".alert-danger").Count > 0);
        Assert.Equal("Scan failed: adb is gone", cut.Find(".alert-danger").TextContent.Trim());
        Assert.False(Button().HasAttribute("disabled"));
        // What the scan had saved until then is shown.
        _devices.Verify(d => d.GetAllDevicesAsync(), Times.Once);
    }
}
