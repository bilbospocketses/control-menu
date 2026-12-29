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

    public Task<DirectoryMigrationResult> MigrateFilesAsync(string oldDir, string newDir, string searchPattern)
    {
        if (MakeTarget(newDir) is { } problem) return Task.FromResult(problem);

        string[] files = Directory.Exists(oldDir) ? Directory.GetFiles(oldDir, searchPattern) : [];
        return Task.FromResult(ReasonAgainst(files, oldDir, newDir) ?? MoveFiles(files, newDir));
    }

    /// <summary>
    /// Why these files must not be moved from the one folder to the other, or null. In the same folder under
    /// another name each file would look like a copy of itself, and the user could delete "the old copies".
    /// With nothing to move there is nothing against it, so a person can still write a path in another way.
    /// </summary>
    private static DirectoryMigrationResult? ReasonAgainst(string[] files, string oldDir, string newDir)
    {
        if (files.Length == 0) return null;
        try
        {
            return SameFolder.Are(oldDir, newDir)
                ? DirectoryMigrationResult.Error($"{newDir} is the same folder as {oldDir} under another name, so nothing was moved.")
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DirectoryMigrationResult.Error($"Nothing can be written into {newDir}: {ex.Message}");
        }
    }

    private DirectoryMigrationResult MoveFiles(string[] files, string newDir)
    {
        var moved = 0;
        var copied = 0;
        var failed = new List<FailedFile>();

        foreach (var src in files)
        {
            var name = Path.GetFileName(src);
            switch (Carrier.Carry(src, Path.Combine(newDir, name), out var cause))
            {
                case Carried.Moved: moved++; break;
                case Carried.Copied: copied++; break;
                default: failed.Add(new(name, cause!)); break;
            }
        }

        return DirectoryMigrationResult.Ok(moved, failed, copied);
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

    public Task<DirectoryMigrationResult> MigrateBackupsAsync(string oldDir, string newDir) =>
        Task.FromResult(MigrateBackups(oldDir, newDir));

    private DirectoryMigrationResult MigrateBackups(string oldDir, string newDir)
    {
        var oldCards = Path.Combine(oldDir, IJellyfinDirectoryResolver.MediaCardsFolder);
        var newCards = Path.Combine(newDir, IJellyfinDirectoryResolver.MediaCardsFolder);
        string[] databaseFiles = Directory.Exists(oldDir) ? [.. DatabaseBackups.FindIn(oldDir)] : [];
        string[] cardFiles = Directory.Exists(oldCards) ? [.. CardBackupsIn(oldCards)] : [];

        // Both folders before the first move: if one cannot be used, the setting stays the old one,
        // and the databases must still be where it points. An empty media-cards/ under the new path
        // would be noise.
        if ((MakeTarget(newDir) ?? (cardFiles.Length > 0 ? MakeTarget(newCards) : null)
                ?? ReasonAgainst(databaseFiles, oldDir, newDir) ?? ReasonAgainst(cardFiles, oldCards, newCards)) is { } problem)
            return problem;

        var databases = MoveFiles(databaseFiles, newDir);
        var cards = MoveFiles(cardFiles, newCards);

        return DirectoryMigrationResult.Ok(
            databases.MovedCount + cards.MovedCount,
            [.. databases.Failures, .. cards.Failures.Select(f => f with { Name = Path.Combine(IJellyfinDirectoryResolver.MediaCardsFolder, f.Name) })],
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
