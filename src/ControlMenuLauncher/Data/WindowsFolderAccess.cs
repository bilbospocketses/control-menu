using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ControlMenu.Common.Access;

namespace ControlMenu.Launcher.Data;

/// <summary>The real steps. None of them needs administrator rights: whoever owns a folder may change
/// its access list.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsFolderAccess : WindowsFileOwners, IFolderAccess
{
    private const InheritanceFlags ToAllInside = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    private IEnumerable<SecurityIdentifier> Three => new[] { Me, System, Administrators }.Distinct();

    public bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public bool Exists(string path) => Path.Exists(path);

    public void CreateForMe(string folder)
    {
        // The folder above keeps the rights it has, or gets those of the one above it.
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var account in Three) security.AddAccessRule(FullRights(account));
        // As administrator it would otherwise belong to the administrators, and nobody could tell later
        // whose data is in it.
        security.SetOwner(Me);
        new DirectoryInfo(folder).Create(security);
    }

    public FolderRights Read(string folder)
    {
        var security = new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        var direct = security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToList();
        return new FolderRights(
            Tell(security),
            Three.All(account => direct.Any(rule => IsFullRights(rule, account))),
            Inherits: !security.AreAccessRulesProtected);
    }

    public void AddThree(string folder) => Change(folder, security =>
    {
        foreach (var account in Three) security.AddAccessRule(FullRights(account));
    });

    public void DropInherited(string folder) =>
        Change(folder, security => security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false));

    public void RestoreInherited(string folder) =>
        Change(folder, security => security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false));

    public bool CanWrite(string folder) => InstallAcl.IsWritable(folder);

    private static void Change(string folder, Action<DirectorySecurity> change)
    {
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl(AccessControlSections.Access);
        change(security);
        info.SetAccessControl(security);
    }

    private static FileSystemAccessRule FullRights(SecurityIdentifier account) =>
        new(account, FileSystemRights.FullControl, ToAllInside, PropagationFlags.None, AccessControlType.Allow);

    private static bool IsFullRights(FileSystemAccessRule rule, SecurityIdentifier account) =>
        rule.AccessControlType == AccessControlType.Allow
        && rule.IdentityReference.Equals(account)
        && (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl
        && (rule.InheritanceFlags & ToAllInside) == ToAllInside
        && rule.PropagationFlags == PropagationFlags.None;
}

/// <summary>A Windows message box. The launcher has no window of its own.</summary>
[SupportedOSPlatform("windows")]
internal static class MessageWindow
{
    private const uint Warning = 0x30, SetForeground = 0x10000;

    /// <summary>Returns when the user has closed it.</summary>
    public static void Show(string text)
    {
        if (MessageBoxW(IntPtr.Zero, text, "Control Menu", Warning | SetForeground) == 0)
            throw new InvalidOperationException($"Windows error {Marshal.GetLastWin32Error()}");
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
