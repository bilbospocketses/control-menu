using ControlMenu.Common.Files;

namespace ControlMenu.Tests.Services;

/// <summary>Every file ends up new, or every file stays as it was. Never a mixture, never none.</summary>
public class ToolFileExchangeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-exchange-" + Guid.NewGuid().ToString("N"));
    private readonly string _tool;
    private readonly string _source;

    public ToolFileExchangeTests()
    {
        _tool = Directory.CreateDirectory(Path.Combine(_root, "tool")).FullName;
        _source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_root, recursive: true);
    }

    private string Tool(string name) => Path.Combine(_tool, name);

    private string New(string name)
    {
        var path = Path.Combine(_source, name);
        File.WriteAllText(path, "new " + name);
        return path;
    }

    private void Old(params string[] names)
    {
        foreach (var name in names) File.WriteAllText(Tool(name), "old " + name);
    }

    private void AssertFolderHolds(params string[] contents) =>
        Assert.Equal(contents.Order(), Directory.GetFileSystemEntries(_tool).Where(File.Exists).Select(File.ReadAllText).Order());

    [Fact]
    public void Replace_PutsAllFilesInPlace_AndLeavesNothingElseBehind()
    {
        Old("a.exe", "keep.txt");

        ToolFileExchange.Replace(_tool, [New("a.exe"), New("b.dll")], _ => true);

        Assert.Equal("new a.exe", File.ReadAllText(Tool("a.exe")));
        AssertFolderHolds("new a.exe", "new b.dll", "old keep.txt");
    }

    [Fact]
    public void Replace_ChecksEveryCopy_BeforeItTouchesAnOldFile()
    {
        Old("a.exe", "b.dll");
        var seen = new List<string>();

        ToolFileExchange.Replace(_tool, [New("a.exe"), New("b.dll")], copy =>
        {
            Assert.Equal("old a.exe", File.ReadAllText(Tool("a.exe")));
            Assert.Equal("old b.dll", File.ReadAllText(Tool("b.dll")));
            seen.Add(File.ReadAllText(copy));
            return true;
        });

        Assert.Equal(["new a.exe", "new b.dll"], seen);
    }

    [Fact]
    public void Replace_KeepsTheOldFiles_WhenACopyIsNotRight()
    {
        Old("a.exe", "b.dll");

        Assert.Throws<IOException>(() => ToolFileExchange.Replace(
            _tool, [New("a.exe"), New("b.dll")], copy => !File.ReadAllText(copy).EndsWith("b.dll")));

        AssertFolderHolds("old a.exe", "old b.dll");
    }

    [Fact]
    public void Replace_KeepsTheOldFiles_WhenACopyBreaksOff()
    {
        Old("a.exe", "b.dll");
        var missing = Path.Combine(_source, "b.dll");

        Assert.ThrowsAny<IOException>(() => ToolFileExchange.Replace(_tool, [New("a.exe"), missing], _ => true));

        AssertFolderHolds("old a.exe", "old b.dll");
    }

    [Fact]
    public void Replace_PutsTheOldFilesBack_WhenALaterOneCannotBeExchanged()
    {
        Old("a.exe");
        // A folder with the name of the third file: a.exe is exchanged and new.dll added by then.
        Directory.CreateDirectory(Tool("b.dll"));

        Assert.ThrowsAny<Exception>(() => ToolFileExchange.Replace(
            _tool, [New("a.exe"), New("new.dll"), New("b.dll")], _ => true));

        AssertFolderHolds("old a.exe");
    }

    [Fact]
    public void Replace_PutsAllFiveBack_WhenTheThirdCannotBeExchanged()
    {
        string[] names = ["a.exe", "b.dll", "c.dll", "d.dll", "e.txt"];
        Old(names);

        Assert.ThrowsAny<IOException>(() => ToolFileExchange.Replace(_tool, names.Select(New).ToList(), copy =>
        {
            // The check of the last copy is the moment before the first exchange. Without its copy the
            // third one fails.
            if (copy.Contains("e.txt")) File.Delete(copy.Replace("e.txt", "c.dll"));
            return true;
        }));

        AssertFolderHolds(names.Select(n => "old " + n).ToArray());
    }

    [Fact]
    public void Replace_NamesTheFileThatCannotBePutBack_AndPutsTheOthersBack()
    {
        string[] names = ["a.exe", "b.dll", "c.dll"];
        Old(names);
        Directory.CreateDirectory(Tool("d.dll")); // no file can get this name

        var ex = Assert.Throws<IOException>(() => ToolFileExchange.Replace(_tool,
            [.. names.Append("d.dll").Select(n => (New(n), n))], isRight: null,
            (source, copy) => File.Copy(source, copy, overwrite: true),
            (old, target) =>
            {
                if (target == Tool("b.dll")) throw new UnauthorizedAccessException("held by a scanner");
                File.Move(old, target, overwrite: true);
            }));

        Assert.Contains("could not be put back: b.dll.", ex.Message);
        Assert.NotNull(ex.InnerException);
        Assert.Contains(ex.InnerException.Message, ex.Message); // why the exchange failed at all
        Assert.Equal(["old a.exe", "new b.dll", "old c.dll"], names.Select(n => File.ReadAllText(Tool(n))));
    }

    [Fact]
    public void Replace_KeepsTheOldFiles_WhenACopyArrivesWithOtherBytes()
    {
        Old("a.exe", "b.dll");

        Assert.Throws<IOException>(() => ToolFileExchange.Replace(_tool, [(New("a.exe"), "a.exe"), (New("b.dll"), "b.dll")], isRight: null,
            (source, copy) => File.WriteAllText(copy, source.EndsWith("b.dll") ? "new b.dl?" : File.ReadAllText(source))));

        AssertFolderHolds("old a.exe", "old b.dll");
    }

    [Fact]
    public void Replace_LetsASecondOneWait_UntilTheFirstIsDone()
    {
        Old("a.exe", "b.dll");
        List<(string, string)> first = [(New("first-a"), "a.exe"), (New("first-b"), "b.dll")];
        List<(string, string)> second = [(New("second-a"), "a.exe"), (New("second-b"), "b.dll")];
        var secondIsInside = false;
        Exception? problem = null;
        var other = new Thread(() => problem = Record.Exception(() => ToolFileExchange.Replace(_tool, second, _ =>
        {
            Volatile.Write(ref secondIsInside, true);
            return true;
        })));

        var overlap = false;
        var problemOfTheFirst = Record.Exception(() => ToolFileExchange.Replace(_tool, first, _ =>
        {
            // The second one begins while the first is here, and the first goes on only when the second is
            // either inside too, or waits. No time decides.
            if (other.ThreadState.HasFlag(ThreadState.Unstarted)) other.Start();
            SpinWait.SpinUntil(() => Volatile.Read(ref secondIsInside) || !other.IsAlive || other.ThreadState.HasFlag(ThreadState.WaitSleepJoin));
            overlap |= Volatile.Read(ref secondIsInside);
            return true;
        }));
        other.Join();

        Assert.False(overlap, "two exchanges at once");
        Assert.Null(problemOfTheFirst);
        Assert.Null(problem);
        AssertFolderHolds("new second-a", "new second-b");
    }

    [Fact]
    public void Replace_LeavesFilesAlone_ThatEndInOldOrNew()
    {
        Old("a.exe", "a.exe.old", "a.exe.new", "a.exe.bak");

        ToolFileExchange.Replace(_tool, [New("a.exe")], _ => true);

        AssertFolderHolds("new a.exe", "old a.exe.old", "old a.exe.new", "old a.exe.bak");
    }

    [Fact]
    public void Replace_GivesAFileTheNameItIsTold()
    {
        Old("policy.xml");

        ToolFileExchange.Replace(_tool, [(New("ours.xml"), "policy.xml")]);

        Assert.Equal("new ours.xml", File.ReadAllText(Tool("policy.xml")));
        AssertFolderHolds("new ours.xml");
    }

    [Fact]
    public void Replace_KeepsTheOldFile_WhenItCannotBeWritten()
    {
        Old("a.exe");
        // On Windows a file that is in use; elsewhere that does not stop anybody, so the folder is closed.
        FileStream? inUse = null;
        if (OperatingSystem.IsWindows())
            inUse = new FileStream(Tool("a.exe"), FileMode.Open, FileAccess.Read, FileShare.None);
        else
            File.SetUnixFileMode(_tool, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        Exception? ex;
        using (inUse)
            ex = Record.Exception(() => ToolFileExchange.Replace(_tool, [New("a.exe")], _ => true));

        Assert.True(ex is IOException or UnauthorizedAccessException, $"got {ex}");
        AssertFolderHolds("old a.exe");
    }

    [Fact]
    public void Replace_IsNotDisturbed_ByWhatAnInterruptedOneLeft()
    {
        Old("a.exe");
        File.WriteAllText(Tool("a.exe.cm-new"), "half");
        File.WriteAllText(Tool("a.exe.cm-old"), "very old");

        Assert.Throws<IOException>(() => ToolFileExchange.Replace(_tool, [New("a.exe")], _ => false));
        AssertFolderHolds("old a.exe");

        ToolFileExchange.Replace(_tool, [New("a.exe")], _ => true);
        AssertFolderHolds("new a.exe");
    }
}
