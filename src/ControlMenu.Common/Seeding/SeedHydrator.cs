using ControlMenu.Common.Access;
using ControlMenu.Common.Files;

namespace ControlMenu.Common.Seeding;

/// <summary>
/// Copies pre-seeded runtime dependencies bundled inside the install's
/// <c>current\seed\dependencies\</c> tree into the writable
/// <c>&lt;dataRoot&gt;\dependencies\</c> on first launch (and every launch
/// thereafter, idempotently — tools that are there are preserved so that
/// any user-updated dependency survives a Velopack swap of the seed bundle).
/// A tool that was only copied in part, because the first launch was cut off,
/// is completed at the next one.
///
/// Mirrors ws-scrcpy-web's <c>seed/node/</c> bootstrap pattern: the seed
/// inside <c>current\</c> is immutable and ships with the MSI; the working
/// copy in <c>dataRoot\</c> is what the resolver actually reads, and is
/// hot-swappable via the Dependencies UI.
/// </summary>
public static class SeedHydrator
{
    /// <param name="Problems">A line for each tool that could not be copied. The next launch tries again.</param>
    public record Result(int Copied, int Skipped, int Pruned, IReadOnlyList<string> Problems);

    /// <summary>
    /// Dependencies that were previously seeded/installed but have since been
    /// removed from the app. The dependency manager never cleans a removed dep's
    /// directory, so <see cref="Hydrate"/> prunes them from
    /// <c>&lt;dataRoot&gt;\dependencies\</c> on launch to reclaim disk space.
    /// Best-effort — a delete failure (locked file, permissions) is swallowed so
    /// it can never block launch; the next launch retries.
    /// </summary>
    private static readonly string[] RetiredLeaves = ["scrcpy"];

    /// <param name="owners">Tells whose a file is. A tool's folder with something of another account in it is
    /// left as it is: nothing is copied into it and it is not pruned.</param>
    public static Result Hydrate(string currentDir, string targetDependenciesDir, IFileOwners owners)
    {
        // Prune retired deps first so existing installs reclaim the space even in
        // dev mode (no seed/), where the hydration loop below early-returns.
        var pruned = PruneRetiredLeaves(targetDependenciesDir, owners);

        var seedRoot = Path.Combine(currentDir, "seed", "dependencies");
        if (!Directory.Exists(seedRoot))
            return new Result(0, 0, pruned, []);

        Directory.CreateDirectory(targetDependenciesDir);

        var copied = 0;
        var skipped = 0;
        var problems = new List<string>();

        foreach (var leafSeed in Directory.EnumerateDirectories(seedRoot))
        {
            var leafName = Path.GetFileName(leafSeed);
            var targetLeaf = Path.Combine(targetDependenciesDir, leafName);
            if (ToolFolder.FirstForeign(targetDependenciesDir, targetLeaf, owners) is { } foreign)
            {
                problems.Add($"{leafName}: {foreign} belongs to another Windows account, or it cannot be told to whom");
                continue;
            }

            var isNew = !Directory.Exists(targetLeaf);
            try
            {
                var files = FilesToCopy(FilesInOrder(leafSeed), OwnProgram(leafName), targetLeaf);
                if (files.Count == 0)
                {
                    skipped++;
                    continue;
                }

                ToolFileExchange.Replace(targetLeaf, files);
                copied++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // E.g. a virus scanner has a new file open. The exchange has put back what was there.
                problems.Add($"{leafName}: {ex.Message}");
                if (isNew) DeleteBestEffort(targetLeaf);
            }
        }

        return new Result(copied, skipped, pruned, problems);
    }

    /// <summary>The program that Control Menu starts, by the folder of the tool. Without it the tool is of no use.</summary>
    public static string OwnProgram(string leafName) =>
        leafName == "platform-tools" ? "adb.exe" : leafName + ".exe";

    /// <summary>
    /// The files of a bundled tool, in the order in which they are put in place: other files (such as
    /// ImageMagick's policy.xml), DLLs, other programs, and the tool's own program last of all. So whenever
    /// the launcher is ended, that program is missing, and <see cref="FilesToCopy"/> sees it at the next launch.
    /// </summary>
    internal static List<(string Source, string Name)> FilesInOrder(string leafSeed)
    {
        var own = OwnProgram(Path.GetFileName(leafSeed));
        return Directory.EnumerateFiles(leafSeed, "*", SearchOption.AllDirectories)
            .Select(file => (Source: file, Name: Path.GetRelativePath(leafSeed, file)))
            .OrderBy(f => f.Name == own ? 3 : !IsProgram(f.Name) ? 0 : f.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ToList();
    }

    /// <summary>
    /// What has to be copied into the folder of a tool, in the same order. A file is in need of it if it is
    /// missing or cut off (<see cref="CutCopy"/>); one that differs in any other way is the user's. If none
    /// is in need, nothing is copied. Else the tool's own program decides:
    /// <list type="bullet">
    /// <item>It is in need itself: the tool cannot run. All files, so that no two versions mix.</item>
    /// <item>It is ours: the copy was cut off. The files in need.</item>
    /// <item>It is another one: the tool was updated, and may have more, fewer or other files. Nothing.</item>
    /// </list>
    /// </summary>
    private static List<(string Source, string Name)> FilesToCopy(List<(string Source, string Name)> files, string own, string targetLeaf)
    {
        string Target((string Source, string Name) f) => Path.Combine(targetLeaf, f.Name);

        var inNeed = files.Where(f => !File.Exists(Target(f)) || CutCopy.IsCut(f.Source, Target(f))).ToList();
        if (inNeed.Count == 0) return [];
        if (inNeed.Any(f => f.Name == own)) return files;
        return files.Where(f => f.Name == own).All(f => ToolFileExchange.SameContent(f.Source, Target(f))) ? inNeed : [];
    }

    private static bool IsProgram(string name) => Path.GetExtension(name).ToLowerInvariant() is ".exe" or ".dll";

    private static int PruneRetiredLeaves(string targetDependenciesDir, IFileOwners owners)
    {
        if (!Directory.Exists(targetDependenciesDir))
            return 0;

        var pruned = 0;
        foreach (var leaf in RetiredLeaves)
        {
            var dir = Path.Combine(targetDependenciesDir, leaf);
            if (!Directory.Exists(dir) || ToolFolder.FirstForeign(targetDependenciesDir, dir, owners) is not null)
                continue;
            if (DeleteBestEffort(dir)) pruned++;
        }
        return pruned;
    }

    // A locked file or permission issue must never block launch. The next launch retries.
    private static bool DeleteBestEffort(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
