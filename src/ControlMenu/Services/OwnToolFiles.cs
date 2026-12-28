using ControlMenu.Common.Files;
using ControlMenu.Modules;

namespace ControlMenu.Services;

/// <summary>
/// The files of ours that lie in a tool's folder (<see cref="ModuleDependency.OwnFiles"/>). ImageMagick
/// comes with an open policy.xml and reads whatever lies beside it, so it must never run without ours.
/// </summary>
internal static class OwnToolFiles
{
    /// <summary>Whether this is the folder that Control Menu gives the tool, not one the user chose.</summary>
    public static bool IsAppFolder(ModuleDependency dep, string toolDir) =>
        dep.InstallPath is not null && InstallPathResolver.IsUnder(toolDir, dep.InstallPath);

    public static bool AreInPlace(ModuleDependency dep, string toolDir)
    {
        try
        {
            return dep.OwnFiles.All(f => ToolFileExchange.SameContent(f.Value, Path.Combine(toolDir, f.Key)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Puts them into the folder over what is there, and checks that they arrived.</summary>
    /// <exception cref="IOException">One is missing in Control Menu, or could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder or a file may not be written.</exception>
    public static void Put(ModuleDependency dep, string toolDir) =>
        ToolFileExchange.Replace(toolDir, dep.OwnFiles.Select(f => (f.Value, f.Key)).ToList());
}
