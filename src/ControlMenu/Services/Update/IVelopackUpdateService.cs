namespace ControlMenu.Services.Update;

public interface IVelopackUpdateService
{
    /// <summary>
    /// Looks for a newer version. Throws if the check fails, so that a failure is never taken for
    /// "no update". Forgets an earlier check and an earlier download.
    /// </summary>
    Task<UpdateAvailability> CheckForUpdatesAsync(CancellationToken ct = default);

    /// <summary>Downloads what the last check found. Throws if the download does not finish.</summary>
    /// <exception cref="UpdateRefusedException">The update would delete something of the user's. Nothing is downloaded.</exception>
    Task DownloadUpdateAsync(CancellationToken ct = default);

    /// <summary>
    /// Ends the app with exit code 75, which makes the launcher install the downloaded update.
    /// Throws if no download has finished for the version that the last check found.
    /// </summary>
    /// <exception cref="UpdateRefusedException">The update would delete something of the user's.</exception>
    Task RequestApplyUpdateAsync(CancellationToken ct = default);
}

/// <summary>The update must not start now. The message says why, and what the user can do.</summary>
public sealed class UpdateRefusedException(string message) : InvalidOperationException(message);

/// <param name="HasUpdate">Whether a newer version was found.</param>
/// <param name="AvailableVersion">That version.</param>
/// <param name="CurrentVersion">The installed version.</param>
/// <param name="IsInstalled">False if this copy was not installed. Nothing was checked then.</param>
public sealed record UpdateAvailability(bool HasUpdate, string? AvailableVersion, string? CurrentVersion, bool IsInstalled = true);
