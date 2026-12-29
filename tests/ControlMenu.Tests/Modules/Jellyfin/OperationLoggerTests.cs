using ControlMenu.Common.Paths;
using ControlMenu.Modules.Jellyfin.Services;
using Moq;

namespace ControlMenu.Tests.Modules.Jellyfin;

public sealed class OperationLoggerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cm-oplog-").FullName;

    private string Chosen => Path.Combine(_root, "chosen");
    private string Default => Path.Combine(_root, "logs", "jellyfin");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void GetDefaultBackupDirectory_IsPure_DoesNotCreateDirectory()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cm-backupdir-" + Guid.NewGuid().ToString("N"));
        var paths = new Mock<IDataPathResolver>();
        paths.Setup(p => p.GetJellyfinBackupsDir()).Returns(temp);

        var result = OperationLogger.GetDefaultBackupDirectory(paths.Object);

        Assert.Equal(temp, result);
        Assert.False(Directory.Exists(temp), "a path getter must not create the directory");
    }

    [Fact]
    public void TheLogGoesIntoTheChosenFolder()
    {
        using (var log = OperationLogger.Create("db-date-update", null, Chosen, Default)) log.Done("finished");

        var file = Assert.Single(Directory.GetFiles(Chosen));
        Assert.Contains("finished", File.ReadAllText(file));
        Assert.False(Directory.Exists(Default));
    }

    [Fact]
    public void AFolderThatCannotBeUsed_FallsBackToTheDefault()
    {
        File.WriteAllText(Chosen, "a file, where the folder should be");

        using (var log = OperationLogger.Create("db-date-update", null, Chosen, Default)) log.Done("finished");

        var lines = File.ReadAllLines(Assert.Single(Directory.GetFiles(Default)));
        Assert.Equal(3, lines.Length);
        Assert.Contains($"The log folder {Chosen} cannot be used", lines[1]);
        Assert.Contains("finished", lines[2]);
    }

    [Fact]
    public void RecentLogs_ShowsBothFolders_NewestFirst()
    {
        // Older logs lie in the default folder, from before a folder was chosen.
        MakeLog(Default, "20260101_100000", 1, "DONE first");
        MakeLog(Chosen, "20260101_110000", 2, "FAIL second");
        MakeLog(Default, "20260101_120000", 3, "DONE third");

        var logs = OperationLogger.GetRecentLogs(10, Chosen, Default);

        Assert.Equal(["DONE third", "FAIL second", "DONE first"], logs.Select(l => l.Summary));
        Assert.Equal(["DONE third", "FAIL second"], OperationLogger.GetRecentLogs(2, Chosen, Default).Select(l => l.Summary));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public void RecentLogs_ShowsEachFileOnce_IfTheTwoFoldersAreTheSame(string end)
    {
        MakeLog(Default, "20260101_100000", 1, "DONE first");

        Assert.Single(OperationLogger.GetRecentLogs(10, Default + end, Default));
    }

    [Fact]
    public void RecentLogs_PassesOverFilesThatAreNotOurs()
    {
        MakeLog(Chosen, "20260101_100000", 1, "DONE first");
        for (var i = 0; i < 10; i++) File.WriteAllText(Path.Combine(Chosen, $"another-program-{i}.log"), "DONE");

        Assert.Equal(["DONE first"], OperationLogger.GetRecentLogs(10, Chosen, Default).Select(l => l.Summary));
    }

    [Theory]
    [InlineData("a file")]
    [InlineData("missing")]
    [InlineData("bad\0name")]
    public void AnUnreadableFolder_CountsAsEmpty(string name)
    {
        File.WriteAllText(Path.Combine(_root, "a file"), "");
        MakeLog(Default, "20260101_100000", 1, "DONE first");
        var folder = _root + Path.DirectorySeparatorChar + name;

        Assert.Single(OperationLogger.GetRecentLogs(10, folder, Default));
        Assert.Empty(OperationLogger.GetRecentLogs(10, folder, folder));
    }

    [Fact]
    public void TheNewest50LogsOfAJobStay_AndNothingElseIsDeleted()
    {
        for (var i = 0; i < 50; i++) MakeLog(Chosen, $"20260101_1000{i:00}", 0, "DONE", minute: i);
        string[] others = ["notes.log", "db-date-update_old.log", "db-date-update_20260101_1000.log",
            "cast-crew-update_20250101_100000.log", "my-db-date-update_20250101_100000.log", "db-date-update_20250101_100000.log.bak"];
        foreach (var name in others)
        {
            File.WriteAllText(Path.Combine(Chosen, name), "");
            File.SetLastWriteTimeUtc(Path.Combine(Chosen, name), new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }
        var before = Directory.GetFiles(Chosen);

        string made;
        using (var log = OperationLogger.Create("db-date-update", null, Chosen, Default)) made = log.FilePath;

        Assert.Equal([Path.Combine(Chosen, "db-date-update_20260101_100000.log")], before.Except(Directory.GetFiles(Chosen)));
        Assert.True(File.Exists(made));
    }

    private static void MakeLog(string folder, string time, int hour, string lastLine, int minute = 0)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"db-date-update_{time}.log");
        File.WriteAllLines(file, ["START db-date-update", lastLine]);
        File.SetLastWriteTimeUtc(file, new DateTime(2026, 1, 1, hour, minute, 0, DateTimeKind.Utc));
    }
}
