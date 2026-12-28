using System.Runtime.Versioning;

namespace ControlMenu.Launcher;

/// <summary>
/// Whether the running user can write into a folder. The launcher changes no rights here; what it does
/// about the rights of the program folder is in <see cref="OldWriteGrant"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public static class InstallAcl
{
    private const string SentinelPrefix = ".controlmenu-write-test-";

    /// <summary>
    /// Test whether the running user can write to <paramref name="path"/> by creating then deleting
    /// a sentinel file. The sentinel name is unique per call (a fresh GUID), so concurrent launcher
    /// self-tests — multiple instances can run at once — and Velopack's own probe never delete each
    /// other's sentinel mid-flight. (A fixed name made the probe race-prone / DoS-able: an external
    /// watcher or a second instance could remove the file between the write and the delete, or the
    /// delete could hit a foreign sentinel.) The file is removed in a finally, so a write that
    /// succeeds but can't be deleted leaves nothing behind.
    /// </summary>
    public static bool IsWritable(string path)
    {
        var testPath = Path.Combine(path, SentinelPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(testPath, []);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { if (File.Exists(testPath)) File.Delete(testPath); } catch { /* best-effort cleanup */ }
        }
    }
}
