using System.Globalization;
using ControlMenu.Common.Config;
using ControlMenu.Common.Logging;
using Xunit;

namespace ControlMenu.Common.Tests.Logging;

[Collection("EnvVarSerialized")]
public class LauncherLoggerTests : IDisposable
{
    private readonly string? _origProgramData;
    private readonly string _testProgramData;
    private readonly string _dataRoot;

    public LauncherLoggerTests()
    {
        // For the row about where the data folder comes from. The others hand theirs in.
        _origProgramData = Environment.GetEnvironmentVariable("PROGRAMDATA");
        _testProgramData = Path.Combine(Path.GetTempPath(), "cm-log-test-" + Guid.NewGuid().ToString("N"));
        _dataRoot = Path.Combine(_testProgramData, "ControlMenu");
        Directory.CreateDirectory(_testProgramData);
        Environment.SetEnvironmentVariable("PROGRAMDATA", _testProgramData);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PROGRAMDATA", _origProgramData);
        if (Directory.Exists(_testProgramData))
            Directory.Delete(_testProgramData, recursive: true);
    }

    [Fact]
    public void Info_AppendsLineToLogFileUnderProgramDataLogs()
    {
        LauncherLogger.Info("hello", _dataRoot);
        var expectedPath = Path.Combine(_dataRoot, "logs", "launcher.log");
        Assert.True(File.Exists(expectedPath), $"expected {expectedPath}");
        var content = File.ReadAllText(expectedPath);
        Assert.Contains("hello", content);
        Assert.Contains("[INFO]", content);
    }

    [Fact]
    public void Error_AppendsLineWithErrorLevel()
    {
        LauncherLogger.Error("oops", _dataRoot);
        var expectedPath = Path.Combine(_dataRoot, "logs", "launcher.log");
        var content = File.ReadAllText(expectedPath);
        Assert.Contains("oops", content);
        Assert.Contains("[ERROR]", content);
    }

    [Fact]
    public void MultipleCalls_AllLinesAppendInOrder()
    {
        LauncherLogger.Info("first", _dataRoot);
        LauncherLogger.Info("second", _dataRoot);
        LauncherLogger.Error("third", _dataRoot);
        var path = Path.Combine(_dataRoot, "logs", "launcher.log");
        var lines = File.ReadAllLines(path);
        Assert.Equal(3, lines.Length);
        Assert.Contains("first", lines[0]);
        Assert.Contains("second", lines[1]);
        Assert.Contains("third", lines[2]);
        Assert.Contains("[INFO]", lines[0]);
        Assert.Contains("[INFO]", lines[1]);
        Assert.Contains("[ERROR]", lines[2]);
    }

    [Fact]
    public void TimestampFormat_IsIso8601UtcWithMillisecondsAndBrackets()
    {
        LauncherLogger.Info("ts-check", _dataRoot);
        var path = Path.Combine(_dataRoot, "logs", "launcher.log");
        var line = File.ReadAllText(path).TrimEnd();
        // Format: "yyyy-MM-dd HH:mm:ss.fff [INFO] ts-check"
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} \[INFO\] ts-check$", line);
    }

    [Fact]
    public void HeldLines_MakeNoFolder_AndComeInTheirOrder_WithTheTimeTheyWereLogged()
    {
        var path = Path.Combine(_dataRoot, "logs", "launcher.log");
        LauncherLogger.Hold();
        DateTimeOffset logged;
        try
        {
            LauncherLogger.Info("first", _dataRoot);
            LauncherLogger.Hold(); // once more changes nothing
            LauncherLogger.Error("second", _dataRoot);
            logged = DateTimeOffset.UtcNow;
            // timing: allow -- waits for the clock itself to move on; a loaded box only makes this longer, never red
            SpinWait.SpinUntil(() => DateTimeOffset.UtcNow - logged > TimeSpan.FromMilliseconds(5));
            Assert.False(Directory.Exists(_dataRoot));
        }
        finally
        {
            LauncherLogger.WriteHeld();
        }
        LauncherLogger.Info("third", _dataRoot);
        LauncherLogger.WriteHeld(); // nothing waits, nothing is written twice

        var lines = File.ReadAllLines(path);
        Assert.Equal(["[INFO] first", "[ERROR] second", "[INFO] third"], lines.Select(line => line[24..]));
        Assert.All(lines[..2], line => Assert.True(
            DateTimeOffset.ParseExact(line[..23], "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) <= logged, line));
    }

    /// <summary>As at the installer's call: whose folder it became would depend on who installs. A file in a
    /// folder where others may write is no way out: a link could lie in its place.</summary>
    [Fact]
    public void AnEarlyEnd_WithoutALogFolder_MakesNone_AndNoFileAnywhereElse()
    {
        static (string, long)[] OursInTemp() => new DirectoryInfo(Path.GetTempPath())
            .GetFiles("ControlMenuLauncher*").Select(file => (file.Name, file.Length)).Order().ToArray();

        var before = OursInTemp();
        LauncherLogger.Hold();
        try
        {
            LauncherLogger.Info("first", _dataRoot);
            LauncherLogger.WriteHeldWithoutFolder();
            // They go on waiting: what is logged after that makes no folder either.
            LauncherLogger.Error("second", _dataRoot);
            Assert.Empty(Directory.GetFileSystemEntries(_testProgramData));
            LauncherLogger.WriteHeldWithoutFolder();
        }
        finally
        {
            LauncherLogger.WriteHeld(); // nothing waits any more; it only ends the waiting
        }

        Assert.Empty(Directory.GetFileSystemEntries(_testProgramData));
        Assert.Equal(before, OursInTemp());
    }

    [Fact]
    public void AnEarlyEnd_WithALogFolder_WritesEachLineOnceIntoItsLog()
    {
        var log = Path.Combine(Directory.CreateDirectory(Path.Combine(_dataRoot, "logs")).FullName, "launcher.log");
        LauncherLogger.Hold();
        try
        {
            LauncherLogger.Info("first", _dataRoot);
            LauncherLogger.WriteHeldWithoutFolder();
            Assert.Equal(["[INFO] first"], File.ReadAllLines(log).Select(line => line[24..]));

            LauncherLogger.Error("second", _dataRoot);
            LauncherLogger.WriteHeldWithoutFolder();
            Assert.Equal(["[INFO] first", "[ERROR] second"], File.ReadAllLines(log).Select(line => line[24..]));
        }
        finally
        {
            LauncherLogger.WriteHeld();
        }
        Assert.Equal(2, File.ReadAllLines(log).Length);
    }

    [Fact]
    public void AnEarlyEnd_ThatCanWriteNowhere_DoesNotThrow()
    {
        var blocking = Directory.CreateDirectory(Path.Combine(_dataRoot, "logs", "launcher.log")).FullName;
        LauncherLogger.Hold();
        try
        {
            LauncherLogger.Info("lost", _dataRoot);
            Assert.Null(Record.Exception(LauncherLogger.WriteHeldWithoutFolder));
        }
        finally
        {
            LauncherLogger.WriteHeld();
        }
        Assert.Empty(Directory.GetFileSystemEntries(blocking));
    }

    [Fact]
    public void DoesNotThrow_WhenFileWriteFails()
    {
        // Creates a directory at the log path so File.AppendAllText fails.
        var logsDir = Path.Combine(_dataRoot, "logs");
        Directory.CreateDirectory(logsDir);
        var blocking = Path.Combine(logsDir, "launcher.log");
        Directory.CreateDirectory(blocking);  // path exists as dir, blocks file write
        Assert.Throws<UnauthorizedAccessException>(() => File.AppendAllText(blocking, "x")); // it does

        // Must not throw — best-effort logging.
        var ex = Record.Exception(() => LauncherLogger.Info("blocked", _dataRoot));
        Assert.Null(ex);
    }

    private const long Limit = 10 * 1024 * 1024;

    /// <summary>A log of that length, zeros but for its first line.</summary>
    private string MakeLog(long length)
    {
        var log = Path.Combine(Directory.CreateDirectory(Path.Combine(_dataRoot, "logs")).FullName, "launcher.log");
        File.WriteAllText(log, "old lines\n");
        using var file = File.OpenWrite(log);
        file.SetLength(length);
        return log;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALogOverItsLimit_BecomesTheOlderOne_AndANewOneBegins(bool withAnOlderOne)
    {
        var log = MakeLog(Limit + 1);
        if (withAnOlderOne) File.WriteAllText(log + ".1", "older still");

        LauncherLogger.Info("new", _dataRoot);

        Assert.Equal(["[INFO] new"], File.ReadAllLines(log).Select(line => line[24..]));
        Assert.Equal(Limit + 1, new FileInfo(log + ".1").Length);
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(log)!).Length);
    }

    [Fact]
    public void ALogAtItsLimit_GoesOn()
    {
        var log = MakeLog(Limit);

        LauncherLogger.Info("one more", _dataRoot);

        Assert.True(new FileInfo(log).Length > Limit);
        Assert.False(File.Exists(log + ".1"));
    }

    [Fact]
    public void ALogOverItsLimit_ThatCannotBeMoved_GoesOn()
    {
        var log = MakeLog(Limit + 1);
        Directory.CreateDirectory(log + ".1"); // a folder in the way
        Assert.ThrowsAny<Exception>(() => File.Move(log, log + ".1", overwrite: true)); // it is

        Assert.Null(Record.Exception(() => LauncherLogger.Info("one more", _dataRoot)));

        Assert.True(new FileInfo(log).Length > Limit + 1);
    }

    /// <summary>
    /// The way the launcher calls it. Elsewhere there is no such folder, and the line would go beside
    /// the program that runs, so nothing is written here.
    /// </summary>
    [Fact]
    public void TheDataFolder_ComesFromProgramData_OnWindowsOnly()
    {
        Assert.Equal(OperatingSystem.IsWindows() ? _dataRoot : null, AppConfigPaths.DataRootFromEnv());
        if (OperatingSystem.IsWindows())
        {
            LauncherLogger.Info("hello");
            LauncherLogger.Error("oops");
            Assert.Matches(@"\[INFO\] hello\r?\n.*\[ERROR\] oops", File.ReadAllText(Path.Combine(_dataRoot, "logs", "launcher.log")));
        }
    }
}
