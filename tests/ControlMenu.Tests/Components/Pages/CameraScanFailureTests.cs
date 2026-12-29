using Bunit;
using ControlMenu.Components.Pages;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Components.Pages.Setup;
using ControlMenu.Components.Shared.Cameras;
using ControlMenu.Modules.Cameras.Entities;
using ControlMenu.Modules.Cameras.Network;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Components.Pages;

/// <summary>The two pages with a camera scan, with the real scan, when it fails before it finds anything.</summary>
public class CameraScanFailureTests : BunitContext
{
    private const string Failure = "The camera scan failed: no network list";

    private readonly Mock<INetworkDiscoveryService> _arp = new();
    private readonly Mock<ICameraService> _cameras = new();
    private bool _listReadable = true;

    public CameraScanFailureTests()
    {
        var network = new Mock<SubnetDetectionClient>([null!]);
        network.Setup(n => n.DetectAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new DetectedSubnet("192.168.1.0/24", 254, "gateway"));
        _cameras.Setup(c => c.GetAllAsync()).Returns(() => _listReadable
            ? Task.FromResult<IReadOnlyList<Camera>>([])
            : Task.FromException<IReadOnlyList<Camera>>(new InvalidOperationException("the list cannot be read")));
        var onvif = new Mock<IOnvifDiscoveryClient>();
        onvif.Setup(d => d.ProbeAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(new List<OnvifProbeResponse>());
        _arp.SetupSequence(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no network list"))
            .ReturnsAsync(Array.Empty<ArpEntry>());

        Services.AddSingleton(network.Object);
        Services.AddSingleton(_cameras.Object);
        Services.AddSingleton(Mock.Of<IConfigurationService>());
        Services.AddSingleton(Mock.Of<ICameraChangeNotifier>());
        Services.AddSingleton(Mock.Of<IOnvifClient>());
        Services.AddSingleton(Mock.Of<IHikvisionIsapiClient>());
        Services.AddSingleton(new IntervalChangeSignal());
        Services.AddSingleton<ICameraScanService>(sp => new CameraScanService(
            onvif.Object, Mock.Of<IRtspProbeClient>(), _arp.Object, sp.GetRequiredService<IServiceScopeFactory>(), NullLogger<CameraScanService>.Instance));
    }

    [Fact]
    public void CameraSettings_SaySo_UntilTheNextScan() => AssertSaysSo(Render<CameraSettings>(), "Quick Scan…");

    [Fact]
    public void TheWizard_SaysSo_UntilTheNextScan() =>
        AssertSaysSo(Render<WizardCameras>(p => p.Add(c => c.State, new SetupWizard.WizardState())), "Scan Network");

    /// <summary>The panel that says so reads the same list when it comes up.</summary>
    [Fact]
    public void CameraSettings_SaySo_WhenTheListOfCamerasIsWhatCannotBeRead()
    {
        _arp.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<ArpEntry>());
        var cut = Render<CameraSettings>(); // reads it once, for its own table
        _listReadable = false;

        AssertSaysSo(cut, "Quick Scan…", "The camera scan failed: the list cannot be read", () => _listReadable = true);
    }

    [Fact]
    public async Task ThePanel_ShowsWhatWasFound_WhenItCannotReadTheListOfCameras()
    {
        Action<CameraScanEvent>? tell = null;
        var scan = new Mock<ICameraScanService>();
        scan.SetupGet(s => s.Hits).Returns([new CameraScanHit("192.168.1.10", 554, false, null, null, null)]);
        scan.Setup(s => s.Subscribe(It.IsAny<Action<CameraScanEvent>>()))
            .Callback((Action<CameraScanEvent> onEvent) => tell = onEvent).Returns(Mock.Of<IDisposable>());
        var log = new ListLogger<DiscoveredCamerasPanel>();
        Services.AddSingleton(scan.Object);
        Services.AddSingleton<ILogger<DiscoveredCamerasPanel>>(log);
        _listReadable = false;

        var cut = Render<DiscoveredCamerasPanel>();

        Assert.Contains("192.168.1.10", Assert.Single(cut.FindAll("tbody tr")).TextContent);
        Assert.Equal("the list cannot be read", Assert.Single(log.Entries, e => e.Level == LogLevel.Warning).Error?.Message);

        Assert.NotNull(tell);
        await cut.InvokeAsync(() => tell(new CameraScanHitEvent(new CameraScanHit("192.168.1.11", 554, false, null, null, null))));
        cut.WaitForStateOrHung(() => cut.FindAll("tbody tr").Any(r => r.TextContent.Contains("192.168.1.11")));
    }

    private static void AssertSaysSo<T>(IRenderedComponent<T> cut, string button, string failure = Failure, Action? beforeTheNext = null) where T : IComponent
    {
        AngleSharp.Dom.IElement Button() => cut.FindAll("button").Single(b => b.TextContent.Trim() == button);

        Button().Click();
        cut.WaitForStateOrHung(() => cut.Markup.Contains(failure));
        cut.WaitForStateOrHung(() => cut.FindAll("button").Any(b => b.TextContent.Trim() == button && !b.HasAttribute("disabled")));

        beforeTheNext?.Invoke();
        Button().Click();
        cut.WaitForStateOrHung(() => !cut.Markup.Contains(failure));
    }
}
