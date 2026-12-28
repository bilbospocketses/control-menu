namespace ControlMenu.Launcher;

/// <summary>What was seen in the program folder. Links in it were not followed.</summary>
/// <param name="OnFolder">Whether the folder itself has the old entry.</param>
/// <param name="Inside">The first file or folder in it that has the old entry, or null if none has.</param>
/// <param name="Links">Links and junctions in it.</param>
/// <param name="Unopened">Folders in it that could not be opened. There could be a link in one.</param>
/// <param name="Unread">Files and folders in it whose access list could not be read.</param>
public sealed record ProgramFolderLook(
    bool OnFolder, string? Inside, IReadOnlyList<string> Links, IReadOnlyList<string> Unopened, IReadOnlyList<string> Unread)
{
    public bool HasOldGrant => OnFolder || Inside is not null;

    /// <summary>Whether a command that goes into every folder stays in here. As administrator it would
    /// otherwise change what a link leads to.</summary>
    public bool NothingLeadsOut => Links.Count == 0 && Unopened.Count == 0;

    /// <param name="folder">The program folder.</param>
    /// <param name="hasOldGrant">Reads the access list of one file or folder. May throw.</param>
    /// <param name="list">For the tests: what is in a folder. May throw.</param>
    /// <returns>Throws only if the folder itself cannot be read.</returns>
    internal static ProgramFolderLook At(string folder, Func<FileSystemInfo, bool> hasOldGrant,
        Func<DirectoryInfo, IEnumerable<FileSystemInfo>>? list = null)
    {
        list ??= directory => directory.EnumerateFileSystemInfos();
        var root = new DirectoryInfo(folder);
        var onFolder = hasOldGrant(root);
        string? inside = null;
        List<string> links = [], unopened = [], unread = [];

        var waiting = new Stack<DirectoryInfo>([root]);
        while (waiting.TryPop(out var directory))
        {
            IReadOnlyList<FileSystemInfo> entries;
            try
            {
                entries = list(directory).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unopened.Add(directory.FullName);
                continue;
            }

            foreach (var entry in entries)
            {
                // Neither read nor opened: both would be about what it leads to.
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    links.Add(entry.FullName);
                    continue;
                }

                try
                {
                    if (hasOldGrant(entry)) inside ??= entry.FullName;
                }
                catch (SystemException)
                {
                    unread.Add(entry.FullName);
                }
                if (entry is DirectoryInfo below) waiting.Push(below);
            }
        }

        return new ProgramFolderLook(onFolder, inside, links, unopened, unread);
    }
}
