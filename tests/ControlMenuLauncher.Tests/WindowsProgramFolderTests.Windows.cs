using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ControlMenu.Launcher;
using Xunit;

namespace ControlMenu.Launcher.Tests;

/// <summary>
/// The real access list and the real icacls.exe, on a folder of the test's own and without administrator
/// rights: whoever made a folder may change its list. Windows only.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsProgramFolderTests : IDisposable
{
    private static readonly SecurityIdentifier EveryAccount = new("S-1-5-11");
    private static readonly SecurityIdentifier Users = new("S-1-5-32-545");

    // A space, as in "Program Files".
    private readonly string _parent = Path.Combine(Path.GetTempPath(), "cm program folder " + Guid.NewGuid().ToString("N"));
    private readonly string _folder;

    public WindowsProgramFolderTests()
    {
        _folder = Path.Combine(_parent, "ControlMenu");
        Directory.CreateDirectory(_folder);
    }

    public void Dispose() => Directory.Delete(_parent, recursive: true);

    private static void Grant(string folder, SecurityIdentifier account, FileSystemRights rights,
        AccessControlType type = AccessControlType.Allow)
    {
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(account, rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, type));
        info.SetAccessControl(security);
    }

    private static void GrantOnFile(string file, SecurityIdentifier account)
    {
        var info = new FileInfo(file);
        var security = info.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.Modify, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    /// <summary>The accounts with an entry set on the file or folder itself.</summary>
    private static string[] SetDirectlyOn(FileSystemSecurity security) =>
        security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().Select(rule => rule.IdentityReference.Value).ToArray();

    private bool Found() => new WindowsProgramFolder(_folder).HasOldGrant();

    [Theory]
    [InlineData(FileSystemRights.Modify)]
    [InlineData(FileSystemRights.WriteData)]
    [InlineData(FileSystemRights.Delete)]
    [InlineData(FileSystemRights.ChangePermissions)]
    public void AWriteEntryOnTheFolderItself_IsFound(FileSystemRights rights)
    {
        Assert.False(Found());

        Grant(_folder, EveryAccount, rights);

        Assert.True(Found());
    }

    [Fact]
    public void AnInheritedEntry_IsNotOurs()
    {
        Grant(_parent, EveryAccount, FileSystemRights.Modify);

        // It has arrived, so the row is about "inherited" and not about "none".
        Assert.Contains(EveryAccount.Value, new DirectoryInfo(_folder).GetAccessControl(AccessControlSections.Access)
            .GetAccessRules(includeExplicit: false, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().Select(rule => rule.IdentityReference.Value));
        Assert.False(Found());
    }

    [Fact]
    public void AReadOnlyEntry_IsNotOurs()
    {
        Grant(_folder, EveryAccount, FileSystemRights.ReadAndExecute);

        Assert.False(Found());
    }

    [Fact]
    public void AnEntryThatDenies_IsNotOurs()
    {
        Grant(_folder, EveryAccount, FileSystemRights.WriteExtendedAttributes, AccessControlType.Deny);

        Assert.False(Found());
    }

    [Fact]
    public void AnotherAccountsEntry_IsNotOurs()
    {
        Grant(_folder, Users, FileSystemRights.Modify);

        Assert.False(Found());
    }

    [Fact]
    public void TheRealCommand_TakesOurEntryFromTheFolderAndAFileInIt_AndLeavesAnotherAccounts()
    {
        var file = Path.Combine(_folder, "ControlMenu.exe.txt");
        File.WriteAllText(file, "a stand-in");
        foreach (var account in new[] { EveryAccount, Users })
        {
            Grant(_folder, account, FileSystemRights.Modify);
            GrantOnFile(file, account);
        }

        var start = new ProcessStartInfo(WindowsProgramFolder.Icacls) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in WindowsProgramFolder.RemoveArguments(_folder)) start.ArgumentList.Add(argument);
        using var icacls = Process.Start(start)!;
        icacls.WaitForExit();

        Assert.Equal(0, icacls.ExitCode);
        Assert.False(Found());
        Assert.Equal([Users.Value], SetDirectlyOn(new DirectoryInfo(_folder).GetAccessControl(AccessControlSections.Access)));
        Assert.Equal([Users.Value], SetDirectlyOn(new FileInfo(file).GetAccessControl(AccessControlSections.Access)));
    }
}
