using System.Globalization;
using System.Text.RegularExpressions;

namespace ControlMenu.Modules.Jellyfin.Services;

public partial class OperationLogger : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly string _filePath;
    private readonly TimeSpan _utcOffset;

    public string FilePath => _filePath;

    private OperationLogger(StreamWriter writer, string filePath, TimeSpan utcOffset)
    {
        _writer = writer;
        _filePath = filePath;
        _utcOffset = utcOffset;
    }

    /// <summary>
    /// A new log in <paramref name="folder"/>, the one chosen in the settings. If that cannot be used (a share
    /// that is off), the job still runs: its log is in <paramref name="defaultFolder"/> then, and says so.
    /// </summary>
    public static OperationLogger Create(string operation, TimeSpan? utcOffset, string folder, string defaultFolder)
    {
        var offset = utcOffset ?? TimeSpan.Zero;
        string? problem = null;
        OperationLogger logger;
        try
        {
            logger = CreateIn(folder, operation, offset);
        }
        catch (Exception ex) when (IsFolderProblem(ex) && !IsSameFolder(folder, defaultFolder))
        {
            problem = $"The log folder {folder} cannot be used, so this log is in the default folder: {ex.Message}";
            logger = CreateIn(defaultFolder, operation, offset);
        }

        logger.Log("START", operation);
        if (problem is not null) logger.Step(problem);
        DeleteOldLogs(operation, logger.FilePath);
        return logger;
    }

    private const int LogsKeptPerJob = 50;

    /// <summary>The newest logs of this job in the folder of <paramref name="newLog"/> stay.</summary>
    private static void DeleteOldLogs(string operation, string newLog)
    {
        var old = LogsIn(Path.GetDirectoryName(newLog)!)
            .Where(f => OwnName().Match(Path.GetFileName(f)).Groups[1].Value == operation && !PathComparer.Equals(f, Path.GetFullPath(newLog)))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Skip(LogsKeptPerJob - 1);
        foreach (var file in old)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (IsFolderProblem(ex)) { /* it stays */ }
        }
    }

    private static OperationLogger CreateIn(string folder, string operation, TimeSpan offset)
    {
        Directory.CreateDirectory(folder);
        var timestamp = DateTimeOffset.UtcNow.ToOffset(offset).ToString("yyyyMMdd_HHmmss");
        var filePath = Path.Combine(folder, $"{operation}_{timestamp}.log");
        return new OperationLogger(new StreamWriter(filePath, append: false) { AutoFlush = true }, filePath, offset);
    }

    private static bool IsFolderProblem(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static bool IsSameFolder(string one, string other)
    {
        try { return PathComparer.Equals(FullPath(one), FullPath(other)); }
        catch (Exception ex) when (IsFolderProblem(ex)) { return false; }
    }

    private static string FullPath(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    // The folder can be one that other programs write into, too: no other file is shown or deleted.
    [GeneratedRegex(@"\A(.+)_[0-9]{8}_[0-9]{6}\.log\z")]
    private static partial Regex OwnName();

    /// <summary>Our logs in a folder; none if it cannot be read.</summary>
    private static string[] LogsIn(string folder)
    {
        try { return [.. Directory.GetFiles(FullPath(folder), "*.log").Where(f => OwnName().IsMatch(Path.GetFileName(f)))]; }
        catch (Exception ex) when (IsFolderProblem(ex)) { return []; }
    }

    /// <summary>
    /// Parses the "app-timezone" setting value into a TimeSpan offset.
    /// Returns TimeSpan.Zero (UTC) for null, empty, or "UTC".
    /// </summary>
    public static TimeSpan ParseTimezoneOffset(string? setting)
    {
        if (string.IsNullOrEmpty(setting) || setting == "UTC")
            return TimeSpan.Zero;
        // The list in the settings writes "+05:30"; TimeSpan knows a minus only.
        var text = setting.StartsWith('+') ? setting[1..] : setting;
        return TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var offset) ? offset : TimeSpan.Zero;
    }

    public void Log(string level, string message)
    {
        var ts = DateTimeOffset.UtcNow.ToOffset(_utcOffset).ToString("yyyy-MM-dd HH:mm:ss");
        _writer.WriteLine($"{ts} {level,-5} {message}");
    }

    public void Step(string message) => Log("STEP", message);
    public void Ok(string message) => Log("OK", message);
    public void Fail(string message) => Log("FAIL", message);
    public void Done(string message) => Log("DONE", message);

    public static string GetDefaultLogDirectory(ControlMenu.Common.Paths.IDataPathResolver paths) =>
        Path.Combine(paths.GetLogsDir(), "jellyfin");

    // Pure: returns the path only. Callers that WRITE backups create the directory
    // (JellyfinService.BackupDatabaseAsync already does), so a getter shouldn't have a
    // filesystem side effect — mirrors GetDefaultLogDirectory above.
    public static string GetDefaultBackupDirectory(ControlMenu.Common.Paths.IDataPathResolver paths) =>
        paths.GetJellyfinBackupsDir();

    /// <summary>
    /// The newest logs of both folders together. The default one can hold some from before a folder was
    /// chosen, or from when that could not be used.
    /// </summary>
    public static IReadOnlyList<OperationLogEntry> GetRecentLogs(int count, string folder, string defaultFolder)
    {
        var entries = new List<OperationLogEntry>();
        var files = LogsIn(folder).Concat(LogsIn(defaultFolder))
            .Distinct(PathComparer)
            .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
            .Take(count);

        foreach (var f in files)
        {
            try
            {
                var name = Path.GetFileNameWithoutExtension(f);
                var parts = name.Split('_', 2);
                // Open with FileShare.ReadWrite so we can read logs that are actively being written
                using var stream = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                var lastLine = "";
                while (reader.ReadLine() is { } line)
                    lastLine = line;
                var hasDone = lastLine.Contains("DONE");
                var hasFail = lastLine.Contains("FAIL");
                var status = hasFail ? OperationLogStatus.Failed
                    : hasDone ? OperationLogStatus.Success
                    : OperationLogStatus.InProgress;
                entries.Add(new OperationLogEntry(
                    Operation: parts[0],
                    Timestamp: File.GetLastWriteTimeUtc(f),
                    Status: status,
                    FilePath: f,
                    Summary: lastLine
                ));
            }
            catch (Exception ex) when (IsFolderProblem(ex))
            {
                // Skip files that can't be read
            }
        }

        return entries;
    }

    public void Dispose() => _writer.Dispose();
}

public enum OperationLogStatus { InProgress, Success, Failed }

public record OperationLogEntry(
    string Operation,
    DateTime Timestamp,
    OperationLogStatus Status,
    string FilePath,
    string Summary)
{
    // Backward compat for existing callers that check .Success
    public bool Success => Status == OperationLogStatus.Success;
};
