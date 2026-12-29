using Bunit;
using ControlMenu.Components.Pages;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Components.Pages.Setup;
using ControlMenu.Components.Shared.Cameras;
using ControlMenu.Components.Shared.Scanner;
using ControlMenu.Modules.Cameras.Network;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Components.Pages;

/// <summary>What the three pages say that ask ws-scrcpy-web for this computer's network, when none comes.</summary>
public class NetworkRefusalTests : BunitContext
{
    private const string Refusal = "ws-scrcpy-web at http://localhost:8000 does not let Control Menu in.";

    private readonly Mock<SubnetDetectionClient> _network = new([null!]);

    public NetworkRefusalTests()
    {
        JSInterop.SetupVoid("controlMenu.openModal", _ => true).SetVoidResult(); // a window opens
        ComponentFactories.AddStub<DiscoveredCamerasPanel>();
        _network.Setup(n => n.DetectAsync(It.IsAny<CancellationToken>())).ReturnsAsync((DetectedSubnet?)null);
        var cameras = new Mock<ICameraService>();
        cameras.Setup(c => c.GetAllAsync()).ReturnsAsync([]);
        Services.AddSingleton(_network.Object);
        Services.AddSingleton(cameras.Object);
        Services.AddSingleton(Mock.Of<IConfigurationService>());
        Services.AddSingleton(Mock.Of<ICameraScanService>(s => s.Hits == Array.Empty<CameraScanHit>()));
        Services.AddSingleton(Mock.Of<ICameraChangeNotifier>());
        Services.AddSingleton(new IntervalChangeSignal());
    }

    private void Refuse() => _network.Setup(n => n.Refusal).Returns(Refusal);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScanNetwork_ShowsTheRefusal_AndANetworkCanStillBeAdded(bool refused)
    {
        if (refused) Refuse();

        var cut = Render<ScanNetworkModal>();

        Assert.Equal(refused, cut.FindAll("p.form-hint").Any(p => p.TextContent.Trim() == Refusal));
        cut.FindAll("button").Single(b => b.TextContent.Contains("Add subnet")).Click();
        Assert.Single(cut.FindComponents<AddSubnetModal>());
    }

    [Fact]
    public void ScanNetwork_ShowsNoRefusalOfAnEarlierCall_OnlyItsOwn()
    {
        const string own = "ws-scrcpy-web at http://localhost:8001 does not let Control Menu in.";
        var answer = new TaskCompletionSource<DetectedSubnet?>();
        _network.Setup(n => n.DetectAsync(It.IsAny<CancellationToken>())).Returns(answer.Task);
        Refuse();

        var cut = Render<ScanNetworkModal>();

        Assert.DoesNotContain(Refusal, cut.Markup);

        _network.Setup(n => n.Refusal).Returns(own);
        answer.SetResult(null);

        cut.WaitForStateOrHung(() => cut.FindAll("p.form-hint").Any(p => p.TextContent.Trim() == own));
    }

    [Theory]
    [InlineData(false, "Could not auto-detect a network subnet — verify ws-scrcpy-web is running. Use Scan Network to enter a subnet manually.")]
    [InlineData(true, Refusal + " Use Scan Network to enter a subnet manually.")]
    public void CameraSettings_SaysWhy_AndKeepsItsAdvice(bool refused, string expected)
    {
        if (refused) Refuse();
        var cut = Render<CameraSettings>();

        cut.FindAll("button").Single(b => b.TextContent.Contains("Quick Scan")).Click();

        cut.WaitForStateOrHung(() => cut.FindAll(".alert").Count > 0);
        Assert.Equal(expected, cut.Find(".alert").TextContent.Trim());
    }

    [Theory]
    [InlineData(false, "Could not auto-detect a network subnet — verify ws-scrcpy-web is running. You can also add cameras manually from Settings → Cameras after setup completes.")]
    [InlineData(true, Refusal + " You can also add cameras manually from Settings → Cameras after setup completes.")]
    public void TheWizard_SaysWhy_AndKeepsItsAdvice(bool refused, string expected)
    {
        if (refused) Refuse();
        var cut = Render<WizardCameras>(p => p.Add(c => c.State, new SetupWizard.WizardState()));

        cut.FindAll("button").Single(b => b.TextContent.Contains("Scan Network")).Click();

        cut.WaitForStateOrHung(() => cut.FindAll(".alert").Count > 0);
        Assert.Equal(expected, cut.Find(".alert").TextContent.Trim());
    }
}
