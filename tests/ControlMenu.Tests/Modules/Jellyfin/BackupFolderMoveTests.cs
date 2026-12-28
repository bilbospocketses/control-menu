using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using Moq;

namespace ControlMenu.Tests.Modules.Jellyfin;

/// <summary>
/// The move to a new backup folder when files cannot simply be moved, as out of the program folder.
/// The setting points to the new folder afterwards, so what is there must be whole.
/// </summary>
public sealed class BackupFolderMoveTests : IDisposable
{
    private const string Name = "jellyfin_20260101_000000.db";
    private static readonly string Card = Path.Combine("media-cards", "Movies-20260101-000000.png");
    private static readonly Action<string, string> Refused = (_, _) => throw new UnauthorizedAccessException("made up");
    private static readonly Action<string> KeepsTheOld = _ => throw new UnauthorizedAccessException("made up");

    private readonly string _root = Directory.CreateTempSubdirectory("cm-move-").FullName;
    private readonly string _old;
    private readonly string _new;

    public BackupFolderMoveTests()
    {
        _old = Path.Combine(_root, "old");
        _new = Path.Combine(_root, "new");
        Put(_old, Name, "a database");
        Put(_old, Card, "a card");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static void Put(string folder, string name, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, name))!);
        File.WriteAllText(Path.Combine(folder, name), content);
    }

    private static Dictionary<string, string> FilesIn(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(folder, f), File.ReadAllText);

    private static readonly Dictionary<string, string> Both = new() { [Name] = "a database", [Card] = "a card" };

    private Task<DirectoryMigrationResult> MoveAsync(FileCarrier carrier) =>
        new JellyfinDirectoryResolver(Mock.Of<IConfigurationService>(), new TestPathResolver(_root)) { Carrier = carrier }
            .MigrateBackupsAsync(_old, _new);

    [Fact]
    public async Task WhatCannotBeMoved_IsCopied()
    {
        var result = await MoveAsync(new FileCarrier { Move = Refused, Delete = KeepsTheOld });

        Assert.Equal((0, 2, 0), (result.MovedCount, result.CopiedCount, result.FailedCount));
        Assert.Equal(Both, FilesIn(_new));
        Assert.Equal(Both, FilesIn(_old));
    }

    [Fact]
    public async Task IfTheFolderForTheCardsCannotBeMade_NothingMoves()
    {
        Put(_new, "media-cards", "a file in the way");

        var result = await MoveAsync(new FileCarrier());

        Assert.False(result.Success);
        Assert.Contains("Could not create target directory", result.ErrorMessage);
        Assert.Equal(Both, FilesIn(_old));
        Assert.Equal(new() { ["media-cards"] = "a file in the way" }, FilesIn(_new));
    }

    [Fact]
    public async Task WithoutCardBackups_NoFolderIsMadeForThem()
    {
        File.Delete(Path.Combine(_old, Card));

        var result = await MoveAsync(new FileCarrier());

        Assert.Equal((true, 1), (result.Success, result.MovedCount));
        Assert.Empty(Directory.GetDirectories(_new));
    }

    [Fact]
    public async Task IfTheOldOneCanBeDeletedAfterTheCopy_ItWasMoved()
    {
        var result = await MoveAsync(new FileCarrier { Move = Refused });

        Assert.Equal((2, 0, 0), (result.MovedCount, result.CopiedCount, result.FailedCount));
        Assert.Equal(Both, FilesIn(_new));
        Assert.Empty(FilesIn(_old));
    }

    [Fact]
    public async Task AMoveThatLeavesTheOldOneBehind_CountsAsCopied()
    {
        // As Windows does between two drives if the old file may not be deleted.
        var result = await MoveAsync(new FileCarrier { Move = (source, target) => File.Copy(source, target) });

        Assert.Equal((0, 2, 0), (result.MovedCount, result.CopiedCount, result.FailedCount));
        Assert.Equal(Both, FilesIn(_new));
    }

    [Fact]
    public async Task AMoveThatLeavesTheOldOneBehind_AndHalfANewOne_CountsAsFailed()
    {
        var result = await MoveAsync(new FileCarrier { Move = (_, target) => File.WriteAllText(target, "a da") });

        Assert.Equal([Name, Card], result.FailedFiles);
        Assert.Empty(FilesIn(_new));
        Assert.Equal(Both, FilesIn(_old));
    }

    [Theory]
    [InlineData(true)]  // breaks off with an error
    [InlineData(false)] // ends as if all were well
    public async Task ACopyThatIsNotWhole_NeverGetsTheBackupsName(bool withError)
    {
        var names = new List<string>();
        var result = await MoveAsync(new FileCarrier
        {
            Move = Refused,
            Copy = (_, target) =>
            {
                File.WriteAllText(target, "half");
                names.Add(target);
                if (withError) throw new IOException("made up");
            },
        });

        // The name it had while it was written is one that is never taken for a backup.
        Assert.Equal(2, names.Count);
        Assert.All(names, name => Assert.True(PartialBackup.Is(name), name));
        Assert.Equal([Name, Card], result.FailedFiles);
        Assert.Equal((0, 0), (result.MovedCount, result.CopiedCount));
        Assert.Empty(FilesIn(_new));
        Assert.Equal(Both, FilesIn(_old));
    }

    [Fact]
    public async Task AFileOfTheSameName_IsSafeWithTheSameContent_AndNamedWithAnother_AndNeverWrittenOver()
    {
        Put(_new, Name, "a database");
        Put(_new, Card, "another card");

        var result = await MoveAsync(new FileCarrier());

        Assert.Equal((0, 1), (result.MovedCount, result.CopiedCount));
        Assert.Equal([Card], result.FailedFiles);
        Assert.Equal(new() { [Name] = "a database", [Card] = "another card" }, FilesIn(_new));
        Assert.Equal(Both, FilesIn(_old));
    }
}
