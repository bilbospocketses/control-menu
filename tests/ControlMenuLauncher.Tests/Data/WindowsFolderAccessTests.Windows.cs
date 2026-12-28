using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ControlMenu.Common.Access;
using ControlMenu.Common.Paths;
using ControlMenu.Launcher.Data;
using Xunit;

namespace ControlMenu.Launcher.Tests.Data;

/// <summary>
/// The real lists, on folders of the test's own. Windows only. What a second account can and cannot do
/// is for the guest: a test cannot sign in as somebody else.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsFolderAccessTests : IDisposable
{
    private static readonly SecurityIdentifier Users = new("S-1-5-32-545");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-data-" + Guid.NewGuid().ToString("N"));
    private readonly VelopackDataPathResolver _paths;
    private readonly List<string> _infos = [];
    private readonly List<string> _errors = [];

    public WindowsFolderAccessTests()
    {
        _paths = new VelopackDataPathResolver(Path.Combine(_root, "program"), _root);
        // As in C:\ProgramData: every account may read what is made in here.
        Directory.CreateDirectory(_root);
        Grant(_root, Users, FileSystemRights.ReadAndExecute);
        // A folder made by an administrator's start would be the administrators', and stay as it is.
        Directory.CreateDirectory(_paths.GetConfigDir());
        var security = new DirectorySecurity();
        security.SetOwner(Me);
        new DirectoryInfo(_paths.GetConfigDir()).SetAccessControl(security);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static SecurityIdentifier Me
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User!;
        }
    }

    private static string[] Three => [Me.Value, "S-1-5-18", "S-1-5-32-544"];

    private static void Grant(string folder, SecurityIdentifier account, FileSystemRights rights)
    {
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(account, rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    private static string[] Accounts(FileSystemSecurity security) =>
        security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().Select(rule => rule.IdentityReference.Value).Distinct().Order().ToArray();

    private static string[] AccountsOf(string path) => Accounts(Directory.Exists(path)
        ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
        : new FileInfo(path).GetAccessControl(AccessControlSections.Access));

    private bool Prepare() => new DataFolders(_paths, new WindowsFolderAccess(), _infos.Add, _errors.Add)
        .Prepare(text => Assert.Fail(text));

    [Fact]
    public void AfterTheCure_TheFolderAndAFileInIt_HaveTheThree_AndICanStillUseIt()
    {
        var file = Path.Combine(_paths.GetConfigDir(), "go2rtc.yaml");
        File.WriteAllText(file, "before");
        Assert.Contains(Users.Value, AccountsOf(file));

        Assert.True(Prepare());

        Assert.Empty(_errors);
        Assert.Equal(Three.Order(), AccountsOf(_paths.GetConfigDir()));
        Assert.Equal(Three.Order(), AccountsOf(file));
        Assert.Equal("before", File.ReadAllText(file));
        File.WriteAllText(file, "after");
        File.WriteAllText(Path.Combine(_paths.GetConfigDir(), "new.txt"), "new");
    }

    [Fact]
    public void AnEntrySetOnTheFolderItself_Stays()
    {
        var file = Path.Combine(_paths.GetConfigDir(), "go2rtc.yaml");
        File.WriteAllText(file, "before");
        var guests = new SecurityIdentifier("S-1-5-32-546");
        Grant(_paths.GetConfigDir(), guests, FileSystemRights.Read);

        Assert.True(Prepare());

        Assert.Equal(Three.Append(guests.Value).Order(), AccountsOf(_paths.GetConfigDir()));
        Assert.Equal(Three.Append(guests.Value).Order(), AccountsOf(file));
    }

    [Fact]
    public void AMissingFolder_IsMine_WithTheThreeFromTheStart()
    {
        Assert.True(Prepare());

        Assert.Equal(Three.Order(), AccountsOf(_paths.GetKeysDir()));
        Assert.Equal(new FolderRights(FileOwner.Me, HasThree: true, Inherits: false), new WindowsFolderAccess().Read(_paths.GetKeysDir()));
        File.WriteAllText(Path.Combine(_paths.GetKeysDir(), "key.xml"), "mine");
    }

    [Fact]
    public void TheDataRoot_KeepsItsRights()
    {
        var before = AccountsOf(_paths.GetDataRoot());

        Prepare();

        Assert.Equal(before, AccountsOf(_paths.GetDataRoot()));
        Assert.Contains(Users.Value, before);
    }

    [Fact]
    public void TheSecondStart_ChangesAndLogsNothing()
    {
        Prepare();
        _infos.Clear();

        Assert.True(Prepare());

        Assert.Empty(_infos);
        Assert.Empty(_errors);
    }

    [Fact]
    public void RestoreInherited_LetsTheRightsAboveInAgain()
    {
        Prepare();

        new WindowsFolderAccess().RestoreInherited(_paths.GetConfigDir());

        Assert.Contains(Users.Value, AccountsOf(_paths.GetConfigDir()));
    }
}
