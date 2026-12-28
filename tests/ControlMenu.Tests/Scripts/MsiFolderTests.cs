using System.ComponentModel;
using System.Diagnostics;

namespace ControlMenu.Tests.Scripts;

/// <summary>
/// scripts/msi-default-programfiles.ps1 gives the MSI its default folder after the pack. It is run for
/// real with pwsh. What it does to an MSI needs Windows Installer: MsiFolderTests.Windows.cs.
/// </summary>
public sealed partial class MsiFolderTests : IDisposable
{
    private const string Script = "msi-default-programfiles.ps1";

    private readonly string _root = Directory.CreateTempSubdirectory("cm-msi-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Msi => Path.Combine(_root, "ControlMenu-stable.msi");

    [Fact]
    public void AMissingFileName_IsRefused()
    {
        var (exitCode, output, error) = RunScript();

        Assert.Equal("", output);
        Assert.Contains("Name the MSI", error);
        Assert.Equal(1, exitCode);
    }

    [Theory]
    [InlineData()]
    [InlineData("-Check")]
    public void AMissingFile_IsRefused(params string[] more)
    {
        var (exitCode, output, error) = RunScript([Msi, .. more]);

        Assert.Equal("", output);
        Assert.Contains($"{Msi} is not there", error);
        Assert.Equal(1, exitCode);
    }

    [Fact]
    public void TheRelease_ChangesAndChecksTheMsiRightAfterThePack_BeforeAnythingTakesIt()
    {
        var steps = File.ReadAllLines(Path.Combine(RepoDir(), ".github", "workflows", "release.yml"))
            .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToList();

        const string call = "run: pwsh -NoProfile -File scripts/msi-default-programfiles.ps1 Releases/ControlMenu-${{ needs.prepare.outputs.channel }}.msi";
        Assert.Equal([call, call + " -Check"], steps.Where(line => line.Contains(Script)));
        var at = steps.IndexOf(call + " -Check");
        // Nothing may let the run go on after a failure: no other key stands in the steps.
        Assert.Equal(
            [
                "-o Releases",
                "- name: Default folder of the MSI",
                "shell: pwsh",
                call,
                "- name: Check the default folder of the MSI",
                "shell: pwsh",
                call + " -Check",
            ],
            steps[(at - 6)..(at + 1)]);
        Assert.StartsWith("- name: ", steps[at + 1]);

        Assert.True(steps.FindLastIndex(line => line.StartsWith("vpk pack", StringComparison.Ordinal)) is var pack and >= 0 && pack < at);
        string[] takers = ["uses: actions/attest-build-provenance@", "path: Releases/*.msi", "Releases/*.msi", "sha256sum -- *.msi"];
        Assert.All(takers, taker =>
            Assert.True(steps.FindIndex(line => line.StartsWith(taker, StringComparison.Ordinal)) > at, taker));
    }

    private static string RepoDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir.FullName;
    }

    /// <summary>Runs it as the release does.</summary>
    private static (int ExitCode, string Output, string Error) RunScript(params string[] arguments) =>
        Pwsh(["-NoProfile", "-File", Path.Combine(RepoDir(), "scripts", Script), .. arguments]);

    private static (int ExitCode, string Output, string Error) Pwsh(string[] arguments)
    {
        var start = new ProcessStartInfo("pwsh")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("pwsh (PowerShell 7) is missing. This test needs it and does not skip.", ex);
        }

        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output.GetAwaiter().GetResult(), error);
        }
    }
}
