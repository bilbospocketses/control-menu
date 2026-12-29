namespace ControlMenu.Modules.Jellyfin.Services;

/// <summary>
/// Whether two paths lead to one folder. A junction, a mapped drive or a share gives a folder a second
/// name, and paths cannot tell that. A file can: made in the one, it must not appear in the other.
/// </summary>
internal static class SameFolder
{
    /// <summary>Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> if no file can
    /// be made in <paramref name="b"/>.</summary>
    public static bool Are(string a, string b)
    {
        // The name of an unfinished backup: never taken for a real one, and cleared later should it stay.
        var probe = PartialBackup.For(Path.Combine(b, "jellyfin_00000000_000000.db"));
        using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.DeleteOnClose))
            return File.Exists(Path.Combine(a, Path.GetFileName(probe)));
    }
}
