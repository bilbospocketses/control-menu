namespace ControlMenu.Modules.Jellyfin.Services;

/// <param name="CopiedCount">Files that are in both folders now, because the old one could not be deleted.</param>
/// <param name="FailedFiles">Files that are in the old folder only, by name.</param>
public sealed record DirectoryMigrationResult(
    bool Success,
    int MovedCount,
    int CopiedCount,
    int FailedCount,
    IReadOnlyList<string> FailedFiles,
    string? ErrorMessage)
{
    public static DirectoryMigrationResult Ok(int movedCount, IReadOnlyList<string> failedFiles, int copiedCount = 0) =>
        new(Success: true, MovedCount: movedCount, CopiedCount: copiedCount, FailedCount: failedFiles.Count, FailedFiles: failedFiles, ErrorMessage: null);

    public static DirectoryMigrationResult Error(string message) =>
        new(Success: false, MovedCount: 0, CopiedCount: 0, FailedCount: 0, FailedFiles: [], ErrorMessage: message);
}
