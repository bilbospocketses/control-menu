using ControlMenu.Launcher;
using Xunit;

namespace ControlMenu.Launcher.Tests;

/// <summary>
/// The walk through the program folder, with real folders and a real link. Which file has the old
/// entry is made up: its name begins with "granted".
/// </summary>
public sealed class ProgramFolderLookTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-look-" + Guid.NewGuid().ToString("N"));
    private readonly string _program;
    private readonly string _outside;
    private readonly List<string> _read = [];
    private string? _link;

    public ProgramFolderLookTests()
    {
        _program = Directory.CreateDirectory(Path.Combine(_root, "program")).FullName;
        _outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
    }

    public void Dispose()
    {
        if (Directory.Exists(_link)) Directory.Delete(_link); // the link, not what it leads to: the call below fails on a junction
        Directory.Delete(_root, recursive: true);
    }

    private string Put(params string[] path)
    {
        var file = Path.Combine([_program, .. path]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "a stand-in");
        return file;
    }

    private bool Granted(FileSystemInfo entry)
    {
        _read.Add(entry.FullName);
        return entry.Name.StartsWith("granted", StringComparison.Ordinal);
    }

    private ProgramFolderLook Look() => ProgramFolderLook.At(_program, Granted);

    [Fact]
    public void AnEntryDeepInside_IsFound_AndEverythingIsRead()
    {
        var clean = Put("current", "a.dll");
        var hidden = Put("current", ".hidden");
        var granted = Put("current", "seed", "tools", "granted.exe");

        var look = Look();

        Assert.Equal((false, granted, true), (look.OnFolder, look.Inside, look.HasOldGrant));
        Assert.True(look.NothingLeadsOut);
        Assert.Empty(look.Unread);
        Assert.Equal(
            new[] { _program, Path.Combine(_program, "current"), clean, hidden, Path.Combine(_program, "current", "seed"),
                Path.Combine(_program, "current", "seed", "tools"), granted }.Order(StringComparer.Ordinal),
            _read.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void WithoutAnEntry_ThereIsNothingToTakeBack()
    {
        Put("current", "a.dll");

        Assert.False(Look().HasOldGrant);
    }

    [Fact]
    public void ALink_IsNamed_AndNeitherReadNorFollowed()
    {
        File.WriteAllText(Path.Combine(_outside, "granted.txt"), "somebody's");
        Put("current", "a.dll");
        var link = _link = Path.Combine(_program, "current", "elsewhere");
        TestLinks.Make(link, _outside);

        var look = Look();

        Assert.Equal([link], look.Links);
        Assert.False(look.NothingLeadsOut);
        Assert.False(look.HasOldGrant, $"found on {look.Inside}");
        Assert.DoesNotContain(_read, path => path.StartsWith(link, StringComparison.Ordinal) || path.StartsWith(_outside, StringComparison.Ordinal));
    }

    [Fact]
    public void AFolderThatCannotBeOpened_IsNamed_AndTheRestIsStillLookedAt()
    {
        Put("closed", "a.dll");
        var granted = Put("open", "granted.exe");
        var closed = Path.Combine(_program, "closed");

        var look = ProgramFolderLook.At(_program, Granted,
            folder => folder.FullName == closed ? throw new UnauthorizedAccessException("made up") : folder.EnumerateFileSystemInfos());

        Assert.Equal([closed], look.Unopened);
        Assert.False(look.NothingLeadsOut);
        Assert.Equal(granted, look.Inside);
    }

    [Fact]
    public void AListThatCannotBeRead_IsNamed_AndTheRestIsStillLookedAt()
    {
        var unreadable = Path.GetDirectoryName(Put("unreadable", "granted.exe"))!;

        var look = ProgramFolderLook.At(_program,
            entry => entry.FullName == unreadable ? throw new UnauthorizedAccessException("made up") : Granted(entry));

        Assert.Equal([unreadable], look.Unread);
        Assert.True(look.NothingLeadsOut);
        Assert.Equal(Path.Combine(unreadable, "granted.exe"), look.Inside);
    }

    [Fact]
    public void TheListOfTheFolderItself_MustBeReadable()
    {
        Assert.Throws<UnauthorizedAccessException>(() =>
            ProgramFolderLook.At(_program, _ => throw new UnauthorizedAccessException("made up")));
    }
}
