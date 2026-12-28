namespace ControlMenu.Common.Access;

/// <summary>
/// Looks for something of another account among Control Menu's tools. A tool loads what lies beside it,
/// so one such file is enough for its whole folder under <c>dependencies</c> to be left alone: nothing in
/// it is started, copied over or deleted.
/// </summary>
public static class ToolFolder
{
    /// <summary>
    /// The folder right under <paramref name="dependenciesDir"/> that <paramref name="toolDir"/> is or lies
    /// in; the dependencies folder itself if that is what is given. Null if it lies elsewhere: a folder the
    /// user chose is the user's affair.
    /// </summary>
    public static string? TopOf(string dependenciesDir, string toolDir)
    {
        var root = Path.GetFullPath(dependenciesDir);
        var relative = Path.GetRelativePath(root, Path.GetFullPath(toolDir));
        if (Path.IsPathRooted(relative)) return null;

        var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return first switch
        {
            ".." => null,
            "." => root,
            _ => Path.Combine(root, first),
        };
    }

    /// <summary>
    /// The first thing of another account: the dependencies folder, the tool's folder in it, or anything
    /// inside that. Null if there is none, or if the tool lies elsewhere. A program, a DLL or a folder
    /// whose owner cannot be read counts too, because it cannot be told whose it is.
    /// </summary>
    public static string? FirstForeign(string dependenciesDir, string toolDir, IFileOwners owners)
    {
        if (TopOf(dependenciesDir, toolDir) is not { } top) return null;

        var root = Path.GetFullPath(dependenciesDir);
        if (IsForeign(root, owners)) return root;
        if (IsForeign(top, owners)) return top;
        return Directory.Exists(top) ? FirstForeignInside(top, owners) : null;
    }

    private static string? FirstForeignInside(string folder, IFileOwners owners)
    {
        string[] entries;
        try
        {
            entries = Directory.GetFileSystemEntries(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Gone in the meantime, or closed to us: then nobody can say what a tool would load from it.
            return Directory.Exists(folder) ? folder : null;
        }

        Array.Sort(entries, StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (IsForeign(entry, owners)) return entry;
            // A link is not followed, or two of them could lead round in circles.
            if (Directory.Exists(entry) && new DirectoryInfo(entry).LinkTarget is null
                && FirstForeignInside(entry, owners) is { } found)
                return found;
        }
        return null;
    }

    private static bool IsForeign(string path, IFileOwners owners)
    {
        if (!Path.Exists(path)) return false;
        try
        {
            return owners.OwnerOf(path) == FileOwner.Foreign;
        }
        catch (Exception)
        {
            return Path.Exists(path)
                && (Directory.Exists(path) || Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".dll");
        }
    }
}
