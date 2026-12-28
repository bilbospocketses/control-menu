using ControlMenu.Common.Access;

namespace ControlMenu.Common.Tests.Access;

/// <summary>Everything is mine, except what a test says is another account's or cannot be read.</summary>
internal sealed class StandInOwners : IFileOwners
{
    public HashSet<string> Foreign { get; } = [];
    public HashSet<string> Neutral { get; } = [];
    public HashSet<string> Unreadable { get; } = [];

    public FileOwner OwnerOf(string path)
    {
        if (Unreadable.Contains(path)) throw new UnauthorizedAccessException("made up");
        return Foreign.Contains(path) ? FileOwner.Foreign : Neutral.Contains(path) ? FileOwner.Neutral : FileOwner.Me;
    }
}
