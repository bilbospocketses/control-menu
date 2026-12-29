using AngleSharp.Dom;
using Bunit;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Components.Shared.Cameras;
using ControlMenu.Components.Shared.Scanner;
using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using ControlMenu.Modules;
using ControlMenu.Modules.AndroidDevices.Services;
using ControlMenu.Modules.Cameras.Entities;
using ControlMenu.Modules.Cameras.Network;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Moq;

namespace ControlMenu.Tests.Components.Shared;

/// <summary>
/// The windows that lie over a page. The browser opens each one, so that Tab stays inside. Esc is passed on to
/// the page as "cancel" by wwwroot/js/dialog.js, which gives the focus back afterwards, too.
/// </summary>
public sealed class DialogTests : BunitContext
{
    private const string Open = "controlMenu.openModal";

    private readonly ListLogger _log = new();
    private readonly Mock<IDeviceService> _devices = new();
    private readonly Mock<ICameraService> _cameras = new();
    private readonly Mock<IRtspProbeClient> _rtsp = new();
    private readonly Mock<IDependencyManagerService> _tools = new();
    private readonly Device _phone = new() { Id = Guid.NewGuid(), Name = "Phone", MacAddress = "aa-bb-cc-dd-ee-ff", ModuleId = "android-devices" };
    private readonly Camera _porch = new() { Id = Guid.NewGuid(), Name = "Porch", IpAddress = "10.0.0.5", Port = 554 };
    private readonly Dependency _tool = new() { Id = Guid.NewGuid(), ModuleId = "m", Name = "go2rtc", Status = DependencyStatus.UpdateAvailable, InstalledVersion = "1.0" };

    public DialogTests()
    {
        JSInterop.SetupVoid(Open, _ => true).SetVoidResult();
        ComponentFactories.AddStub<DiscoveredPanel>();
        ComponentFactories.AddStub<DiscoveredCamerasPanel>();
        _devices.Setup(d => d.GetAllDevicesAsync()).ReturnsAsync([_phone]);
        _cameras.Setup(c => c.GetAllAsync()).ReturnsAsync([_porch]);
        _tools.Setup(t => t.GetAllDependenciesAsync()).ReturnsAsync([_tool]);
        _tools.Setup(t => t.ResolveDownloadAssetAsync(_tool.Id)).ReturnsAsync(new AssetMatch("x.zip", "https://github.com/x.zip", 1, true));
        _tools.Setup(t => t.DownloadAndInstallAsync(_tool.Id, It.IsAny<AssetMatch>(), false)).ReturnsAsync(
            new UpdateResult(false, null, "not verified", null, UpdateOutcome.NeedsUnverifiedConfirmation, "go2rtc", "2.0", "github.com"));
        var config = new Mock<IConfigurationService>();
        config.Setup(c => c.GetSettingAsync("scan-subnets", null)).ReturnsAsync("""["10.0.0.0/16"]""");
        Services.AddSingleton(config.Object);
        Services.AddSingleton(_devices.Object);
        Services.AddSingleton(_cameras.Object);
        Services.AddSingleton(_rtsp.Object);
        Services.AddSingleton(_tools.Object);
        Services.AddSingleton(Mock.Of<ICameraScanService>(s => s.Hits == Array.Empty<CameraScanHit>()));
        Services.AddSingleton(Mock.Of<ICameraChangeNotifier>());
        Services.AddSingleton(Mock.Of<IDeviceChangeNotifier>());
        Services.AddSingleton(Mock.Of<IDeviceQuickScanService>());
        Services.AddSingleton(Mock.Of<IDeviceRegistrationService>());
        Services.AddSingleton(Mock.Of<IScanLifecycleHandler>(h => h.Discovered == Array.Empty<DiscoveredDevice>()));
        Services.AddSingleton(new Mock<SubnetDetectionClient>([null!]).Object);
        Services.AddSingleton(new IntervalChangeSignal());
        Services.AddSingleton(new ModuleDiscoveryService([typeof(IToolModule).Assembly]));
        Services.AddSingleton(Mock.Of<ILoggerFactory>(f => f.CreateLogger(It.IsAny<string>()) == _log));
    }

    private static void Press(IRenderedComponent<IComponent> page, string button) =>
        page.FindAll("button").Last(b => b.TextContent.Trim() == button).Click();

    private IRenderedComponent<IComponent> After<T>(params string[] buttons) where T : class, IComponent
    {
        IRenderedComponent<IComponent> page = Render<T>();
        foreach (var button in buttons) Press(page, button);
        return page;
    }

    /// <summary>Opens a window the way a person does.</summary>
    private IRenderedComponent<IComponent> OpenWindow(string window) => window switch
    {
        "device" => After<DeviceManagement>("Add Device Manually"),
        "device, edit" => After<DeviceManagement>("Edit"),
        "device, delete" => After<DeviceManagement>("Delete"),
        "devices, delete all" => After<DeviceManagement>("Delete All"),
        "scan network" => After<DeviceManagement>("Scan Network…"),
        "add subnet" => After<DeviceManagement>("Scan Network…", "+ Add subnet"),
        "large subnet" => After<DeviceManagement>("Scan Network…", "Start"),
        "scan for cameras" => After<CameraSettings>("Scan Network…"),
        "camera by hand" => After<CameraSettings>("Add Camera Manually"),
        "camera, edit" => After<CameraSettings>("Edit"),
        "camera, delete" => After<CameraSettings>("Delete"),
        "cameras, delete all" => After<CameraSettings>("Delete All"),
        "download" => After<DependencyManagement>("Update"),
        "install anyway" => After<DependencyManagement>("Update", "Download"),
        _ => throw new ArgumentOutOfRangeException(nameof(window)),
    };

    private static List<IElement> Windows(IRenderedComponent<IComponent> page) => [.. page.FindAll(".dialog-overlay, .modal-overlay")];

    /// <summary>What dialog.js does when Esc is pressed. Only a real dialog of the browser gets it.</summary>
    private static void PressEsc(IRenderedComponent<IComponent> page)
    {
        var top = Windows(page)[^1];
        Assert.Equal("DIALOG", top.NodeName);
        top.TriggerEvent("oncancel", EventArgs.Empty);
    }

    [Theory]
    [InlineData("device", "Add Device")]
    [InlineData("device, edit", "Edit Device")]
    [InlineData("device, delete", "Delete Device")]
    [InlineData("devices, delete all", "Delete all devices?")]
    [InlineData("scan network", "Scan network")]
    [InlineData("add subnet", "Add subnet", 2)]
    [InlineData("large subnet", "Large subnet", 2)]
    [InlineData("scan for cameras", "Scan for cameras")]
    [InlineData("camera by hand", "Add RTSP camera manually")]
    [InlineData("camera, edit", "Edit camera")]
    [InlineData("camera, delete", "Delete Camera")]
    [InlineData("cameras, delete all", "Delete all cameras?")]
    [InlineData("download", "Download & Install")]
    [InlineData("install anyway", "go2rtc 2.0 could not be cryptographically verified", 1, 2)]
    public void EachWindow_IsOpenedByTheBrowser_AndHasItsName(string window, string name, int there = 1, int opened = 0)
    {
        var page = OpenWindow(window);

        var top = Windows(page)[^1];
        Assert.Equal(("DIALOG", name), (top.NodeName, top.GetAttribute("aria-label")));
        Assert.Equal(there, Windows(page).Count);
        Assert.Equal(Math.Max(there, opened), JSInterop.Invocations[Open].Count);
    }

    [Theory]
    [InlineData("device")]
    [InlineData("device, edit")]
    [InlineData("device, delete")]
    [InlineData("devices, delete all")]
    [InlineData("scan network")]
    [InlineData("add subnet", 1)]
    [InlineData("large subnet", 1)]
    [InlineData("scan for cameras")]
    [InlineData("camera by hand")]
    [InlineData("camera, edit")]
    [InlineData("camera, delete")]
    [InlineData("cameras, delete all")]
    [InlineData("download")]
    public void Esc_ClosesTheWindowOnTop(string window, int left = 0)
    {
        var page = OpenWindow(window);

        PressEsc(page);

        Assert.Equal(left, Windows(page).Count);
        _devices.Verify(d => d.DeleteDeviceAsync(It.IsAny<Guid>()), Times.Never);
        _devices.Verify(d => d.DeleteAllDevicesAsync(), Times.Never);
        _cameras.Verify(c => c.DeleteAsync(It.IsAny<Guid>()), Times.Never);
        _cameras.Verify(c => c.DeleteAllAsync(), Times.Never);
        _tools.Verify(t => t.DownloadAndInstallAsync(It.IsAny<Guid>(), It.IsAny<AssetMatch>(), It.IsAny<bool>()), Times.Never);
    }

    /// <summary>It asks a security question: only one of its two buttons is an answer.</summary>
    [Fact]
    public void Esc_IsNoAnswerToTheQuestionInstallAnyway()
    {
        var page = OpenWindow("install anyway");

        PressEsc(page);

        Assert.Contains("Install anyway", Assert.Single(Windows(page)).TextContent);
    }

    [Theory]
    [InlineData("device", 0)]
    [InlineData("device, delete", 0)]
    [InlineData("devices, delete all", 0)]
    [InlineData("scan network", 0)]
    [InlineData("add subnet", 1)]
    [InlineData("large subnet", 1)]
    [InlineData("camera by hand", 0)]
    [InlineData("camera, edit", 0)]
    [InlineData("camera, delete", 0)]
    [InlineData("cameras, delete all", 0)]
    public void AClickBesideTheWindow_ClosesIt_AndOneInsideDoesNot(string window, int left)
    {
        var page = OpenWindow(window);
        var before = Windows(page).Count;

        Assert.Throws<MissingEventHandlerException>(() => Windows(page)[^1].QuerySelector("h3")!.Click()); // nothing hears it
        Assert.Equal(before, Windows(page).Count);

        Windows(page)[^1].Click();

        Assert.Equal(left, Windows(page).Count);
    }

    [Theory]
    [InlineData("device, delete")]
    [InlineData("camera, delete")]
    [InlineData("camera by hand")]
    [InlineData("camera, edit")]
    public async Task WhileItWorks_EscDoesNotCloseIt(string window)
    {
        var work = new TaskCompletionSource();
        _devices.Setup(d => d.DeleteDeviceAsync(_phone.Id)).Returns(work.Task);
        _cameras.Setup(c => c.DeleteAsync(_porch.Id)).Returns(work.Task);
        _cameras.Setup(c => c.UpdateAsync(It.IsAny<Camera>())).Returns(work.Task);
        _rtsp.Setup(r => r.DescribeAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Returns(async () => { await work.Task; return new RtspDescribeResult(true, 200, "OK", null); });
        var page = OpenWindow(window);
        if (window == "camera by hand")
        {
            page.FindAll(".dialog input")[0].Change("10.0.0.5");
            page.FindAll(".dialog input")[2].Change("Porch");
            page.Find(".dialog input[list]").Change("/live/1");
        }
        page.Find(".dialog-actions .btn-primary, .dialog-actions .btn-danger").Click();

        PressEsc(page);
        Assert.Single(Windows(page));

        await page.InvokeAsync(work.SetResult);
        page.WaitForAssertionOrHung(() => Assert.Empty(Windows(page)));
    }

    [Fact]
    public async Task WhileADeviceIsSaved_EscDoesNotCloseTheForm()
    {
        var (work, canceled) = (new TaskCompletionSource(), 0);
        var form = Render<DeviceForm>(p => p.Add(f => f.Model, _phone)
            .Add(f => f.OnSave, EventCallback.Factory.Create(this, () => work.Task))
            .Add(f => f.OnCancel, EventCallback.Factory.Create(this, () => { canceled++; })));
        form.Find("button.btn-primary").Click();

        PressEsc(form);
        Assert.Equal(0, canceled);

        await form.InvokeAsync(work.SetResult);
        PressEsc(form);
        Assert.Equal(1, canceled);
    }

    /// <summary>An error of the browser that nobody catches ends the whole page.</summary>
    [Fact]
    public void WhenTheBrowserRefuses_ThePageStays()
    {
        JSInterop.SetupVoid(Open, _ => true).SetException(new JSException("not a dialog"));

        var page = OpenWindow("add subnet");

        Assert.Equal(2, Windows(page).Count);
        Assert.Equal(["not a dialog", "not a dialog"], _log.Entries.Where(e => e.Error is not null).Select(e => e.Error!.Message));
    }
}
