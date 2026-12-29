using System.Text.RegularExpressions;
using ControlMenu.Common.Files;
using ControlMenu.Data;
using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using ControlMenu.Modules;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services.Archive;
using ControlMenu.Services.Verification;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControlMenu.Services;

public class DependencyManagerService : IDependencyManagerService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IReadOnlyList<IToolModule> _modules;
    private readonly ICommandExecutor _executor;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IConfigurationService _config;
    private readonly WsScrcpyService _wsScrcpy;
    private readonly IGo2RtcService _go2Rtc;
    private readonly IDependencyPathResolver _resolver;
    private readonly ILogger<DependencyManagerService> _logger;
    private readonly IArtifactVerifier _verifier;
    private readonly IArchiveExtractor _extractor;

    public DependencyManagerService(
        IDbContextFactory<AppDbContext> dbFactory,
        IReadOnlyList<IToolModule> modules,
        ICommandExecutor executor,
        IHttpClientFactory httpFactory,
        IConfigurationService config,
        WsScrcpyService wsScrcpy,
        IGo2RtcService go2Rtc,
        IDependencyPathResolver resolver,
        ILogger<DependencyManagerService> logger,
        IArtifactVerifier verifier,
        IArchiveExtractor extractor)
    {
        _dbFactory = dbFactory;
        _modules = modules;
        _executor = executor;
        _httpFactory = httpFactory;
        _config = config;
        _wsScrcpy = wsScrcpy;
        _go2Rtc = go2Rtc;
        _resolver = resolver;
        _logger = logger;
        _verifier = verifier;
        _extractor = extractor;
    }

    public async Task SyncDependenciesAsync()
    {
        await ValidateInstallPathOverridesAsync();

        using var db = await _dbFactory.CreateDbContextAsync();
        var declared = _modules
            .SelectMany(m => m.Dependencies.Select(d => (Module: m, Dep: d)))
            .ToList();

        var existing = await db.Dependencies.ToListAsync();

        // Remove orphaned
        var declaredKeys = declared
            .Select(d => (d.Module.Id, d.Dep.Name))
            .ToHashSet();

        var toRemove = existing
            .Where(e => !declaredKeys.Contains((e.ModuleId, e.Name)))
            .ToList();

        db.Dependencies.RemoveRange(toRemove);

        // Upsert declared
        foreach (var (module, dep) in declared)
        {
            var entity = existing.FirstOrDefault(e =>
                e.ModuleId == module.Id && e.Name == dep.Name);

            if (entity is null)
            {
                entity = new Dependency
                {
                    Id = Guid.NewGuid(),
                    ModuleId = module.Id,
                    Name = dep.Name,
                    Status = DependencyStatus.UpToDate
                };
                db.Dependencies.Add(entity);
            }

            // Update static fields from code
            entity.SourceType = dep.SourceType;
            entity.ProjectHomeUrl = dep.ProjectHomeUrl;
            // With a version check the row has the address of the version it found. Without one the
            // address is fixed, and the row may still have a redirect that an older app put there.
            entity.DownloadUrl = dep.VersionCheckUrl is null ? dep.DownloadUrl : entity.DownloadUrl ?? dep.DownloadUrl;

            // Refresh installed version — local install path only (no PATH fallback)
            entity.InstalledVersion = await GetInstalledVersionAsync(dep, module.Id);
        }

        await db.SaveChangesAsync();
    }

    public async Task<int> GetUpdateAvailableCountAsync()
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Dependencies
            .CountAsync(d => d.Status == DependencyStatus.UpdateAvailable);
    }

    public async Task<IReadOnlyList<Dependency>> GetAllDependenciesAsync()
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Dependencies
            .OrderBy(d => d.ModuleId)
            .ThenBy(d => d.Name)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<DependencyCheckResult> CheckDependencyAsync(Guid dependencyId)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.Dependencies.FindAsync(dependencyId);
        if (entity is null)
            return new DependencyCheckResult(dependencyId, "", DependencyStatus.CheckFailed,
                null, null, "Dependency not found");

        var moduleDep = FindModuleDependency(entity.ModuleId, entity.Name);
        if (moduleDep is null)
            return new DependencyCheckResult(dependencyId, entity.Name, DependencyStatus.CheckFailed,
                entity.InstalledVersion, null, "Module dependency declaration not found");

        // ws-scrcpy-web is always external: health = HTTP ping of configured URL.
        // No install-path or version check makes sense when the node server lives elsewhere.
        if (entity.Name == "ws-scrcpy-web")
        {
            // Through WsScrcpyService rather than reading the setting again: it repairs a stored
            // blank or trailing slash and `?? default` here did not -- a blank value reached
            // HttpClient as a relative URI and threw InvalidOperationException past the catch below.
            var url = await _wsScrcpy.GetBaseUrlAsync();
            try
            {
                var http = _httpFactory.CreateClient();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var resp = await http.GetAsync(url, cts.Token);
                entity.Status = resp.IsSuccessStatusCode ? DependencyStatus.UpToDate : DependencyStatus.CheckFailed;
                entity.LastChecked = DateTime.UtcNow;
                entity.InstalledVersion = resp.IsSuccessStatusCode ? "external" : null;
                entity.LatestKnownVersion = null;
                await db.SaveChangesAsync();
                return new DependencyCheckResult(
                    entity.Id, entity.Name, entity.Status,
                    entity.InstalledVersion, entity.LatestKnownVersion,
                    resp.IsSuccessStatusCode ? null : $"ws-scrcpy-web at {url} returned HTTP {(int)resp.StatusCode}");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                entity.Status = DependencyStatus.CheckFailed;
                entity.LastChecked = DateTime.UtcNow;
                entity.InstalledVersion = null;
                await db.SaveChangesAsync();
                _logger.LogWarning(ex, "ws-scrcpy-web external URL unreachable: {Url}", url);
                return new DependencyCheckResult(
                    entity.Id, entity.Name, DependencyStatus.CheckFailed,
                    null, null, $"ws-scrcpy-web at {url} unreachable: {ex.Message}");
            }
        }

        try
        {
            // Said here and not only in the log: the tool would look as if it were not installed.
            if (await GetInstallPathAsync(entity.Name, entity.ModuleId) is { } toolDir
                && _resolver.Refusal(entity.Name, toolDir) is { } refusal)
                throw refusal;

            // Refresh installed version — local install path only (no PATH fallback)
            entity.InstalledVersion = await GetInstalledVersionAsync(moduleDep, entity.ModuleId);

            switch (entity.SourceType)
            {
                case UpdateSourceType.GitHub:
                    await CheckGitHubVersionAsync(entity, moduleDep);
                    break;
                case UpdateSourceType.DirectUrl:
                    await CheckDirectUrlVersionAsync(entity, moduleDep);
                    break;
                case UpdateSourceType.Manual when moduleDep.VersionCheckUrl is not null && moduleDep.VersionCheckPattern is not null:
                    await CheckDirectUrlVersionAsync(entity, moduleDep);
                    break;
                case UpdateSourceType.Manual:
                    entity.Status = DependencyStatus.UpToDate;
                    break;
            }

            entity.LastChecked = DateTime.UtcNow;
            await db.SaveChangesAsync();

            return new DependencyCheckResult(
                entity.Id, entity.Name, entity.Status,
                entity.InstalledVersion, entity.LatestKnownVersion, null);
        }
        catch (Exception ex)
        {
            entity.Status = DependencyStatus.CheckFailed;
            entity.LastChecked = DateTime.UtcNow;
            await db.SaveChangesAsync();

            _logger.LogError(ex, "Failed to check dependency {Name}", entity.Name);
            return new DependencyCheckResult(
                entity.Id, entity.Name, DependencyStatus.CheckFailed,
                entity.InstalledVersion, null, ex.Message);
        }
    }

    /// <summary>Maximum number of dependency checks <see cref="CheckAllAsync"/> runs concurrently.</summary>
    public const int MaxConcurrentChecks = 4;

    public async Task<IReadOnlyList<DependencyCheckResult>> CheckAllAsync()
    {
        List<Guid> depIds;
        {
            using var db = await _dbFactory.CreateDbContextAsync();
            depIds = await db.Dependencies.Select(d => d.Id).ToListAsync();
        }
        // Run the per-dependency checks (each a version spawn + HTTP round-trip) concurrently
        // but bounded, instead of strictly sequentially. Task.WhenAll preserves input order, so
        // the results stay in dependency-id order. Each CheckDependencyAsync opens its own
        // DbContext; the busy-timeout interceptor keeps concurrent SaveChanges from lock-erroring.
        using var gate = new SemaphoreSlim(MaxConcurrentChecks);
        var tasks = depIds.Select(async id =>
        {
            await gate.WaitAsync();
            try
            {
                return await CheckDependencyAsync(id);
            }
            finally
            {
                gate.Release();
            }
        });

        return await Task.WhenAll(tasks);
    }

    public async Task<AssetMatch?> ResolveDownloadAssetAsync(Guid dependencyId)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.Dependencies.FindAsync(dependencyId);
        if (entity is null) return null;

        var moduleDep = FindModuleDependency(entity.ModuleId, entity.Name);
        if (moduleDep is null || moduleDep.InstallPath is null) return null;

        if (entity.SourceType == UpdateSourceType.GitHub && moduleDep.GitHubRepo is not null)
        {
            return await ResolveGitHubAssetAsync(moduleDep);
        }

        if (entity.SourceType == UpdateSourceType.DirectUrl && entity.DownloadUrl is not null)
        {
            // DirectUrl — deterministic URL, just need the file size
            var client = _httpFactory.CreateClient("dependency-updates");
            using var headResponse = await client.SendAsync(
                new HttpRequestMessage(HttpMethod.Head, entity.DownloadUrl));

            var size = headResponse.Content.Headers.ContentLength ?? 0;
            var fileName = Path.GetFileName(new Uri(entity.DownloadUrl).AbsolutePath);

            return new AssetMatch(fileName, entity.DownloadUrl, size, AutoSelected: true);
        }

        return null;
    }

    public async Task<UpdateResult> DownloadAndInstallAsync(Guid dependencyId, AssetMatch asset, bool allowUnverified = false)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.Dependencies.FindAsync(dependencyId);
        if (entity is null)
            return new UpdateResult(false, null, "Dependency not found", null, UpdateOutcome.Failed);

        var moduleDep = FindModuleDependency(entity.ModuleId, entity.Name);
        if (moduleDep?.InstallPath is null)
            return new UpdateResult(false, null, "No install path configured", null, UpdateOutcome.Failed);

        // Use user-configured path if set, otherwise module default
        var installPath = await GetInstallPathAsync(entity.Name, entity.ModuleId) ?? moduleDep.InstallPath;

        // The new files would lie beside the foreign one, and the tool would not be started all the same.
        if (_resolver.Refusal(entity.Name, installPath) is { } refusal)
            return new UpdateResult(false, null, refusal.Message, null, UpdateOutcome.Failed);

        var needsAdbKill = entity.Name == "adb";
        var needsGo2RtcStop = entity.Name == "go2rtc";
        var startGo2Rtc = false;
        var tempDir = Path.Combine(Path.GetTempPath(), "ControlMenu", Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. Download
            var client = _httpFactory.CreateClient("dependency-updates");
            using var response = await client.GetAsync(asset.DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead);

            // Transport: the FINAL host (HttpClient follows redirects) against the allowlist, before
            // anything of the answer is read. The final address is not kept: a mirror may be gone
            // tomorrow, the address we asked is the one that leads to the next.
            var finalUri = response.RequestMessage?.RequestUri ?? new Uri(asset.DownloadUrl);
            if (moduleDep.AllowedHosts.Length > 0 && !TransportGuard.IsAllowedFinalUri(finalUri, moduleDep.AllowedHosts))
            {
                return new UpdateResult(false, null,
                    $"Blocked: download host not allowed ({finalUri.Host})", StaleUrlAction.Invalid,
                    UpdateOutcome.Failed);
            }

            if (!response.IsSuccessStatusCode)
            {
                entity.Status = DependencyStatus.UrlInvalid;
                await db.SaveChangesAsync();
                return new UpdateResult(false, null,
                    $"Download failed: HTTP {(int)response.StatusCode}", StaleUrlAction.Invalid,
                    UpdateOutcome.Failed);
            }

            // Download to temp
            var tempFile = Path.Combine(tempDir, Path.GetFileName(asset.FileName));
            await using (var fs = File.Create(tempFile))
            {
                await response.Content.CopyToAsync(fs);
            }

            // 2b. Integrity: the hash of the download, before it is unpacked. If there is none to
            // compare with, the signatures decide (2d), for a tool that has them.
            var targetVersion = ResolveTargetVersion(entity, asset);
            var verification = await _verifier.VerifyAsync(tempFile, moduleDep, targetVersion, default);
            var signaturesDecide = verification.Tier == VerificationTier.Unverified && moduleDep.ExpectedSigner is not null;
            if (!signaturesDecide && Refusal(verification) is { } refused) return refused;

            // 2c. Extract
            var extractDir = Path.Combine(tempDir, "extracted");
            _extractor.Extract(tempFile, extractDir);

            // 3. Verify — find the executable in extracted dir and run version command
            var newExe = FindExecutable(extractDir, moduleDep);
            if (newExe is null)
                return new UpdateResult(false, null,
                    $"Could not find {moduleDep.ExecutableName} in extracted archive", null,
                    UpdateOutcome.Failed);
            var newFilesDir = Path.GetDirectoryName(newExe)!;

            // 2d. Before the new program runs: every program and DLL beside it and in the folders below,
            // because it can load them at its first start.
            if (signaturesDecide)
            {
                var programs = Directory.GetFiles(newFilesDir, "*", SearchOption.AllDirectories)
                    .Where(f => f == newExe || Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".dll")
                    .ToList();
                if (Refusal(_verifier.VerifySignatures(programs, moduleDep)) is { } wronglySigned) return wronglySigned;
            }

            // Our files go over those of the download before the new program runs at all, and are
            // copied into the tool's folder with the others.
            OwnToolFiles.Put(moduleDep, newFilesDir);

            var versionParts = moduleDep.VersionCommand.Split(' ', 2);
            var verifyArgs = versionParts.Length > 1 ? versionParts[1] : null;
            var verifyResult = await _executor.ExecuteWithLimitAsync(newExe, verifyArgs);
            if (verifyResult.ExitCode != 0)
                return new UpdateResult(false, null,
                    $"New binary verification failed: {verifyResult.StandardError}", null,
                    UpdateOutcome.Failed);

            var newVersion = ReadVersion(verifyResult, moduleDep.VersionPattern);
            if (newVersion is null)
                return new UpdateResult(false, null,
                    $"The new {moduleDep.Name} does not tell its version, so it was not installed", null,
                    UpdateOutcome.Failed);

            // 4. Swap — stop processes that lock the binary, then exchange the files
            if (needsAdbKill)
            {
                _logger.LogInformation("Stopping ADB server before updating adb");
                try
                {
                    await _executor.ExecuteResolvedAsync(_resolver, "android-devices", "adb", "kill-server");
                }
                catch (DependencyNotInstalledException)
                {
                    // adb not installed — nothing to kill. Continue with the install/swap.
                }
                await Task.Delay(500);
            }

            if (needsGo2RtcStop && _go2Rtc.IsRunning)
            {
                _logger.LogInformation("Stopping go2rtc before updating");
                await _go2Rtc.StopAsync();
                startGo2Rtc = true;
                await Task.Delay(500);
            }

            Directory.CreateDirectory(installPath);

            // All files that lie beside the program (e.g., in platform-tools/), or none of them
            ToolFileExchange.Replace(installPath, FilesToInstall(newExe));
            if (OwnToolFiles.IsAppFolder(moduleDep, installPath)) DeleteCopyOfOldVersions(Path.Combine(installPath, Path.GetFileName(newExe)));

            // 5. Update DB
            entity.InstalledVersion = newVersion;
            entity.LatestKnownVersion = newVersion;
            entity.Status = DependencyStatus.UpToDate;
            entity.LastChecked = DateTime.UtcNow;
            await db.SaveChangesAsync();

            // Also when it did not run before: a version that is too old is not started.
            startGo2Rtc = needsGo2RtcStop;
            return new UpdateResult(true, newVersion, null, null);

            // A failed check ends the update, also with "Install anyway"; no check at all asks for it.
            UpdateResult? Refusal(VerificationResult check)
            {
                if (check.Verified) return null;
                if (check.Tier != VerificationTier.Unverified)
                    return new UpdateResult(false, null,
                        $"Integrity check failed: {check.Detail}", null, UpdateOutcome.Failed);
                return allowUnverified ? null : new UpdateResult(false, null,
                    "Update could not be cryptographically verified", null,
                    UpdateOutcome.NeedsUnverifiedConfirmation,
                    ConfirmTool: entity.Name, ConfirmVersion: targetVersion, ConfirmHost: finalUri.Host,
                    ConfirmMissingSigner: moduleDep.ExpectedSigner,
                    ConfirmChecksumPublished: moduleDep.Checksum is not null,
                    ConfirmChecksumProblem: check.ChecksumProblem,
                    ConfirmSignatureProblem: check.SignatureProblem);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to install update for {Name}", entity.Name);
            return new UpdateResult(false, null, ex.Message, null, UpdateOutcome.Failed);
        }
        finally
        {
            if (startGo2Rtc)
            {
                _logger.LogInformation("Starting go2rtc after update");
                _go2Rtc.Restart();
            }
            try { Directory.Delete(tempDir, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    public async Task<IReadOnlyList<DependencyScanResult>> ScanForDependenciesAsync()
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var existing = await db.Dependencies.ToListAsync();
        var results = new List<DependencyScanResult>();

        foreach (var module in _modules)
        {
            foreach (var dep in module.Dependencies)
            {
                var entity = existing.FirstOrDefault(e =>
                    e.ModuleId == module.Id && e.Name == dep.Name);

                if (entity?.InstalledVersion is not null)
                {
                    results.Add(new DependencyScanResult(
                        dep.Name, module.Id, Found: true,
                        Path: null, Version: entity.InstalledVersion,
                        Source: "Previously configured"));
                    continue;
                }

                results.Add(new DependencyScanResult(
                    dep.Name, module.Id, Found: false,
                    Path: null, Version: null,
                    Source: "Not found"));
            }
        }

        return results;
    }

    public async Task<DependencyScanResult?> ValidateManualPathAsync(string name, string moduleId, string executablePath)
    {
        if (!File.Exists(executablePath))
            return null;

        var dep = _modules
            .Where(m => m.Id == moduleId)
            .SelectMany(m => m.Dependencies)
            .FirstOrDefault(d => d.Name == name);
        if (dep is null || _resolver.Refusal(name, Path.GetDirectoryName(Path.GetFullPath(executablePath))!) is not null) return null;

        // Run the version command using the manual path as the executable
        var parts = dep.VersionCommand.Split(' ', 2);
        var args = parts.Length > 1 ? parts[1] : null;

        try
        {
            var result = await _executor.ExecuteWithLimitAsync(executablePath, args);
            if (result.ExitCode != 0) return null;

            var version = ReadVersion(result, dep.VersionPattern);
            if (version is null) return null;

            // Persist to DB so future scans find it as "Previously configured"
            using var db = await _dbFactory.CreateDbContextAsync();
            var entity = await db.Dependencies.FirstOrDefaultAsync(e =>
                e.ModuleId == moduleId && e.Name == name);
            if (entity is not null)
            {
                entity.InstalledVersion = version;
                await db.SaveChangesAsync();
            }

            return new DependencyScanResult(name, moduleId, Found: true,
                Path: executablePath, Version: version, Source: "Manual");
        }
        catch
        {
            return null;
        }
    }

    // --- Private helpers ---

    private async Task<string?> GetInstalledVersionAsync(ModuleDependency dep, string? moduleId = null)
    {
        if (moduleId is null || dep.InstallPath is null)
            return null; // No local install path declared — we can't (and won't) check PATH.

        var parts = dep.VersionCommand.Split(' ', 2);
        var args = parts.Length > 1 ? parts[1] : null;

        var customPath = await _config.GetSettingAsync($"dep-path-{dep.Name}");
        var installDir = InstallPathResolver.Resolve(dep.InstallPath, customPath);

        var exeName = InstallPathResolver.WithExecutableSuffix(dep.ExecutableName);

        var localExe = Path.Combine(installDir, exeName);
        if (!File.Exists(localExe) || _resolver.Refusal(dep.Name, installDir) is not null || !SetOwnFilesRight(dep, installDir))
            return null;

        try
        {
            var localResult = await _executor.ExecuteWithLimitAsync(localExe, args);
            if (localResult.ExitCode == 0)
                return ReadVersion(localResult, dep.VersionPattern);
        }
        catch { /* binary exists but failed to run */ }

        return null;
    }

    /// <summary>
    /// Puts our files into the folder of an installed tool again if they are missing or differ, e.g.
    /// because this version of Control Menu brings newer ones. A folder the user chose is not changed.
    /// </summary>
    /// <returns>Whether the tool may be started.</returns>
    private bool SetOwnFilesRight(ModuleDependency dep, string toolDir)
    {
        if (OwnToolFiles.AreInPlace(dep, toolDir)) return true;

        var names = string.Join(", ", dep.OwnFiles.Keys);
        if (!OwnToolFiles.IsAppFolder(dep, toolDir))
        {
            _logger.LogWarning("{Name} in {Dir} runs without the {Files} of Control Menu, because this folder was chosen by the user",
                dep.Name, toolDir, names);
            return true;
        }

        try
        {
            OwnToolFiles.Put(dep, toolDir);
            _logger.LogInformation("Put the {Files} of Control Menu beside {Name}", names, dep.Name);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not put the {Files} of Control Menu beside {Name} in {Dir}: it is not started", names, dep.Name, toolDir);
            return false;
        }
    }

    /// <summary>go2rtc 1.9.14 writes its version to the output, newer ones to the error text.</summary>
    private static string? ReadVersion(CommandResult result, string pattern) =>
        ExtractVersion(result.StandardOutput, pattern) ?? ExtractVersion(result.StandardError, pattern);

    private static string? ExtractVersion(string output, string pattern)
    {
        var match = Regex.Match(output, pattern);
        if (!match.Success) return null;

        // If multiple capture groups (e.g., major.minor.micro), join them
        if (match.Groups.Count > 2)
        {
            return string.Join(".",
                Enumerable.Range(1, match.Groups.Count - 1)
                    .Select(i => match.Groups[i].Value));
        }

        return match.Groups[1].Value;
    }

    private async Task CheckGitHubVersionAsync(Dependency entity, ModuleDependency moduleDep)
    {
        if (moduleDep.GitHubRepo is null) return;

        using var doc = await FetchGitHubReleaseAsync(moduleDep.GitHubRepo);
        if (VersionOfRelease(doc) is not { Length: > 0 } tag)
            throw new InvalidOperationException($"Could not look for updates: the newest release of {moduleDep.GitHubRepo} names no version");

        entity.LatestKnownVersion = tag;
        entity.Status = CompareVersions(entity.InstalledVersion, entity.LatestKnownVersion) < 0
            ? DependencyStatus.UpdateAvailable
            : DependencyStatus.UpToDate;
    }

    private async Task CheckDirectUrlVersionAsync(Dependency entity, ModuleDependency moduleDep)
    {
        if (moduleDep.VersionCheckUrl is null || moduleDep.VersionCheckPattern is null)
        {
            // Pinned: the download URL names the only version that will ever be installed, so that
            // IS the latest. Derived on every check rather than remembered -- LatestKnownVersion
            // was written only by an install or a version-check scrape, and a pinned dependency
            // has neither, so a wrong value written once ("1.16.") sat on the row indefinitely
            // and the UI presented it as fact. No version in the URL leaves the column empty.
            var pinned = moduleDep.DownloadUrl is null ? null : VersionFromFileName(moduleDep.DownloadUrl);
            entity.LatestKnownVersion = pinned;
            entity.Status = pinned is not null && CompareVersions(entity.InstalledVersion, pinned) < 0
                ? DependencyStatus.UpdateAvailable
                : DependencyStatus.UpToDate;
            return;
        }

        var client = _httpFactory.CreateClient("dependency-updates");
        var content = await client.GetStringAsync(moduleDep.VersionCheckUrl);

        var match = Regex.Match(content, moduleDep.VersionCheckPattern, RegexOptions.Singleline);
        if (!match.Success)
        {
            if (moduleDep.SourceType != UpdateSourceType.DirectUrl) return;
            throw new InvalidOperationException($"Could not look for updates: {moduleDep.VersionCheckUrl} names no version");
        }

        string latestVersion;
        if (match.Groups.Count > 2)
            latestVersion = string.Join(".",
                Enumerable.Range(1, match.Groups.Count - 1).Select(i => match.Groups[i].Value));
        else
            latestVersion = match.Groups[1].Value;

        var status = CompareVersions(entity.InstalledVersion, latestVersion) < 0
            ? DependencyStatus.UpdateAvailable
            : DependencyStatus.UpToDate;

        // Resolve versioned download URL from template (e.g., Node.js dist)
        // Skip for Manual deps — they have no download URL to construct.
        if (moduleDep.SourceType == UpdateSourceType.DirectUrl && moduleDep.DownloadUrlTemplate is not null)
        {
            entity.DownloadUrl = moduleDep.DownloadUrlTemplate.Replace("{version}", latestVersion);
        }
        // The address of the new version is on the page. Without it the row stays as it was.
        else if (moduleDep.SourceType == UpdateSourceType.DirectUrl
            && status == DependencyStatus.UpdateAvailable
            && moduleDep.DownloadUrl is not null)
        {
            entity.DownloadUrl = BuildVersionedDownloadUrl(content, moduleDep)
                ?? throw new InvalidOperationException($"Could not look for updates: {moduleDep.VersionCheckUrl} does not list the file");
        }

        entity.LatestKnownVersion = latestVersion;
        entity.Status = status;
    }

    /// <summary>
    /// The address of the newest file from the product list on sqlite's page, or null if it is not there:
    /// the path has the year of the release in it, so it cannot be known before. The host is always
    /// sqlite.org. <paramref name="dep"/>'s <c>AssetPattern</c>, or sqlite-tools for this system, names the
    /// file. Only sqlite3 comes here.
    /// </summary>
    internal static string? BuildVersionedDownloadUrl(string page, ModuleDependency dep)
    {
        var platform = OperatingSystem.IsWindows() ? "win" : "linux";
        var pattern = dep.AssetPattern is { Length: > 0 } declared ? declared : $@"sqlite-tools-{platform}-x64-\d+\.zip";
        var path = UpstreamChecksum.SqliteProducts(page).FirstOrDefault(p => Regex.IsMatch(p.File, $@"\A(?:{pattern})\z")).Path;
        return path is null ? null : "https://sqlite.org/" + path;
    }

    private async Task<AssetMatch?> ResolveGitHubAssetAsync(ModuleDependency moduleDep)
    {
        using var doc = await FetchGitHubReleaseAsync(moduleDep.GitHubRepo!);

        var basePattern = moduleDep.AssetPattern ?? moduleDep.ExecutableName;

        // An explicit AssetPattern already pins the platform -- ImageMagick encodes it as
        // "-Q8-x64", vtracer as "x86_64-pc-windows-msvc" -- so the platform-token check must not
        // second-guess it. It used to apply unconditionally, and since neither name contains
        // "win64" it vetoed both assets: their patterns matched, no asset resolved, and the two
        // imaging tools could never be installed or updated in-app. The token remains the
        // heuristic for dependencies that declare no pattern and fall back to matching on the bare
        // executable name, where an asset for the wrong OS could otherwise be selected.
        var requirePlatformToken = string.IsNullOrEmpty(moduleDep.AssetPattern);
        var platformToken = GetPlatformToken();

        var matches = new List<AssetMatch>();
        if (doc.RootElement.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString();
                var url = asset.GetProperty("browser_download_url").GetString();
                var size = asset.GetProperty("size").GetInt64();
                if (name is null || url is null) continue;

                if (Regex.IsMatch(name, basePattern)
                    && (!requirePlatformToken || name.Contains(platformToken)))
                {
                    matches.Add(new AssetMatch(name, url, size, AutoSelected: true, VersionOfRelease(doc)));
                }
            }
        }

        if (matches.Count == 1)
            return matches[0];

        if (matches.Count > 1)
            return matches[0] with { AutoSelected = false };

        return null;
    }

    private static string? VersionOfRelease(System.Text.Json.JsonDocument release) =>
        release.RootElement.TryGetProperty("tag_name", out var tag) ? tag.GetString()?.TrimStart('v') : null;

    private async Task<System.Text.Json.JsonDocument> FetchGitHubReleaseAsync(string repo)
    {
        var client = _httpFactory.CreateClient("github-api");
        var url = $"https://api.github.com/repos/{repo}/releases/latest";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Accept", "application/vnd.github+json");
        request.Headers.Add("User-Agent", "ControlMenu");

        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        var stream = await response.Content.ReadAsStreamAsync();
        return await System.Text.Json.JsonDocument.ParseAsync(stream);
    }

    private static string GetPlatformToken()
    {
        if (OperatingSystem.IsWindows())
            return System.Runtime.InteropServices.RuntimeInformation.OSArchitecture ==
                   System.Runtime.InteropServices.Architecture.X64 ? "win64" : "win32";
        if (OperatingSystem.IsLinux())
            return "linux-x86_64";
        return "unknown";
    }

    private ModuleDependency? FindModuleDependency(string moduleId, string name)
    {
        return _modules
            .FirstOrDefault(m => m.Id == moduleId)
            ?.Dependencies
            .FirstOrDefault(d => d.Name == name);
    }

    public bool CanAutoInstall(string name, string moduleId)
    {
        var dep = FindModuleDependency(moduleId, name);
        return dep?.InstallPath is not null && dep.SourceType != UpdateSourceType.Manual;
    }

    public string? GetInstallPath(string name, string moduleId)
    {
        // Check for user-configured override first (sync read — cached by ConfigurationService)
        return FindModuleDependency(moduleId, name)?.InstallPath;
    }

    public async Task<string?> GetInstallPathAsync(string name, string moduleId)
    {
        var dep = FindModuleDependency(moduleId, name);
        if (dep?.InstallPath is null) return dep?.InstallPath;

        var custom = await _config.GetSettingAsync($"dep-path-{name}");
        return InstallPathResolver.Resolve(dep.InstallPath, custom);
    }

    public async Task SetInstallPathAsync(string name, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            await _config.DeleteSettingAsync($"dep-path-{name}");
            return;
        }

        var defaultInstallPath = _modules
            .SelectMany(m => m.Dependencies)
            .FirstOrDefault(d => d.Name == name)?.InstallPath;

        var toStore = defaultInstallPath is null
            ? path
            : InstallPathResolver.Encode(path, defaultInstallPath);

        await _config.SetSettingAsync($"dep-path-{name}", toStore);
    }

    /// <summary>
    /// Clears any <c>dep-path-{name}</c> override whose configured directory has no existing parent
    /// (e.g., the repo was renamed/moved and the override still points at the old absolute path).
    /// Relative overrides resolve against the current <c>DepsRoot</c> and are not affected.
    /// </summary>
    private async Task ValidateInstallPathOverridesAsync()
    {
        foreach (var module in _modules)
        {
            foreach (var dep in module.Dependencies)
            {
                if (dep.InstallPath is null) continue;

                var stored = await _config.GetSettingAsync($"dep-path-{dep.Name}");
                if (string.IsNullOrWhiteSpace(stored)) continue;

                var resolved = InstallPathResolver.Resolve(dep.InstallPath, stored);
                if (!InstallPathResolver.IsParentMissing(resolved)) continue;

                _logger.LogWarning(
                    "Clearing stale install-path override for {Name}: {Path} (parent directory does not exist)",
                    dep.Name, resolved);
                await _config.DeleteSettingAsync($"dep-path-{dep.Name}");
            }
        }
    }

    public bool IsConfigurable(string name, string moduleId)
    {
        var dep = FindModuleDependency(moduleId, name);
        return dep?.InstallPath is not null;
    }

    /// <summary>
    /// Compares the numbers before a dash first. If they are equal, what is behind the dash decides: a
    /// number counts up (ImageMagick: 7.1.2-25, 7.1.2-26), a word is a version before the final one
    /// (vtracer: 1.0.0-alpha.3, 1.0.0). A tool that is not installed is older than everything.
    /// </summary>
    private static int CompareVersions(string? installed, string? latest)
    {
        if (installed is null || latest is null) return -1;

        var (a, aRest) = SplitAtDash(installed);
        var (b, bRest) = SplitAtDash(latest);
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var difference = NumberAt(a, i).CompareTo(NumberAt(b, i));
            if (difference != 0) return difference;
        }

        return Rank(aRest) != Rank(bRest) ? Rank(aRest).CompareTo(Rank(bRest)) : CompareRests(aRest, bRest);

        static (string[] Numbers, string[] BehindDash) SplitAtDash(string version)
        {
            var parts = version.Split('+')[0].Split('-', 2);
            return (parts[0].Split('.'), parts.Length > 1 ? parts[1].Split('.') : []);
        }

        static long NumberAt(string[] parts, int i) => i < parts.Length && long.TryParse(parts[i], out var n) ? n : 0;

        static int Rank(string[] rest) => rest.Length == 0 ? 0 : long.TryParse(rest[0], out _) ? 1 : -1;

        // As in SemVer: numbers as numbers, words by the alphabet, the longer one is newer.
        static int CompareRests(string[] a, string[] b)
        {
            for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                var numbers = (long.TryParse(a[i], out var x), long.TryParse(b[i], out var y));
                var difference = numbers switch
                {
                    (true, true) => x.CompareTo(y),
                    (false, false) => string.CompareOrdinal(a[i], b[i]),
                    (true, false) => -1,
                    (false, true) => 1
                };
                if (difference != 0) return difference;
            }
            return a.Length.CompareTo(b.Length);
        }
    }

    /// <summary>All files that lie beside the new program, itself last: an update that is cut off in the
    /// middle still shows the old version, and is offered again.</summary>
    internal static List<(string Source, string Name)> FilesToInstall(string newExe) =>
        Directory.GetFiles(Path.GetDirectoryName(newExe)!).OrderBy(file => file == newExe)
            .Select(file => (file, Path.GetFileName(file))).ToList();

    /// <summary>Up to 1.3.1 an update left the old program as .bak. In a folder that the user chose such a
    /// file could be theirs, so it is only looked for in the app's own.</summary>
    private static void DeleteCopyOfOldVersions(string exe)
    {
        try { File.Delete(exe + ".bak"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the next update tries again */ }
    }

    /// <summary>Finds the program of the tool in an unpacked download. If it has another name there, it
    /// gets the one under which it is installed.</summary>
    private static string? FindExecutable(string dir, ModuleDependency dep)
    {
        var exe = InstallPathResolver.WithExecutableSuffix(dep.ExecutableName);
        foreach (var name in (string[])[exe, .. dep.NamesInDownload])
        {
            var found = Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault();
            if (found is null) continue;
            if (name == exe) return found;

            var renamed = Path.Combine(Path.GetDirectoryName(found)!, exe);
            File.Move(found, renamed);
            return renamed;
        }
        return null;
    }

    /// <summary>
    /// Resolves the version string of the update being installed WITHOUT executing the
    /// downloaded binary (the whole point of the integrity check is to verify before running).
    ///
    /// The returned string is the lookup key for <see cref="ModuleDependency.KnownHashes"/>, so
    /// Task 8 KnownHashes entries MUST use the same normalization:
    ///   • GitHub source: GitHub tag with 'v' prefix stripped (e.g. "36.0.0"), matches
    ///     <see cref="CheckGitHubVersionAsync"/> which stores TrimStart('v') in LatestKnownVersion.
    ///   • DirectUrl source: version-check URL pattern result as-is.
    ///
    /// Priority:
    ///   1. asset.Version — of the very release the file was found in (GitHub). There may be a newer one
    ///      than at the last check.
    ///   2. entity.LatestKnownVersion — set by CheckDependencyAsync from the source.
    ///   3. Version regex from the asset filename — fallback when no prior check has run.
    ///   4. entity.InstalledVersion — last resort; this is the OLD version, so the KnownHashes
    ///      lookup will almost certainly miss, and the verifier falls through to Unverified
    ///      (correct fail-closed behavior — no hash → not pinned-verified).
    /// </summary>
    private static string ResolveTargetVersion(Dependency entity, AssetMatch asset)
    {
        if (asset.Version is not null)
            return asset.Version;

        // The version recorded during CheckDependencyAsync.
        if (entity.LatestKnownVersion is not null)
            return entity.LatestKnownVersion;

        // Fallback: parse the version from the asset filename (e.g., "adb-36.0.0-windows.zip").
        if (VersionFromFileName(asset.FileName) is { } versionInName)
            return versionInName;

        // Last resort: the installed (old) version — will fail-closed to Unverified for a new version.
        return entity.InstalledVersion ?? "unknown";
    }

    /// <summary>
    /// The dotted version embedded in an asset file name or download URL -- "36.0.0" from
    /// <c>adb-36.0.0-windows.zip</c>, "1.16" from <c>potrace-1.16.win64.zip</c> -- or null when
    /// there is none. Digits and interior dots only: the previous pattern, <c>\d+\.\d+[\.\d]*</c>,
    /// also took the dot before <c>win64</c> and produced "1.16.", which is not a KnownHashes
    /// key, so the integrity check fell through to Unverified for a version it had a hash for.
    /// </summary>
    internal static string? VersionFromFileName(string fileNameOrUrl)
    {
        var match = Regex.Match(fileNameOrUrl, @"(\d+(?:\.\d+)+)");
        return match.Success ? match.Groups[1].Value : null;
    }
}
