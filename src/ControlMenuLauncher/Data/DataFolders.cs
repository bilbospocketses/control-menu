using ControlMenu.Common.Access;
using ControlMenu.Common.Paths;

namespace ControlMenu.Launcher.Data;

/// <param name="Owner">Whose the folder is.</param>
/// <param name="HasThree">Whether this account, SYSTEM and Administrators each have full rights, set on
/// the folder itself and passed on to all that is in it.</param>
/// <param name="Inherits">Whether it takes over the rights of the folder above, which let every account in.</param>
public sealed record FolderRights(FileOwner Owner, bool HasThree, bool Inherits);

/// <summary>The single steps on Windows. An interface, so that their order can be tested elsewhere.</summary>
public interface IFolderAccess : IFileOwners
{
    /// <summary>Whether this process runs with administrator rights.</summary>
    bool IsElevated { get; }

    bool Exists(string path);

    /// <summary>Makes the folder as this account's own, with the three and nothing inherited from its first moment.</summary>
    void CreateForMe(string folder);

    /// <summary>One read of the folder's owner and list.</summary>
    FolderRights Read(string folder);

    /// <summary>Adds the three; everything else stays.</summary>
    void AddThree(string folder);

    /// <summary>Takes away what is inherited. What is set on the folder itself stays, whoever it is for.</summary>
    void DropInherited(string folder);

    /// <summary>Lets it inherit again.</summary>
    void RestoreInherited(string folder);

    bool CanWrite(string folder);
}

/// <summary>
/// Keeps Control Menu's data to the account that uses it, and administrators. The folders lie in
/// C:\ProgramData, whose rights they would otherwise take over.
///
/// Whoever uses the data must never lose it. So rights are taken away only in a folder that is this
/// account's own, only after its own full rights are there and proven, and they are put back if it
/// cannot write there afterwards. Everything else stays as it is.
/// </summary>
public sealed class DataFolders(IDataPathResolver paths, IFolderAccess access, Action<string> info, Action<string> error)
{
    /// <summary>
    /// Every folder of ours. The default backup folder only: one the user chose is not ours. The data
    /// root is not among them, because the installer may have made it.
    /// </summary>
    internal IReadOnlyList<string> Folders { get; } = new[]
        {
            paths.GetConfigDir(), paths.GetKeysDir(), paths.GetLogsDir(), paths.GetDependenciesDir(),
            paths.GetJellyfinBackupsDir(),
            Path.Combine(paths.GetDataRoot(), "temp"), Path.Combine(paths.GetDataRoot(), "control"),
        }
        // Without an installation, the settings lie in the data root itself.
        .Where(folder => folder != paths.GetDataRoot())
        .ToList();

    /// <summary>
    /// Sets the rights. Never throws; a folder that fails stays usable as it was.
    /// </summary>
    /// <param name="tell">Shows a text to the user and waits until it is read.</param>
    /// <returns>False if the data is another account's: then neither the app nor a tool may start.</returns>
    public bool Prepare(Action<string> tell)
    {
        if (DataIsForeign())
        {
            if (access.IsElevated)
            {
                info("data folder: it belongs to another account; as this is an administrator's start, the app starts and no rights are changed");
                return true;
            }

            var text = "Control Menu's data on this PC belongs to another Windows account:\n\n"
                + $"{paths.GetConfigDir()}\n\nControl Menu can be used from that account.";
            error($"data folder: {text.ReplaceLineEndings(" ")} The app is not started.");
            try
            {
                tell(text);
            }
            catch (Exception ex)
            {
                error($"data folder: the message could not be shown: {ex.Message}");
            }
            return false;
        }

        foreach (var folder in Folders)
        {
            try
            {
                SetRights(folder);
            }
            catch (Exception ex)
            {
                error($"data folder: the rights of {folder} could not be set: {ex.Message}");
            }
        }
        return true;
    }

    private bool DataIsForeign()
    {
        foreach (var path in new[] { paths.GetConfigDir(), paths.GetDbPath() })
        {
            try
            {
                if (access.Exists(path) && access.OwnerOf(path) == FileOwner.Foreign) return true;
            }
            catch (UnauthorizedAccessException ex) when (!access.IsElevated)
            {
                // The account that uses the data has closed it to all others, and then they may not even
                // read whose it is. That account itself always may.
                error($"data folder: the owner of {path} may not be read by this account ({ex.Message}), so the data counts as another account's");
                return true;
            }
            catch (Exception ex)
            {
                // Then it cannot be said that it is another account's, and the app starts as before.
                error($"data folder: the owner of {path} cannot be read: {ex.Message}");
            }
        }
        return false;
    }

    private void SetRights(string folder)
    {
        if (!access.Exists(folder))
        {
            access.CreateForMe(folder);
            return;
        }

        var now = access.Read(folder);
        if (now is { HasThree: true, Inherits: false }) return;

        switch (now.Owner)
        {
            case FileOwner.Neutral:
                info($"data folder: {folder} keeps its old rights, because it belongs to the system or the administrators and it cannot be told whose data is in it");
                return;
            case FileOwner.Foreign:
                info($"data folder: {folder} keeps its old rights, because it belongs to another account");
                return;
        }

        if (!now.HasThree)
        {
            access.AddThree(folder);
            now = access.Read(folder);
        }
        if (!now.HasThree || !access.CanWrite(folder))
        {
            error($"data folder: {folder} keeps its old rights, because this account's own did not arrive");
            return;
        }
        if (!now.Inherits)
        {
            // It let nobody in from above before, so there is nothing to take away or to give back.
            info($"data folder: {folder} is now open to this account and administrators only");
            return;
        }

        string? failure = null;
        try
        {
            access.DropInherited(folder);
            if (!access.CanWrite(folder)) failure = "this account could no longer write there";
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }

        if (failure is null)
        {
            info($"data folder: {folder} is now open to this account and administrators only");
            return;
        }
        try
        {
            access.RestoreInherited(folder);
        }
        catch (Exception ex)
        {
            error($"data folder: {folder} could not be opened again after a failure, so this account may be locked out of it: {ex.Message} The failure before: {failure}");
            return;
        }
        error($"data folder: {folder} has its old rights again: {failure}");
    }
}
