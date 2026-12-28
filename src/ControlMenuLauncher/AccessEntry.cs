using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ControlMenu.Launcher;

/// <summary>
/// One entry of a Windows access list, as plain values. So what the launcher makes of a list can be
/// tested on every system; only the reading needs a Windows.
/// </summary>
/// <param name="Account">Its number (SID), such as S-1-5-18.</param>
/// <param name="Allows">False for an entry that denies.</param>
/// <param name="Rights">The bits, as in FileSystemRights.</param>
/// <param name="PassedOn">Whether it holds for everything inside too, files and folders.</param>
/// <param name="Inherited">Whether it comes from the folder above.</param>
public sealed record AccessEntry(string Account, bool Allows, int Rights, bool PassedOn, bool Inherited)
{
    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<AccessEntry> In(FileSystemSecurity security) =>
        security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Select(rule => new AccessEntry(
                rule.IdentityReference.Value,
                rule.AccessControlType == AccessControlType.Allow,
                (int)rule.FileSystemRights,
                rule.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit) && rule.PropagationFlags == PropagationFlags.None,
                rule.IsInherited))
            .ToList();
}
