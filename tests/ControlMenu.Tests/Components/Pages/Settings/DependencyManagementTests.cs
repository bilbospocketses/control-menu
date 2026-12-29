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
        JSInterop.SetupVoid("controlMenu.openModal", _ => true).SetVoidResult(); // a window opens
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

        Assert.Equal(("Updated 1, failed 1: magick (no). go2rtc needs your confirmation: update it by itself.", false), UpdateAll(page));
    }

    [Theory]
    [InlineData(0, 0, "x", "All dependencies up to date", true)]
    [InlineData(0, 2, "x", "0 update(s) available, 2 check(s) failed: x, x", false)]
    [InlineData(1, 1, "x", "1 update(s) available, 1 check(s) failed: x", false)]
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

    [Theory]
    [InlineData("Control Menu could not read the maker's list of checksums: no such host.")]
    [InlineData("This system cannot check the kind of checksum the maker publishes.")]
    public void TheWarning_SaysWhyThereIsNoChecksum(string problem)
    {
        var page = Page(("magick", NeedsYes("magick", published: true) with { ConfirmChecksumProblem = problem }));

        page.Find("td.actions .btn-primary").Click();
        page.WaitForElement(".modal-actions .btn-primary", AsyncSignal.Timeout).Click();
        page.WaitForState(() => page.Markup.Contains("Install anyway"), AsyncSignal.Timeout);

        var text = string.Join(' ', page.Find(".modal-dialog").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains($"{problem} All that is known is that it arrived over HTTPS from the expected source (github.com). Cancel and try again later, or install it only if you trust it as delivered.", text);
        Assert.DoesNotContain("could not find a checksum", text);
    }

    [Theory]
    [InlineData(null, "found no signature in this download from github.com.")]
    [InlineData("The file is in use", "could not read the signature of this download from github.com: The file is in use.")]
    public void TheWarning_SaysWhetherThereIsNoSignature_OrItCouldNotBeRead(string? problem, string found)
    {
        var page = Page(("adb", NeedsYes("adb") with { ConfirmMissingSigner = "CN=Google LLC", ConfirmSignatureProblem = problem }));

        page.Find("td.actions .btn-primary").Click();
        page.WaitForElement(".modal-actions .btn-primary", AsyncSignal.Timeout).Click();
        page.WaitForState(() => page.Markup.Contains("Install anyway"), AsyncSignal.Timeout);

        var text = string.Join(' ', page.Find(".modal-dialog p").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal($"adb is normally signed by CN=Google LLC, but Control Menu {found} On Windows, do not install it unless you know why.", text);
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

    /// <summary>It asks a security question: a click beside it is no answer.</summary>
    [Fact]
    public async Task TheQuestion_StaysAfterAClickBesideIt()
    {
        var page = PageThatWaits("go2rtc");
        await BeginDownload(page, "go2rtc");
        await page.InvokeAsync(() => _installing["go2rtc"].SetResult(NeedsYes("go2rtc")));

        Assert.Throws<MissingEventHandlerException>(() => page.Find(".modal-overlay").Click());

        Assert.Contains("Install anyway", page.Find(".modal-dialog").TextContent);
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

    /// <summary>The page has shown a notice before, and is left while a tool downloads. The task of the click ends with its
    /// handler, and an error of the handler is with the renderer by then.</summary>
    [Fact]
    public async Task ADownloadThatEnds_AfterThePageWasLeft_CausesNoError()
    {
        var page = PageThatWaits("go2rtc", "vtracer");
        await BeginDownload(page, "go2rtc");
        await page.InvokeAsync(() => _installing["go2rtc"].SetResult(Failed));
        Assert.Equal("Update failed: no", page.Find(".alert-danger").TextContent.Trim());
        UpdateButton(page, "vtracer").Click();
        await page.InvokeAsync(() => _resolving["vtracer"].SetResult(FileOf("vtracer")));
        var download = page.FindAll(".modal-actions button").Single(b => b.TextContent.Trim() == "Download").ClickAsync(new());
        _manager.Invocations.Clear();

        await DisposeComponentsAsync();
        Assert.False(download.IsCompleted);
        _installing["vtracer"].SetResult(Installed);
        await AsyncSignal.ArrivesAsync(download);

        Assert.Null(Renderer.UnhandledException.IsCompleted ? await Renderer.UnhandledException : null);
        _manager.Verify(m => m.GetAllDependenciesAsync(), Times.Once); // the handler came past its notice
    }

    // The look-up of the download asks GitHub or the maker's server, and each error of it comes through.

    public static TheoryData<Exception> LookUpErrors => [new HttpRequestException("no such host"), new TaskCanceledException("no answer in time")];

    [Theory]
    [MemberData(nameof(LookUpErrors))]
    public async Task ALookUpThatFails_ClosesTheWindow_AndSaysWhy(Exception error)
    {
        var page = PageThatWaits("go2rtc");
        UpdateButton(page, "go2rtc").Click();

        await page.InvokeAsync(() => _resolving["go2rtc"].SetException(error));

        Assert.Equal($"Could not find the download for go2rtc: {error.Message}", page.Find(".alert-danger").TextContent.Trim());
        Assert.Empty(page.FindAll(".modal-dialog"));
        Assert.False(UpdateButton(page, "go2rtc").HasAttribute("disabled"));
    }

    [Fact]
    public async Task ALateError_LeavesTheWindowOfTheNextToolAlone()
    {
        var page = PageThatWaits("go2rtc", "vtracer");
        UpdateButton(page, "go2rtc").Click();
        UpdateButton(page, "vtracer").Click();

        await page.InvokeAsync(() => _resolving["go2rtc"].SetException(new HttpRequestException("no such host")));

        Assert.Contains("Resolving download...", page.Find(".modal-dialog").TextContent);
    }

    [Theory]
    [MemberData(nameof(LookUpErrors))]
    public async Task UpdateAll_GoesOnWithTheNextTool_AndNamesTheOneThatFailed(Exception error)
    {
        var page = Page(("adb", Installed), ("sqlite3", Installed), ("vtracer", Installed));
        var broken = (await _manager.Object.GetAllDependenciesAsync()).Single(d => d.Name == "sqlite3").Id;
        _manager.Setup(m => m.ResolveDownloadAssetAsync(broken)).ThrowsAsync(error);

        Assert.Equal(($"Updated 2, failed 1: sqlite3 ({error.Message})", false), UpdateAll(page));

        _manager.Verify(m => m.DownloadAndInstallAsync(It.IsAny<Guid>(), It.IsAny<AssetMatch>(), false), Times.Exactly(2));
        Assert.False(page.Find(".toolbar .btn-primary").HasAttribute("disabled"));
    }

    [Fact]
    public async Task UpdateAll_NamesEachToolThatFailed_WithItsCause()
    {
        var page = Page(("adb", Failed), ("sqlite3", Installed), ("vtracer", Installed));
        var without = (await _manager.Object.GetAllDependenciesAsync()).Single(d => d.Name == "vtracer").Id;
        _manager.Setup(m => m.ResolveDownloadAssetAsync(without)).ReturnsAsync((AssetMatch?)null);

        Assert.Equal(("Updated 1, failed 2: adb (no), vtracer (no file that fits this computer)", false), UpdateAll(page));
    }

    /// <summary>An error that nobody expected, behind the look-up.</summary>
    [Fact]
    public void UpdateAll_FreesItsButton_AlsoAfterAnErrorOfTheInstallation()
    {
        var page = Page(("adb", Installed));
        _manager.Setup(m => m.DownloadAndInstallAsync(It.IsAny<Guid>(), It.IsAny<AssetMatch>(), false)).ThrowsAsync(new InvalidOperationException("the database is locked"));

        Assert.Equal(("Updated 0, failed 1: adb (the database is locked)", false), UpdateAll(page));

        Assert.False(page.Find(".toolbar .btn-primary").HasAttribute("disabled"));
    }

    [Fact]
    public void FailedChecks_AreNamed()
    {
        _manager.Setup(m => m.CheckAllAsync()).ReturnsAsync([.. new[] { ("sqlite3", DependencyStatus.CheckFailed), ("go2rtc", DependencyStatus.UpToDate), ("adb", DependencyStatus.CheckFailed) }
            .Select(t => new DependencyCheckResult(Guid.NewGuid(), t.Item1, t.Item2, "1.0", null, null))]);
        var page = Page();

        page.Find(".toolbar .btn-secondary").Click();

        Assert.Equal("0 update(s) available, 2 check(s) failed: adb, sqlite3", page.WaitForElement(".alert", AsyncSignal.Timeout).TextContent.Trim());
    }

    [Fact]
    public void AnEmptiedPath_IsForgotten()
    {
        _manager.Setup(m => m.IsConfigurable("adb", "m")).Returns(true);
        _manager.Setup(m => m.GetInstallPathAsync("adb", "m")).ReturnsAsync("/my/own/adb");
        _manager.Setup(m => m.GetInstallPath("adb", "m")).Returns("/data/dependencies/adb");
        var page = Page(("adb", Installed));

        page.Find("tbody input").Change("  ");

        page.WaitForAssertionOrHung(() =>
        {
            Assert.Equal("/data/dependencies/adb", page.Find("tbody input").GetAttribute("value"));
            Assert.Equal("adb path reset to default.", page.Find(".alert").TextContent.Trim());
        });
        _manager.Verify(m => m.SetInstallPathAsync("adb", ""), Times.Once);
    }

    /// <summary>The browser gets only what differs from the last drawing: without an empty one, a field that showed the
    /// default path stays empty.</summary>
    [Fact]
    public async Task AnEmptiedPath_IsDrawnAsEmpty_AndThenAsTheDefault()
    {
        _manager.Setup(m => m.IsConfigurable("adb", "m")).Returns(true);
        _manager.Setup(m => m.GetInstallPathAsync("adb", "m")).ReturnsAsync("/data/dependencies/adb");
        _manager.Setup(m => m.GetInstallPath("adb", "m")).Returns("/data/dependencies/adb");
        var page = Page(("adb", Installed));
        var drawn = new List<string?>();
        page.OnMarkupUpdated += (_, _) => drawn.Add(page.Find("tbody input").GetAttribute("value"));

        page.Find("tbody input").Change("");
        page.WaitForAssertionOrHung(() =>
        {
            Assert.Equal("adb path reset to default.", page.Find(".alert").TextContent.Trim());
            Assert.Equal("/data/dependencies/adb", page.Find("tbody input").GetAttribute("value"));
        });

        await page.InvokeAsync(() => { }); // what listens to the last drawing has run
        Assert.Equal(["", "/data/dependencies/adb"], drawn.Distinct());
    }
}
