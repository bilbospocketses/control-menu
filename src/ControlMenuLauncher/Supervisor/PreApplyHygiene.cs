using System.Diagnostics;
using ControlMenu.Common.Logging;
using ControlMenu.Common.Paths;

namespace ControlMenu.Launcher.Supervisor;

/// <summary>
/// Ends Control Menu's own adb server before an update is installed: the installation should not find a
/// helper of the old version still running. One that this run of the app started would end with the
/// launcher anyway (<see cref="JobObject"/>), but only then; one from an earlier run may be left.
///
/// Only an adb whose program file lies under <c>&lt;dataRoot&gt;/dependencies/</c> is ours. Android
/// Studio, scrcpy and others bring their own; those are left alone, and so is one whose path cannot
/// be read. Each is ended by the handle held on it since it was looked at, never by its name or
/// number, so that no other process can be hit in its place.
///
/// Best effort: every failure is logged and the update goes on. Never throws.
/// </summary>
public static class PreApplyHygiene
{
    // How long a process may show no exit after it was killed before the log says so.
    private static readonly TimeSpan ExitWindow = TimeSpan.FromSeconds(30);

    /// <param name="paths">Gives the folder whose adb is ours.</param>
    /// <param name="ct">Once canceled, nothing more is ended.</param>
    public static Task RunAsync(IDataPathResolver paths, CancellationToken ct = default) =>
        RunAsync(paths, process => process.MainModule?.FileName, ct);

    /// <summary>For the tests: <paramref name="programFile"/> stands in for reading the path.</summary>
    internal static async Task RunAsync(IDataPathResolver paths, Func<Process, string?> programFile, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            LauncherLogger.Info("pre-apply hygiene: canceled; nothing was ended");
            return;
        }

        Process[] candidates;
        try
        {
            candidates = Process.GetProcessesByName("adb");
        }
        catch (Exception ex)
        {
            LauncherLogger.Error($"pre-apply hygiene: the processes cannot be listed: {ex.Message}");
            return;
        }

        var ours = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.GetDependenciesDir()))
            + Path.DirectorySeparatorChar;
        foreach (var process in candidates)
        {
            using (process)
            {
                if (ct.IsCancellationRequested) continue;
                await EndIfOursAsync(process, programFile, ours, ct);
            }
        }

        LauncherLogger.Info("pre-apply hygiene: done");
    }

    private static async Task EndIfOursAsync(
        Process process, Func<Process, string?> programFile, string ours, CancellationToken ct)
    {
        string? file;
        try
        {
            // Taken first and held until the end: while it is open, Windows gives the number to no
            // other process, so the path, the kill and the wait are all about this one.
            _ = process.SafeHandle;
            file = programFile(process);
        }
        catch (Exception ex)
        {
            LauncherLogger.Info($"pre-apply hygiene: adb {process.Id} left alone, its path cannot be read: {ex.Message}");
            return;
        }

        if (string.IsNullOrEmpty(file))
        {
            LauncherLogger.Info($"pre-apply hygiene: adb {process.Id} left alone, its path cannot be read");
            return;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!Path.GetFullPath(file).StartsWith(ours, comparison))
        {
            LauncherLogger.Info($"pre-apply hygiene: adb {process.Id} left alone, not ours: {file}");
            return;
        }

        try
        {
            process.Kill();
            using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
            window.CancelAfter(ExitWindow);
            await process.WaitForExitAsync(window.Token);
            LauncherLogger.Info($"pre-apply hygiene: adb {process.Id} ended: {file}");
        }
        catch (OperationCanceledException)
        {
            LauncherLogger.Error($"pre-apply hygiene: adb {process.Id} still running after the kill, end not proven: {file}");
        }
        catch (Exception ex)
        {
            LauncherLogger.Error($"pre-apply hygiene: adb {process.Id} could not be ended: {ex.Message}");
        }
    }
}
