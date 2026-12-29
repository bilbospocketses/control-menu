using Bunit;
using ControlMenu.Components.Pages;
using ControlMenu.Components.Pages.Setup;
using ControlMenu.Data.Entities;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Components.Pages;

/// <summary>The tools in the setup wizard.</summary>
public class WizardDependenciesTests : BunitContext
{
    private readonly Mock<IDependencyManagerService> _manager = new();

    public WizardDependenciesTests()
    {
        _manager.Setup(m => m.ScanForDependenciesAsync()).ReturnsAsync([new DependencyScanResult("adb", "m", false, null, null, "none")]);
        _manager.Setup(m => m.IsConfigurable("adb", "m")).Returns(true);
        _manager.Setup(m => m.CanAutoInstall("adb", "m")).Returns(true);
        _manager.Setup(m => m.GetInstallPathAsync("adb", "m")).ReturnsAsync("/my/own/adb");
        _manager.Setup(m => m.GetInstallPath("adb", "m")).Returns("/data/dependencies/adb");
        Services.AddSingleton(_manager.Object);
    }

    private IRenderedComponent<WizardDependencies> Page() => Render<WizardDependencies>(p => p.Add(w => w.State, new SetupWizard.WizardState()));

    [Fact]
    public void AnEmptiedPath_IsForgotten()
    {
        var page = Page();

        page.Find("tbody input").Change("");

        page.WaitForAssertionOrHung(() => Assert.Equal("/data/dependencies/adb", page.Find("tbody input").GetAttribute("value")));
        _manager.Verify(m => m.SetInstallPathAsync("adb", ""), Times.Once);
    }

    /// <summary>The browser gets only what differs from the last drawing: without an empty one, a field that showed the
    /// default path stays empty.</summary>
    [Fact]
    public async Task AnEmptiedPath_IsDrawnAsEmpty_AndThenAsTheDefault()
    {
        _manager.Setup(m => m.GetInstallPathAsync("adb", "m")).ReturnsAsync("/data/dependencies/adb");
        var page = Page();
        var drawn = new List<string?>();
        page.OnMarkupUpdated += (_, _) => drawn.Add(page.Find("tbody input").GetAttribute("value"));

        page.Find("tbody input").Change("");
        page.WaitForAssertionOrHung(() =>
        {
            _manager.Verify(m => m.SetInstallPathAsync("adb", ""), Times.Once);
            Assert.Equal("/data/dependencies/adb", page.Find("tbody input").GetAttribute("value"));
        });

        await page.InvokeAsync(() => { }); // what listens to the last drawing has run
        Assert.Equal(["", "/data/dependencies/adb"], drawn.Distinct());
    }

    /// <summary>The wizard has no window to confirm it, so it says where there is one.</summary>
    [Fact]
    public void AToolThatCannotBeVerified_PointsToSettings()
    {
        var adb = new Dependency { Id = Guid.NewGuid(), ModuleId = "m", Name = "adb" };
        _manager.Setup(m => m.GetAllDependenciesAsync()).ReturnsAsync([adb]);
        _manager.Setup(m => m.ResolveDownloadAssetAsync(adb.Id)).ReturnsAsync(new AssetMatch("x.zip", "https://github.com/x.zip", 1, true));
        _manager.Setup(m => m.DownloadAndInstallAsync(adb.Id, It.IsAny<AssetMatch>(), false))
            .ReturnsAsync(new UpdateResult(false, null, "not verified", null, UpdateOutcome.NeedsUnverifiedConfirmation, "adb", "2.0", "github.com"));
        var page = Page();

        page.Find("tbody .btn-primary").Click();

        Assert.Equal("adb was not installed: it could not be verified. You can confirm it in Settings > Dependencies after the setup.",
            page.FindAll(".form-hint")[^1].TextContent.Trim());
    }
}
