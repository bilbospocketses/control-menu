using System.Text.RegularExpressions;

namespace ControlMenu.Modules.Jellyfin.Services;

public record ComposeParseResult(
    string? ContainerName,
    string? ConfigHostPath,
    string? DbPath,
    string? ErrorMessage);

public static partial class ComposeParser
{
    // A docker-compose.yml is a small text file; cap the read so a pathological or hostile
    // file can't be slurped whole into memory.
    private const long MaxComposeBytes = 1_048_576; // 1 MB

    public static ComposeParseResult Parse(string composePath)
    {
        if (!File.Exists(composePath))
            return new(null, null, null, $"File not found: {composePath}");

        long fileLength;
        try
        {
            fileLength = new FileInfo(composePath).Length;
        }
        catch (Exception ex)
        {
            return new(null, null, null, $"Cannot read file: {ex.Message}");
        }
        if (fileLength > MaxComposeBytes)
            return new(null, null, null, $"Compose file is too large (> 1 MB): {composePath}");

        string[] lines;
        try
        {
            lines = File.ReadAllLines(composePath);
        }
        catch (Exception ex)
        {
            return new(null, null, null, $"Cannot read file: {ex.Message}");
        }

        IReadOnlyList<ComposeService> services;
        try
        {
            services = ComposeServices.Read(lines);
        }
        catch (FormatException ex)
        {
            return new(null, null, null, $"The compose file cannot be read with certainty, {ex.Message}");
        }

        // /config is common: of several services with one, only a service called Jellyfin will do.
        // And if a Jellyfin has none that can be seen, another service's folder is not its own.
        var candidates = services.Where(s => s.MountsConfig).ToList();
        if (candidates.Count == 0)
            return new(null, null, null, "No volume mount to /config found in compose file");
        if (services.Any(s => s.IsCalledJellyfin))
            candidates = candidates.Where(s => s.IsCalledJellyfin).ToList();
        if (candidates.Count == 0)
            return new(null, null, null, "The Jellyfin service in the compose file has no volume mount to /config");
        if (candidates.Count > 1)
            return new(null, null, null,
                $"More than one service in the compose file could be Jellyfin: {string.Join(", ", candidates.Select(s => s.Name))}");

        var service = candidates[0];
        if (service.ConfigUnreadable || service.ConfigHostPath is not { } configHostPath)
            return new(null, null, null,
                $"The volume mount to /config of \"{service.Name}\" is not in the form \"- /host/folder:/config\"");

        var containerName = service.ContainerName;
        if (containerName is null && service.Inherits)
            return new(null, null, null,
                $"\"{service.Name}\" takes settings from elsewhere, so its container name is not certain. Add a container_name to it");

        if (!IsValidHostPath(configHostPath))
            return new(null, null, null,
                $"Unsupported /config host path (must be a fully-qualified path with no quotes or control characters): {configHostPath}");

        if (containerName is not null && !IsValidContainerName(containerName))
            return new(null, null, null,
                $"Unsupported container_name (use the plain name, with letters, digits and _ . - only): {containerName}");

        var dbPath = Path.Combine(configHostPath, "data", "jellyfin.db");
        return new(containerName, configHostPath, dbPath, null);
    }

    /// <summary>
    /// Docker's own rule for container names. The name goes into a docker filter, and whatever that
    /// finds is stopped, so nothing that could widen the search gets through.
    /// </summary>
    public static bool IsValidContainerName(string name) => ContainerName().IsMatch(name);

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]+\z")]
    private static partial Regex ContainerName();

    /// <summary>
    /// The /config host path flows to <see cref="Path.Combine(string,string,string)"/> and the
    /// sqlite3 update sink, so reject anything that isn't a plain fully-qualified path: no quotes
    /// or control characters, and rooted enough to resolve to a real local jellyfin.db (a relative
    /// or Unix-style path can't on this host).
    /// <para>
    /// A <c>..</c> segment in an otherwise fully-qualified path is intentionally allowed: it just
    /// normalises to another real local path the user already controls (it's their own compose
    /// file), and the sqlite3 sink it feeds is structured-arg (no shell, no injection), so there is
    /// nothing to escalate. Don't "tighten" this to ban <c>..</c> without that context.
    /// </para>
    /// </summary>
    private static bool IsValidHostPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.Contains('"') || path.Contains('\'')) return false;
        foreach (var c in path)
            if (char.IsControl(c)) return false;
        return Path.IsPathFullyQualified(path);
    }
}
