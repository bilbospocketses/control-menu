namespace ControlMenu.Services;

/// <param name="Version">The version of the release it was found in, if the same answer names it.</param>
public record AssetMatch(
    string FileName,
    string DownloadUrl,
    long SizeBytes,
    bool AutoSelected,
    string? Version = null);
