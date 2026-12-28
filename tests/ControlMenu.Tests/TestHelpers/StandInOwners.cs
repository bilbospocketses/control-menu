using ControlMenu.Common.Access;
using ControlMenu.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlMenu.Tests.TestHelpers;

/// <summary>Everything is mine, except what a test says is another account's or cannot be read.</summary>
internal sealed class StandInOwners : IFileOwners
{
    /// <summary>For tests that are about something else.</summary>
    public static ForeignToolFiles NothingForeign =>
        new(new StandInOwners(), Path.GetTempPath(), NullLogger<ForeignToolFiles>.Instance);

    public HashSet<string> Foreign { get; } = [];
    public HashSet<string> Unreadable { get; } = [];
    public List<string> Looked { get; } = [];

    public FileOwner OwnerOf(string path)
    {
        lock (Looked) Looked.Add(path);
        if (Unreadable.Contains(path)) throw new UnauthorizedAccessException("made up");
        return Foreign.Contains(path) ? FileOwner.Foreign : FileOwner.Me;
    }
}
