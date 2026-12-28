using System.Diagnostics;
using ControlMenu.Common.Logging;
using ControlMenu.Common.Paths;

namespace ControlMenu.Launcher.Supervisor;

/// <summary>
/// Starts the app and waits for its end. An interface, so that the supervisor can be tested without
/// ControlMenu.exe.
/// </summary>
public interface IAppProcess
{
    /// <summary>Starts the app, waits until it has ended and returns its exit code. Never throws; a
    /// start that fails is logged and returns 1.</summary>
    int RunToExit();
}

/// <summary>The real one: <c>current\ControlMenu.exe</c>, put into the launcher's job object.</summary>
public sealed class ControlMenuProcess(IDataPathResolver paths, JobObject? job) : IAppProcess
{
    public int RunToExit()
    {
        var childExe = Path.Combine(paths.GetCurrentDir(), "ControlMenu.exe");
        if (!File.Exists(childExe))
        {
            LauncherLogger.Error($"child not found: {childExe}");
            return 1;
        }

        LauncherLogger.Info($"spawning child: {childExe}");
        var psi = new ProcessStartInfo
        {
            FileName = childExe,
            WorkingDirectory = paths.GetCurrentDir(),
            UseShellExecute = false,
            CreateNoWindow = false,
        };

        try
        {
            using var p = Process.Start(psi)
                ?? throw new InvalidOperationException("Process.Start returned null");

            // Put the child — and, by job-membership inheritance, its grandchildren
            // (go2rtc/adb/scrcpy) — into the launcher's kill-on-close job so nothing
            // orphans when the launcher ends. Adopt immediately after spawn, before
            // the child has a chance to spawn its own descendants. Mirrors
            // ws-scrcpy-web supervisor.rs job_object::adopt(&child).
            if (job is not null && OperatingSystem.IsWindows() && job.Adopt(p))
            {
                LauncherLogger.Info($"job_object: child PID {p.Id} adopted into kill-on-close job");
            }

            LauncherLogger.Info($"child PID: {p.Id}");
            p.WaitForExit();
            var code = p.ExitCode;
            LauncherLogger.Info($"child exited with code {code}");
            return code;
        }
        catch (Exception ex)
        {
            LauncherLogger.Error($"supervisor failed: {ex}");
            return 1;
        }
    }
}
