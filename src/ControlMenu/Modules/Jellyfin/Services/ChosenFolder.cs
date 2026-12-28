using ControlMenu.Common.Paths;

namespace ControlMenu.Modules.Jellyfin.Services;

/// <summary>Why a folder for backups or logs is not acceptable.</summary>
/// <param name="FullPath">The folder that the text really means.</param>
/// <param name="IsFull">Whether it was given as a full path.</param>
/// <param name="InProgramFolder">Whether it lies in the program folder, where an update deletes it.</param>
public sealed record FolderProblem(string FullPath, bool IsFull, bool InProgramFolder);

/// <summary>
/// The rule for a folder that the user chooses: a full path outside the program folder. The app runs in
/// <c>current</c>, inside the program folder, so a path that is not full leads there; and an update
/// replaces <c>current</c> as a whole.
/// </summary>
internal static class ChosenFolder
{
    /// <summary>Null if the folder is acceptable.</summary>
    public static FolderProblem? Look(string path, IDataPathResolver paths)
    {
        var isFull = Path.IsPathFullyQualified(path);
        string full;
        try
        {
            full = Path.GetFullPath(WithoutDevicePrefix(path));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            // Not a usable path at all. If it looks like a full one, making the folder reports why.
            return isFull ? null : new FolderProblem(path, IsFull: false, InProgramFolder: false);
        }

        var inside = IsInProgramFolder(full, paths);
        return isFull && !inside ? null : new FolderProblem(full, isFull, inside);
    }

    private static bool IsInProgramFolder(string fullPath, IDataPathResolver paths)
    {
        var program = Path.GetFullPath(paths.GetInstallRoot());
        // Not installed: the data lies beside the program, and there are no updates.
        if (Path.GetRelativePath(program, Path.GetFullPath(paths.GetDataRoot())) == ".") return false;

        // Compares upper and lower case as the system does.
        var relative = Path.GetRelativePath(program, fullPath);
        return !Path.IsPathRooted(relative)
            && relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0] != "..";
    }

    /// <summary><c>\\?\C:\x</c> is the same folder as <c>C:\x</c>, but is not compared as such.</summary>
    private static string WithoutDevicePrefix(string path) =>
        OperatingSystem.IsWindows() && path.Length > 6 && path[5] == ':'
        && (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            ? path[4..]
            : path;
}
