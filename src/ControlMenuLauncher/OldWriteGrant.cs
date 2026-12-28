using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;

namespace ControlMenu.Launcher;

/// <summary>What <see cref="OldWriteGrant"/> needs of the program folder. An interface, so that the
/// decision can be tested without a Windows access list and without a question to the user.</summary>
public interface IProgramFolder
{
    /// <summary>Looks for the write entry that versions up to 1.3.1 made, on the folder and on all that is
    /// in it, and for links. Throws if the folder's own access list cannot be read.</summary>
    ProgramFolderLook Look();

    /// <summary>Takes that entry away, as administrator, so Windows asks the user. Returns null if that
    /// worked, otherwise why it did not. May throw.</summary>
    /// <param name="inside">Also from everything in the folder. Only if nothing leads out of it.</param>
    string? RemoveOldGrant(bool inside);
}

/// <summary>
/// Takes back the write access to the program folder that versions up to 1.3.1 gave to every signed-in
/// account. Only administrators write there now. An update does not need more: Velopack's Update.exe
/// asks for administrator rights itself, and Velopack keeps its packages in the user's own folder
/// (<c>%LocalAppData%\ControlMenu</c>) if it cannot write into the program folder.
///
/// The user is asked at most once per installed version, whatever comes of it, and the app starts in
/// every case.
/// </summary>
public sealed class OldWriteGrant(
    IProgramFolder folder, string dataRoot, string version, Action<string> info, Action<string> error)
{
    /// <summary>There if this version has asked. One file per version, so that no account has to change
    /// a file that another account made.</summary>
    internal string AskedPath { get; } = Path.Combine(dataRoot, "control", $"write-access-asked-{version}");

    /// <summary>Never throws.</summary>
    public void TakeBack()
    {
        ProgramFolderLook before;
        try
        {
            before = folder.Look();
        }
        catch (Exception ex)
        {
            error($"program folder: its access list cannot be read, nothing is changed: {ex.Message}");
            return;
        }

        if (before.Unopened.Count > 0) error($"program folder: not looked at, because it cannot be opened: {Some(before.Unopened)}");
        if (before.Unread.Count > 0) error($"program folder: not looked at, because the access list cannot be read: {Some(before.Unread)}");
        if (!before.HasOldGrant) return;

        // Then only the folder itself is changed. If it has no such entry, there is nothing to ask for.
        if (!before.NothingLeadsOut && !before.OnFolder)
        {
            error($"program folder: an older version's write access is still on {before.Inside}, but it is left alone. {WhyNotInside(before)}");
            return;
        }

        if (!MayAsk()) return;
        if (!before.NothingLeadsOut) info($"program folder: only the folder itself is changed, not what is in it. {WhyNotInside(before)}");

        info("program folder: taking back the write access that an older version gave to every account; Windows asks for permission");
        try
        {
            if (folder.RemoveOldGrant(inside: before.NothingLeadsOut) is { } failure)
            {
                error($"program folder: the old write access is still there: {failure}");
                return;
            }
        }
        catch (Exception ex)
        {
            error($"program folder: the old write access could not be taken back: {ex.Message}");
            return;
        }

        try
        {
            var after = folder.Look();
            if (after.OnFolder || (before.NothingLeadsOut && after.HasOldGrant))
                error("program folder: Windows reported success, but the old write access is still there");
            else if (after.HasOldGrant)
                info($"program folder: the old write access is gone from the folder itself; it is still on {after.Inside}");
            else
                info("program folder: the old write access is gone");
        }
        catch (Exception ex)
        {
            error($"program folder: Windows reported success, but the access list cannot be read again: {ex.Message}");
        }
    }

    private static string WhyNotInside(ProgramFolderLook look) => look.Links.Count > 0
        ? $"There are links in it that could lead elsewhere: {Some(look.Links)}"
        : $"There could be links in what cannot be opened: {Some(look.Unopened)}";

    private static string Some(IReadOnlyList<string> paths) =>
        string.Join(", ", paths.Take(5)) + (paths.Count > 5 ? $" and {paths.Count - 5} more" : "");

    /// <summary>Writes down that this version asks, before it does. True for the one start that may ask;
    /// without the note the question would come at every start.</summary>
    private bool MayAsk()
    {
        try
        {
            if (!File.Exists(AskedPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AskedPath)!);
                // Fails if another account's launcher was faster.
                using var note = new FileStream(AskedPath, FileMode.CreateNew);
                return true;
            }
        }
        catch (Exception ex)
        {
            if (!File.Exists(AskedPath))
            {
                error($"program folder: an older version's write access is still there, but {AskedPath} cannot be written, so Windows is not asked: {ex.Message}");
                return false;
            }
        }

        info($"program folder: an older version's write access is still there; version {version} has asked before and does not ask again");
        return false;
    }
}

/// <summary>The real program folder.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsProgramFolder(string path) : IProgramFolder
{
    // Every signed-in account (Authenticated Users).
    private const string EveryAccount = "S-1-5-11";

    // The Win32 error for a refused question, as Win32Exception.NativeErrorCode has it (0x4C7).
    private const int Refused = 1223;

    // Any right to write, create, delete or change. The last two are GENERIC_WRITE and GENERIC_ALL,
    // which an entry can also hold as they are.
    private const FileSystemRights Changes =
        FileSystemRights.WriteData | FileSystemRights.AppendData
        | FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes
        | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
        | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership
        | (FileSystemRights)0x40000000 | (FileSystemRights)0x10000000;

    /// <summary>By its full path: it runs as administrator, so nothing else may be found in its place.</summary>
    internal static string Icacls => Path.Combine(Environment.SystemDirectory, "icacls.exe");

    /// <summary>
    /// /remove:g takes away what was granted to the account, and only what is set directly; /T also on
    /// everything inside, because the old command wrote its entry there too, and it follows links; /C
    /// goes on after an error; /Q is quiet.
    /// </summary>
    internal static string[] RemoveArguments(string path, bool inside = true) =>
        [Path.TrimEndingDirectorySeparator(path), "/remove:g", "*" + EveryAccount, .. inside ? ["/T"] : Array.Empty<string>(), "/C", "/Q"];

    /// <summary>Whether this is the entry that older versions made. What is inherited is not: it goes
    /// with the entry above it.</summary>
    internal static bool IsOldGrant(AccessEntry entry) =>
        entry is { Allows: true, Inherited: false, Account: EveryAccount } && (entry.Rights & (int)Changes) != 0;

    /// <summary>On the folder itself.</summary>
    public bool HasOldGrant() => HasOldGrant(new DirectoryInfo(path));

    private static bool HasOldGrant(FileSystemInfo entry)
    {
        FileSystemSecurity security = entry is DirectoryInfo directory
            ? directory.GetAccessControl(AccessControlSections.Access)
            : ((FileInfo)entry).GetAccessControl(AccessControlSections.Access);
        return AccessEntry.In(security).Any(IsOldGrant);
    }

    public ProgramFolderLook Look() => ProgramFolderLook.At(path, HasOldGrant);

    public string? RemoveOldGrant(bool inside)
    {
        var start = new ProcessStartInfo
        {
            FileName = Icacls,
            Verb = "runas",          // Windows asks for permission
            UseShellExecute = true,  // required for the verb
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var argument in RemoveArguments(path, inside)) start.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(start);
            if (process is null) return "icacls.exe did not start";
            // A launcher that hangs here would keep the app from starting. icacls.exe is left to finish.
            if (!process.WaitForExit(TimeSpan.FromSeconds(30))) return "icacls.exe still runs after 30 seconds; it is left alone";
            return process.ExitCode == 0 ? null : $"icacls.exe ended with code {process.ExitCode}";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Refused)
        {
            return "the question from Windows was refused";
        }
    }
}
