using System.Diagnostics;
using System.Runtime.Versioning;
using ControlMenu.Common.Update;
using ControlMenu.Launcher.Supervisor;
using Xunit;

namespace ControlMenu.Launcher.Tests;

/// <summary>
/// The kill-on-close Job Object (mirrors ws-scrcpy-web launcher/src/job_object.rs tests). What is in
/// the job ends when it closes, for an update too; a program started beside the job, as the launcher
/// starts Update.exe, lives on. Whether the real Update.exe finishes a swap is for the VM smoke.
/// Windows only: there is no job object elsewhere.
/// </summary>
[SupportedOSPlatform("windows")]
public class JobObjectTests
{
    private const int Answered = 7;

    /// <summary>Waits for a line, then ends with code 7. So one that was not ended still answers.</summary>
    private static Process StartWaiting() => Process.Start(new ProcessStartInfo
    {
        FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
        Arguments = $"/d /c \"set /p line= & exit {Answered}\"",
        UseShellExecute = false,
        RedirectStandardInput = true,
        CreateNoWindow = true,
    })!;

    /// <summary>Asks for the answer and waits for the end, on the handle held since the start. A
    /// program that was ended cannot take the line; its exit code tells the two apart.</summary>
    private static int ExitCodeAfterAsking(Process process)
    {
        try
        {
            process.StandardInput.WriteLine("go");
        }
        catch (IOException)
        {
            // Nobody reads any more.
        }
        process.WaitForExit();
        return process.ExitCode;
    }

    private static void End(Process process)
    {
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        process.WaitForExit();
    }

    /// <summary>The app: starts a helper in the launcher's job and ends with the given code.</summary>
    private sealed class AppWithHelper(JobObject job, Process helper, int exitCode) : IAppProcess
    {
        public int RunToExit()
        {
            Assert.True(job.Adopt(helper), "adopt should succeed for a fresh child");
            return exitCode;
        }
    }

    private sealed class NothingToInstall : IUpdateInstaller
    {
        public string? InstalledVersion() => "1.3.2";
        public string? PendingVersion() => "1.3.3";
        public void StartInstallation() { }
    }

    [Fact]
    public void CreateKillOnClose_ReturnsInstance()
    {
        using var job = JobObject.CreateKillOnClose();
        Assert.NotNull(job);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(ChildSupervisor.ExitCodeApplyUpdate)]
    public void Dispose_EndsTheChildInTheJob_AfterAnyExitCode(int exitCode)
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), "cm-job-" + Guid.NewGuid().ToString("N"));
        using var helper = StartWaiting();
        try
        {
            using (var job = JobObject.CreateKillOnClose())
            {
                Assert.NotNull(job);
                ChildSupervisor.Run(new AppWithHelper(job, helper, exitCode), new NothingToInstall(), UpdateNoteFile.In(dataRoot), () => { });
                Assert.False(helper.HasExited, "the helper ended before the job was closed");
            }

            Assert.NotEqual(Answered, ExitCodeAfterAsking(helper));
        }
        finally
        {
            End(helper);
            if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, recursive: true);
        }
    }

    [Fact]
    public void Dispose_LeavesAProgramAloneThatWasStartedBesideTheJob()
    {
        using var inside = StartWaiting();
        using var beside = StartWaiting();
        try
        {
            using (var job = JobObject.CreateKillOnClose())
            {
                Assert.NotNull(job);
                Assert.True(job.Adopt(inside));
            }

            // The first shows that the job really closed.
            Assert.NotEqual(Answered, ExitCodeAfterAsking(inside));
            Assert.Equal(Answered, ExitCodeAfterAsking(beside));
        }
        finally
        {
            End(inside);
            End(beside);
        }
    }

    [Fact]
    public void Adopt_PlacesFreshChildInJob()
    {
        using var job = JobObject.CreateKillOnClose();
        Assert.NotNull(job);

        // Interactive cmd.exe blocks reading the redirected (never-closed) stdin,
        // so the child stays alive until we kill it — long enough to adopt.
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var child = Process.Start(new ProcessStartInfo
        {
            FileName = cmd,
            UseShellExecute = false,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        })!;
        try
        {
            // Modern Windows (all supported CI runners) permits nested job objects,
            // so adopting a child already in the runner's job still succeeds.
            Assert.True(job!.Adopt(child), "adopt should succeed for a fresh child");
        }
        finally
        {
            try { child.Kill(entireProcessTree: true); } catch { /* already gone */ }
            child.WaitForExit();
        }
    }
}
