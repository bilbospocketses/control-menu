using System.Security.Cryptography;

namespace ControlMenu.Common.Files;

/// <summary>
/// Puts new files into the folder of an installed tool. Either all of them end up in place, or the
/// folder keeps the files it had. If one of those cannot be put back, the error names it.
/// </summary>
public static class ToolFileExchange
{
    // While an exchange runs. A file with one of these endings is ours and may be deleted. So they must be
    // endings that nobody else uses: the folder can be one the user chose, with files of their own.
    private const string NewEnding = ".cm-new", OldEnding = ".cm-old";

    // One exchange at a time, or two updates of one tool could leave files of both. Held only while files
    // are copied; nothing in here waits for anything else.
    private static readonly Lock OneAtATime = new();

    /// <param name="toolDir">The tool's folder.</param>
    /// <param name="newFiles">Full paths of the new files. Each goes into the folder under its own name.</param>
    /// <param name="isRight">Looks at each copy, already on the tool's disk, before an old file is
    /// touched. False ends the exchange.</param>
    /// <exception cref="IOException">A file is in use, could not be copied, or is not right.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder or a file may not be written.</exception>
    public static void Replace(string toolDir, IReadOnlyList<string> newFiles, Func<string, bool> isRight) =>
        Replace(toolDir, newFiles.Select(source => (source, Path.GetFileName(source))).ToList(), isRight);

    /// <param name="newFiles">Each new file with its name in the tool's folder, or its path from there.
    /// They are put in place in this order.</param>
    /// <param name="isRight">As above. Without it, each copy must be equal to its source.</param>
    /// <inheritdoc cref="Replace(string, IReadOnlyList{string}, Func{string, bool})"/>
    public static void Replace(string toolDir, IReadOnlyList<(string Source, string Name)> newFiles, Func<string, bool>? isRight = null) =>
        Replace(toolDir, newFiles, isRight, (source, copy) => File.Copy(source, copy, overwrite: true));

    /// <param name="copyFile">Copies the first path to the second. Tests hand in one that goes wrong.</param>
    /// <param name="putBack">Moves an old file, the first path, back to the second. As above.</param>
    /// <inheritdoc cref="Replace(string, IReadOnlyList{ValueTuple{string, string}}, Func{string, bool})"/>
    internal static void Replace(string toolDir, IReadOnlyList<(string Source, string Name)> newFiles, Func<string, bool>? isRight,
        Action<string, string> copyFile, Action<string, string>? putBack = null)
    {
        lock (OneAtATime)
            ReplaceAlone(toolDir, newFiles, isRight, copyFile, putBack ?? ((old, target) => File.Move(old, target, overwrite: true)));
    }

    private static void ReplaceAlone(string toolDir, IReadOnlyList<(string Source, string Name)> newFiles, Func<string, bool>? isRight,
        Action<string, string> copyFile, Action<string, string> putBack)
    {
        var files = newFiles.Select(f => new Entry(f.Source, Path.Combine(toolDir, f.Name))).ToList();
        var touched = new List<Entry>();
        try
        {
            foreach (var file in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file.Target)!);
                // Left from an exchange that was cut off. Must go first: Undo trusts what it finds here.
                File.Delete(file.Old);
                copyFile(file.Source, file.New);
                if (!(isRight?.Invoke(file.New) ?? SameContent(file.Source, file.New)))
                    throw new IOException($"The copy of {Path.GetFileName(file.Target)} is not the expected file");
            }

            foreach (var file in files)
            {
                file.HadOld = File.Exists(file.Target);
                touched.Add(file);
                if (file.HadOld)
                    File.Replace(file.New, file.Target, file.Old, ignoreMetadataErrors: true);
                else
                    File.Move(file.New, file.Target);
            }
        }
        catch (Exception first)
        {
            var notPutBack = touched.Where(file => !BestEffort(() => file.Undo(putBack)))
                .Select(file => Path.GetRelativePath(toolDir, file.Target)).ToList();
            foreach (var file in files) BestEffort(() => File.Delete(file.New));
            if (notPutBack.Count == 0) throw;
            throw new IOException($"These files could not be put back: {string.Join(", ", notPutBack)}. The first error: {first.Message}", first);
        }

        // An old file that is still open cannot be deleted yet; the next exchange does it.
        foreach (var file in files) BestEffort(() => File.Delete(file.Old));
    }

    /// <exception cref="IOException">A file is missing or cannot be read.</exception>
    public static bool SameContent(string path, string otherPath)
    {
        using var file = File.OpenRead(path);
        using var other = File.OpenRead(otherPath);
        return file.Length == other.Length
            && SHA256.HashData(file).AsSpan().SequenceEqual(SHA256.HashData(other));
    }

    /// <returns>Whether it worked.</returns>
    private static bool BestEffort(Action action)
    {
        try { action(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private sealed class Entry(string source, string target)
    {
        public string Source => source;
        public string Target => target;
        public string New => target + NewEnding;
        public string Old => target + OldEnding;
        public bool HadOld { get; set; }

        public void Undo(Action<string, string> putBack)
        {
            if (File.Exists(Old)) putBack(Old, Target);
            else if (!HadOld && File.Exists(Target)) File.Delete(Target);
        }
    }
}
