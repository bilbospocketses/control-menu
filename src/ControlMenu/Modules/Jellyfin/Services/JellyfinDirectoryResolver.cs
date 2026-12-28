using ControlMenu.Common.Paths;
using ControlMenu.Services;

namespace ControlMenu.Modules.Jellyfin.Services;

public sealed class JellyfinDirectoryResolver : IJellyfinDirectoryResolver
{
    private const string BackupDirectoryKey = "jellyfin-backup-directory";
    private const string LogDirectoryKey = "jellyfin-log-directory";

    private readonly IConfigurationService _config;
    private readonly IDataPathResolver _paths;

    /// <summary>Tests hand in one whose moves fail.</summary>
    internal FileCarrier Carrier { get; init; } = new();

    public JellyfinDirectoryResolver(IConfigurationService config, IDataPathResolver paths)
    {
        _config = config;
        _paths = paths;
    }

    public async Task<string> GetBackupDirectoryAsync()
    {
        var overridePath = await _config.GetSettingAsync(BackupDirectoryKey);
        return string.IsNullOrWhiteSpace(overridePath)
            ? OperationLogger.GetDefaultBackupDirectory(_paths)
            : overridePath;
    }

    public async Task<string> GetLogDirectoryAsync()
    {
        var overridePath = await _config.GetSettingAsync(LogDirectoryKey);
        return string.IsNullOrWhiteSpace(overridePath)
            ? OperationLogger.GetDefaultLogDirectory(_paths)
            : overridePath;
    }

    public FolderProblem? ProblemWith(string path) => ChosenFolder.Look(path, _paths);

    public Task<DirectoryMigrationResult> MigrateFilesAsync(string oldDir, string newDir, string searchPattern) =>
        MoveFilesAsync(oldDir, newDir, () => Directory.GetFiles(oldDir, searchPattern));

    private Task<DirectoryMigrationResult> MoveFilesAsync(string oldDir, string newDir, Func<IEnumerable<string>> listFiles)
    {
        if (MakeTarget(newDir) is { } problem) return Task.FromResult(problem);

        if (!Directory.Exists(oldDir))
        {
            return Task.FromResult(DirectoryMigrationResult.Ok(movedCount: 0, failedFiles: []));
        }

        var moved = 0;
        var copied = 0;
        var failed = new List<string>();

        foreach (var src in listFiles())
        {
            var name = Path.GetFileName(src);
            switch (Carrier.Carry(src, Path.Combine(newDir, name)))
            {
                case Carried.Moved: moved++; break;
                case Carried.Copied: copied++; break;
                default: failed.Add(name); break;
            }
        }

        return Task.FromResult(DirectoryMigrationResult.Ok(moved, failed, copied));
    }

    /// <summary>Null if the folder is there now.</summary>
    private static DirectoryMigrationResult? MakeTarget(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            return null;
        }
        catch (Exception ex)
        {
            return DirectoryMigrationResult.Error($"Could not create target directory: {ex.Message}");
        }
    }

    public async Task<DirectoryMigrationResult> MigrateBackupsAsync(string oldDir, string newDir)
    {
        // An empty media-cards/ under the new path would be noise.
        var oldCards = Path.Combine(oldDir, IJellyfinDirectoryResolver.MediaCardsFolder);
        var newCards = Path.Combine(newDir, IJellyfinDirectoryResolver.MediaCardsFolder);
        var hasCards = Directory.Exists(oldCards) && CardBackupsIn(oldCards).Any();

        // Both folders before the first move: if one cannot be made, the setting stays the old one,
        // and the databases must still be where it points.
        if ((MakeTarget(newDir) ?? (hasCards ? MakeTarget(newCards) : null)) is { } problem) return problem;

        var databases = await MoveFilesAsync(oldDir, newDir, () => DatabaseBackups.FindIn(oldDir));
        if (!databases.Success || !hasCards) return databases;

        var cards = await MoveFilesAsync(oldCards, newCards, () => CardBackupsIn(oldCards));
        if (!cards.Success) return cards;

        return DirectoryMigrationResult.Ok(
            databases.MovedCount + cards.MovedCount,
            [.. databases.FailedFiles, .. cards.FailedFiles.Select(f => Path.Combine(IJellyfinDirectoryResolver.MediaCardsFolder, f))],
            databases.CopiedCount + cards.CopiedCount);
    }

    /// <summary>Everything in the folder but what is unfinished.</summary>
    internal static IEnumerable<string> CardBackupsIn(string cardsDir) =>
        Directory.GetFiles(cardsDir).Where(f => !PartialBackup.Is(f));

    public BackupDirectoryStats GetBackupStats(string backupDir)
    {
        if (!Directory.Exists(backupDir)) return new BackupDirectoryStats(0, 0);

        var cardsDir = Path.Combine(backupDir, IJellyfinDirectoryResolver.MediaCardsFolder);
        var files = DatabaseBackups.FindIn(backupDir)
            .Concat(Directory.Exists(cardsDir) ? CardBackupsIn(cardsDir) : [])
            .ToArray();

        // A file can vanish between the listing and the stat (retention runs on its own
        // schedule); a missing one simply contributes nothing.
        var bytes = files.Sum(f => { try { return new FileInfo(f).Length; } catch (IOException) { return 0L; } });
        return new BackupDirectoryStats(files.Length, bytes);
    }
}
