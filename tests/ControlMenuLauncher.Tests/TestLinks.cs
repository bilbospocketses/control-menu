using System.Diagnostics;

namespace ControlMenu.Launcher.Tests;

internal static class TestLinks
{
    /// <summary>
    /// A folder that leads to another one: on Windows a junction, which everybody may make; elsewhere
    /// a symbolic link.
    /// </summary>
    public static void Make(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        using var cmd = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = $"/d /c mklink /J \"{link}\" \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        cmd.WaitForExit();
        if (cmd.ExitCode != 0) throw new IOException($"mklink ended with code {cmd.ExitCode}");
    }
}
