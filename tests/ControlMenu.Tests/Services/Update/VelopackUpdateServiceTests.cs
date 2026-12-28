using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services.Update;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace ControlMenu.Tests.Services.Update;

// Regression coverage for the locator-init bug: VelopackUpdateService's ctor constructs a Velopack
// UpdateManager, which reads the global static VelopackLocator.Current. That static is only
// populated by VelopackApp.Build().Run() — a per-process call that must happen before any Velopack
// API is touched. These tests assert the service is constructible once it has run, that the dev-tree
// (not-installed) path short-circuits, and that the apply-exit-code contract holds (#50).
//
// The rows for an installed copy use Velopack's real UpdateManager on a made-up installation of 1.3.2
// in a folder of their own, with a made-up feed. So the download, its checksum and its files are real.
public sealed class VelopackUpdateServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-update-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    public VelopackUpdateServiceTests() => VelopackInit.Once();

    // Why an update must not start now; null: nothing is in its way. What asks for real is
    // BackupsInProgramFolder, which has its own tests.
    private string? _obstacle;

    private VelopackUpdateService Create(UpdateApplyState? state = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IJellyfinDirectoryResolver>(r => r.GetBackupDirectoryAsync() == Task.FromResult(_root)));
        return new(new StubAppLifetime(), state ?? new UpdateApplyState(), NullLogger<VelopackUpdateService>.Instance,
            new BackupsInProgramFolder(new TestPathResolver(_root), services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>()));
    }

    [Fact]
    public void Constructor_DoesNotThrow_WhenVelopackLocatorInitialized()
    {
        Assert.NotNull(Create());
    }

    [Fact]
    public async Task CheckForUpdatesAsync_NotInstalled_ReturnsNoUpdate()
    {
        var result = await Create().CheckForUpdatesAsync();

        Assert.False(result.HasUpdate);
        Assert.Null(result.AvailableVersion);
        Assert.Null(result.CurrentVersion);
        // So that the page does not call it "No updates available": nothing was checked.
        Assert.False(result.IsInstalled);
    }

    /// <summary>A feed with one newer version, whose check or download can be made to fail.</summary>
    private sealed class Feed : IUpdateSource
    {
        private static readonly byte[] Package = "a made-up package"u8.ToArray();

        public Exception? CheckFailure { get; set; }
        public bool HasUpdate { get; init; } = true;
        public byte[] Sent { get; set; } = Package;
        public Action WhileDownloading { get; set; } = () => { };
        public int Downloads { get; private set; }

        public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel,
            Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
        {
            Assert.Equal("stable", channel);
            if (CheckFailure is not null) throw CheckFailure;
            return Task.FromResult(new VelopackAssetFeed { Assets = HasUpdate ? [Release()] : [] });
        }

        public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile,
            Action<int> progress, CancellationToken cancelToken = default)
        {
            Downloads++;
            File.WriteAllBytes(localFile, Sent);
            WhileDownloading();
            return Task.CompletedTask;
        }

        private static VelopackAsset Release() => new()
        {
            PackageId = "ControlMenu",
            Version = SemanticVersion.Parse("1.3.3"),
            Type = VelopackAssetType.Full,
            FileName = "ControlMenu-1.3.3-stable-full.nupkg",
            Size = Package.Length,
            SHA1 = Convert.ToHexString(SHA1.HashData(Package)),
            SHA256 = Convert.ToHexString(SHA256.HashData(Package)),
        };
    }

    private VelopackUpdateService CreateInstalled(Feed feed, UpdateApplyState state)
    {
        var packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        var locator = new TestVelopackLocator("ControlMenu", "1.3.2", packages, Path.Combine(_root, "current"),
            _root, Path.Combine(_root, "Update.exe"));
        return new VelopackUpdateService(
            new UpdateManager(feed, new UpdateOptions { ExplicitChannel = "stable" }, locator),
            new StubAppLifetime(), state, NullLogger<VelopackUpdateService>.Instance, _ => Task.FromResult(_obstacle));
    }

    [Fact]
    public async Task CheckForUpdatesAsync_ThatWorks_SaysWhatItFound()
    {
        var newer = await CreateInstalled(new Feed(), new UpdateApplyState()).CheckForUpdatesAsync();
        var none = await CreateInstalled(new Feed { HasUpdate = false }, new UpdateApplyState()).CheckForUpdatesAsync();

        Assert.Equal(new UpdateAvailability(true, "1.3.3", "1.3.2"), newer);
        Assert.Equal(new UpdateAvailability(false, null, "1.3.2"), none);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_ThatFails_Throws()
    {
        var service = CreateInstalled(new Feed { CheckFailure = new HttpRequestException("no network") }, new UpdateApplyState());

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => service.CheckForUpdatesAsync());

        Assert.Equal("no network", ex.Message);
    }

    private static async Task AssertRefusedAsync(VelopackUpdateService service, UpdateApplyState state)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestApplyUpdateAsync());
        Assert.False(state.ApplyRequested);
    }

    [Fact]
    public async Task RequestApplyUpdate_AfterAFinishedDownload_AsksForIt()
    {
        var state = new UpdateApplyState();
        var service = CreateInstalled(new Feed(), state);
        await service.CheckForUpdatesAsync();
        await service.DownloadUpdateAsync();

        await service.RequestApplyUpdateAsync();

        Assert.True(state.ApplyRequested);
        Assert.True(File.Exists(Path.Combine(_root, "packages", "ControlMenu-1.3.3-stable-full.nupkg")));
    }

    [Fact]
    public async Task RequestApplyUpdate_AfterACheckOnly_IsRefused()
    {
        var state = new UpdateApplyState();
        var service = CreateInstalled(new Feed(), state);
        await service.CheckForUpdatesAsync();

        await AssertRefusedAsync(service, state);
    }

    [Fact]
    public async Task RequestApplyUpdate_AfterADownloadThatBrokeOff_IsRefused_AlsoIfAnEarlierOneFinished()
    {
        var state = new UpdateApplyState();
        var feed = new Feed();
        var service = CreateInstalled(feed, state);
        await service.CheckForUpdatesAsync();
        await service.DownloadUpdateAsync();

        // The package is taken away, so that it is downloaded again, and this time half of it comes.
        File.Delete(Path.Combine(_root, "packages", "ControlMenu-1.3.3-stable-full.nupkg"));
        feed.Sent = feed.Sent[..5];
        await Assert.ThrowsAnyAsync<Exception>(() => service.DownloadUpdateAsync());

        await AssertRefusedAsync(service, state);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestApplyUpdate_AfterANewCheck_IsRefused(bool checkFails)
    {
        var state = new UpdateApplyState();
        var feed = new Feed();
        var service = CreateInstalled(feed, state);
        await service.CheckForUpdatesAsync();
        await service.DownloadUpdateAsync();

        if (checkFails)
        {
            feed.CheckFailure = new HttpRequestException("no network");
            await Assert.ThrowsAsync<HttpRequestException>(() => service.CheckForUpdatesAsync());
        }
        else
        {
            await service.CheckForUpdatesAsync();
        }

        await AssertRefusedAsync(service, state);
    }

    [Fact]
    public async Task RequestApplyUpdate_AfterACheckInAnotherTabDuringTheDownload_IsRefused()
    {
        var state = new UpdateApplyState();
        var feed = new Feed();
        var service = CreateInstalled(feed, state);
        await service.CheckForUpdatesAsync();
        feed.WhileDownloading = () => service.CheckForUpdatesAsync().GetAwaiter().GetResult();

        await service.DownloadUpdateAsync();

        await AssertRefusedAsync(service, state);
    }

    [Fact]
    public async Task SomethingInTheWay_StopsTheUpdate_BeforeAnythingIsDownloaded()
    {
        var feed = new Feed();
        var service = CreateInstalled(feed, new UpdateApplyState());
        await service.CheckForUpdatesAsync();
        _obstacle = "There are backups in the way";

        var ex = await Assert.ThrowsAsync<UpdateRefusedException>(() => service.DownloadUpdateAsync());

        Assert.Equal("There are backups in the way", ex.Message);
        Assert.Equal(0, feed.Downloads);

        // Once it is gone, the same update goes in.
        _obstacle = null;
        await service.DownloadUpdateAsync();
        Assert.Equal(1, feed.Downloads);
    }

    [Fact]
    public async Task SomethingThatCameInTheWayDuringTheDownload_StopsTheUpdate_RightBeforeTheEnd()
    {
        var state = new UpdateApplyState();
        var feed = new Feed { WhileDownloading = () => _obstacle = "There are backups in the way" };
        var service = CreateInstalled(feed, state);
        await service.CheckForUpdatesAsync();
        await service.DownloadUpdateAsync();

        var ex = await Assert.ThrowsAsync<UpdateRefusedException>(() => service.RequestApplyUpdateAsync());

        Assert.Equal("There are backups in the way", ex.Message);
        Assert.False(state.ApplyRequested);

        _obstacle = null;
        await service.RequestApplyUpdateAsync();
        Assert.True(state.ApplyRequested);
    }

    [Fact]
    public void ANormalBuild_HasNoFeedOfItsOwn()
    {
        Assert.Null(VelopackUpdateService.CompiledInFeed(typeof(VelopackUpdateService).Assembly));
    }

    [Theory]
    [InlineData(null, typeof(GithubSource))]
    [InlineData("", typeof(GithubSource))]
    [InlineData("http://10.0.2.2:8000/feed", typeof(SimpleWebSource))]
    [InlineData("https://example.test/feed", typeof(SimpleWebSource))]
    [InlineData(@"C:\feed", typeof(SimpleFileSource))]
    [InlineData("/srv/feed", typeof(SimpleFileSource))]
    public void CreateSource_IsGitHub_UnlessTheBuildNamesAFeed(string? feed, Type expected)
    {
        Assert.IsType(expected, VelopackUpdateService.CreateSource(feed));
    }

    // Read from the sources: neither program can be started here. Velopack switches auto-apply on by
    // itself, and a package that could not be installed would then be tried again at every start.
    [Theory]
    [InlineData("ControlMenu")]
    [InlineData("ControlMenuLauncher")]
    public void BothPrograms_SwitchAutoApplyOff(string project)
    {
        Assert.Matches(new Regex(@"VelopackApp\.Build\(\)\s*\.SetAutoApplyOnStartup\(false\)\s*\.Run\(\);"), ProgramCode(project));
    }

    [Fact]
    public void TheApp_ReadsTheLaunchersNoteAtItsStart()
    {
        Assert.Contains("GetRequiredService<ControlMenu.Services.Update.AppUpdateResult>().ReadNote();", ProgramCode("ControlMenu"));
    }

    [Fact]
    public void TheApp_FailsTheJobsOfAnEarlierRunAtItsStart_OnceTheDatabaseIsMigrated()
    {
        var code = ProgramCode("ControlMenu");
        var migrated = code.IndexOf("db.Database.Migrate();", StringComparison.Ordinal);
        var failed = code.IndexOf("await scope.ServiceProvider.GetRequiredService<IBackgroundJobService>().FailInterruptedJobsAsync();", StringComparison.Ordinal);
        Assert.InRange(migrated, 0, failed);
        Assert.InRange(failed, 0, code.IndexOf("await app.RunAsync();", StringComparison.Ordinal));
    }

    /// <summary>A project's Program.cs without its comment lines.</summary>
    private static string ProgramCode(string project)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return string.Join('\n', File.ReadAllLines(Path.Combine(dir.FullName, "src", project, "Program.cs"))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RequestApplyUpdate_NoPending_Throws_AndDoesNotRequestApply()
    {
        var state = new UpdateApplyState();
        var service = Create(state);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestApplyUpdateAsync());
        Assert.False(state.ApplyRequested);
    }

    [Fact]
    public void ExitCodeApplyUpdate_StaysInSyncAt75()
    {
        // Must match ControlMenu.Launcher.Supervisor.ChildSupervisor.ExitCodeApplyUpdate.
        Assert.Equal(75, VelopackUpdateService.ExitCodeApplyUpdate);
    }

    private sealed class StubAppLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
