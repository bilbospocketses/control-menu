using ControlMenu.Common.Files;

namespace ControlMenu.Modules.Jellyfin.Services;

internal enum Carried
{
    /// <summary>In the new folder only.</summary>
    Moved,
    /// <summary>In both folders, with the same content.</summary>
    Copied,
    /// <summary>In the old folder only, or another file has its name in the new one.</summary>
    Failed,
}

/// <summary>
/// Brings one file into another folder: moves it, or copies it if it may be read but not moved, as in
/// the program folder. A file never gets its name in the new folder before it is whole there, and
/// nothing that is there is written over.
/// </summary>
internal sealed class FileCarrier
{
    // Tests hand in ones that go wrong.
    public Action<string, string> Move { get; init; } = (source, target) => File.Move(source, target, overwrite: false);
    public Action<string, string> Copy { get; init; } = (source, target) => File.Copy(source, target, overwrite: false);
    public Action<string> Delete { get; init; } = File.Delete;

    /// <param name="cause">Why it failed, or null if it did not.</param>
    public Carried Carry(string source, string target, out string? cause)
    {
        cause = null;
        try
        {
            if (File.Exists(target)) return SafeIfSame(source, target, out cause);

            // To another drive, a move is a copy under the final name, which can be cut off.
            if (OnOneDrive(source, target))
            {
                try
                {
                    Move(source, target);
                    if (!File.Exists(source)) return Carried.Moved;
                    // Windows reports success, too, if it has copied the file but may not delete the old one.
                    if (ToolFileExchange.SameContent(source, target)) return Carried.Copied;
                    cause = NotEqual(source);
                    File.Delete(target);
                    return Carried.Failed;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (File.Exists(target)) return SafeIfSame(source, target, out cause);
                }
            }

            return CopyAndDelete(source, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cause = ex.Message;
            return Carried.Failed;
        }
    }

    private static string NotEqual(string source) => $"The copy of {Path.GetFileName(source)} is not equal to it";

    private static Carried SafeIfSame(string source, string target, out string? cause)
    {
        var same = ToolFileExchange.SameContent(source, target);
        cause = same ? null : "another file has this name there";
        return same ? Carried.Copied : Carried.Failed;
    }

    private Carried CopyAndDelete(string source, string target)
    {
        var unfinished = PartialBackup.For(target);
        try
        {
            Copy(source, unfinished);
            if (!ToolFileExchange.SameContent(source, unfinished))
                throw new IOException(NotEqual(source));
            FlushToDisk(unfinished);
            File.Move(unfinished, target, overwrite: false);
        }
        catch
        {
            PartialBackup.Discard(unfinished);
            throw;
        }

        try { Delete(source); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return File.Exists(source) ? Carried.Copied : Carried.Moved;
    }

    /// <summary>The old file may be deleted next. Best effort: a write-protected copy cannot be opened for it.</summary>
    private static void FlushToDisk(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
            file.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool OnOneDrive(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}
