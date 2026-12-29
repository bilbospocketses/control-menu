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
    private string? _link;

    public BackupFolderMoveTests()
    {
        _old = Path.Combine(_root, "old");
        _new = Path.Combine(_root, "new");
        Put(_old, Name, "a database");
        Put(_old, Card, "a card");
    }

    public void Dispose()
    {
        if (Directory.Exists(_link)) Directory.Delete(_link); // the link, not what it leads to
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>One per test: it is deleted by itself at the end.</summary>
    private void MakeLink(string link, string target)
    {
        _link = link;
        TestFolders.MakeLink(link, target);
    }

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
        Assert.Equal([$"The copy of {Name} is not equal to it", $"The copy of {Path.GetFileName(Card)} is not equal to it"],
            result.Failures.Select(f => f.Cause));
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

    /// <summary>Two files, each with a cause of its own.</summary>
    [Fact]
    public async Task WhatStayedBehind_HasItsCause()
    {
        Put(_new, Card, "another card");

        var result = await MoveAsync(new FileCarrier
        {
            Move = Refused,
            Copy = (_, _) => throw new UnauthorizedAccessException("may not be read"),
        });

        Assert.Equal([new(Name, "may not be read"), new(Card, "another file has this name there")], result.Failures);
    }

    [Fact]
    public async Task ACopyThatFails_IsTheCause_NotTheMoveBeforeIt()
    {
        var result = await MoveAsync(new FileCarrier { Move = Refused, Copy = (_, _) => throw new IOException("the disk is full") });

        Assert.Equal([new(Name, "the disk is full"), new(Card, "the disk is full")], result.Failures);
    }

    private static string Refusal(string folder, string old) =>
        $"{folder} is the same folder as {old} under another name, so nothing was moved.";

    [Fact]
    public async Task MovingToTheSameFolderUnderAnotherName_IsRefused()
    {
        MakeLink(_new, _old);

        var result = await MoveAsync(new FileCarrier());

        Assert.Equal((false, Refusal(_new, _old)), (result.Success, result.ErrorMessage));
        Assert.Equal(Both, FilesIn(_old)); // all that is there, so no probe stayed behind either
    }

    [Fact]
    public async Task TheCardsFolderUnderAnotherName_IsRefusedToo_BeforeAnythingMoves()
    {
        Directory.CreateDirectory(_new);
        var (oldCards, newCards) = (Path.Combine(_old, "media-cards"), Path.Combine(_new, "media-cards"));
        MakeLink(newCards, oldCards);

        var result = await MoveAsync(new FileCarrier());

        Assert.Equal((false, Refusal(newCards, oldCards)), (result.Success, result.ErrorMessage));
        Assert.Equal(Both, FilesIn(_old));
        Assert.Empty(Directory.GetFiles(_new));
    }

    [Fact]
    public async Task TheLogsFolderUnderAnotherName_IsRefusedToo()
    {
        Put(_old, "db-update_20260101_000000.log", "a log");
        var before = FilesIn(_old);
        MakeLink(_new, _old);

        var result = await new JellyfinDirectoryResolver(Mock.Of<IConfigurationService>(), new TestPathResolver(_root))
            .MigrateFilesAsync(_old, _new, "*.log");

        Assert.Equal((false, Refusal(_new, _old)), (result.Success, result.ErrorMessage));
        Assert.Equal(before, FilesIn(_old));
    }

    [Theory]
    [InlineData("")]
    [InlineData("media-cards")]
    public async Task AFolderThatCannotBeWrittenTo_IsRefused_BeforeAnythingMoves(string which)
    {
        var closed = Path.Combine(_new, which).TrimEnd(Path.DirectorySeparatorChar);
        Directory.CreateDirectory(Path.Combine(_new, "media-cards"));
        TestFolders.WriteProtect(closed, true);
        try
        {
            var result = await MoveAsync(new FileCarrier());

            Assert.False(result.Success);
            Assert.StartsWith($"Nothing can be written into {closed}:", result.ErrorMessage);
        }
        finally
        {
            TestFolders.WriteProtect(closed, false);
        }
        Assert.Equal(Both, FilesIn(_old));
        Assert.Empty(FilesIn(_new));
    }

    [Fact]
    public async Task WithNothingToMove_TheSameFolderIsFine()
    {
        File.Delete(Path.Combine(_old, Name));
        File.Delete(Path.Combine(_old, Card));
        MakeLink(_new, _old);

        var result = await MoveAsync(new FileCarrier());

        Assert.Equal((true, 0, 0, 0), (result.Success, result.MovedCount, result.CopiedCount, result.FailedCount));
    }
}
