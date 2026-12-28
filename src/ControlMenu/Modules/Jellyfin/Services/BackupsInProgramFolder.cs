using ControlMenu.Common.Files;
using ControlMenu.Common.Paths;

namespace ControlMenu.Modules.Jellyfin.Services;

/// <summary>
/// Looks for Jellyfin backups in <c>current</c>, which an update deletes as a whole. It looks into the
/// folder itself and not at the setting: files can have stayed behind when the setting was changed.
/// Registered as a singleton.
/// </summary>
public sealed class BackupsInProgramFolder(IDataPathResolver paths, IServiceScopeFactory scopes)
{
    /// <summary>Why an update must not start now and what to do, or null if nothing is in its way.</summary>
    public async Task<string?> ObstacleAsync(CancellationToken ct = default)
    {
        string backupFolder;
        using (var scope = scopes.CreateScope())
            backupFolder = await scope.ServiceProvider.GetRequiredService<IJellyfinDirectoryResolver>().GetBackupDirectoryAsync();

        // A copy in here protects nothing, because it would be deleted with the rest.
        var safeFolder = ChosenFolder.Look(backupFolder, paths) is null ? backupFolder : null;
        return await Task.Run(() => LookInto(paths.GetCurrentDir(), safeFolder, ct), ct);
    }

    private static string? LookInto(string folder, string? safeFolder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(folder)) return null;

        string[] subfolders;
        try
        {
            var isCards = Path.GetFileName(folder).Equals(IJellyfinDirectoryResolver.MediaCardsFolder, StringComparison.OrdinalIgnoreCase);
            var backups = DatabaseBackups.FindIn(folder).Select(file => (File: file, Name: Path.GetFileName(file)))
                .Concat(isCards
                    ? JellyfinDirectoryResolver.CardBackupsIn(folder).Select(file => (File: file,
                        Name: Path.Combine(IJellyfinDirectoryResolver.MediaCardsFolder, Path.GetFileName(file))))
                    : []);
            if (backups.Any(backup => safeFolder is null || !HasTwin(backup.File, Path.Combine(safeFolder, backup.Name))))
                return $"There are Jellyfin backups in {folder}, and an update deletes that folder. In Settings → Jellyfin, enter a "
                    + "folder for Backups outside the program folder: they are moved there. If one is set there already, move the "
                    + "files yourself, or delete those you no longer need. Then start the update again.";

            subfolders = Directory.GetDirectories(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The folder {folder} cannot be read, so there may be Jellyfin backups in it, and an update would delete them. "
                + "Have an administrator look into it, and move or delete it. Then start the update again.";
        }

        // Of a link, an update deletes only the link.
        return subfolders.Where(subfolder => new DirectoryInfo(subfolder).LinkTarget is null)
            .Select(subfolder => LookInto(subfolder, safeFolder, ct))
            .FirstOrDefault(obstacle => obstacle is not null);
    }

    /// <summary>Whether the same backup is in the folder that is used now. An old copy that this account may
    /// not delete would otherwise stand in the way of every update.</summary>
    private static bool HasTwin(string backup, string twin)
    {
        try
        {
            return File.Exists(twin) && ToolFileExchange.SameContent(backup, twin) && !IsSameFolder(backup, twin);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the two lie in one folder under two names. A junction, a mapped drive or a share can lead
    /// back into the program folder, and then the "twin" is the backup itself. Paths cannot tell that; a
    /// file can: made beside the twin, it must not appear beside the backup. Throws if it cannot be made.
    /// </summary>
    private static bool IsSameFolder(string backup, string twin)
    {
        // The name of an unfinished backup: never taken for a real one, and cleared later should it stay.
        var probe = PartialBackup.For(Path.Combine(Path.GetDirectoryName(twin)!, "jellyfin_00000000_000000.db"));
        using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.DeleteOnClose))
            return File.Exists(Path.Combine(Path.GetDirectoryName(backup)!, Path.GetFileName(probe)));
    }
}
