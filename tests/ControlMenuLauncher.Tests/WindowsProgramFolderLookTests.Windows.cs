using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ControlMenu.Launcher;
using Xunit;

namespace ControlMenu.Launcher.Tests;

/// <summary>The real access lists of what lies in the program folder, a real junction and the real
/// icacls.exe, on folders of the test's own and without administrator rights.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsProgramFolderLookTests : IDisposable
{
    private static readonly SecurityIdentifier EveryAccount = new("S-1-5-11");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm program look " + Guid.NewGuid().ToString("N"));
    private readonly string _program;
    private readonly string _outside;

    public WindowsProgramFolderLookTests()
    {
        _program = Directory.CreateDirectory(Path.Combine(_root, "ControlMenu")).FullName;
        _outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
    }

    public void Dispose()
    {
        var link = Path.Combine(_program, "elsewhere");
        if (Directory.Exists(link)) Directory.Delete(link); // the junction, not what it leads to
        Directory.Delete(_root, recursive: true);
    }

    private static void Grant(string folder)
    {
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(EveryAccount, FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    [Fact]
    public void AnEntryOnlyOnAFileInside_IsFound()
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_program, "current")).FullName, "ControlMenu.exe.txt");
        File.WriteAllText(file, "a stand-in");
        Assert.False(new WindowsProgramFolder(_program).Look().HasOldGrant);
        var info = new FileInfo(file);
        var security = info.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(EveryAccount, FileSystemRights.Modify, AccessControlType.Allow));
        info.SetAccessControl(security);

        var look = new WindowsProgramFolder(_program).Look();

        Assert.Equal((false, file), (look.OnFolder, look.Inside));
        Assert.True(look.NothingLeadsOut);
    }

    [Fact]
    public void WithAJunction_TheRealCommandForTheFolderItself_LeavesAloneWhatItLeadsTo()
    {
        Grant(_program);
        Grant(_outside);
        var link = Path.Combine(_program, "elsewhere");
        TestLinks.Make(link, _outside);
        var look = new WindowsProgramFolder(_program).Look();
        Assert.Equal([link], look.Links);

        var start = new ProcessStartInfo(WindowsProgramFolder.Icacls) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in WindowsProgramFolder.RemoveArguments(_program, look.NothingLeadsOut)) start.ArgumentList.Add(argument);
        using var icacls = Process.Start(start)!;
        icacls.WaitForExit();

        Assert.Equal(0, icacls.ExitCode);
        Assert.False(new WindowsProgramFolder(_program).HasOldGrant());
        Assert.True(new WindowsProgramFolder(_outside).HasOldGrant());
    }
}
