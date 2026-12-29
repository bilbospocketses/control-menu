using System.Net.Http;
using Bunit;
using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using ControlMenu.Modules.AndroidDevices.Pages;
using ControlMenu.Modules.AndroidDevices.Services;
using ControlMenu.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.Logging;
using Moq;

namespace ControlMenu.Tests.Modules.AndroidDevices;

/// <summary>
/// Circuit-resilience tests for the shared <see cref="DeviceDashboard"/> (#10-rem): a failing
/// adb call during the unbidden OnInitializedAsync connect path must degrade to "Disconnected"
/// rather than throw out of the render and tear down the SignalR circuit.
/// </summary>
public class DeviceDashboardResilienceTests : BunitContext
{
    private readonly Mock<IDeviceService> _devices = new();
    private readonly Mock<IAdbService> _adb = new();
    private readonly Mock<IConfigurationService> _config = new();
    private readonly Mock<INetworkDiscoveryService> _net = new();

    public DeviceDashboardResilienceTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(_devices.Object);
        Services.AddSingleton(_adb.Object);
        Services.AddSingleton(_config.Object);
        Services.AddSingleton(_net.Object);
        Services.AddSingleton(new Mock<IDeviceChangeNotifier>().Object);
        Services.AddSingleton(new Mock<IScrcpyProbeService>().Object);
        // ScrcpyMirror child resolves WsScrcpyService; a non-started instance reports IsRunning=false
        // so it renders its "unavailable" alert (no iframe / focus interop) — enough for these tests.
        Services.AddSingleton(new WsScrcpyService(
            Mock.Of<IServiceScopeFactory>(), Mock.Of<IHttpClientFactory>(), NullLogger<WsScrcpyService>.Instance));
    }

    [Fact]
    public void Init_when_adb_connect_throws_degrades_to_disconnected_without_tearing_down_circuit()
    {
        var device = new Device
        {
            Id = Guid.NewGuid(),
            Type = DeviceType.AndroidPhone,
            ModuleId = "android-devices",
            Name = "Pixel",
            MacAddress = "",
            LastKnownIp = "1.2.3.4",
            AdbPort = 5555,
        };
        _devices.Setup(s => s.GetAllDevicesAsync()).ReturnsAsync(new[] { device });
        _config.Setup(c => c.GetSecretAsync(It.IsAny<string>())).ReturnsAsync((string?)null);
        _adb.Setup(a => a.ConnectAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ThrowsAsync(new InvalidOperationException("adb unreachable"));

        var cut = Render<DeviceDashboard>(p => p
            .Add(d => d.Title, "Android Phone")
            .Add(d => d.Icon, "bi-phone")
            .Add(d => d.DeviceType, DeviceType.AndroidPhone)
            .Add(d => d.DeviceKind, "phone"));

        // Reached render without an unhandled exception, and the failed connect shows as disconnected.
        Assert.Contains("Disconnected", cut.Markup);
    }

    [Fact]
    public void Connect_action_when_it_throws_shows_error_notice_and_does_not_tear_down_circuit()
    {
        var device = new Device
        {
            Id = Guid.NewGuid(),
            Type = DeviceType.AndroidPhone,
            ModuleId = "android-devices",
            Name = "Pixel",
            MacAddress = "aa:bb:cc",
            LastKnownIp = null,
            AdbPort = 5555,
        };
        _devices.Setup(s => s.GetAllDevicesAsync()).ReturnsAsync(new[] { device });
        _config.Setup(c => c.GetSecretAsync(It.IsAny<string>())).ReturnsAsync((string?)null);
        // Drive the Connect handler down a throwing path; the guard must catch it.
        _net.Setup(n => n.ResolveIpFromMacAsync(It.IsAny<string>()))
            .ThrowsAsync(new InvalidOperationException("network down"));

        var cut = Render<DeviceDashboard>(p => p
            .Add(d => d.Title, "Android Phone")
            .Add(d => d.Icon, "bi-phone")
            .Add(d => d.DeviceType, DeviceType.AndroidPhone)
            .Add(d => d.DeviceKind, "phone"));

        var connect = cut.FindAll("button").First(b => b.TextContent.Trim() == "Connect");
        var ex = Record.Exception(() => connect.Click());

        Assert.Null(ex);                                    // guard swallowed the throw; circuit intact
        Assert.Contains("Connection failed.", cut.Markup);  // and surfaced the error notice
    }

    [Theory]
    [InlineData("2222")]
    [InlineData(null)]
    public void Unlock_sends_the_pin_saved_now_not_the_one_at_opening(string? now)
    {
        var device = new Device
        {
            Id = Guid.NewGuid(),
            Type = DeviceType.AndroidPhone,
            ModuleId = "android-devices",
            Name = "Pixel",
            MacAddress = "",
            LastKnownIp = "1.2.3.4",
            AdbPort = 5555,
        };
        string? pin = "1111";
        _devices.Setup(s => s.GetAllDevicesAsync()).ReturnsAsync(new[] { device });
        _config.Setup(c => c.GetSecretAsync($"device-pin-{device.Id}", null)).ReturnsAsync(() => pin);
        _adb.Setup(a => a.ConnectAsync("1.2.3.4", 5555)).ReturnsAsync(true);
        var cut = Render<DeviceDashboard>(p => p
            .Add(d => d.Title, "Android Phone")
            .Add(d => d.Icon, "bi-phone")
            .Add(d => d.DeviceType, DeviceType.AndroidPhone)
            .Add(d => d.DeviceKind, "phone"));
        pin = now;

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Unlock").Click();

        _adb.Verify(a => a.UnlockWithPinAsync("1.2.3.4", 5555, "2222"), now is null ? Times.Never() : Times.Once());
        _adb.Verify(a => a.UnlockWithPinAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>()),
            now is null ? Times.Never() : Times.Once());
        Assert.Contains(now is null ? "No PIN can be read for this Phone. Nothing was sent." : "Phone unlocked.", cut.Markup);
    }

    /// <summary>With the real adb service, so that its message is the one that is logged.</summary>
    [Fact]
    public void AnUnlockThatFails_IsLogged_WithoutThePin()
    {
        var log = new ListLogger<DeviceDashboard>();
        Services.AddSingleton<ILogger<DeviceDashboard>>(log);
        var executor = new Mock<ICommandExecutor>();
        executor.Setup(e => e.ExecuteAsync("adb", It.IsAny<IReadOnlyList<string>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IReadOnlyList<string> args, string? _, CancellationToken _) =>
                args.Contains("text") ? new CommandResult(1, "", $"Error: {string.Join(' ', args)}", false) : new CommandResult(0, "connected", "", false));
        var resolver = new Mock<IDependencyPathResolver>();
        resolver.Setup(x => x.ResolveAsync("android-devices", "adb", It.IsAny<CancellationToken>())).ReturnsAsync("adb");
        Services.AddSingleton<IAdbService>(new AdbService(executor.Object, resolver.Object));
        var device = new Device { Id = Guid.NewGuid(), Type = DeviceType.AndroidPhone, ModuleId = "android-devices", Name = "Pixel", MacAddress = "", LastKnownIp = "1.2.3.4", AdbPort = 5555 };
        _devices.Setup(s => s.GetAllDevicesAsync()).ReturnsAsync([device]);
        _config.Setup(c => c.GetSecretAsync($"device-pin-{device.Id}", null)).ReturnsAsync("4711");
        var cut = Render<DeviceDashboard>(p => p
            .Add(d => d.Title, "Android Phone").Add(d => d.Icon, "bi-phone").Add(d => d.DeviceType, DeviceType.AndroidPhone).Add(d => d.DeviceKind, "phone"));

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Unlock").Click();

        Assert.Contains("Failed to unlock Phone.", cut.Markup);
        var (level, text, error) = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.IsType<AdbCommandException>(error);
        Assert.DoesNotContain("4711", text + error);
    }

    /// <summary>A device added by hand has no address yet, only its MAC.</summary>
    [Theory]
    [InlineData("192.168.1.7", "Connected")]
    [InlineData(null, "Disconnected")]
    public void ADeviceAddedByHand_ConnectsWhenThePageOpens(string? found, string shown)
    {
        var device = new Device { Id = Guid.NewGuid(), Type = DeviceType.AndroidPhone, ModuleId = "android-devices", Name = "Pixel", MacAddress = "aa-bb-cc-dd-ee-ff", AdbPort = 5555 };
        _devices.Setup(s => s.GetAllDevicesAsync()).ReturnsAsync([device]);
        _net.Setup(n => n.ResolveIpFromMacAsync("aa-bb-cc-dd-ee-ff")).ReturnsAsync(found);
        _adb.Setup(a => a.ConnectAsync(It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(true);

        var cut = Render<DeviceDashboard>(p => p
            .Add(d => d.Title, "Android Phone").Add(d => d.Icon, "bi-phone").Add(d => d.DeviceType, DeviceType.AndroidPhone).Add(d => d.DeviceKind, "phone"));

        Assert.Equal(found is null ? [] : [found], _adb.Invocations.Where(i => i.Method.Name == nameof(IAdbService.ConnectAsync)).Select(i => i.Arguments[0]));
        _devices.Verify(d => d.UpdateLastSeenAsync(device.Id, "192.168.1.7"), found is null ? Times.Never() : Times.AtLeastOnce());
        Assert.Equal(shown, cut.Find(".status-badge").TextContent.Trim());
    }
}
