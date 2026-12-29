using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Modules.Jellyfin.Pages;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Modules.Jellyfin;

public class MediaCardsPageTests : BunitContext, IDisposable
{
    private const string Backup = "/backups/media-cards/Movies-20260830-100000.png";

    private readonly string _temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly Mock<IJellyfinService> _jellyfin = new();
    private readonly List<string> _calls = [];

    public MediaCardsPageTests()
    {
        Directory.CreateDirectory(_temp);
        _jellyfin.Setup(j => j.GetApiConfigAsync()).ReturnsAsync(new JellyfinApiConfig("http://jf:8096", "key", "user"));
        _jellyfin.Setup(j => j.GetMediaCardTargetsAsync(It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new MediaCardTarget("lib-movies", "Movies", "movies", "CollectionFolder", true, true, null)]);
        _jellyfin.Setup(j => j.FindLatestCardBackupAsync("Movies")).ReturnsAsync(Backup);
        _jellyfin.Setup(j => j.RestoreLibraryCardAsync("lib-movies", Backup, It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("restore")).Returns(Task.CompletedTask);

        var jobs = new Mock<IBackgroundJobService>();
        jobs.Setup(j => j.GetJobsByModuleAsync("jellyfin")).ReturnsAsync([]);

        Services.AddSingleton(_jellyfin.Object);
        Services.AddSingleton(jobs.Object);
        Services.AddSingleton<ILogger<MediaCards>>(NullLogger<MediaCards>.Instance);
        Services.AddSingleton<IDataPathResolver>(new TestPathResolver(_temp));
        Services.AddSingleton<IJellyfinDirectoryResolver>(new JellyfinDirectoryResolver(Mock.Of<IConfigurationService>(), new TestPathResolver(_temp)));
        Services.AddSingleton(Mock.Of<IHostApplicationLifetime>());
    }

    private Moq.Language.Flow.ISetup<IJellyfinService, Task<string?>> SetupBackup() =>
        _jellyfin.Setup(j => j.BackupLibraryCardAsync("lib-movies", "Movies", It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()));

    private IRenderedComponent<MediaCards> ClickRestore()
    {
        var cut = Render<MediaCards>();
        cut.Find("tbody button.btn-secondary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll(".alert-info").Count > 0);
        return cut;
    }

    [Fact]
    public void Restore_BacksUpThePresentCardBeforeItReplacesIt()
    {
        SetupBackup().Callback(() => _calls.Add("backup")).ReturnsAsync("/backups/media-cards/Movies-20260901-100000.png");

        var cut = ClickRestore();

        Assert.Equal(["backup", "restore"], _calls);
        Assert.Contains("Restored the previous Movies card.", cut.Find(".alert-info").TextContent);
    }

    [Fact]
    public void Restore_ReplacesNothing_WhenThePresentCardCannotBeBackedUp()
    {
        SetupBackup().ThrowsAsync(new IOException("disk full"));

        var cut = ClickRestore();

        Assert.Empty(_calls);
        Assert.Contains("disk full", cut.Find(".alert-info").TextContent);
    }

    [Fact]
    public void Restore_StillWorks_WhenTheTileHasNoCard()
    {
        SetupBackup().ReturnsAsync((string?)null);

        ClickRestore();

        Assert.Equal(["restore"], _calls);
    }

    public new void Dispose()
    {
        base.Dispose();
        try { Directory.Delete(_temp, recursive: true); } catch { /* best effort */ }
    }
}
