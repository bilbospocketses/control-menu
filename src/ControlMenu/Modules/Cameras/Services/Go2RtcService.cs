using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ControlMenu.Common.Files;
using ControlMenu.Common.Paths;
using ControlMenu.Services;

namespace ControlMenu.Modules.Cameras.Services;

/// <summary>Why go2rtc was not started. The camera page has a text for each.</summary>
public enum Go2RtcProblem
{
    None,
    /// <summary>Older than the first version that knows the settings that keep others out.</summary>
    TooOld,
    VersionUnknown,
    /// <summary>Too old, and putting the bundled one in its place failed.</summary>
    ReplacementFailed,
    /// <summary>Another program has port 1984.</summary>
    PortTaken,
    /// <summary>Something of another Windows account lies in its folder: <see cref="IGo2RtcService.ForeignFile"/>.</summary>
    ForeignFile,
}

public interface IGo2RtcService
{
    bool IsRunning { get; }
    /// <summary>What kept the last start from happening, or None.</summary>
    Go2RtcProblem Problem { get; }
    /// <summary>The file or folder behind <see cref="Go2RtcProblem.ForeignFile"/>.</summary>
    string? ForeignFile { get; }
    string BaseUrl { get; }
    Task RegenerateConfigAsync();
    Task StopAsync();
    void Restart();
}

public class Go2RtcService : IHostedService, IDisposable, IGo2RtcService
{
    /// <summary>The first go2rtc that knows <c>app.modules</c> and <c>api.allow_paths</c>. Older ones
    /// ignore them without a word, so they are never started.</summary>
    private static readonly Version MinimumVersion = new(1, 9, 12);

    /// <summary>SHA-256 of the go2rtc.exe that the installer bundles. The same value is in
    /// scripts/dependencies/fetch-go2rtc.ps1; a test keeps the two together.</summary>
    internal virtual string BundledSha256 => "923d57252e8139a69c52e4acc1e399a640244a8ef457fd9b7267a25847d68f8c";

    private readonly ICameraChangeNotifier _cameraNotifier;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<Go2RtcService> _logger;
    private readonly string _streamsFile;
    private readonly string _ownDir;
    private readonly string _bundledDir;
    private readonly object _lock = new();
    // One start at a time, whoever asks for it: app start, camera change, update, crash.
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private Process? _process;
    private int _crashCount;
    private DateTime _lastCrash = DateTime.MinValue;
    private bool _serviceReady;
    private bool _disposed;

    // Not "localhost": go2rtc listens on 127.0.0.1 only (Limits), and localhost can mean [::1].
    public string BaseUrl => "http://127.0.0.1:1984";
    public bool IsRunning => _serviceReady && _process is { HasExited: false };
    public Go2RtcProblem Problem { get; private set; }
    public string? ForeignFile { get; private set; }

    /// <summary>Whether a go2rtc of ours runs, ready or not. Tests stand in for it.</summary>
    internal virtual bool HelperRuns => _process is { HasExited: false };

    public Go2RtcService(
        IServiceScopeFactory scopeFactory,
        ILogger<Go2RtcService> logger,
        ICameraChangeNotifier cameraNotifier,
        IHostApplicationLifetime appLifetime,
        IDataPathResolver dataPathResolver)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        // go2rtc.yaml is written to the data-root config dir (outside current\) so that
        // go2rtc's spawned process does not hold a working-directory handle inside current\
        // during a Velopack swap (Gotcha 9). The binary is invoked with -config <absolutePath>
        // so it does not need to discover the config file from its working directory.
        _streamsFile = Path.Combine(dataPathResolver.GetConfigDir(), "go2rtc.yaml");
        _ownDir = Path.Combine(dataPathResolver.GetDependenciesDir(), "go2rtc");
        _bundledDir = Path.Combine(dataPathResolver.GetCurrentDir(), "seed", "dependencies", "go2rtc");
        _cameraNotifier = cameraNotifier;
        _cameraNotifier.CamerasChanged += OnCamerasChanged;

        // Belt-and-suspenders: IHostedService.StopAsync is the canonical stop
        // hook, but ApplicationStopping fires earlier in the host lifecycle and
        // ProcessExit catches non-graceful shutdowns (terminal close, debugger
        // stop, force-quit) that may skip IHostedService.StopAsync entirely.
        // All three call into the same idempotent KillProcess path.
        appLifetime.ApplicationStopping.Register(() =>
        {
            _disposed = true;
            _serviceReady = false;
            lock (_lock) { KillProcess(); }
        });
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            _disposed = true;
            _serviceReady = false;
            lock (_lock) { KillProcess(); }
        };
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _startGate.WaitAsync(cancellationToken);
        try
        {
            await StartHelperAsync(cancellationToken);
        }
        finally
        {
            _startGate.Release();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _disposed = true;
        _serviceReady = false;
        lock (_lock) { KillProcess(); }
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        return StopAsync(CancellationToken.None);
    }

    public void Restart() => _ = RestartAsync();

    private async Task RestartAsync()
    {
        _disposed = false;
        _crashCount = 0;
        await _startGate.WaitAsync();
        try
        {
            await StartHelperAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to restart go2rtc");
        }
        finally
        {
            _startGate.Release();
        }
    }

    public async Task RegenerateConfigAsync()
    {
        // Serialize all regeneration calls. Concurrent CamerasChanged events
        // (e.g., bulk camera scan adds 8 cameras in rapid succession) would
        // otherwise all pass the alive-check before any reached the lock,
        // then each would kill+spawn through the lock — leaking processes
        // any time a kill silently fails (handle is reset to null while the
        // OS-level process is still alive).
        await _startGate.WaitAsync();
        try
        {
            // GenerateConfigAsync now returns false when the YAML is unchanged,
            // letting us skip the restart entirely for liveness-triggered
            // CamerasChanged events that don't actually change go2rtc's view
            // of the world.
            var changed = await GenerateConfigAsync();
            if (!changed) return;

            if (HelperRuns)
            {
                _logger.LogInformation("Restarting go2rtc after config change");
                _crashCount = 0;
                await StartHelperAsync();
            }
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>
    /// Builds a go2rtc stream line with <b>percent-encoded</b> credentials, or returns null with a
    /// <paramref name="skipReason"/> if the camera should be skipped. Credentials are encoded so a
    /// password containing @ : / or whitespace can't restructure the RTSP URL or inject a YAML line;
    /// a host that itself carries whitespace/quotes is rejected. The stored URL came from the device,
    /// so only its path, query and port are used: the host is always the camera's own address, and
    /// only rtsp/rtsps is accepted (other go2rtc schemes fetch from elsewhere or start programs).
    /// <c>internal</c> for unit tests.
    /// </summary>
    internal static string? TryBuildStreamLine(
        string? rtspStreamUrl, string ipAddress, int port, string username, string password, out string? skipReason)
    {
        skipReason = null;
        string scheme = "rtsp", pathAndQuery = string.Empty;
        var resolvedPort = port;
        if (!string.IsNullOrEmpty(rtspStreamUrl))
        {
            if (!Uri.TryCreate(rtspStreamUrl, UriKind.Absolute, out var uri))
            {
                skipReason = "invalid RtspStreamUrl";
                return null;
            }
            if (uri.Scheme is not ("rtsp" or "rtsps"))
            {
                skipReason = $"stream address of type '{uri.Scheme}' is not supported (only rtsp and rtsps)";
                return null;
            }
            scheme = uri.Scheme;
            // Uri knows no default port for rtsp: without one in the URL, Port is -1.
            if (uri.Port > 0) resolvedPort = uri.Port;
            pathAndQuery = uri.PathAndQuery;
        }

        var host = ipAddress.Trim();
        if (!host.StartsWith('[') && Uri.CheckHostName(host) == UriHostNameType.IPv6)
            host = $"[{host}]";

        if (host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '"'))
        {
            skipReason = "invalid host in stream config";
            return null;
        }

        // Without a user name there is no login: ":@" would be one with an empty name.
        var login = username.Length == 0 ? "" : $"{Uri.EscapeDataString(username)}:{Uri.EscapeDataString(password)}@";
        return $"{scheme}://{login}{host}:{resolvedPort}{pathAndQuery}";
    }

    /// <summary>
    /// The fixed settings of go2rtc. go2rtc's API is not made for strangers, and it asks for no
    /// password. So it listens on this computer only, and, because web pages in the user's browser
    /// are on this computer too, it runs only the modules and answers only the paths that the camera
    /// page needs: "/" is go2rtc's name for all its pages, "/api/ws" carries the picture. go2rtc's own
    /// defaults open 1984, 8554 and 8555 on every address, so each one is named here.
    /// <c>modules</c> and <c>allow_paths</c> need go2rtc 1.9.12; older versions ignore them silently.
    /// If port 8555 is taken, go2rtc takes free ports instead: <c>ips</c> keeps them on this address.
    /// <para>
    /// They go on the command line and not into the file, because go2rtc only warns about a file that it
    /// cannot read, and goes on with its defaults. They come after the file: the last value wins. As they
    /// begin with a brace, go2rtc takes them as text. No double quotes, which Windows would need escaped.
    /// </para>
    /// <para>
    /// The empty ones are empty by default too. They are named because a value in the file would stay:
    /// more places to listen (<c>tls_listen</c>, <c>unix_listen</c>), a folder to give out
    /// (<c>static_dir</c>), web pages from elsewhere (<c>origin</c>), more addresses for the picture
    /// (<c>candidates</c>). What can only close more, such as a password, is not named.
    /// </para>
    /// <c>internal</c> for unit tests.
    /// </summary>
    internal const string Limits =
        "{app: {modules: [api, ws, rtsp, webrtc, mp4, mjpeg]}, " +
        "api: {listen: '127.0.0.1:1984', allow_paths: ['/', '/api/ws'], " +
        "tls_listen: '', unix_listen: '', static_dir: '', origin: ''}, " +
        "rtsp: {listen: ''}, " +
        "webrtc: {listen: '127.0.0.1:8555', candidates: [], ice_servers: [], filters: {loopback: true, ips: ['127.0.0.1']}}}";

    /// <summary>
    /// The text of go2rtc.yaml: the cameras and nothing else. Part of an address comes from the camera, so
    /// each one is a quoted text, in which only the quote itself has a meaning.
    /// <c>internal</c> for unit tests.
    /// </summary>
    internal static string BuildConfig(IEnumerable<(Guid CameraId, string StreamLine)> streams)
    {
        var sb = new StringBuilder();
        sb.AppendLine("streams:");
        foreach (var (cameraId, streamLine) in streams)
            sb.AppendLine($"  camera-{cameraId:N}: '{streamLine.Replace("'", "''")}'");
        return sb.ToString();
    }

    /// <summary>Builds the go2rtc YAML and writes it to disk only if it
    /// differs from what's already there. Returns true if the file was
    /// written (config genuinely changed), false if the new content matched
    /// what was on disk (no-op skip — caller can avoid the kill+spawn).</summary>
    private async Task<bool> GenerateConfigAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        var cameraService = scope.ServiceProvider.GetRequiredService<ICameraService>();

        var cameras = await cameraService.GetEnabledAsync();
        var streams = new List<(Guid CameraId, string StreamLine)>();

        foreach (var cam in cameras)
        {
            var creds = await cameraService.GetCredentialsAsync(cam.Id);
            if (creds is null)
            {
                // Never a stream without a login instead: the camera would refuse it, and nobody would know why.
                _logger.LogWarning("Camera {Name} ({Id}) skipped - {Reason}", cam.Name, cam.Id,
                    await cameraService.IsLoginUnreadableAsync(cam.Id) ? "its login cannot be read by this account" : "half of its login is missing");
                continue;
            }
            var (username, password) = creds.Value;
            var streamLine = TryBuildStreamLine(cam.RtspStreamUrl, cam.IpAddress, cam.Port, username, password, out var skipReason);
            if (streamLine is null)
            {
                _logger.LogWarning("Camera {Name} ({Id}) skipped — {Reason}", cam.Name, cam.Id, skipReason);
                continue;
            }

            streams.Add((cam.Id, streamLine));
        }

        var newContent = BuildConfig(streams);
        var configPath = _streamsFile;

        // Skip the file write AND the downstream kill+spawn if the config is
        // unchanged. Liveness probes fire ICameraChangeNotifier.CamerasChanged
        // on every successful tick (so the Settings UI status dots refresh),
        // which triggers RegenerateConfigAsync. LastSeen isn't part of the
        // go2rtc YAML, so most of these regen calls produce identical output.
        // Pre-fix this caused N kill+spawn cycles per liveness interval; with
        // KillProcess silent failures sprinkled in, hundreds of zombies could
        // accumulate over a long session.
        if (File.Exists(configPath))
        {
            var existing = await File.ReadAllTextAsync(configPath);
            if (existing == newContent)
            {
                return false;
            }
        }

        await File.WriteAllTextAsync(configPath, newContent);
        _logger.LogInformation("Wrote go2rtc config with {Count} stream(s) to {Path}", cameras.Count, configPath);
        return true;
    }

    private void OnCamerasChanged() => _ = RegenerateAfterChangeAsync();

    // Nobody awaits this one, so an exception has to be logged here or it is lost.
    private async Task RegenerateAfterChangeAsync()
    {
        try
        {
            await RegenerateConfigAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply a camera change to go2rtc");
        }
    }

    internal async Task<string?> FindExecutableAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<IDependencyPathResolver>();
        try
        {
            return await resolver.ResolveAsync("cameras", "go2rtc");
        }
        catch (DependencyNotInstalledException)
        {
            return null;
        }
    }

    /// <summary>
    /// The one way go2rtc is started: ends the running one, checks the version, checks the port,
    /// writes the config and starts. If something is wrong it does not start, and
    /// <see cref="Problem"/> says what. The caller holds <see cref="_startGate"/>.
    /// </summary>
    private async Task StartHelperAsync(CancellationToken ct = default)
    {
        string? exePath;
        try
        {
            exePath = await FindExecutableAsync();
        }
        catch (ForeignToolFileException ex)
        {
            // Cameras off, but the app goes on: this also runs while the app starts.
            ForeignFile = ex.File;
            Problem = Go2RtcProblem.ForeignFile;
            _logger.LogError("{Reason}", ex.Message);
            return;
        }
        if (exePath is null)
        {
            Problem = Go2RtcProblem.None;
            _logger.LogWarning("go2rtc not installed under local dependencies — camera streaming unavailable");
            return;
        }

        _serviceReady = false;
        lock (_lock) { KillProcess(); }
        // Also those that never got the port: camera changes once left hundreds of them behind.
        EndStrayHelpers();

        Problem = await CheckVersionAsync(exePath, ct);
        if (Problem != Go2RtcProblem.None) return;

        if (await IsPortTakenAsync(ct))
        {
            // Not ended: after the sweep above it is most likely another program. go2rtc would keep
            // running without its port, and the camera page would show that other program.
            Problem = Go2RtcProblem.PortTaken;
            _logger.LogError("Port 1984 is in use by another program — go2rtc is not started");
            return;
        }

        // Always written right before the start, so go2rtc never runs with cameras that are not ours.
        try
        {
            await GenerateConfigAsync();
        }
        catch (Exception ex)
        {
            // Cameras off, but the app goes on: this also runs while the app starts.
            _logger.LogError(ex, "Could not write the settings of go2rtc — it is not started");
            return;
        }

        lock (_lock)
        {
            if (_disposed) return;
            SpawnProcess(exePath);
        }

        await WaitForReadyAsync(ct);
    }

    /// <summary>
    /// Refuses a go2rtc that would ignore the settings in <see cref="Limits"/>. An old one in
    /// the app's own folder is first replaced by the one that comes with the app; a folder the user
    /// chose is never changed.
    /// </summary>
    private async Task<Go2RtcProblem> CheckVersionAsync(string exePath, CancellationToken ct)
    {
        var version = await ReadVersionAsync(exePath, ct);
        if (version is not null && version < MinimumVersion)
        {
            var bundled = Path.Combine(_bundledDir, Path.GetFileName(exePath));
            if (!InstallPathResolver.IsUnder(exePath, _ownDir) || !File.Exists(bundled))
            {
                _logger.LogError("go2rtc {Version} is older than {Minimum} and is not started — reset its install path in Settings > Dependencies and restart Control Menu",
                    version, MinimumVersion);
                return Go2RtcProblem.TooOld;
            }

            try
            {
                ToolFileExchange.Replace(Path.GetDirectoryName(exePath)!, [bundled], HasBundledHash);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "go2rtc {Version} is too old and could not be replaced — it is not started", version);
                return Go2RtcProblem.ReplacementFailed;
            }
            _logger.LogInformation("Replaced go2rtc {Version} with the one that comes with Control Menu", version);
            await RefreshDependencyListAsync();
            version = await ReadVersionAsync(exePath, ct);
        }

        if (version is null || version < MinimumVersion)
        {
            _logger.LogError("Could not tell which go2rtc version is installed — it is not started");
            return Go2RtcProblem.VersionUnknown;
        }
        return Go2RtcProblem.None;
    }

    private async Task<Version?> ReadVersionAsync(string exePath, CancellationToken ct)
    {
        // A program that never answers is ended after the time that all bundled tools get.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ResolvedExecutorExtensions.DefaultCommandTimeout);
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var executor = scope.ServiceProvider.GetRequiredService<ICommandExecutor>();
            // Not ExecuteResolvedAsync: that looks the path up again, and the user may have changed it in
            // the meantime. The file that is asked has to be the file that is started.
            var result = await executor.ExecuteAsync(exePath, "--version", cancellationToken: limit.Token);
            if (result.ExitCode != 0) return null;
            // 1.9.14 writes it to the output, 1.11.0 to the error text.
            return FindVersion(result.StandardOutput) ?? FindVersion(result.StandardError);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "go2rtc did not tell its version");
            return null;
        }
    }

    private static Version? FindVersion(string text)
    {
        var match = Regex.Match(text, @"go2rtc\s+version\s+(\d+\.\d+\.\d+)");
        return match.Success ? Version.Parse(match.Groups[1].Value) : null;
    }

    private bool HasBundledHash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file)).Equals(BundledSha256, StringComparison.OrdinalIgnoreCase);
    }

    // Settings > Dependencies read the old version when the app started.
    private async Task RefreshDependencyListAsync()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IDependencyManagerService>().SyncDependenciesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not refresh the dependency list after replacing go2rtc");
        }
    }

    /// <summary>How go2rtc is started. The command line holds no login and no camera.</summary>
    internal ProcessStartInfo StartInfoFor(string exePath)
    {
        // WorkingDirectory is anchored at the binary's own directory (Gotcha 9): go2rtc.exe
        // lives under <dataRoot>/dependencies/cameras/go2rtc/, which is outside current\.
        // The config file path is passed explicitly via -config so go2rtc does not need to
        // discover it from its working directory.
        var binaryDir = Path.GetDirectoryName(exePath)
            ?? throw new InvalidOperationException($"Cannot determine directory for go2rtc at: {exePath}");

        return new ProcessStartInfo
        {
            FileName = exePath,
            ArgumentList = { "-config", _streamsFile, "-config", Limits }, // the order matters, see Limits
            WorkingDirectory = binaryDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
    }

    internal virtual void SpawnProcess(string exePath)
    {
        // Must be called under _lock
        _process = new Process { StartInfo = StartInfoFor(exePath), EnableRaisingEvents = true };

        _process.OutputDataReceived += (_, e) => LogOutput(e.Data);
        _process.ErrorDataReceived += (_, e) => LogErrorOutput(e.Data);
        _process.Exited += OnProcessExited;
        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _logger.LogInformation("go2rtc started (PID {Pid})", _process.Id);
    }

    internal void LogOutput(string? line)
    {
        if (!string.IsNullOrEmpty(line)) _logger.LogDebug("go2rtc: {Line}", WithoutLogins(line));
    }

    internal void LogErrorOutput(string? line)
    {
        if (!string.IsNullOrEmpty(line)) _logger.LogWarning("go2rtc stderr: {Line}", WithoutLogins(line));
    }

    /// <summary>The addresses in a line without the user name and password in front of the last @.</summary>
    private static string WithoutLogins(string line) => Regex.Replace(line, @"://[^/\s]*@", "://***@");

    internal virtual async Task WaitForReadyAsync(CancellationToken ct = default)
    {
        using var http = new HttpClient();
        for (var i = 0; i < 30; i++)
        {
            if (ct.IsCancellationRequested || _disposed) return;
            try
            {
                var response = await http.GetAsync(BaseUrl, ct);
                if (response.IsSuccessStatusCode)
                {
                    _serviceReady = true;
                    _logger.LogInformation("go2rtc ready at {Url}", BaseUrl);
                    return;
                }
            }
            catch { /* not ready yet */ }
            await Task.Delay(500, ct);
        }

        _logger.LogWarning("go2rtc did not become ready within 15 seconds");
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        _serviceReady = false;
        _logger.LogWarning("go2rtc process exited");

        if (_disposed) return;

        var now = DateTime.UtcNow;
        if ((now - _lastCrash).TotalSeconds < 30)
        {
            _crashCount++;
        }
        else
        {
            _crashCount = 1;
        }
        _lastCrash = now;

        if (_crashCount <= 2)
        {
            _logger.LogInformation("Restarting go2rtc in 2 seconds (attempt {Count}/2)...", _crashCount);
            _ = RespawnAfterDelayAsync();
        }
        else
        {
            _logger.LogError("go2rtc crashed 3 times within 30s — giving up");
        }
    }

    // Respawn after the crash-backoff delay as a proper async task. The old
    // Task.Delay(...).ContinueWith(async _ => ...) produced a Task<Task> whose inner
    // faults were never observed; this is still fire-and-forget but exception-safe (#20).
    private async Task RespawnAfterDelayAsync()
    {
        try
        {
            await Task.Delay(2000);
            await RespawnAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to respawn go2rtc after crash");
        }
    }

    internal async Task RespawnAsync()
    {
        await _startGate.WaitAsync();
        try
        {
            // Stopped, or already started again by somebody else, in the meantime.
            if (_disposed || HelperRuns) return;
            await StartHelperAsync();
        }
        finally
        {
            _startGate.Release();
        }
    }

    private void KillProcess()
    {
        // Must be called under _lock
        if (_process is { HasExited: false })
        {
            var pid = _process.Id;

            // CRITICAL: detach the Exited handler before killing. Without this,
            // the intentional kill triggers OnProcessExited which can't tell
            // "we killed it" from "it crashed" and schedules a phantom respawn
            // 2 seconds later. That phantom couldn't bind port 1984 (the real
            // replacement was already spawned), but stayed alive anyway —
            // leaking +1 process per CRUD operation.
            _process.Exited -= OnProcessExited;

            try
            {
                _process.Kill(entireProcessTree: true);
                // Process.Kill is async at the OS level. Wait for confirmation
                // before returning; without this, the next SpawnProcess can
                // race with the dying instance and bind-fail on port 1984.
                if (!_process.WaitForExit(3000))
                {
                    _logger.LogWarning("go2rtc PID {Pid} did not exit within 3s of Kill; sweeping orphans defensively", pid);
                    EndStrayHelpers();
                }
                else
                {
                    _logger.LogInformation("go2rtc stopped (PID {Pid})", pid);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to kill go2rtc PID {Pid}; sweeping orphans defensively", pid);
                EndStrayHelpers();
            }
        }
        _process?.Dispose();
        _process = null;
    }

    /// <summary>Ends every go2rtc that runs from the app's own dependency folder, except _process:
    /// left over from a crash, or one that KillProcess could not confirm as gone. A go2rtc that runs
    /// from anywhere else belongs to the user and is left alone.</summary>
    private void EndStrayHelpers()
    {
        var ended = 0;
        foreach (var helper in FindRunningHelpers())
        {
            if (helper.Id == _process?.Id || helper.ExePath is null
                || !InstallPathResolver.IsUnder(helper.ExePath, _ownDir))
                continue;
            try
            {
                helper.End();
                ended++;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not end go2rtc PID {Pid} during the sweep", helper.Id);
            }
        }
        if (ended > 0)
        {
            _logger.LogWarning("Sweep ended {Count} stray go2rtc instance(s)", ended);
        }
    }

    internal sealed record RunningHelper(int Id, string? ExePath, Action End);

    internal virtual IReadOnlyList<RunningHelper> FindRunningHelpers()
    {
        var found = new List<RunningHelper>();
        // Process.GetProcessesByName expects the bare process name (no ".exe") on every OS.
        foreach (var process in Process.GetProcessesByName("go2rtc"))
        {
            using (process)
            {
                var id = process.Id;
                string? path;
                try { path = process.MainModule?.FileName; }
                catch { path = null; } // gone already, or not ours to look at
                found.Add(new RunningHelper(id, path, () => End(id)));
            }
        }
        return found;

        static void End(int id)
        {
            using var process = Process.GetProcessById(id);
            process.Kill(entireProcessTree: true);
            process.WaitForExit(2000);
        }
    }

    internal virtual async Task<bool> IsPortTakenAsync(CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", 1984, ct);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _cameraNotifier.CamerasChanged -= OnCamerasChanged;
        _disposed = true;
        _serviceReady = false;
        lock (_lock) { KillProcess(); }
        GC.SuppressFinalize(this);
    }
}
