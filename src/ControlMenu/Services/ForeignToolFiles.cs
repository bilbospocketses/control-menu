using System.Collections.Concurrent;
using ControlMenu.Common.Access;

namespace ControlMenu.Services;

/// <summary>
/// Knows which tools have a file of another Windows account in their folder (<see cref="ToolFolder"/>).
/// Each folder is looked at once per start of the app, because adb is resolved very often. Registered
/// as a singleton.
/// </summary>
public sealed class ForeignToolFiles(IFileOwners owners, string dependenciesDir, ILogger<ForeignToolFiles> log)
{
    private readonly ConcurrentDictionary<string, Lazy<string?>> _found = new();

    /// <summary>Why the tool in this folder must not be started or changed, or null if it may.</summary>
    public ForeignToolFileException? Refusal(string tool, string toolDir)
    {
        if (ToolFolder.TopOf(dependenciesDir, toolDir) is not { } top) return null;

        // Nothing there yet: a look now would say nothing about what is there later.
        var file = Directory.Exists(top)
            ? _found.GetOrAdd(top, _ => new Lazy<string?>(() => Look(tool, toolDir))).Value
            : ToolFolder.FirstForeign(dependenciesDir, toolDir, owners);
        return file is null ? null : new ForeignToolFileException(tool, file);
    }

    private string? Look(string tool, string toolDir)
    {
        var file = ToolFolder.FirstForeign(dependenciesDir, toolDir, owners);
        if (file is not null) log.LogError("{Reason}", new ForeignToolFileException(tool, file).Message);
        return file;
    }
}

/// <summary>A tool is not started or changed, because something of another account lies in its folder.</summary>
public sealed class ForeignToolFileException(string tool, string file) : InvalidOperationException(
    $"{tool} is not used, because {file} belongs to another Windows account, or it cannot be told to whom. "
    + "If you do not know it, delete it, or have an administrator do it, and start Control Menu again.")
{
    /// <summary>The file or folder.</summary>
    public string File { get; } = file;
}
