using System.Runtime.Versioning;
using ControlMenu.Launcher;
using Xunit;

namespace ControlMenu.Launcher.Tests;

/// <summary>When the launcher asks to take an older version's write access back, and that nothing about
/// it keeps the app from starting. The folder is a stand-in.</summary>
public sealed class OldWriteGrantTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "cm-grant-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _infos = [];
    private readonly List<string> _errors = [];

    public void Dispose()
    {
        if (Directory.Exists(_dataRoot)) Directory.Delete(_dataRoot, recursive: true);
        if (File.Exists(_dataRoot)) File.Delete(_dataRoot);
    }

    private sealed class Folder : IProgramFolder
    {
        public bool Granted { get; set; } = true;
        public Func<bool>? Look { get; set; }
        public Func<string?> Remove { get; set; } = () => null;
        public int Asked { get; private set; }

        /// <summary>What else the look finds: nothing, unless a test says so.</summary>
        public string? Inside { get; set; }
        public string[] Links { get; init; } = [];
        public string[] Unopened { get; init; } = [];
        public string[] Unread { get; init; } = [];
        /// <summary>Whether the last command went into the folder.</summary>
        public bool? WentInside { get; private set; }

        ProgramFolderLook IProgramFolder.Look() => new(Look?.Invoke() ?? Granted, Inside, Links, Unopened, Unread);

        public string? RemoveOldGrant(bool inside)
        {
            Asked++;
            WentInside = inside;
            return Remove();
        }
    }

    private OldWriteGrant Launcher(IProgramFolder folder, string version = "1.3.2") =>
        new(folder, _dataRoot, version, _infos.Add, _errors.Add);

    [Fact]
    public void NoEntry_NoQuestion_AndNothingIsWrittenDown()
    {
        var folder = new Folder { Granted = false };

        Launcher(folder).TakeBack();

        Assert.Equal(0, folder.Asked);
        Assert.False(Directory.Exists(_dataRoot));
        Assert.Empty(_infos);
        Assert.Empty(_errors);
    }

    [Fact]
    public void AnEntry_IsAskedForOnce_AndThatWasWrittenDownBefore()
    {
        var folder = new Folder();
        var launcher = Launcher(folder);
        var writtenDownBefore = false;
        folder.Remove = () =>
        {
            writtenDownBefore = File.Exists(launcher.AskedPath);
            folder.Granted = false;
            return null;
        };

        launcher.TakeBack();

        Assert.Equal(1, folder.Asked);
        Assert.True(folder.WentInside);
        Assert.True(writtenDownBefore, "asked before it was written down");
        Assert.Equal(Path.Combine(_dataRoot, "control", "write-access-asked-1.3.2"), launcher.AskedPath);
        Assert.Contains("the old write access is gone", _infos[^1]);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Refused_IsNotAskedAgain_UntilTheNextVersion()
    {
        var folder = new Folder { Remove = () => "the question from Windows was refused" };

        Launcher(folder).TakeBack();
        Assert.Contains("the question from Windows was refused", Assert.Single(_errors));

        Launcher(folder).TakeBack();
        Launcher(folder).TakeBack();
        Assert.Equal(1, folder.Asked);
        Assert.Equal(2, _infos.Count(line => line.Contains("does not ask again")));

        Launcher(folder, "1.3.3").TakeBack();
        Launcher(folder, "1.3.3").TakeBack();
        Assert.Equal(2, folder.Asked);
    }

    [Fact]
    public void ANoteThatCannotBeWritten_MeansNoQuestion()
    {
        File.WriteAllText(_dataRoot, "a file where the folder should be");
        var folder = new Folder();

        Launcher(folder).TakeBack();

        Assert.Equal(0, folder.Asked);
        Assert.Contains("cannot be written", Assert.Single(_errors));
    }

    [Fact]
    public void AListThatCannotBeRead_MeansNoQuestion()
    {
        var folder = new Folder { Look = () => throw new UnauthorizedAccessException("made up") };

        Launcher(folder).TakeBack();

        Assert.Equal(0, folder.Asked);
        Assert.False(Directory.Exists(_dataRoot));
        Assert.Contains("cannot be read", Assert.Single(_errors));
    }

    [Fact]
    public void ARemovalThatThrows_IsOnlyLogged()
    {
        Launcher(new Folder { Remove = () => throw new InvalidOperationException("made up") }).TakeBack();

        Assert.Contains("could not be taken back: made up", Assert.Single(_errors));
    }

    [Fact]
    public void ARemovalThatFails_IsOnlyLogged_AndNotCalledASuccess()
    {
        Launcher(new Folder { Remove = () => "icacls.exe ended with code 5" }).TakeBack();

        Assert.Contains("still there: icacls.exe ended with code 5", Assert.Single(_errors));
        Assert.DoesNotContain(_infos, line => line.Contains("is gone"));
    }

    [Fact]
    public void ASuccessThatLeftTheEntry_IsReported()
    {
        Launcher(new Folder()).TakeBack();

        Assert.Contains("Windows reported success, but the old write access is still there", Assert.Single(_errors));
        Assert.DoesNotContain(_infos, line => line.Contains("is gone"));
    }

    [Fact]
    public void AListThatCannotBeReadAgain_IsOnlyLogged()
    {
        var looks = 0;
        var folder = new Folder { Look = () => looks++ == 0 ? true : throw new UnauthorizedAccessException("made up") };

        Launcher(folder).TakeBack();

        Assert.Equal(1, folder.Asked);
        Assert.Contains("cannot be read again: made up", Assert.Single(_errors));
    }

    [Fact]
    public void AnEntryOnlyInside_IsTakenBackToo()
    {
        var folder = new Folder { Granted = false, Inside = "/program/current/a.exe" };
        folder.Remove = () => folder.Inside = null;

        Launcher(folder).TakeBack();

        Assert.Equal((1, true), (folder.Asked, folder.WentInside));
        Assert.Contains("the old write access is gone", _infos[^1]);
        Assert.Empty(_errors);
    }

    [Fact]
    public void AnEntryThatStaysInside_IsReported()
    {
        var folder = new Folder { Inside = "/program/current/a.exe" };
        folder.Remove = () => { folder.Granted = false; return null; };

        Launcher(folder).TakeBack();

        Assert.Contains("Windows reported success, but the old write access is still there", Assert.Single(_errors));
    }

    /// <summary>As administrator, a command that goes into every folder would follow a link.</summary>
    [Fact]
    public void WithALink_OnlyTheFolderItselfIsChanged_AndTheLogNamesTheLink()
    {
        var folder = new Folder { Inside = "/program/current/a.exe", Links = ["/program/current/elsewhere"] };
        folder.Remove = () => { folder.Granted = false; return null; };

        Launcher(folder).TakeBack();

        Assert.Equal((1, false), (folder.Asked, folder.WentInside));
        Assert.Contains(_infos, line => line.Contains("only the folder itself is changed") && line.Contains("/program/current/elsewhere"));
        Assert.Contains("gone from the folder itself; it is still on /program/current/a.exe", _infos[^1]);
        Assert.Empty(_errors);
    }

    /// <summary>There could be a link in it.</summary>
    [Fact]
    public void WithAFolderThatCannotBeOpened_OnlyTheFolderItselfIsChanged()
    {
        var folder = new Folder { Unopened = ["/program/closed"] };
        folder.Remove = () => { folder.Granted = false; return null; };

        Launcher(folder).TakeBack();

        Assert.Equal((1, false), (folder.Asked, folder.WentInside));
        Assert.Contains("not looked at, because it cannot be opened: /program/closed", Assert.Single(_errors));
        Assert.Contains("the old write access is gone", _infos[^1]);
    }

    [Fact]
    public void WithALink_AndAnEntryOnlyInside_ThereIsNoQuestion()
    {
        var folder = new Folder { Granted = false, Inside = "/program/current/a.exe", Links = ["/program/current/elsewhere"] };

        Launcher(folder).TakeBack();

        Assert.Equal(0, folder.Asked);
        Assert.False(Directory.Exists(_dataRoot));
        var said = Assert.Single(_errors);
        Assert.Contains("/program/current/a.exe", said);
        Assert.Contains("/program/current/elsewhere", said);
    }

    [Fact]
    public void AListInsideThatCannotBeRead_IsLogged_AndTheRestIsTakenBack()
    {
        var folder = new Folder { Unread = ["/program/a", "/program/b", "/program/c", "/program/d", "/program/e", "/program/f", "/program/g"] };
        folder.Remove = () => { folder.Granted = false; return null; };

        Launcher(folder).TakeBack();

        Assert.Equal((1, true), (folder.Asked, folder.WentInside));
        var said = Assert.Single(_errors);
        Assert.Contains("the access list cannot be read: /program/a", said);
        Assert.EndsWith("/program/e and 2 more", said);
    }

    /// <summary>The numbers are FileSystemRights as Windows has them in a list.</summary>
    [Theory]
    [InlineData("may change", "S-1-5-11", true, 0x1301BF, false, true)]
    [InlineData("may write data", "S-1-5-11", true, 0x100002, false, true)]
    [InlineData("may delete", "S-1-5-11", true, 0x110000, false, true)]
    [InlineData("may change the rights", "S-1-5-11", true, 0x140000, false, true)]
    [InlineData("GENERIC_WRITE as it is", "S-1-5-11", true, 0x40000000, false, true)]
    [InlineData("GENERIC_ALL as it is", "S-1-5-11", true, 0x10000000, false, true)]
    [InlineData("may only read and start", "S-1-5-11", true, 0x1200A9, false, false)]
    [InlineData("denies", "S-1-5-11", false, 0x10, false, false)]
    [InlineData("another account's", "S-1-5-32-545", true, 0x1301BF, false, false)]
    [InlineData("inherited", "S-1-5-11", true, 0x1301BF, true, false)]
    [SupportedOSPlatform("windows")]
    public void OnlyWhatOlderVersionsMade_IsOurs(string which, string account, bool allows, int rights, bool inherited, bool ours)
    {
        Assert.True(ours == WindowsProgramFolder.IsOldGrant(new AccessEntry(account, allows, rights, PassedOn: true, inherited)), which);
    }

    /// <summary>What Windows makes of this command: WindowsProgramFolderTests.Windows.cs.</summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public void TheCommand_TakesOnlyWhatWasGrantedToEveryAccount_InTheWholeFolder()
    {
        // A separator at the end would escape the quotation mark behind it.
        var arguments = WindowsProgramFolder.RemoveArguments(_dataRoot + Path.DirectorySeparatorChar);

        Assert.Equal([_dataRoot, "/remove:g", "*S-1-5-11", "/T", "/C", "/Q"], arguments);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void TheCommandForTheFolderItself_DoesNotGoInside()
    {
        Assert.Equal([_dataRoot, "/remove:g", "*S-1-5-11", "/C", "/Q"], WindowsProgramFolder.RemoveArguments(_dataRoot, inside: false));
    }

    [Fact]
    public void TheLauncher_LooksAfterTheSingleInstanceGuard_AndBeforeVelopack()
    {
        // Read from the source: the launcher's Main cannot be run here.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = string.Join('\n', File.ReadAllLines(Path.Combine(dir.FullName, "src", "ControlMenuLauncher", "Program.cs"))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        int[] places =
        [
            code.IndexOf("VelopackHookDispatcher.HandleVelopackHook(", StringComparison.Ordinal),
            code.IndexOf("SingleInstance.Acquire(", StringComparison.Ordinal),
            code.IndexOf("new OldWriteGrant(", StringComparison.Ordinal),
            code.IndexOf("Velopack.VelopackApp.Build()", StringComparison.Ordinal),
        ];
        Assert.DoesNotContain(-1, places);
        Assert.Equal(places.Order(), places);
        Assert.Contains(".TakeBack();", code);
    }
}
