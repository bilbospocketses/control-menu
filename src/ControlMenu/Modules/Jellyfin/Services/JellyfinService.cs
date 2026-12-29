using System.Text.RegularExpressions;
using ControlMenu.Services;
using Microsoft.Data.Sqlite;

namespace ControlMenu.Modules.Jellyfin.Services;

public class JellyfinService : IJellyfinService
{
    private readonly ICommandExecutor _executor;
    private readonly IConfigurationService _config;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IDependencyPathResolver _resolver;
    private readonly IJellyfinDirectoryResolver _directoryResolver;

    public JellyfinService(ICommandExecutor executor, IConfigurationService config, IHttpClientFactory httpFactory, IDependencyPathResolver resolver, IJellyfinDirectoryResolver directoryResolver)
    {
        _executor = executor;
        _config = config;
        _httpFactory = httpFactory;
        _resolver = resolver;
        _directoryResolver = directoryResolver;
    }

    public async Task<ComposeParseResult> ParseComposeFileAsync(CancellationToken ct = default)
    {
        var composePath = await _config.GetSettingAsync("jellyfin-compose-path");
        if (string.IsNullOrEmpty(composePath))
            return new(null, null, null, "jellyfin-compose-path not configured");

        var result = ComposeParser.Parse(composePath);

        // A file that cannot be used changes nothing.
        if (result.ErrorMessage is null) await StoreAsync(result);
        return result;
    }

    private async Task StoreAsync(ComposeParseResult result)
    {
        // Without a name in this file, a stored one came from another file, and its container is
        // the one that would be stopped.
        if (result.ContainerName is not null)
            await _config.SetSettingAsync("jellyfin-container-name", result.ContainerName);
        else
            await _config.DeleteSettingAsync("jellyfin-container-name");
        if (result.DbPath is not null)
            await _config.SetSettingAsync("jellyfin-db-path", result.DbPath);
    }

    public async Task<string?> GetContainerIdAsync(CancellationToken ct = default)
    {
        var containerName = await _config.GetSettingAsync("jellyfin-container-name") ?? "jellyfin";
        // An earlier version stored whatever stood in the compose file.
        if (!ComposeParser.IsValidContainerName(containerName)) return null;

        // The filter is a pattern: of the characters a name can have, only the dot means more.
        var result = await _executor.ExecuteAsync("docker",
            ["ps", "-a", "--filter", $"name=^/{containerName.Replace(".", @"\.")}$", "--format", "{{.ID}}"], null, ct);
        var ids = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // The caller stops what this returns, so anything but exactly one container is no answer.
        return ids.Length == 1 ? ids[0] : null;
    }

    public async Task<bool> StopContainerAsync(string containerId, CancellationToken ct = default)
    {
        var result = await _executor.ExecuteAsync("docker", ["stop", "-t=15", containerId], null, ct);
        return result.ExitCode == 0;
    }

    public async Task<bool> StartContainerAsync(string containerId, CancellationToken ct = default)
    {
        var result = await _executor.ExecuteAsync("docker", ["start", containerId], null, ct);
        return result.ExitCode == 0;
    }

    /// <summary>Log line Jellyfin emits once the server is actually serving.</summary>
    /// <remarks>
    /// Deliberately case-sensitive. The same log also carries "Core startup complete" (lowercase s)
    /// and plugin task lines like "MediaBar Startup Completed" (capital C); neither means the server
    /// is up, and neither matches this.
    /// </remarks>
    private const string StartupMarker = "Startup complete";

    /// <summary>
    /// Waits until the container is actually serving.
    /// </summary>
    /// <remarks>
    /// This used to poll <c>docker logs --since &lt;timestamp&gt;</c> for <see cref="StartupMarker"/>.
    /// That is unusable: on a long-lived container <c>--since</c> silently returns ZERO lines for a
    /// recent timestamp while returning the full log for an old one (measured on a container with
    /// 467k lines: <c>--since 2026-06-01</c> returned everything, <c>--since &lt;today&gt;</c> returned
    /// nothing), so readiness could never be observed even though Jellyfin logged the marker ~14s
    /// after start. Every step of the db-date-update routine would succeed and the run would still
    /// report as failed.
    ///
    /// Readiness is now decided by two independent signals, whichever arrives first:
    /// the container's own healthcheck (authoritative when the image defines one -- the Jellyfin
    /// image does), and failing that a <c>--tail</c> read whose docker timestamps are compared
    /// against the container's start time. The timestamp comparison is what <c>--since</c> was
    /// really there for: a long-lived log holds the marker from every previous start, and matching
    /// one of those would report ready while the server is still booting.
    ///
    /// The default budget is 120s rather than 60s because a healthcheck only flips to "healthy" on
    /// its first passing probe, and intervals of 30s are common (the Jellyfin image uses exactly that).
    /// </remarks>
    public async Task<bool> WaitForContainerReadyAsync(string containerId, int timeoutSeconds = 120, CancellationToken ct = default)
    {
        var startedAt = await GetContainerStartedAtAsync(containerId, ct);
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);

        while (!ct.IsCancellationRequested)
        {
            if (await IsContainerHealthyAsync(containerId, ct)) return true;
            if (await LogsReportStartupAsync(containerId, startedAt, ct)) return true;
            if (DateTime.UtcNow >= deadline) return false;

            try { await Task.Delay(2000, ct); }
            catch (OperationCanceledException) { return false; }
        }
        return false;
    }

    /// <summary>Container start time, used to reject a marker left over from an earlier start.</summary>
    private async Task<DateTimeOffset?> GetContainerStartedAtAsync(string containerId, CancellationToken ct)
    {
        var result = await _executor.ExecuteAsync(
            "docker", ["inspect", "-f", "{{.State.StartedAt}}", containerId], null, ct);
        return result.ExitCode == 0 && TryParseTimestamp(result.StandardOutput.Trim(), out var started)
            ? started
            : null;
    }

    /// <summary>Reports the image's own healthcheck verdict; false when the image defines none.</summary>
    private async Task<bool> IsContainerHealthyAsync(string containerId, CancellationToken ct)
    {
        var result = await _executor.ExecuteAsync(
            "docker",
            ["inspect", "-f", "{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}", containerId],
            null, ct);
        return result.ExitCode == 0
            && result.StandardOutput.Trim().Equals("healthy", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Looks for the startup marker in recent logs, ignoring anything older than this start.</summary>
    private async Task<bool> LogsReportStartupAsync(string containerId, DateTimeOffset? startedAt, CancellationToken ct)
    {
        var result = await _executor.ExecuteAsync("docker", ["logs", "-t", "--tail", "200", containerId], null, ct);

        var combined = result.StandardOutput + Environment.NewLine + result.StandardError;
        foreach (var line in combined.Split('\r', '\n'))
        {
            if (!line.Contains(StartupMarker, StringComparison.Ordinal)) continue;

            // No start time available (inspect failed) -- the marker is the only signal we have.
            if (startedAt is null) return true;

            // `docker logs -t` prefixes each line with an RFC3339 timestamp.
            var split = line.IndexOf(' ');
            if (split > 0
                && TryParseTimestamp(line[..split], out var stamp)
                && stamp >= startedAt.Value)
                return true;
        }
        return false;
    }

    private static bool TryParseTimestamp(string value, out DateTimeOffset parsed) =>
        DateTimeOffset.TryParse(
            value,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
            out parsed);

    /// <summary>
    /// Everything the DB Date Update needs, checked while Jellyfin is still up. The routine's cost
    /// is the outage, and it used to stop the container first and only then find out that the DB
    /// path was unset or sqlite3 was missing -- taking Jellyfin offline for nothing.
    /// </summary>
    public async Task<IReadOnlyList<string>> PreflightDateUpdateAsync(CancellationToken ct = default)
    {
        var problems = new List<string>();

        // The compose file is read anew, because what is stored may come from an earlier version
        // that could take another service's container for Jellyfin, or from before a change to the
        // file. It is stored only at the end, when nothing else is in the way.
        var composePath = await _config.GetSettingAsync("jellyfin-compose-path");
        var compose = string.IsNullOrWhiteSpace(composePath) ? null : ComposeParser.Parse(composePath);
        if (compose?.ErrorMessage is not null)
            problems.Add($"{compose.ErrorMessage.TrimEnd('.')}. Correct the compose file, or make a copy that holds only your Jellyfin "
                + "service, with its container_name and its \"- /host/folder:/config\" volume, and enter the copy in Settings → Jellyfin.");
        else if ((compose is null ? await _config.GetSettingAsync("jellyfin-container-name") : compose.ContainerName) is null
            && await ListContainersLikeJellyfinAsync(ct) is not ["jellyfin"] and var found)
            problems.Add("The compose file does not say what the Jellyfin container is called, and "
                + (found.Length == 0 ? "docker lists none with \"jellyfin\" in its name." : $"docker lists {string.Join(", ", found)}.")
                + " Add a container_name to the Jellyfin service.");

        var dbPath = compose?.DbPath ?? await _config.GetSettingAsync("jellyfin-db-path");
        if (string.IsNullOrWhiteSpace(dbPath))
            problems.Add("The Jellyfin database path is not set (Settings → Jellyfin).");
        else if (!File.Exists(dbPath))
            problems.Add($"The Jellyfin database was not found at {dbPath}.");

        // The same lookup UpdateDateCreatedAsync's ExecuteResolvedAsync makes, so the answer here
        // is the answer step 3 will get.
        try
        {
            await _resolver.ResolveAsync("jellyfin", "sqlite3", ct);
        }
        catch (DependencyNotInstalledException)
        {
            problems.Add("sqlite3 is not installed (Settings → Dependencies).");
        }
        catch (ForeignToolFileException ex)
        {
            problems.Add(ex.Message);
        }

        var backupDir = await _directoryResolver.GetBackupDirectoryAsync();
        try
        {
            Directory.CreateDirectory(backupDir);
            var probe = Path.Combine(backupDir, $".write-probe-{Guid.NewGuid():N}");
            await File.WriteAllBytesAsync(probe, [], ct);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add($"The backup folder {backupDir} cannot be written: {ex.Message}");
        }

        if (problems.Count == 0 && compose is not null) await StoreAsync(compose);
        return problems;
    }

    /// <summary>The names of all containers with "jellyfin" in them, running or not.</summary>
    private async Task<string[]> ListContainersLikeJellyfinAsync(CancellationToken ct)
    {
        var result = await _executor.ExecuteAsync("docker",
            ["ps", "-a", "--filter", "name=jellyfin", "--format", "{{.Names}}"], null, ct);
        return result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public async Task<string?> BackupDatabaseAsync(OperationLogger? logger = null, CancellationToken ct = default)
    {
        var dbPath = await _config.GetSettingAsync("jellyfin-db-path");
        var backupDir = await _directoryResolver.GetBackupDirectoryAsync();
        Directory.CreateDirectory(backupDir);

        if (dbPath is null)
        {
            logger?.Fail("Backup failed: dbPath is not configured");
            return null;
        }

        if (!File.Exists(dbPath))
        {
            logger?.Fail($"Database file not found: {dbPath}");
            return null;
        }

        string PathAt(DateTimeOffset time) => Path.Combine(backupDir, $"jellyfin_{time:yyyyMMdd_HHmmss}.db");
        var now = DateTimeOffset.UtcNow;
        var partial = PartialBackup.For(PathAt(now));
        try
        {
            BackupWithSqlite(dbPath, partial);
            var backupPath = PartialBackup.Finish(partial, now, PathAt);
            logger?.Ok($"Backup saved: {Path.GetFileName(backupPath)}");
            return backupPath;
        }
        catch (Exception ex)
        {
            PartialBackup.Discard(partial);
            logger?.Fail($"Backup failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Copies the database through SQLite's online backup API rather than <c>File.Copy</c>.
    /// Jellyfin runs in WAL mode, and <c>docker stop -t=15</c> SIGKILLs a server that does not exit
    /// in time, leaving recent writes in <c>jellyfin.db-wal</c>. A copy of the main file alone then
    /// silently lacks them, while the SQL step runs against the WAL-replayed database -- so the
    /// backup no longer matches what was modified. The backup API reads through the WAL and writes
    /// one self-contained file, with no sidecar for the cleanup to miss.
    /// </summary>
    /// <remarks>
    /// The source opens read-write, not read-only: a read-only open of a WAL database fails when
    /// <c>-wal</c> exists without its <c>-shm</c>. Closing it checkpoints the WAL into the main
    /// file, which changes no content. Pooling is off so neither file is still held open when
    /// sqlite3 runs the update or the container starts again.
    /// </remarks>
    private static void BackupWithSqlite(string dbPath, string backupPath)
    {
        var source = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString();
        var destination = new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        using var src = new SqliteConnection(source);
        using var dst = new SqliteConnection(destination);
        src.Open();
        dst.Open();
        src.BackupDatabase(dst);
    }

    /// <summary>
    /// Scoped to episodes and movies, the only rows Recently Added orders by. Unscoped it also
    /// rewrote Person rows -- whose PremiereDate is a BIRTH date, so actors got a 1976 "date
    /// added" -- and Series, Seasons and BoxSets, scrambling Date Added for everything else.
    /// </summary>
    private const string DateCreatedUpdateSql =
        "UPDATE BaseItems SET DateCreated=PremiereDate WHERE PremiereDate IS NOT NULL"
        + " AND Type IN ('MediaBrowser.Controller.Entities.TV.Episode','MediaBrowser.Controller.Entities.Movies.Movie');";

    public async Task<bool> UpdateDateCreatedAsync(OperationLogger? logger = null, CancellationToken ct = default)
    {
        var dbPath = await _config.GetSettingAsync("jellyfin-db-path");
        if (dbPath is null)
        {
            logger?.Fail("SQL update failed: jellyfin-db-path not configured");
            return false;
        }

        // Structured args: dbPath and the SQL are discrete ArgumentList elements, so a dbPath
        // derived from a compose file (ComposeParser) cannot inject extra sqlite3 arguments.
        var result = await _executor.ExecuteResolvedAsync(_resolver, "jellyfin", "sqlite3",
            new[] { dbPath, DateCreatedUpdateSql },
            null, ct);
        if (result.ExitCode == 0)
        {
            logger?.Ok("SQL update applied: DateCreated = PremiereDate");
            return true;
        }

        logger?.Fail($"SQL update failed (exit {result.ExitCode}): {result.StandardError}");
        return false;
    }

    public async Task CleanupOldBackupsAsync(OperationLogger? logger = null, CancellationToken ct = default)
    {
        var backupDir = await _directoryResolver.GetBackupDirectoryAsync();
        if (!Directory.Exists(backupDir)) return;

        var retentionStr = await _config.GetSettingAsync("jellyfin-backup-retention-days");
        var retentionDays = DatabaseBackups.ReadRetention(retentionStr);
        if (DatabaseBackups.KeepsEverything(retentionDays))
        {
            logger?.Ok($"No backups removed: the retention setting is {retentionDays} days");
            return;
        }

        PartialBackup.ClearAbandoned(backupDir);
        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        var removed = 0;

        // The newest stays whatever its age. This also runs after a card refresh, and after an
        // update whose own backup failed, when the newest may be the only one there is. The newest
        // by file date stays as well: a clock that was wrong once can stamp a name years ahead. It
        // dates the file ahead too, so a date in the future does not count.
        var backups = DatabaseBackups.FindIn(backupDir);
        var newestByDate = backups.Where(f => File.GetLastWriteTimeUtc(f) <= DateTime.UtcNow).MaxBy(File.GetLastWriteTimeUtc);
        foreach (var file in backups.Skip(1).Where(f => f != newestByDate))
        {
            if (File.GetLastWriteTimeUtc(file) < cutoff)
            {
                File.Delete(file);
                removed++;
            }
        }

        logger?.Ok($"Removed {removed} backup(s) older than {retentionDays} days");

        // Card backups are pruned by count, never by age. The newest is the only route back from
        // a bad regeneration and a library regenerated once a year must still have it; the older
        // ones exist in case the newest is itself a bad card. Before this they were invisible to
        // retention, which looked only at the databases in the root, and accumulated forever.
        var cardsDir = Path.Combine(backupDir, IJellyfinDirectoryResolver.MediaCardsFolder);
        if (!Directory.Exists(cardsDir)) return;

        PartialBackup.ClearAbandoned(cardsDir);
        var removedCards = 0;
        var byLibrary = new DirectoryInfo(cardsDir).GetFiles()
            .GroupBy(f => CardBackupLibraryKey(f.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var library in byLibrary)
        {
            foreach (var stale in NewestFirst(library.Where(f => !IsDatedAhead(f))).Skip(CardBackupsKeptPerLibrary))
            {
                stale.Delete();
                removedCards++;
            }
        }

        logger?.Ok($"Removed {removedCards} card backup(s) beyond the newest {CardBackupsKeptPerLibrary} per library");
    }

    /// <summary>By file date, and by the stamp in the name when two were written in the same tick
    /// of the file system's clock. What is dated ahead comes last.</summary>
    private static IEnumerable<FileInfo> NewestFirst(IEnumerable<FileInfo> cardBackups) =>
        cardBackups.OrderBy(IsDatedAhead).ThenByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal);

    /// <summary>Written while a clock was wrong. Counted as the newest, such a card would push out
    /// good ones for years, so it is kept but not counted. The hour is for a network drive whose
    /// clock is a little ahead of this one.</summary>
    private static bool IsDatedAhead(FileInfo file) => file.LastWriteTimeUtc > DateTime.UtcNow.AddHours(1);

    /// <summary>How many card backups retention keeps for each library.</summary>
    public const int CardBackupsKeptPerLibrary = 3;

    /// <summary>Card backups are named <c>&lt;sanitised library&gt;-yyyyMMdd-HHmmss.&lt;ext&gt;</c>.</summary>
    private static readonly Regex CardBackupStamp = new(@"-\d{8}-\d{6}$", RegexOptions.Compiled);

    /// <summary>
    /// The library a card backup belongs to, from its file name. A file without the timestamp
    /// suffix forms a group of its own, so retention never deletes something it did not write.
    /// </summary>
    private static string CardBackupLibraryKey(string fileName) =>
        CardBackupStamp.Replace(Path.GetFileNameWithoutExtension(fileName), "");

    /// <summary>The client for Jellyfin's API. It is registered to follow no redirect.</summary>
    public const string HttpClientName = "jellyfin-api";

    /// <summary>
    /// Every request to Jellyfin's API. The key goes into the one header that Jellyfin 10.11 and 12 both take
    /// (12 switches <c>X-Emby-Token</c> off), never into the address: those land in proxy logs and request
    /// traces. Jellyfin URL-decodes what stands between the quotes.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(JellyfinApiConfig apiConfig, HttpMethod method, string url, CancellationToken ct, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new("MediaBrowser", $"Token=\"{Uri.EscapeDataString(apiConfig.ApiKey.Trim())}\"");
        var response = await _httpFactory.CreateClient(HttpClientName).SendAsync(request, ct);
        if (JellyfinRedirectException.For(new Uri(url), response) is not { } leadsOn) return response;
        response.Dispose();
        throw leadsOn;
    }

    private async Task<string> GetStringAsync(JellyfinApiConfig apiConfig, string url, CancellationToken ct)
    {
        using var response = await SendAsync(apiConfig, HttpMethod.Get, url, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    public async Task<IReadOnlyList<JellyfinPerson>> GetPersonsMissingImagesAsync(CancellationToken ct = default)
    {
        var apiConfig = await GetApiConfigAsync();
        var json = await GetStringAsync(apiConfig, $"{apiConfig.BaseUrl}/Persons", ct);

        var persons = new List<JellyfinPerson>();
        using var doc = System.Text.Json.JsonDocument.Parse(json);

        if (doc.RootElement.TryGetProperty("Items", out var items))
        {
            foreach (var item in items.EnumerateArray())
            {
                var id = item.GetProperty("Id").GetString();
                var name = item.GetProperty("Name").GetString();
                if (id is null || name is null) continue;

                var hasImage = item.TryGetProperty("ImageTags", out var tags)
                    && tags.ValueKind == System.Text.Json.JsonValueKind.Object
                    && tags.EnumerateObject().Any();

                if (!hasImage)
                    persons.Add(new JellyfinPerson(id, name));
            }
        }

        return persons.DistinctBy(p => p.Id).ToList();
    }

    public async Task TriggerPersonImageDownloadAsync(string personId, CancellationToken ct = default)
    {
        var config = await GetApiConfigAsync();
        await TriggerPersonImageDownloadAsync(personId, config, ct);
    }

    public async Task<JellyfinApiConfig> GetApiConfigAsync()
    {
        var baseUrl = await _config.GetSettingAsync("jellyfin-base-url") ?? "http://127.0.0.1:8096";
        var apiKey = await _config.GetSecretAsync("jellyfin-api-key")
            ?? throw new InvalidOperationException("Jellyfin API key not configured");
        var userId = await _config.GetSettingAsync("jellyfin-user-id");
        return new JellyfinApiConfig(baseUrl, apiKey, userId);
    }

    public async Task TriggerPersonImageDownloadAsync(string personId, JellyfinApiConfig apiConfig, CancellationToken ct = default)
    {
        // POST /Items/{id}/Refresh is the only call that makes Jellyfin query its metadata
        // providers and download an image. This previously issued a GET against
        // /Users/{userId}/Items/{personId}, which merely READS the item — no provider is ever
        // contacted, so the job reported success while downloading nothing.
        //
        // Two deliberate choices:
        //  - No UserId guard. Refresh is not user-scoped, and the old guard silently turned the
        //    entire job into a no-op whenever jellyfin-user-id happened to be unset.
        //  - replaceAllImages=false so an existing image is never overwritten; this only fills gaps.
        var url = $"{apiConfig.BaseUrl}/Items/{Uri.EscapeDataString(personId)}/Refresh"
                  + "?metadataRefreshMode=FullRefresh"
                  + "&imageRefreshMode=FullRefresh"
                  + "&replaceAllImages=false";
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await SendAsync(apiConfig, HttpMethod.Post, url, timeoutCts.Token);
        response.EnsureSuccessStatusCode();
    }

    // ---- My Media card regeneration -------------------------------------------------------
    //
    // The card is a collage Jellyfin builds itself (StripCollageBuilder), with the library name
    // baked into the pixels. Its provider only runs when the library has no primary image, which
    // is why regenerating one means delete-then-refresh rather than refresh alone.

    private static string CardUrl(JellyfinApiConfig apiConfig, string libraryId) =>
        $"{apiConfig.BaseUrl}/Items/{Uri.EscapeDataString(libraryId)}/Images/Primary";

    public async Task<IReadOnlyList<MediaCardTarget>> GetMediaCardTargetsAsync(JellyfinApiConfig apiConfig, CancellationToken ct = default)
    {
        // /UserViews is the My Media row itself. /Library/VirtualFolders reports only
        // CollectionFolders, so it silently omits generated views -- Playlists among them.
        var userId = await ResolveUserIdAsync(apiConfig, ct)
            ?? throw new InvalidOperationException("Jellyfin reported no users, so there is no My Media row to read");

        var json = await GetStringAsync(apiConfig, $"{apiConfig.BaseUrl}/UserViews?userId={Uri.EscapeDataString(userId)}", ct);

        var targets = new List<MediaCardTarget>();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Items", out var items)) return targets;

        foreach (var item in items.EnumerateArray())
        {
            var id = StringProperty(item, "Id");
            var name = StringProperty(item, "Name");
            if (id is null || name is null) continue;

            var itemType = StringProperty(item, "Type");
            var collectionType = StringProperty(item, "CollectionType");

            var hasCard = item.TryGetProperty("ImageTags", out var tags)
                && tags.ValueKind == System.Text.Json.JsonValueKind.Object
                && tags.TryGetProperty("Primary", out _);

            var (canRegenerate, reason) = MediaCardSupport.Evaluate(itemType, collectionType);
            targets.Add(new MediaCardTarget(id, name, collectionType, itemType, hasCard, canRegenerate, reason));
        }

        return targets;
    }

    /// <summary>
    /// /UserViews needs a user, and an API key carries none. Prefer the configured user, then the
    /// first administrator -- <c>jellyfin-user-id</c> is often unset, and the cast &amp; crew job
    /// was silently a no-op for exactly that reason.
    /// </summary>
    private async Task<string?> ResolveUserIdAsync(JellyfinApiConfig apiConfig, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(apiConfig.UserId)) return apiConfig.UserId;

        var json = await GetStringAsync(apiConfig, $"{apiConfig.BaseUrl}/Users", ct);
        using var doc = System.Text.Json.JsonDocument.Parse(json);

        string? firstUser = null;
        foreach (var user in doc.RootElement.EnumerateArray())
        {
            var id = StringProperty(user, "Id");
            if (id is null) continue;
            firstUser ??= id;

            if (user.TryGetProperty("Policy", out var policy)
                && policy.TryGetProperty("IsAdministrator", out var isAdmin)
                && isAdmin.ValueKind == System.Text.Json.JsonValueKind.True)
            {
                return id;
            }
        }

        return firstUser;
    }

    private static string? StringProperty(System.Text.Json.JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString()
            : null;

    public async Task<string?> BackupLibraryCardAsync(string libraryId, string libraryName,
        JellyfinApiConfig apiConfig, CancellationToken ct = default)
    {
        using var response = await SendAsync(apiConfig, HttpMethod.Get, CardUrl(apiConfig, libraryId), ct);

        // Null tells the caller there is no card, and it then deletes whatever is there. Only a 404
        // means that. Jellyfin answers it both for a tile without an image and for one whose image
        // file is gone from disk (ExceptionMiddleware maps FileNotFoundException to 404), so a
        // broken tile can still be rebuilt.
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
            throw new InvalidDataException($"The server answered with {mediaType ?? "an unnamed type"} instead of an image");

        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length == 0) throw new InvalidDataException("The server answered with an empty image");

        var backupDir = Path.Combine(await _directoryResolver.GetBackupDirectoryAsync(), IJellyfinDirectoryResolver.MediaCardsFolder);
        Directory.CreateDirectory(backupDir);

        var extension = mediaType switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/webp" => ".webp",
            _ => ".img"
        };

        string PathAt(DateTimeOffset time) =>
            Path.Combine(backupDir, $"{SanitizeForFileName(libraryName)}-{time:yyyyMMdd-HHmmss}{extension}");
        var now = DateTimeOffset.Now;
        var partial = PartialBackup.For(PathAt(now));
        try
        {
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
            {
                await file.WriteAsync(bytes, ct);
                file.Flush(flushToDisk: true);
            }
            return PartialBackup.Finish(partial, now, PathAt);
        }
        catch
        {
            PartialBackup.Discard(partial);
            throw;
        }
    }

    /// <summary>A library name is server-supplied text, so it never becomes a path component.</summary>
    private static string SanitizeForFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).Trim();
        return string.IsNullOrEmpty(cleaned.Trim('.', '_')) ? "library" : cleaned;
    }

    public async Task DeleteLibraryCardAsync(string libraryId, JellyfinApiConfig apiConfig, CancellationToken ct = default)
    {
        using var response = await SendAsync(apiConfig, HttpMethod.Delete, CardUrl(apiConfig, libraryId), ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task RefreshLibraryCardAsync(string libraryId, JellyfinApiConfig apiConfig, CancellationToken ct = default)
    {
        // Both parameters are the way they are because of a real incident on 2026-08-30. Do not
        // "optimise" either one back.
        //
        // replaceAllImages=false: a refresh on a LIBRARY recurses into its children, and with
        // replaceAllImages=true it re-fetches every one of their images. Four ticked libraries
        // rewrote ~2,200 files across D:\Movies, D:\TV_Shows and the boxset folders. We delete the
        // card first, so the provider is filling an empty slot -- `true` buys nothing and costs the
        // whole library. With `false`, children that already have images are left alone.
        //
        // metadataRefreshMode=ValidationOnly, not None: in MetadataService.RefreshMetadata the
        // ImageProvider.RefreshImages call is nested inside `if (MetadataRefreshMode != None)`, so
        // None skips the image refresh entirely and the card can never come back. ValidationOnly
        // clears that gate while still not running metadata providers, which need >= Default.
        var url = $"{apiConfig.BaseUrl}/Items/{Uri.EscapeDataString(libraryId)}/Refresh"
                  + "?metadataRefreshMode=ValidationOnly"
                  + "&imageRefreshMode=FullRefresh"
                  + "&replaceAllImages=false";

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await SendAsync(apiConfig, HttpMethod.Post, url, timeoutCts.Token);
        response.EnsureSuccessStatusCode();
    }

    public async Task RestoreLibraryCardAsync(string libraryId, string backupPath, JellyfinApiConfig apiConfig, CancellationToken ct = default)
    {
        // Deleting the image also removes its BaseItemImageInfos row, so copying the file back into
        // the metadata folder would leave Jellyfin unaware of it. Uploading re-creates the row.
        var bytes = await File.ReadAllBytesAsync(backupPath, ct);
        var mimeType = Path.GetExtension(backupPath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            _ => "application/octet-stream"
        };

        // The body must be BASE64 TEXT, not raw bytes. The OpenAPI document declares this endpoint
        // as `image/*` with `format: binary`, but ImageController.SetItemImage pipes the body
        // through a base64 decoder -- posting raw bytes returns 500 with
        // "System.FormatException ... ThrowBase64FormatException at ImageSaver.SaveImageToLocation".
        // Verified against the running server, 10.11.11.
        using var content = new StringContent(Convert.ToBase64String(bytes));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mimeType);
        try
        {
            using var response = await SendAsync(apiConfig, HttpMethod.Post, CardUrl(apiConfig, libraryId), ct, content);
            response.EnsureSuccessStatusCode();
        }
        catch
        {
            // The page backs up the present card before it restores, which makes that copy the
            // newest. Put the wanted one back in front, so a retry restores it and the cleanup
            // does not count it as the oldest.
            try { File.SetLastWriteTimeUtc(backupPath, DateTime.UtcNow); } catch { /* the upload error matters more */ }
            throw;
        }
    }

    public async Task<string?> FindLatestCardBackupAsync(string libraryName)
    {
        var directory = Path.Combine(await _directoryResolver.GetBackupDirectoryAsync(), IJellyfinDirectoryResolver.MediaCardsFolder);
        if (!Directory.Exists(directory)) return null;

        // The whole name in front of the time stamp has to match: "Movies-" also starts the
        // backups of a library called "Movies-4K".
        var library = SanitizeForFileName(libraryName);
        return NewestFirst(new DirectoryInfo(directory).GetFiles()
            .Where(f => CardBackupStamp.IsMatch(Path.GetFileNameWithoutExtension(f.Name))
                && string.Equals(CardBackupLibraryKey(f.Name), library, StringComparison.OrdinalIgnoreCase)))
            .Select(f => f.FullName)
            .FirstOrDefault();
    }

    public async Task<bool> HasLibraryCardAsync(string libraryId, JellyfinApiConfig apiConfig, CancellationToken ct = default)
    {
        // HEAD: we only care that the image exists, not what it contains.
        using var response = await SendAsync(apiConfig, HttpMethod.Head, CardUrl(apiConfig, libraryId), ct);
        return response.IsSuccessStatusCode;
    }
}
