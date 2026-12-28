using System.Reflection;
using ControlMenu.Common.Update;
using ControlMenu.Modules.Jellyfin.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Velopack;
using Velopack.Sources;

namespace ControlMenu.Services.Update;

/// <summary>
/// Checks for updates, downloads one and asks the launcher to install it, via Velopack.
///
/// The app cannot install an update itself, because its own files are replaced. It ends with exit
/// code 75, and the launcher (ChildSupervisor) starts the installation of the downloaded package.
/// </summary>
public sealed class VelopackUpdateService : IVelopackUpdateService
{
    /// <summary>
    /// Exit-75 contract: must stay in sync with ControlMenu.Launcher.Supervisor.ChildSupervisor.ExitCodeApplyUpdate.
    /// Cannot import it directly — ControlMenu does not reference ControlMenuLauncher.
    /// </summary>
    public const int ExitCodeApplyUpdate = 75;

    /// <summary>The name of the MSBuild property and assembly metadata of a test build's own feed.</summary>
    internal const string FeedMetadataKey = "CmUpdateFeed";

    private readonly UpdateManager _manager;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly UpdateApplyState _applyState;
    private readonly ILogger<VelopackUpdateService> _log;
    private readonly Func<CancellationToken, Task<string?>> _obstacle;

    // What the last check found, and what the last download finished. RequestApplyUpdateAsync needs both
    // to be the same one. This is one service for all tabs, so another tab's check can come between.
    private UpdateInfo? _pending;
    private UpdateInfo? _downloaded;

    public VelopackUpdateService(IHostApplicationLifetime lifetime, UpdateApplyState applyState, ILogger<VelopackUpdateService> log,
        BackupsInProgramFolder backups)
        : this(
            // Publisher/signature pinning is deferred to the Velopack Phase-2 signing initiative.
            new UpdateManager(
                CreateSource(CompiledInFeed(typeof(VelopackUpdateService).Assembly)),
                new UpdateOptions { ExplicitChannel = AppReleases.Channel }),
            lifetime, applyState, log, backups.ObstacleAsync)
    {
    }

    /// <param name="obstacle">Says why an update must not start now, or null.</param>
    internal VelopackUpdateService(UpdateManager manager, IHostApplicationLifetime lifetime, UpdateApplyState applyState, ILogger<VelopackUpdateService> log,
        Func<CancellationToken, Task<string?>> obstacle)
    {
        _manager = manager;
        _lifetime = lifetime;
        _applyState = applyState;
        _log = log;
        _obstacle = obstacle;
    }

    /// <summary>
    /// The feed a test build was made with (<c>-p:CmUpdateFeed=...</c>), or null in every normal build.
    /// Compiled in on purpose: a setting or an environment variable could redirect the updates of an
    /// installed copy.
    /// </summary>
    internal static string? CompiledInFeed(Assembly assembly) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == FeedMetadataKey)?.Value;

    /// <summary>GitHub, or the test build's own address or folder.</summary>
    internal static IUpdateSource CreateSource(string? feed)
    {
        if (string.IsNullOrEmpty(feed))
            return new GithubSource(AppReleases.GitHubRepository, accessToken: null, prerelease: false);

        return Uri.TryCreate(feed, UriKind.Absolute, out var address)
            && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
                ? new SimpleWebSource(address)
                : new SimpleFileSource(new DirectoryInfo(feed));
    }

    public async Task<UpdateAvailability> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        _pending = null;
        _downloaded = null;

        if (!_manager.IsInstalled)
        {
            _log.LogInformation("Velopack not installed (running from dev tree); update check skipped");
            return new UpdateAvailability(false, null, null, IsInstalled: false);
        }

        try
        {
            // CheckForUpdatesAsync has no CancellationToken overload; use WaitAsync for cancellation.
            _pending = await _manager.CheckForUpdatesAsync().WaitAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Logged here, shown by the page. A failed check must never look like "no update".
            // A web request that runs out of time arrives as a cancellation too, and is a failure.
            _log.LogError(ex, "CheckForUpdatesAsync failed");
            throw;
        }

        var current = _manager.CurrentVersion?.ToString();
        return _pending is { } found
            ? new UpdateAvailability(true, found.TargetFullRelease.Version.ToString(), current)
            : new UpdateAvailability(false, null, current);
    }

    public async Task DownloadUpdateAsync(CancellationToken ct = default)
    {
        _downloaded = null;
        var update = _pending
            ?? throw new InvalidOperationException("No pending update; call CheckForUpdatesAsync first");
        await RefuseIfInTheWayAsync(ct);

        // DownloadUpdatesAsync accepts cancelToken as a named parameter directly. It checks the
        // package's checksum and throws if the package is not whole.
        await _manager.DownloadUpdatesAsync(update, cancelToken: ct);
        _downloaded = update;
    }

    /// <summary>In one place, so that no caller goes past it.</summary>
    private async Task RefuseIfInTheWayAsync(CancellationToken ct)
    {
        if (await _obstacle(ct) is not { } obstacle) return;
        _log.LogWarning("The update is not started: {Obstacle}", obstacle);
        throw new UpdateRefusedException(obstacle);
    }

    public async Task RequestApplyUpdateAsync(CancellationToken ct = default)
    {
        // Once more: the download can take long, and backups can have been made in the meantime.
        await RefuseIfInTheWayAsync(ct);

        // Last, with no wait after it: another tab's check can come between.
        if (_downloaded is null || !ReferenceEquals(_downloaded, _pending))
            throw new InvalidOperationException("No downloaded update to apply");

        _log.LogInformation("Requesting the installation of {Version} via exit-{ExitCode}",
            _downloaded.TargetFullRelease.Version, ExitCodeApplyUpdate);
        _applyState.ApplyRequested = true; // Program returns ExitCodeApplyUpdate after RunAsync
        _lifetime.StopApplication();
    }
}
