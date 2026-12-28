using Bunit;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using ControlMenu.Modules;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Components.Pages.Settings;

/// <summary>What Settings > Dependencies says after checks and updates that did not all succeed.</summary>
public class DependencyManagementTests : BunitContext
{
    private readonly Mock<IDependencyManagerService> _manager = new();

    public DependencyManagementTests()
    {
        Services.AddSingleton(_manager.Object);
        Services.AddSingleton(new Mock<IConfigurationService>().Object);
        Services.AddSingleton(new ModuleDiscoveryService([typeof(IToolModule).Assembly]));
    }

    private static readonly UpdateResult Installed = new(true, "2.0", null, null);
    private static readonly UpdateResult Failed = new(false, null, "no", null, UpdateOutcome.Failed);
    private static UpdateResult NeedsYes(string tool, bool published = false) =>
        new(false, null, "not verified", null, UpdateOutcome.NeedsUnverifiedConfirmation, tool, "2.0", "github.com", ConfirmChecksumPublished: published);

    private IRenderedComponent<DependencyManagement> Page(params (string Tool, UpdateResult Result)[] updates)
    {
        var rows = updates.Select(u => new Dependency
        {
            Id = Guid.NewGuid(), ModuleId = "m", Name = u.Tool, Status = DependencyStatus.UpdateAvailable, InstalledVersion = "1.0"
        }).ToList();
        _manager.Setup(m => m.GetAllDependenciesAsync()).ReturnsAsync(rows);
        _manager.Setup(m => m.ResolveDownloadAssetAsync(It.IsAny<Guid>())).ReturnsAsync(new AssetMatch("x.zip", "https://github.com/x.zip", 1, true));
        foreach (var (row, update) in rows.Zip(updates))
            _manager.Setup(m => m.DownloadAndInstallAsync(row.Id, It.IsAny<AssetMatch>(), false)).ReturnsAsync(update.Result);
        return Render<DependencyManagement>();
    }

    private static (string Text, bool Green) UpdateAll(IRenderedComponent<DependencyManagement> page)
    {
        page.Find(".toolbar .btn-primary").Click();
        var notice = page.WaitForElement(".alert", AsyncSignal.Timeout);
        return (notice.TextContent.Trim(), notice.ClassList.Contains("alert-success"));
    }

    [Fact]
    public void UpdateAll_NamesTheToolsItDidNotUpdate()
    {
        var page = Page(("adb", Installed), ("magick", Installed), ("go2rtc", NeedsYes("go2rtc")), ("vtracer", NeedsYes("vtracer")));

        Assert.Equal(("Updated 2. go2rtc and vtracer need your confirmation: update them one by one.", true), UpdateAll(page));
    }

    [Fact]
    public void UpdateAll_IsNotGreen_WhenNothingWasUpdated()
    {
        var page = Page(("go2rtc", NeedsYes("go2rtc")));

        Assert.Equal(("Updated 0. go2rtc needs your confirmation: update it by itself.", false), UpdateAll(page));
    }

    [Fact]
    public void UpdateAll_NamesThem_AlsoWhenOneFailed()
    {
        var page = Page(("adb", Installed), ("magick", Failed), ("go2rtc", NeedsYes("go2rtc")));

        Assert.Equal(("Updated 1, failed 1. go2rtc needs your confirmation: update it by itself.", false), UpdateAll(page));
    }

    [Theory]
    [InlineData(0, 0, "x", "All dependencies up to date", true)]
    [InlineData(0, 2, "x", "0 update(s) available, 2 check(s) failed", false)]
    [InlineData(1, 1, "x", "1 update(s) available, 1 check(s) failed", false)]
    [InlineData(0, 1, "ws-scrcpy-web", "All dependencies up to date", true)] // not ours to update, and not everybody runs it
    public void CheckAll_CountsTheChecksThatFailed_AndIsNotGreenThen(int updates, int failed, string tool, string text, bool green)
    {
        DependencyStatus[] found = [DependencyStatus.UpToDate,
            .. Enumerable.Repeat(DependencyStatus.UpdateAvailable, updates), .. Enumerable.Repeat(DependencyStatus.CheckFailed, failed)];
        _manager.Setup(m => m.CheckAllAsync())
            .ReturnsAsync(found.Select(s => new DependencyCheckResult(Guid.NewGuid(), tool, s, "1.0", null, null)).ToList());
        var page = Page();

        page.Find(".toolbar .btn-secondary").Click();
        var notice = page.WaitForElement(".alert", AsyncSignal.Timeout);

        Assert.Equal((text, green), (notice.TextContent.Trim(), notice.ClassList.Contains("alert-success")));
    }

    [Theory]
    [InlineData("magick", true)]
    [InlineData("go2rtc", false)]
    public void TheWarning_SaysThatThereAreNoChecksums_OnlyWhereThatIsTrue(string tool, bool published)
    {
        var page = Page((tool, NeedsYes(tool, published)));

        page.Find("td.actions .btn-primary").Click();
        page.WaitForElement(".modal-actions .btn-primary", AsyncSignal.Timeout).Click();
        page.WaitForState(() => page.Markup.Contains("Install anyway"), AsyncSignal.Timeout);

        var text = string.Join(' ', page.Find(".modal-dialog").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(published, text.Contains("Control Menu could not find a checksum for this download in the maker's list."));
        Assert.Equal(!published, text.Contains("does not publish checksums"));
    }

    // Two tools at once: the window closes when a download begins, so the next tool can be chosen while it runs.
    private readonly Dictionary<string, Guid> _ids = [];
    private readonly Dictionary<string, TaskCompletionSource<AssetMatch?>> _resolving = [];
    private readonly Dictionary<string, TaskCompletionSource<UpdateResult>> _installing = [];

    private static AssetMatch FileOf(string tool) => new($"{tool}.zip", $"https://github.com/{tool}.zip", 1, true);

    /// <summary>A page whose look-ups and downloads end only when the test says so.</summary>
    private IRenderedComponent<DependencyManagement> PageThatWaits(params string[] tools)
    {
        var rows = tools.Select(t => new Dependency
        {
            Id = Guid.NewGuid(), ModuleId = "m", Name = t, Status = DependencyStatus.UpdateAvailable, InstalledVersion = "1.0"
        }).ToList();
        _manager.Setup(m => m.GetAllDependenciesAsync()).ReturnsAsync(rows);
        foreach (var row in rows)
        {
            _ids[row.Name] = row.Id;
            _resolving[row.Name] = new();
            _installing[row.Name] = new();
            _manager.Setup(m => m.ResolveDownloadAssetAsync(row.Id)).Returns(_resolving[row.Name].Task);
            _manager.Setup(m => m.DownloadAndInstallAsync(row.Id, It.IsAny<AssetMatch>(), false)).Returns(_installing[row.Name].Task);
            _manager.Setup(m => m.DownloadAndInstallAsync(row.Id, It.IsAny<AssetMatch>(), true)).ReturnsAsync(Installed);
        }
        return Render<DependencyManagement>();
    }

    private static AngleSharp.Dom.IElement UpdateButton(IRenderedComponent<DependencyManagement> page, string tool) =>
        page.FindAll("tbody tr").Single(r => r.QuerySelector("strong")!.TextContent == tool).QuerySelector("td.actions .btn-primary")!;

    private static void Press(IRenderedComponent<DependencyManagement> page, string button) =>
        page.FindAll(".modal-actions button").Single(b => b.TextContent.Trim() == button).Click();

    private async Task BeginDownload(IRenderedComponent<DependencyManagement> page, string tool)
    {
        UpdateButton(page, tool).Click();
        await page.InvokeAsync(() => _resolving[tool].SetResult(FileOf(tool)));
        Press(page, "Download");
    }

    private void VerifyInstalledUnverified(string tool, Times times) =>
        _manager.Verify(m => m.DownloadAndInstallAsync(_ids[tool], FileOf(tool), true), times);

    [Fact]
    public async Task InstallAnyway_InstallsTheToolItAskedAbout_AlsoWhenAnotherWasChosenMeanwhile()
    {
        var page = PageThatWaits("go2rtc", "vtracer");
        await BeginDownload(page, "go2rtc");
        UpdateButton(page, "vtracer").Click();
        await page.InvokeAsync(() => _resolving["vtracer"].SetResult(FileOf("vtracer")));

        await page.InvokeAsync(() => _installing["go2rtc"].SetResult(NeedsYes("go2rtc")));
        Assert.Contains("go2rtc 2.0 could not be cryptographically verified", page.Markup);
        Press(page, "Install anyway");

        VerifyInstalledUnverified("go2rtc", Times.Once());
        _manager.Verify(m => m.DownloadAndInstallAsync(It.IsAny<Guid>(), It.IsAny<AssetMatch>(), true), Times.Once);
        // The other tool's window is still there, and starts that one's own download.
        Press(page, "Download");
        _manager.Verify(m => m.DownloadAndInstallAsync(_ids["vtracer"], FileOf("vtracer"), false), Times.Once);
    }

    [Fact]
    public async Task InstallAnyway_InstallsTheOneTool()
    {
        var page = PageThatWaits("go2rtc");
        await BeginDownload(page, "go2rtc");
        await page.InvokeAsync(() => _installing["go2rtc"].SetResult(NeedsYes("go2rtc")));

        Press(page, "Install anyway");

        VerifyInstalledUnverified("go2rtc", Times.Once());
        Assert.Equal("Updated to version 2.0", page.Find(".alert-success").TextContent.Trim());
        Assert.Empty(page.FindAll(".modal-dialog"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALateAnswer_LeavesTheWindowOfTheNextToolAlone(bool found)
    {
        var page = PageThatWaits("go2rtc", "vtracer");
        UpdateButton(page, "go2rtc").Click();
        UpdateButton(page, "vtracer").Click();

        await page.InvokeAsync(() => _resolving["go2rtc"].SetResult(found ? FileOf("go2rtc") : null));
        Assert.Contains("Resolving download...", page.Find(".modal-dialog").TextContent);
        await page.InvokeAsync(() => _resolving["vtracer"].SetResult(FileOf("vtracer")));

        Assert.Equal("vtracer.zip", page.Find(".modal-dialog code").TextContent);
    }

    [Fact]
    public async Task ASecondQuestion_DoesNotTakeThePlaceOfTheOneOnTheScreen()
    {
        var page = PageThatWaits("go2rtc", "vtracer");
        await BeginDownload(page, "go2rtc");
        await BeginDownload(page, "vtracer");

        await page.InvokeAsync(() => _installing["go2rtc"].SetResult(NeedsYes("go2rtc")));
        await page.InvokeAsync(() => _installing["vtracer"].SetResult(NeedsYes("vtracer")));

        Assert.Equal("vtracer needs your confirmation: update it by itself.", page.Find(".alert-danger").TextContent.Trim());
        Press(page, "Install anyway");
        VerifyInstalledUnverified("go2rtc", Times.Once());
        VerifyInstalledUnverified("vtracer", Times.Never());
    }

    [Fact]
    public async Task AToolThatIsBeingUpdated_KeepsItsButtonOff_WhenAnotherBeginsOrEnds()
    {
        var page = PageThatWaits("go2rtc", "vtracer");
        await BeginDownload(page, "go2rtc");
        await BeginDownload(page, "vtracer");
        Assert.All(["go2rtc", "vtracer"], t => Assert.True(UpdateButton(page, t).HasAttribute("disabled"), t));

        await page.InvokeAsync(() => _installing["go2rtc"].SetResult(Failed));

        Assert.False(UpdateButton(page, "go2rtc").HasAttribute("disabled"));
        Assert.True(UpdateButton(page, "vtracer").HasAttribute("disabled"));
    }
}
