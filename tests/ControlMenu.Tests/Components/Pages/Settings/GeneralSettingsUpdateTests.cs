using Bunit;
using ControlMenu.Common.Update;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Services;
using ControlMenu.Services.Update;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Components.Pages.Settings;

/// <summary>The Updates section of Settings → General.</summary>
public sealed class GeneralSettingsUpdateTests : BunitContext, IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "cm-general-" + Guid.NewGuid().ToString("N"));
    private readonly Mock<IVelopackUpdateService> _updates = new();
    private readonly AppUpdateResult _lastUpdate;

    public GeneralSettingsUpdateTests()
    {
        _lastUpdate = new AppUpdateResult(UpdateNoteFile.In(_dataRoot), () => "1.3.2", NullLogger<AppUpdateResult>.Instance);
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(Mock.Of<IConfigurationService>());
        Services.AddSingleton(Mock.Of<IEmailService>());
        Services.AddSingleton(_updates.Object);
        Services.AddSingleton(_lastUpdate);
    }

    void IDisposable.Dispose()
    {
        if (Directory.Exists(_dataRoot)) Directory.Delete(_dataRoot, recursive: true);
        base.Dispose();
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<GeneralSettings> cut, string text) =>
        cut.FindAll("button").Single(b => b.TextContent.Contains(text));

    private IRenderedComponent<GeneralSettings> CheckThatFinds(UpdateAvailability found)
    {
        _updates.Setup(u => u.CheckForUpdatesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(found);
        var cut = Render<GeneralSettings>();
        Button(cut, "Check for updates").Click();
        return cut;
    }

    [Fact]
    public void AWsScrcpyWebWithAName_NeedsAnEntryThere_AndThePageSaysSo() =>
        Assert.Contains(PageText.NameNeedsAnEntry, PageText.Of(Render<GeneralSettings>()));

    [Fact]
    public void ACheckThatFails_SaysSo_AndNotThatThereIsNoUpdate()
    {
        _updates.Setup(u => u.CheckForUpdatesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("no network"));
        var cut = Render<GeneralSettings>();

        Button(cut, "Check for updates").Click();

        cut.WaitForAssertionOrHung(() => Assert.Contains("The check for updates failed: no network", cut.Markup));
        Assert.DoesNotContain("No updates available", cut.Markup);
    }

    [Fact]
    public void ACheckThatWorksAndFindsNothing_SaysNoUpdates()
    {
        var cut = CheckThatFinds(new UpdateAvailability(false, null, "1.3.2"));

        cut.WaitForAssertionOrHung(() => Assert.Contains("No updates available. Current: 1.3.2", cut.Markup));
    }

    [Fact]
    public void ACopyThatIsNotInstalled_SaysThatUpdatesAreForInstalledCopies()
    {
        var cut = CheckThatFinds(new UpdateAvailability(false, null, null, IsInstalled: false));

        cut.WaitForAssertionOrHung(() => Assert.Contains("Updates are for installed copies only.", cut.Markup));
        Assert.DoesNotContain("No updates available", cut.Markup);
    }

    [Fact]
    public void BeforeTheClick_ThePageNamesOtherAccounts_AndTheQuestionFromWindows()
    {
        const string accounts = "Close Control Menu in every other Windows account on this PC first: it would be closed, or the update would not go in.";
        const string permission = "Windows asks for your permission before it installs the update.";
        Assert.DoesNotContain("Close Control Menu", Render<GeneralSettings>().Markup);

        var cut = CheckThatFinds(new UpdateAvailability(true, "1.3.3", "1.3.2"));

        cut.WaitForAssertionOrHung(() =>
        {
            var text = System.Text.RegularExpressions.Regex.Replace(Button(cut, "Download and apply").ParentElement!.TextContent, @"\s+", " ");
            Assert.True(text.IndexOf(accounts, StringComparison.Ordinal) > text.IndexOf("Download and apply", StringComparison.Ordinal), text);
            Assert.Contains(permission, text);
        });
        _updates.Verify(u => u.DownloadUpdateAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void ADownloadThatBreaksOff_ShowsTheError_AndAsksForNoInstallation()
    {
        _updates.Setup(u => u.DownloadUpdateAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("connection lost"));
        var cut = CheckThatFinds(new UpdateAvailability(true, "1.3.3", "1.3.2"));
        cut.WaitForStateOrHung(() => cut.Markup.Contains("Download and apply"));

        Button(cut, "Download and apply").Click();

        cut.WaitForAssertionOrHung(() => Assert.Contains("connection lost", cut.Find(".text-danger").TextContent));
        _updates.Verify(u => u.RequestApplyUpdateAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>A check forgets the package that is being downloaded, and the update would then fail.</summary>
    [Fact]
    public void WhileADownloadRuns_CheckForUpdatesIsOff()
    {
        var download = new TaskCompletionSource();
        _updates.Setup(u => u.DownloadUpdateAsync(It.IsAny<CancellationToken>())).Returns(download.Task);
        var cut = CheckThatFinds(new UpdateAvailability(true, "1.3.3", "1.3.2"));
        cut.WaitForStateOrHung(() => cut.Markup.Contains("Download and apply"));
        Assert.False(Button(cut, "Check for updates").HasAttribute("disabled"));

        Button(cut, "Download and apply").Click();
        cut.WaitForStateOrHung(() => cut.Markup.Contains("Applying"));
        Assert.True(Button(cut, "Check for updates").HasAttribute("disabled"));

        download.SetException(new HttpRequestException("connection lost"));
        cut.WaitForStateOrHung(() => cut.Markup.Contains("connection lost"));
        Assert.False(Button(cut, "Check for updates").HasAttribute("disabled"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnUpdateThatIsRefused_SaysWhy_AndCanBeTriedAgain(bool beforeTheDownload)
    {
        var refusal = new UpdateRefusedException("There are Jellyfin backups in the way");
        if (beforeTheDownload)
            _updates.Setup(u => u.DownloadUpdateAsync(It.IsAny<CancellationToken>())).ThrowsAsync(refusal);
        else
            _updates.Setup(u => u.RequestApplyUpdateAsync(It.IsAny<CancellationToken>())).ThrowsAsync(refusal);
        var cut = CheckThatFinds(new UpdateAvailability(true, "1.3.3", "1.3.2"));
        cut.WaitForStateOrHung(() => cut.Markup.Contains("Download and apply"));

        Button(cut, "Download and apply").Click();

        cut.WaitForAssertionOrHung(() => Assert.Equal("There are Jellyfin backups in the way", cut.Find(".text-danger").TextContent));
        Assert.False(Button(cut, "Download and apply").HasAttribute("disabled"));
    }

    [Theory]
    [InlineData("1.3.2", ".text-success", "Updated to 1.3.2.")]
    [InlineData("1.3.3", ".text-danger", "The update to 1.3.3 was not installed. Control Menu is at 1.3.2.")]
    public void TheResultOfTheLastUpdate_IsShown(string wanted, string look, string words)
    {
        UpdateNoteFile.In(_dataRoot).Write(new UpdateNote("1.3.1", wanted));
        _lastUpdate.ReadNote();

        var cut = Render<GeneralSettings>();

        Assert.StartsWith(words, cut.Find(look).TextContent);
    }

    [Fact]
    public void WithoutAnUpdateBefore_NoResultIsShown()
    {
        _lastUpdate.ReadNote();

        var cut = Render<GeneralSettings>();

        Assert.Empty(cut.FindAll(".text-success, .text-danger"));
    }
}
