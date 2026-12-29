namespace ControlMenu.Modules.Jellyfin.Services;

/// <param name="CopiedCount">Files that are in both folders now, because the old one could not be deleted.</param>
/// <param name="Failures">Files that are in the old folder only.</param>
public sealed record DirectoryMigrationResult(
    bool Success,
    int MovedCount,
    int CopiedCount,
    IReadOnlyList<FailedFile> Failures,
    string? ErrorMessage)
{
    public int FailedCount => Failures.Count;
    public IReadOnlyList<string> FailedFiles => [.. Failures.Select(f => f.Name)];

    public static DirectoryMigrationResult Ok(int movedCount, IReadOnlyList<FailedFile> failures, int copiedCount = 0) =>
        new(Success: true, MovedCount: movedCount, CopiedCount: copiedCount, Failures: failures, ErrorMessage: null);

    public static DirectoryMigrationResult Error(string message) =>
        new(Success: false, MovedCount: 0, CopiedCount: 0, Failures: [], ErrorMessage: message);
}

/// <param name="Cause">Why it could not be moved or copied, for the user.</param>
public sealed record FailedFile(string Name, string Cause);
