using System.Runtime.Versioning;
using System.Security.AccessControl;
using ControlMenu.Launcher.Supervisor;
using Xunit;

namespace ControlMenu.Launcher.Tests.Supervisor;

/// <summary>
/// The real access list, on a folder of the test's own and without administrator rights. That a folder
/// unpacked in it keeps the rights when it is moved is for the guest: only an administrator may write
/// in it.
/// </summary>
public sealed partial class UnpackFolderTests
{
    [Fact]
    [SupportedOSPlatform("windows")]
    public void AFolderOfMineWithLeftovers_GetsExactlyTheThree_AndSoDoesWhatIsInIt()
    {
        var folder = Path.Combine(Path.GetTempPath(), "cm-unpack-" + Guid.NewGuid().ToString("N"));
        var leftover = Path.Combine(folder, "tmp_left", "ControlMenu.exe.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        File.WriteAllText(leftover, "from an update that broke off");
        try
        {
            var rights = new WindowsUnpackFolderRights();
            Assert.False(rights.AreRight(folder));

            rights.Set(folder);

            Assert.True(rights.AreRight(folder));
            var entries = AccessEntry.In(new FileInfo(leftover).GetAccessControl(AccessControlSections.Access));
            Assert.Equal(new[] { System, Administrators, Users }.Order(), entries.Select(entry => entry.Account).Order());
            Assert.All(entries, entry => Assert.True(entry is { Allows: true, Inherited: true }));
        }
        finally
        {
            // It is still mine, so I may open it again.
            var open = new DirectorySecurity();
            open.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            new DirectoryInfo(folder).SetAccessControl(open);
            Directory.Delete(folder, recursive: true);
        }
    }
}
