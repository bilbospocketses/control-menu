namespace ControlMenu.Common.Seeding;

/// <summary>
/// Tells a copy that was cut off from a file that is another one. A cut copy is equal to the original up
/// to a point, and there it ends or holds only zeros: the room for the whole file can be taken before its
/// content is written.
/// </summary>
internal static class CutCopy
{
    private const int BlockSize = 4096;

    /// <remarks>
    /// Of a whole copy only the end is read, one block as a rule: if the last content of the original is
    /// there, nothing was cut. Of another file only the part up to the first difference is read, and the
    /// zeros after it.
    /// </remarks>
    public static bool IsCut(string originalPath, string copyPath)
    {
        using var original = Open(originalPath);
        using var copy = Open(copyPath);
        if (copy.Length > original.Length) return false;
        if (copy.Length == original.Length && EndsAlike(original, copy)) return false;

        original.Position = copy.Position = 0;
        byte[] ours = new byte[BlockSize], theirs = new byte[BlockSize];
        var alike = true;
        int read;
        while ((read = copy.ReadAtLeast(theirs, BlockSize, throwOnEndOfStream: false)) > 0)
        {
            var rest = theirs.AsSpan(0, read);
            if (alike)
            {
                original.ReadExactly(ours, 0, read);
                var same = rest.CommonPrefixLength(ours.AsSpan(0, read));
                alike = same == read;
                rest = rest[same..];
            }
            if (rest.ContainsAnyExcept((byte)0)) return false;
        }
        return true;
    }

    /// <summary>Whether two files of the same length are equal from the last block of the original that is
    /// not all zeros to the end.</summary>
    private static bool EndsAlike(FileStream original, FileStream copy)
    {
        byte[] ours = new byte[BlockSize], theirs = new byte[BlockSize];
        for (var end = original.Length; end > 0;)
        {
            var size = (int)Math.Min(BlockSize, end);
            original.Position = copy.Position = end -= size;
            original.ReadExactly(ours, 0, size);
            copy.ReadExactly(theirs, 0, size);
            if (!ours.AsSpan(0, size).SequenceEqual(theirs.AsSpan(0, size))) return false;
            if (ours.AsSpan(0, size).ContainsAnyExcept((byte)0)) return true;
        }
        return true;
    }

    // bufferSize 0: read what is asked for and no more. A program that runs, or is being scanned, may be open.
    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
}
