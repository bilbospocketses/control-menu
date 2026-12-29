using ControlMenu.Common.Config;

namespace ControlMenu.Common.Logging;

/// <summary>
/// File logger for the Velopack launcher and tray helper. Ported from
/// ws-scrcpy-web/launcher/src/log.rs (HEAD 384c6fc).
///
/// Shape mirrors upstream's stateless design:
///   - NO Init/cached writer. Every Info/Error call resolves the path,
///     opens-appends-closes, AND writes to Console.Error.
///   - Path resolution per-call via LogPath() helper (private). Probes
///     <c>AppConfigPaths.DataRootFromEnv() + "/logs/launcher.log"</c> first;
///     falls back to <c>&lt;exeDir&gt;/launcher.log</c> if data_root unavailable.
///   - Best-effort everything: failed mkdir falls through; failed open silently
///     swallowed; logger never throws.
///   - Line format: "yyyy-MM-dd HH:mm:ss.fff [LEVEL] message" (LEVEL = INFO/ERROR,
///     no padding so [INFO] and [ERROR] differ in width — matches upstream).
///
/// CM-specific deltas vs. upstream:
///   - DateTimeOffset.UtcNow.ToString instead of upstream's hand-rolled civil_from_days
///     (env: .NET has the formatter built in; Rust avoids dragging in chrono).
///   - A limit of 10 MB, with one older file (launcher.log.1).
///   - Hold/WriteHeld: lines of the first moments of a start wait until the log folder has its rights.
///   - Console.Error.WriteLine instead of upstream's eprintln! (env: .NET equivalent).
///   - PathBuf → string (env).
/// </summary>
public static class LauncherLogger
{
    public static void Info(string msg) => Info(msg, AppConfigPaths.DataRootFromEnv());
    public static void Error(string msg) => Error(msg, AppConfigPaths.DataRootFromEnv());

    /// <summary>With the data folder handed in, which tests do: off Windows the environment names none.</summary>
    internal static void Info(string msg, string? dataRoot) => Append("INFO", msg, dataRoot);

    /// <inheritdoc cref="Info(string, string?)"/>
    internal static void Error(string msg, string? dataRoot) => Append("ERROR", msg, dataRoot);

    private static readonly Lock Gate = new();

    // Lines that wait for WriteHeld, in their order; null while nothing is held.
    private static List<(string Line, string? DataRoot)>? _held;

    /// <summary>
    /// From now on lines wait instead of going to the file, which would make its folder: the launcher
    /// first sees to the rights of that. Whoever calls this must call <see cref="WriteHeld"/> once it has
    /// them, and <see cref="WriteHeldWithoutFolder"/> if the start ends before that.
    /// </summary>
    public static void Hold()
    {
        lock (Gate) _held ??= [];
    }

    /// <summary>Writes what waited, each line with the time it was logged, and holds no more.</summary>
    public static void WriteHeld()
    {
        lock (Gate)
        {
            foreach (var (line, dataRoot) in _held ?? []) Write(line, dataRoot);
            _held = null;
        }
    }

    /// <summary>
    /// For a start that ends before the log folder has its rights: writes what waited into the log if that
    /// folder is there, and drops it if not; it stood on the error output already. No other file takes it:
    /// the launcher may run as SYSTEM, and in a folder where others may write, a link could lie in its place.
    /// Lines go on waiting afterwards, so that a later one does not make the folder either.
    /// </summary>
    public static void WriteHeldWithoutFolder()
    {
        lock (Gate)
        {
            foreach (var (line, dataRoot) in _held ?? [])
            {
                var logs = dataRoot is null ? null : Path.Combine(dataRoot, "logs");
                if (Directory.Exists(logs)) AppendTo(Path.Combine(logs, "launcher.log"), line);
            }
            _held?.Clear();
        }
    }

    private static void Append(string level, string msg, string? dataRoot)
    {
        var ts = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff");
        var line = $"{ts} [{level}] {msg}";

        lock (Gate)
        {
            if (_held is null) Write(line, dataRoot);
            else _held.Add((line, dataRoot));
        }

        // Always also write to stderr — matches upstream's eprintln!.
        try { Console.Error.WriteLine(line); } catch { /* best-effort */ }
    }

    private static void Write(string line, string? dataRoot)
    {
        if (LogPath(dataRoot) is { } path) AppendTo(path, line);
    }

    private const long Limit = 10 * 1024 * 1024;

    /// <summary>A log over the limit becomes launcher.log.1, in place of an older one, and a new one begins.</summary>
    private static void PutAsideOverLimit(string path)
    {
        try
        {
            if (new FileInfo(path) is { Exists: true, Length: > Limit }) File.Move(path, path + ".1", overwrite: true);
        }
        catch
        {
            // Then the log goes on in the same file.
        }
    }

    private static void AppendTo(string path, string line)
    {
        PutAsideOverLimit(path);
        try
        {
            File.AppendAllText(path, line + Environment.NewLine);
        }
        catch
        {
            // Best-effort: failed file write must not propagate (matches upstream).
        }
    }

    private static string? LogPath(string? dataRoot)
    {
        // Primary: <dataRoot>/logs/launcher.log (Windows; PROGRAMDATA-rooted via AppConfigPaths).
        if (dataRoot is not null)
        {
            var logsDir = Path.Combine(dataRoot, "logs");
            try
            {
                Directory.CreateDirectory(logsDir);
                if (Directory.Exists(logsDir))
                    return Path.Combine(logsDir, "launcher.log");
            }
            catch
            {
                // Fall through to exe_dir fallback.
            }
        }

        // Fallback: <exeDir>/launcher.log (dev convenience; matches upstream).
        try
        {
            var exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (exe is null) return null;
            var dir = Path.GetDirectoryName(exe);
            if (dir is null) return null;
            return Path.Combine(dir, "launcher.log");
        }
        catch
        {
            return null;
        }
    }
}
