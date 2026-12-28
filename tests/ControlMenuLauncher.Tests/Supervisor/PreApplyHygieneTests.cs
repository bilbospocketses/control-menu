using System.Diagnostics;
using ControlMenu.Common.Paths;
using ControlMenu.Launcher.Supervisor;
using Xunit;

namespace ControlMenu.Launcher.Tests.Supervisor;

/// <summary>
/// The programs here are a shell copied under the name adb, which waits for a line and then ends
/// with code 7. So a program that lived through the hygiene can prove it: it still answers. Each test
/// has a folder of its own, so no adb of anyone else is ever under the folder that is looked at.
/// </summary>
public sealed class PreApplyHygieneTests : IDisposable
{
    private const int Answered = 7;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-hyg-test-" + Guid.NewGuid().ToString("N"));
    private readonly List<Process> _started = [];

    public PreApplyHygieneTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var process in _started)
        {
            try { process.Kill(); } catch (InvalidOperationException) { /* has ended */ }
            process.WaitForExit();
            process.Dispose();
        }
        Directory.Delete(_root, recursive: true);
    }

    private sealed class StubPaths : IDataPathResolver
    {
        private readonly string _root;
        public StubPaths(string root) { _root = root; }
        public string GetInstallRoot() => _root;
        public string GetCurrentDir() => _root;
        public string GetDataRoot() => _root;
        public string GetConfigDir() => _root;
        public string GetDbPath() => Path.Combine(_root, "controlmenu.db");
        public string GetAppConfigPath() => Path.Combine(_root, "app-config.json");
        public string GetDependenciesDir() => Path.Combine(_root, "dependencies");
        public string GetLogsDir() => Path.Combine(_root, "logs");
        public string GetKeysDir() => Path.Combine(_root, "keys");
        public string GetJellyfinBackupsDir() => Path.Combine(_root, "jellyfin-backups");
    }

    private Process StartAdb(string folder)
    {
        var windows = OperatingSystem.IsWindows();
        var directory = Directory.CreateDirectory(Path.Combine(_root, folder)).FullName;
        var adb = Path.Combine(directory, windows ? "adb.exe" : "adb");
        File.Copy(windows ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : "/bin/bash", adb);

        var start = new ProcessStartInfo(adb)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            WorkingDirectory = _root,
        };
        if (windows)
        {
            start.Arguments = $"/d /c \"set /p line= & exit {Answered}\"";
        }
        else
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add($"read line; exit {Answered}");
        }

        var process = Process.Start(start)!;
        _started.Add(process);
        return process;
    }

    private static void AssertStillAnswers(Process process)
    {
        process.StandardInput.WriteLine("go");
        process.WaitForExit();
        Assert.Equal(Answered, process.ExitCode);
    }

    [Fact]
    public async Task RunAsync_EndsOurOwnAdb_AndLeavesAnotherOneAlone()
    {
        var ours = StartAdb(Path.Combine("dependencies", "platform-tools"));
        var other = StartAdb("android-studio");

        await PreApplyHygiene.RunAsync(new StubPaths(_root));

        Assert.True(ours.HasExited, "our own adb still runs");
        Assert.NotEqual(Answered, ours.ExitCode);
        AssertStillAnswers(other);
    }

    [Fact]
    public async Task RunAsync_DoesNotThrow_WhenAdbAbsent()
    {
        // Neither a program of ours nor the folder it would lie in.
        Assert.False(Directory.Exists(new StubPaths(_root).GetDependenciesDir()));

        var ex = await Record.ExceptionAsync(() => PreApplyHygiene.RunAsync(new StubPaths(_root)));

        Assert.Null(ex);
    }

    [Fact]
    public async Task RunAsync_Canceled_EndsNothing()
    {
        var ours = StartAdb(Path.Combine("dependencies", "platform-tools"));
        var other = StartAdb("android-studio");

        await PreApplyHygiene.RunAsync(new StubPaths(_root), new CancellationToken(canceled: true));

        AssertStillAnswers(ours);
        AssertStillAnswers(other);
    }

    [Fact]
    public async Task RunAsync_AFolderWhoseNameOnlyBeginsLikeOurs_IsNotOurs()
    {
        var other = StartAdb("dependencies-old");

        await PreApplyHygiene.RunAsync(new StubPaths(_root));

        AssertStillAnswers(other);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_AnAdbWhosePathCannotBeRead_IsLeftAlone(bool throws)
    {
        var unknown = StartAdb(Path.Combine("dependencies", "platform-tools"));

        await PreApplyHygiene.RunAsync(
            new StubPaths(_root),
            _ => throws ? throw new UnauthorizedAccessException("made up") : null,
            CancellationToken.None);

        AssertStillAnswers(unknown);
    }
}
