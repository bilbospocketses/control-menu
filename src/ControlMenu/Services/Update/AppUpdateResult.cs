using ControlMenu.Common.Update;
using Microsoft.Extensions.Logging;
using Velopack.Locators;

namespace ControlMenu.Services.Update;

/// <summary>
/// How the last requested update went, for Settings → General. The launcher left a note with the
/// version it wanted to install; the version that runs now says whether that worked. The note is
/// read once, at the app's start, and the result is kept until the app ends. Registered as a singleton.
/// </summary>
public sealed class AppUpdateResult(UpdateNoteFile notes, Func<string> runningVersion, ILogger<AppUpdateResult> log)
{
    /// <summary>Velopack's log folder, as it can be typed into Explorer.</summary>
    private const string VelopackLogFolder = @"%LocalAppData%\velopack";

    /// <summary>What to show, or null if no update was asked for before this start.</summary>
    public string? Message { get; private set; }

    /// <summary>Whether <see cref="Message"/> reports an update that is in.</summary>
    public bool Updated { get; private set; }

    /// <summary>Reads the launcher's note and deletes it. Never throws.</summary>
    public void ReadNote()
    {
        var note = notes.TakeOnce(problem => log.LogWarning("Update: {Problem}", problem));
        if (note is null) return;

        var running = runningVersion();
        Updated = note.ToVersion is not null && string.Equals(note.ToVersion, running, StringComparison.OrdinalIgnoreCase);
        if (Updated)
        {
            Message = $"Updated to {running}.";
            log.LogInformation("Update: updated from {From} to {To}", note.FromVersion, running);
            return;
        }

        var what = note.ToVersion is null ? "The update" : $"The update to {note.ToVersion}";
        // Neither the old nor the new version: someone has installed another one by hand since.
        var still = note.FromVersion is null || string.Equals(note.FromVersion, running, StringComparison.OrdinalIgnoreCase)
            ? "still " : "";
        var why = note.Failure is null ? "" : $" {note.Failure}";
        Message = $"{what} was not installed. Control Menu is {still}at {running}.{why} Velopack's log is in {VelopackLogFolder}.";
        log.LogWarning("Update: {Message}", Message);
    }

    /// <summary>The installed version, or that of the program file in a copy that is not installed.</summary>
    internal static string RunningVersion() =>
        (VelopackLocator.IsCurrentSet ? VelopackLocator.Current.CurrentlyInstalledVersion?.ToString() : null)
        ?? typeof(AppUpdateResult).Assembly.GetName().Version?.ToString(3)
        ?? "an unknown version";
}
