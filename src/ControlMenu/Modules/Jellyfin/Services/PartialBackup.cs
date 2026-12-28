using System.Text.RegularExpressions;

namespace ControlMenu.Modules.Jellyfin.Services;

/// <summary>
/// A backup is written under a name that says it is unfinished, and gets its real name only when it
/// is whole. A run that breaks off, or a full disk, so never leaves half a file that is taken for
/// the newest backup.
/// </summary>
internal static partial class PartialBackup
{
    /// <summary>The unfinished name for a backup that will be called <paramref name="path"/>.</summary>
    public static string For(string path) => $"{path}.{Guid.NewGuid():N}.partial";

    /// <summary>
    /// Gives a finished backup its name, which <paramref name="pathAt"/> makes from a time. A name
    /// that is taken is never written over: the backup gets the one of the next free second.
    /// </summary>
    public static string Finish(string partial, DateTimeOffset time, Func<DateTimeOffset, string> pathAt)
    {
        for (; ; time = time.AddSeconds(1))
        {
            var path = pathAt(time);
            try
            {
                File.Move(partial, path, overwrite: false);
                return path;
            }
            catch (IOException) when (File.Exists(path))
            {
            }
        }
    }

    /// <summary>Best effort: what is left over is never taken for a backup, and is cleared later.</summary>
    public static void Discard(string partial)
    {
        // SQLite may have put its journal next to the file.
        foreach (var file in new[] { partial, partial + "-journal", partial + "-wal", partial + "-shm" })
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>True only for the exact names made here, for the two kinds of backup there are.</summary>
    public static bool Is(string path) => Name().IsMatch(Path.GetFileName(path));

    /// <summary>Deletes what broken-off runs left. A file changed within the last day may still be
    /// in use and stays.</summary>
    public static void ClearAbandoned(string directory)
    {
        foreach (var file in Directory.GetFiles(directory).Where(Is))
            if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1))
                Discard(file);
    }

    [GeneratedRegex(@"\A(jellyfin_[0-9]{8}_[0-9]{6}\.db|.+-[0-9]{8}-[0-9]{6}\.(png|jpg|webp|img))\.[0-9a-f]{32}\.partial(-journal|-wal|-shm)?\z")]
    private static partial Regex Name();
}
