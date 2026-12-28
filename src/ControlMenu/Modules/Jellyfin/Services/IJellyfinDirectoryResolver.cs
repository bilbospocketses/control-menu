namespace ControlMenu.Modules.Jellyfin.Services;

public interface IJellyfinDirectoryResolver
{
    /// <summary>The folder under the backup directory that holds library-card backups.</summary>
    const string MediaCardsFolder = "media-cards";

    Task<string> GetBackupDirectoryAsync();
    Task<string> GetLogDirectoryAsync();

    /// <summary>
    /// Why <paramref name="path"/> must not be used for backups or logs, or null if it may. It has to be a
    /// full path outside the program folder, because an update deletes what is in there.
    /// </summary>
    FolderProblem? ProblemWith(string path);

    /// <summary>
    /// Best-effort move of files matching <paramref name="searchPattern"/> from
    /// <paramref name="oldDir"/> to <paramref name="newDir"/>. Creates <paramref name="newDir"/>
    /// if missing. A file that cannot be moved is copied. Per-file failures (e.g. file locks) do not
    /// abort the batch.
    /// </summary>
    Task<DirectoryMigrationResult> MigrateFilesAsync(string oldDir, string newDir, string searchPattern);

    /// <summary>
    /// Moves a whole Jellyfin backup directory: the database backups at its root and the
    /// <c>media-cards/</c> folder of library-card backups beneath it. Migrating only the databases
    /// left the card backups orphaned at the old path, where the Media Cards page's Restore --
    /// which reads the current path -- could not see them. Other <c>*.db</c> files are not ours
    /// (<see cref="DatabaseBackups.FindIn"/>) and stay where they are.
    /// </summary>
    Task<DirectoryMigrationResult> MigrateBackupsAsync(string oldDir, string newDir);

    /// <summary>
    /// What the backup directory holds: the database backups at its root plus every card backup
    /// under <c>media-cards/</c>. Counting only the databases hid the disk the cards occupied.
    /// </summary>
    BackupDirectoryStats GetBackupStats(string backupDir);
}

/// <param name="FileCount">Database backups plus card backups.</param>
/// <param name="TotalBytes">Their combined size on disk.</param>
public sealed record BackupDirectoryStats(int FileCount, long TotalBytes);
