using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ControlMenu.Common.Access;

/// <summary>Whose a file or folder is, seen from the account that runs this process.</summary>
public enum FileOwner
{
    /// <summary>That account's own.</summary>
    Me,
    /// <summary>The system's or the administrators', e.g. because Control Menu ran as administrator.</summary>
    Neutral,
    /// <summary>Any other account's, one that no longer exists too.</summary>
    Foreign,
}

/// <summary>Reads who owns a file or folder. An interface, so that what follows from it can be tested
/// without a second Windows account.</summary>
public interface IFileOwners
{
    /// <summary>Throws if the owner cannot be read.</summary>
    FileOwner OwnerOf(string path);
}

public static class FileOwners
{
    /// <summary>The real one. Outside Windows Control Menu's data lies in the user's own folder, so
    /// there is nothing to tell apart and everything counts as the user's.</summary>
    public static IFileOwners OfThisComputer() =>
        OperatingSystem.IsWindows() ? new WindowsFileOwners() : new AllMine();

    private sealed class AllMine : IFileOwners
    {
        public FileOwner OwnerOf(string path) => FileOwner.Me;
    }
}

[SupportedOSPlatform("windows")]
public class WindowsFileOwners : IFileOwners
{
    public static readonly SecurityIdentifier System = new("S-1-5-18");
    public static readonly SecurityIdentifier Administrators = new("S-1-5-32-544");
    private static readonly SecurityIdentifier TrustedInstaller =
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    /// <summary>The account of this process.</summary>
    protected SecurityIdentifier Me { get; }

    public WindowsFileOwners()
    {
        using var identity = WindowsIdentity.GetCurrent();
        Me = identity.User ?? throw new InvalidOperationException("Windows does not tell the account of this process");
    }

    public FileOwner OwnerOf(string path)
    {
        FileSystemSecurity security = Directory.Exists(path)
            ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner)
            : new FileInfo(path).GetAccessControl(AccessControlSections.Owner);
        return Tell(security);
    }

    protected FileOwner Tell(FileSystemSecurity security)
    {
        var owner = security.GetOwner(typeof(SecurityIdentifier))
            ?? throw new InvalidOperationException("Windows does not tell the owner");
        if (owner.Equals(Me)) return FileOwner.Me;
        return owner.Equals(System) || owner.Equals(Administrators) || owner.Equals(TrustedInstaller)
            ? FileOwner.Neutral
            : FileOwner.Foreign;
    }
}
