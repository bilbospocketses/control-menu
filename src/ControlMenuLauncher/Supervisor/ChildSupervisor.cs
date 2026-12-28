using ControlMenu.Common.Logging;
using ControlMenu.Common.Update;

namespace ControlMenu.Launcher.Supervisor;

/// <summary>
/// Runs ControlMenu.exe, waits for its end and passes its exit code on. Exit code 75 is the app's
/// request to install the update it has downloaded (VelopackUpdateService.RequestApplyUpdateAsync): the
/// launcher then ends what could hold the program folder, leaves a note for the next start of the
/// app, starts the installation and ends. Nothing else starts an installation, so a failed one
/// cannot repeat itself: each takes a click in the app.
/// </summary>
public static class ChildSupervisor
{
    /// <summary>
    /// Special exit code: ControlMenu.exe asks the launcher to install the downloaded
    /// update. Keep in sync with ControlMenu.Services.Update.VelopackUpdateService.
    /// </summary>
    public const int ExitCodeApplyUpdate = 75;

    /// <param name="app">The app.</param>
    /// <param name="installer">Installs the downloaded update.</param>
    /// <param name="notes">Where the note for the app's next start goes.</param>
    /// <param name="hygiene">Ends the programs that must not run during the installation.</param>
    /// <returns>The app's last exit code.</returns>
    public static int Run(IAppProcess app, IUpdateInstaller installer, UpdateNoteFile notes, Action hygiene)
    {
        var startedAgain = false;
        while (true)
        {
            var code = app.RunToExit();
            if (code != ExitCodeApplyUpdate) return code;

            LauncherLogger.Info("child asked for the update to be installed (exit code 75)");
            if (TryStartInstallation(installer, notes, hygiene)) return code;

            if (startedAgain)
            {
                LauncherLogger.Error("update: the installation could not be started a second time; the launcher ends");
                return code;
            }

            startedAgain = true;
            LauncherLogger.Info("update: starting the app again without it");
        }
    }

    private static bool TryStartInstallation(IUpdateInstaller installer, UpdateNoteFile notes, Action hygiene)
    {
        try
        {
            hygiene();
        }
        catch (Exception ex)
        {
            // It reports its own failures; whatever still gets out must not stop the update.
            LauncherLogger.Error($"pre-apply hygiene threw: {ex}");
        }

        string? from = null;
        string? to = null;
        try
        {
            from = installer.InstalledVersion();
            to = installer.PendingVersion();
            if (to is null)
            {
                LauncherLogger.Error("update: no downloaded package that is newer than the installed version");
                WriteNote(notes, new UpdateNote(from, null, "No downloaded update was found."));
                return false;
            }

            // Before the start: from then on Update.exe waits only for this process to end.
            WriteNote(notes, new UpdateNote(from, to));
            installer.StartInstallation();
            LauncherLogger.Info($"update: installation of {to} over {from} started; the launcher ends so that it can go on");
            return true;
        }
        catch (Exception ex)
        {
            LauncherLogger.Error($"update: the installation could not be started: {ex}");
            WriteNote(notes, new UpdateNote(from, to, $"The installation could not be started: {ex.Message}"));
            return false;
        }
    }

    /// <summary>The note only tells the user how it went, so a failure to write it stops nothing.</summary>
    private static void WriteNote(UpdateNoteFile notes, UpdateNote note)
    {
        try
        {
            notes.Write(note);
        }
        catch (Exception ex)
        {
            LauncherLogger.Error($"update: the note {notes.FilePath} could not be written: {ex.Message}");
        }
    }
}
