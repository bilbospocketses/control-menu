using System.Net.Http;
using Bunit;
using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using ControlMenu.Modules.AndroidDevices.Pages;
using ControlMenu.Modules.AndroidDevices.Services;
using ControlMenu.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Modules.AndroidDevices;

/// <summary>
/// Circuit-resilience tests for <see cref="GoogleTvDashboard"/> (#10-rem): a failing adb call
/// during the unbidden OnInitializedAsync -> ConnectToDevice path must degrade to "Disconnected"
/// rather than throw out of the render and tear down the SignalR circuit.
/// </summary>
public class GoogleTvDashboardTests : BunitContext
{
    private readonly Mock<IDeviceService> _devices = new();
    private readonly Mock<IAdbService> _adb = new();
    private readonly Mock<INetworkDiscoveryService> _net = new();

    public GoogleTvDashboardTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(_devices.Object);
        Services.AddSingleton(_adb.Object);
        Services.AddSingleton(_net.Object);
        Services.AddSingleton(new Mock<IConfigurationService>().Object);
        Services.AddSingleton(new Mock<IDeviceChangeNotifier>().Object);
        Services.AddSingleton(new Mock<IScrcpyProbeService>().Object);
        Services.AddSingleton(new WsScrcpyService(
            Mock.Of<IServiceScopeFactory>(), Mock.Of<IHttpClientFactory>(), NullLogger<WsScrcpyService>.Instance));
    }

    [Fact]
    public void Init_when_adb_connect_throws_degrades_to_disconnected_without_tearing_down_circuit()
    {
        var device = new Device
        {
            Id = Guid.NewGuid(),
            Type = DeviceType.GoogleTV,
            ModuleId = "android-devices",
            Name = "Living Room TV",
            MacAddress = "",
            LastKnownIp = "1.2.3.4",
            AdbPort = 5555,
        };
        _devices.Setup(s => s.GetAllDevicesAsync()).ReturnsAsync(new[] { device });
        _adb.Setup(a => a.ConnectAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ThrowsAsync(new InvalidOperationException("adb unreachable"));

        var cut = Render<GoogleTvDashboard>();

        Assert.Contains("Disconnected", cut.Markup);
    }

    [Fact]
    public void Power_check_action_when_it_throws_shows_error_notice_and_does_not_tear_down_circuit()
    {
        var device = new Device
        {
            Id = Guid.NewGuid(),
            Type = DeviceType.GoogleTV,
            ModuleId = "android-devices",
            Name = "Living Room TV",
            MacAddress = "",
            LastKnownIp = null,
            AdbPort = 5555,
        };
        _devices.Setup(s => s.GetAllDevicesAsync()).ReturnsAsync(new[] { device });
        _adb.Setup(a => a.GetPowerStateAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ThrowsAsync(new InvalidOperationException("adb down"));

        var cut = Render<GoogleTvDashboard>();

        var check = cut.FindAll("button").First(b => b.TextContent.Trim() == "Check");
        var ex = Record.Exception(() => check.Click());

        Assert.Null(ex);                                            // guard swallowed the throw; circuit intact
        Assert.Contains("Failed to read power status.", cut.Markup); // and surfaced the error notice
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<GoogleTvDashboard> cut, string text) =>
        cut.FindAll("button").Single(b => b.TextContent.Trim() == text);

    private IRenderedComponent<GoogleTvDashboard> Page()
    {
        _devices.Setup(s => s.GetAllDevicesAsync()).ReturnsAsync([new Device
        {
            Id = Guid.NewGuid(), Type = DeviceType.GoogleTV, ModuleId = "android-devices", Name = "Living Room TV", MacAddress = "", AdbPort = 5555,
        }]);
        return Render<GoogleTvDashboard>();
    }

    [Fact]
    public void ARebootWithoutAnAnswer_IsAWarning_AndNeitherSentNorFailed()
    {
        _adb.Setup(a => a.RebootAsync(It.IsAny<string>(), It.IsAny<int>())).ThrowsAsync(new AdbNoAnswerException());
        var cut = Page();

        Button(cut, "Reboot").Click();

        Assert.Equal("The device gave no answer in time, so it is not known whether it restarts. Please look at the device.",
            cut.Find(".status-bar.status-warning").TextContent.Trim());
        Assert.DoesNotContain("Reboot sent", cut.Markup);
        Assert.DoesNotContain("Failed to reboot device.", cut.Markup);
        Assert.False(Button(cut, "Reboot").HasAttribute("disabled"));
    }

    [Fact]
    public void ARefusedScreensaver_KeepsTheOldOne_AndSaysSo()
    {
        _adb.Setup(a => a.GetScreensaverAsync(It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync("Google");
        _adb.Setup(a => a.SetScreensaverAsync(It.IsAny<string>(), It.IsAny<int>(), "SkyFolio")).ThrowsAsync(new AdbCommandException("refused"));
        var cut = Page();
        Button(cut, "Refresh").Click();

        Button(cut, "Switch").Click();

        Assert.Contains("Failed to set screensaver.", cut.Markup);
        Assert.Contains("Google", cut.Markup);
        Assert.DoesNotContain("SkyFolio", cut.Markup);
    }

    /// <summary>A device added by hand has no address yet, only its MAC.</summary>
    [Theory]
    [InlineData("192.168.1.7", "Connected")]
    [InlineData(null, "Disconnected")]
    public void ADeviceAddedByHand_ConnectsWhenThePageOpens(string? found, string shown)
    {
        var device = new Device { Id = Guid.NewGuid(), Type = DeviceType.GoogleTV, ModuleId = "android-devices", Name = "Living Room TV", MacAddress = "aa-bb-cc-dd-ee-ff", AdbPort = 5555 };
        _devices.Setup(s => s.GetAllDevicesAsync()).ReturnsAsync([device]);
        _net.Setup(n => n.ResolveIpFromMacAsync("aa-bb-cc-dd-ee-ff")).ReturnsAsync(found);
        _adb.Setup(a => a.ConnectAsync(It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(true);

        var cut = Render<GoogleTvDashboard>();

        Assert.Equal(found is null ? [] : [found], _adb.Invocations.Where(i => i.Method.Name == nameof(IAdbService.ConnectAsync)).Select(i => i.Arguments[0]));
        _devices.Verify(d => d.UpdateLastSeenAsync(device.Id, "192.168.1.7"), found is null ? Times.Never() : Times.AtLeastOnce());
        Assert.Equal(shown, cut.Find(".status-badge").TextContent.Trim());
    }
}
