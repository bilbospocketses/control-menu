using ControlMenu.Common.Update;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace ControlMenu.Launcher.Supervisor;

/// <summary>
/// Installs the update that the app downloaded. An interface, so that the supervisor can be tested
/// without an installed copy.
/// </summary>
public interface IUpdateInstaller
{
    /// <summary>The installed version, or null if this copy is not installed.</summary>
    string? InstalledVersion();

    /// <summary>The downloaded version that is newer than the installed one, or null if there is none.</summary>
    string? PendingVersion();

    /// <summary>
    /// Starts the installation of the version that <see cref="PendingVersion"/> named last. It goes on
    /// once this process has ended, so the caller must end soon. Throws if it cannot be started.
    /// </summary>
    void StartInstallation();
}

/// <summary>
/// The real one: Velopack's Update.exe. It waits for this launcher to end (60 seconds at most), asks
/// for administrator rights if the program folder needs them, swaps <c>current\</c> and starts the
/// launcher again without them. If the swap fails, it starts the old version again.
/// Nothing is checked or downloaded here; that is the app's part.
/// </summary>
public sealed class VelopackUpdateInstaller : IUpdateInstaller
{
    // Opened on first use: it needs VelopackApp.Run() to have run, and a normal start needs none of it.
    private readonly Lazy<UpdateManager> _manager;
    private readonly Func<IVelopackLocator> _locator;
    private readonly IUnpackFolderRights? _unpackRights;

    private VelopackAsset? _pending;

    public VelopackUpdateInstaller() : this(() => new UpdateManager(
        new GithubSource(AppReleases.GitHubRepository, accessToken: null, prerelease: false),
        new UpdateOptions { ExplicitChannel = AppReleases.Channel }),
        () => VelopackLocator.Current,
        OperatingSystem.IsWindows() ? new WindowsUnpackFolderRights() : null)
    {
    }

    /// <param name="open">Opens Velopack.</param>
    /// <param name="locator">Where Velopack has its folders; the one <paramref name="open"/> uses.</param>
    /// <param name="unpackRights">Null where Windows' rights do not exist.</param>
    internal VelopackUpdateInstaller(Func<UpdateManager> open, Func<IVelopackLocator> locator, IUnpackFolderRights? unpackRights)
    {
        _manager = new Lazy<UpdateManager>(open);
        _locator = locator;
        _unpackRights = unpackRights;
    }

    /// <summary>For the test that the real one has them on Windows.</summary>
    internal IUnpackFolderRights? UnpackRights => _unpackRights;

    public string? InstalledVersion() => _manager.Value.CurrentVersion?.ToString();

    public string? PendingVersion()
    {
        _pending = _manager.Value.UpdatePendingRestart;
        return _pending?.Version.ToString();
    }

    public void StartInstallation()
    {
        var pending = _pending ?? throw new InvalidOperationException("No downloaded update to install");
        // Throws if it fails. An update that hands the program to one account is worse than none.
        if (_unpackRights is not null) UnpackFolder.Prepare(_locator(), _unpackRights);
        _manager.Value.WaitExitThenApplyUpdates(pending, silent: false, restart: true);
    }
}
