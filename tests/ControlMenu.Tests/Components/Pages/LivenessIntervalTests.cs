using Bunit;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Components.Shared.Cameras;
using ControlMenu.Components.Shared.Scanner;
using ControlMenu.Modules.AndroidDevices.Services;
using ControlMenu.Modules.Cameras.Network;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Components.Pages;

/// <summary>The two pages with a liveness interval show the one that counts.</summary>
public class LivenessIntervalTests : BunitContext
{
    private readonly Mock<IConfigurationService> _config = new();

    public LivenessIntervalTests()
    {
        ComponentFactories.AddStub<DiscoveredPanel>();
        ComponentFactories.AddStub<DiscoveredCamerasPanel>();
        var cameras = new Mock<ICameraService>();
        cameras.Setup(c => c.GetAllAsync()).ReturnsAsync([]);
        var devices = new Mock<IDeviceService>();
        devices.Setup(d => d.GetAllDevicesAsync()).ReturnsAsync([]);
        var scan = new Mock<ICameraScanService>();
        scan.SetupGet(s => s.Hits).Returns([]);
        Services.AddSingleton(_config.Object);
        Services.AddSingleton(cameras.Object);
        Services.AddSingleton(devices.Object);
        Services.AddSingleton(scan.Object);
        Services.AddSingleton(Mock.Of<ICameraChangeNotifier>());
        Services.AddSingleton(Mock.Of<IDeviceChangeNotifier>());
        Services.AddSingleton(Mock.Of<IDeviceQuickScanService>());
        Services.AddSingleton(Mock.Of<IDeviceRegistrationService>());
        Services.AddSingleton(Mock.Of<IScanLifecycleHandler>(h => h.Discovered == Array.Empty<DiscoveredDevice>()));
        Services.AddSingleton(new Mock<SubnetDetectionClient>([null!]).Object);
        Services.AddSingleton(new IntervalChangeSignal());
    }

    [Theory]
    [InlineData("-5", "300")]
    [InlineData("often", "300")]
    [InlineData("0", "0")]
    [InlineData("900", "900")]
    public void TheFieldShowsTheOneThatCounts(string stored, string shown)
    {
        _config.Setup(c => c.GetSettingAsync("discovery-interval", null)).ReturnsAsync(stored);
        _config.Setup(c => c.GetSettingAsync("cameras-liveness-interval-seconds", "cameras")).ReturnsAsync(stored);

        Assert.Equal((shown, shown), (Field(Render<DeviceManagement>()), Field(Render<CameraSettings>())));
    }

    private static string? Field<T>(IRenderedComponent<T> cut) where T : IComponent =>
        cut.FindAll(".form-group").First(g => g.TextContent.Contains("Liveness Interval")).QuerySelector("input")!.GetAttribute("value");
}
