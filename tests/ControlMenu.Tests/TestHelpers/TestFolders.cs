using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ControlMenu.Tests.TestHelpers;

/// <summary>Folders that are links, or that the account of the test has fewer rights to.</summary>
internal static class TestFolders
{
    /// <summary>
    /// On Windows a junction, which needs no administrator rights. A test deletes it by itself at its end:
    /// deleting the folder around it fails on a junction there.
    /// </summary>
    public static void MakeLink(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var mklink = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true })!;
            mklink.WaitForExit();
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }
    }

    /// <summary>Takes the right to list the folder from the account of the test, or gives it back.</summary>
    public static void Close(string folder, bool close) =>
        Deny(folder, close, UnixFileMode.None, OperatingSystem.IsWindows() ? FileSystemRights.ListDirectory : 0);

    /// <summary>The same for the right to make files in it.</summary>
    public static void WriteProtect(string folder, bool protect) =>
        Deny(folder, protect, UnixFileMode.UserRead | UnixFileMode.UserExecute, OperatingSystem.IsWindows() ? FileSystemRights.CreateFiles : 0);

    private static void Deny(string folder, bool close, UnixFileMode left, FileSystemRights denied)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, close ? left : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return;
        }
        using var identity = WindowsIdentity.GetCurrent();
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl(AccessControlSections.Access);
        var rule = new FileSystemAccessRule(identity.User!, denied, AccessControlType.Deny);
        if (close) security.AddAccessRule(rule); else security.RemoveAccessRule(rule);
        info.SetAccessControl(security);
    }
}
