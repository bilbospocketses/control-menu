namespace ControlMenu.Common.Update;

/// <summary>
/// Where Control Menu's releases are. The app checks and downloads there; the launcher needs the
/// same values to open Velopack's update manager, but it only installs what the app downloaded.
/// </summary>
public static class AppReleases
{
    public const string GitHubRepository = "https://github.com/bilbospocketses/control-menu";

    /// <summary>
    /// The channel release.yml packs non-prerelease tags into (<c>vpk pack --channel stable</c>).
    /// Named explicitly, because Velopack's own default comes from the platform and would not match.
    /// </summary>
    public const string Channel = "stable";
}
