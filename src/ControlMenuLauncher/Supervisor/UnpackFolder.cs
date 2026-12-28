using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ControlMenu.Common.Logging;
using Velopack.Locators;

namespace ControlMenu.Launcher.Supervisor;

/// <summary>The rights of the folder that an update is unpacked in. An interface, so that when they are
/// set can be tested without Windows' access lists.</summary>
public interface IUnpackFolderRights
{
    /// <summary>Whether the folder has exactly the rights of <see cref="UnpackFolder"/> already.</summary>
    bool AreRight(string folder);

    /// <summary>Gives it exactly these. Throws if that fails.</summary>
    void Set(string folder);
}

/// <summary>
/// Update.exe unpacks the new version in a folder beside the downloaded package and then moves it to
/// where the program is. What is moved keeps the rights it has. Where only administrators may write
/// into the program folder, the packages lie in the folder of the person who updates, and the program
/// would take that person's rights along: they could change it, and nobody else could start it.
///
/// So the folder gets the rights of a program folder first: administrators and the system may do
/// everything, everybody else may read and start, and nothing comes from the folder above. Update.exe
/// has administrator rights when it unpacks, so it can write there. A delta download would unpack there
/// without them: it fails, and Velopack downloads the full package instead.
/// </summary>
public static class UnpackFolder
{
    internal const string System = "S-1-5-18", Administrators = "S-1-5-32-544", Users = "S-1-5-32-545";

    // As in FileSystemRights. Windows adds Synchronize to every entry that allows something.
    internal const int Synchronize = 0x100000, FullControl = 0x1F01FF, ReadAndExecute = 0x0200A9;

    /// <summary>Call right before Update.exe is started. Throws if the rights cannot be set: then the
    /// update must not start.</summary>
    public static void Prepare(IVelopackLocator locator, IUnpackFolderRights rights)
    {
        var packages = locator.PackagesDir ?? throw new InvalidOperationException("Velopack names no folder for packages");
        var program = locator.RootAppDir ?? throw new InvalidOperationException("Velopack names no program folder");
        // In there it has the rights of the program folder by itself.
        if (IsIn(packages, program)) return;

        var folder = locator.AppTempDir ?? throw new InvalidOperationException($"There is no folder to unpack the update in, at {packages}");
        if (rights.AreRight(folder)) return;
        rights.Set(folder);
        LauncherLogger.Info($"update: {folder} has the rights of a program folder now");
    }

    private static bool IsIn(string path, string folder) =>
        Path.GetFullPath(path).StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Whether these entries are the three and no other.</summary>
    internal static bool AreRight(IReadOnlyCollection<AccessEntry> entries) =>
        entries.Count == 3
        && entries.All(entry => entry is { Allows: true, PassedOn: true, Inherited: false })
        && Has(entries, System, FullControl)
        && Has(entries, Administrators, FullControl)
        && Has(entries, Users, ReadAndExecute);

    private static bool Has(IEnumerable<AccessEntry> entries, string account, int rights) =>
        entries.Any(entry => entry.Account == account && (entry.Rights | Synchronize) == (rights | Synchronize));
}

/// <summary>The real ones. No administrator rights are needed: the folder is the person's own, or they
/// have full rights on it.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsUnpackFolderRights : IUnpackFolderRights
{
    public bool AreRight(string folder)
    {
        var security = new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Access);
        return security.AreAccessRulesProtected && UnpackFolder.AreRight(AccessEntry.In(security));
    }

    public void Set(string folder)
    {
        // A new list, so whatever was set before is gone, and what lies in the folder takes this one on.
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        Add(UnpackFolder.System, FileSystemRights.FullControl);
        Add(UnpackFolder.Administrators, FileSystemRights.FullControl);
        Add(UnpackFolder.Users, FileSystemRights.ReadAndExecute);
        new DirectoryInfo(folder).SetAccessControl(security);

        void Add(string account, FileSystemRights rights) => security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(account), rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
    }
}
