using System.Numerics;
using System.Text.RegularExpressions;

namespace ControlMenu.Modules.Jellyfin.Services;

/// <summary>
/// The rules for Jellyfin database backups that the cleanup, the backup-folder move and the pages
/// share: how long they are kept, and which files are ours.
/// </summary>
public static partial class DatabaseBackups
{
    public const int DefaultRetentionDays = 5;
    public const int MinRetentionDays = 1;
    public const int MaxRetentionDays = 365;

    public static readonly string RetentionRangeMessage =
        $"Backup retention must be between {MinRetentionDays} and {MaxRetentionDays} days. It was not saved.";

    public static bool IsValidRetention(int days) => days is >= MinRetentionDays and <= MaxRetentionDays;

    /// <summary>The stored retention in days. Text that is no number means the default; a number too
    /// big for an <c>int</c> stays a big one, and does not turn into the default.</summary>
    public static int ReadRetention(string? stored) =>
        BigInteger.TryParse(stored, out var days)
            ? (int)BigInteger.Clamp(days, int.MinValue, int.MaxValue)
            : DefaultRetentionDays;

    /// <summary>
    /// True for a stored retention with which nothing is deleted. The pages refuse such values, but
    /// an earlier version stored them: whoever typed 0 may have meant "forever", and so many days
    /// that they reach back beyond the first date there is mean the same.
    /// </summary>
    public static bool KeepsEverything(int days) =>
        days < MinRetentionDays || days >= (DateTime.UtcNow - DateTime.MinValue).Days;

    /// <summary>
    /// The database backups in <paramref name="directory"/>, newest first. Only names this app
    /// writes, <c>jellyfin_yyyyMMdd_HHmmss.db</c>: the folder is the user's choice and may hold
    /// other databases, even Jellyfin's own. The stamp in the name gives the order, because a
    /// copied file can carry a new modification time.
    /// </summary>
    public static IReadOnlyList<string> FindIn(string directory) =>
        [.. Directory.GetFiles(directory, "*.db")
            .Where(f => BackupName().IsMatch(Path.GetFileName(f)))
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)];

    [GeneratedRegex(@"\Ajellyfin_[0-9]{8}_[0-9]{6}\.db\z")]
    private static partial Regex BackupName();
}
