namespace ControlMenu.Modules.Utilities.Services;

/// <param name="Success">Everything found was unblocked. False as soon as one file was not.</param>
/// <param name="FileCount">Files unblocked, also when others failed.</param>
/// <param name="FailedCount">Files that could not be unblocked and subfolders that could not be read.</param>
public record UnblockResult(bool Success, int FileCount = 0, string? ErrorMessage = null, int FailedCount = 0);

public interface IFileUnblockService
{
    bool IsSupported { get; }
    Task<UnblockResult> UnblockDirectoryAsync(string directoryPath, CancellationToken ct = default);
}
