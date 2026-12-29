using System.ComponentModel;
using System.Diagnostics;
using System.Xml.Linq;

namespace ControlMenu.Tests.Scripts;

/// <summary>
/// The packer (vpk) is taken in the version of the Velopack package. scripts/velopack-version.ps1 names that
/// version and is run for real with pwsh; the two files that install vpk are only read.
/// </summary>
public sealed class VelopackVersionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cm-velopack-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Props => Path.Combine(_root, "Directory.Packages.props");

    [Fact]
    public void ItNamesTheVersionOfTheRepo()
    {
        var pinned = XDocument.Load(Path.Combine(RepoDir(), "Directory.Packages.props")).Descendants("PackageVersion")
            .Single(p => (string?)p.Attribute("Include") == "Velopack").Attribute("Version")!.Value;

        var (exitCode, output, error) = Run();

        Assert.Equal("", error);
        Assert.Equal(pinned, output.TrimEnd());
        Assert.Equal(0, exitCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<PackageVersion Include=\"Velopack.Other\" Version=\"1.2.3\" />")]
    [InlineData("<PackageVersion Include=\"Velopack\" />")]
    [InlineData("<PackageVersion Include=\"Velopack\" Version=\"\" />")]
    public void WithoutAVersion_ItStops(string entry)
    {
        File.WriteAllText(Props, $"<Project><ItemGroup>{entry}</ItemGroup></Project>");

        var (exitCode, output, error) = Run(Props);

        Assert.Equal("", output);
        Assert.Contains($"{Props} names no version of Velopack", error);
        Assert.Equal(1, exitCode);
    }

    [Fact]
    public void TheRelease_InstallsThePackerInThatVersion()
    {
        var code = Code(".github", "workflows", "release.yml");

        var at = code.FindIndex(line => line.Contains("tool install -g vpk"));
        Assert.Equal(
            [
                "- name: Install vpk CLI",
                "shell: pwsh",
                "run: |",
                "$version = pwsh -NoProfile -File scripts/velopack-version.ps1",
                "if ($LASTEXITCODE -ne 0) { exit 1 }",
                "dotnet tool install -g vpk --version $version --configfile nuget.config",
            ],
            code[(at - 5)..(at + 1)]);
        Assert.Single(code, line => line.Contains("tool install"));
    }

    [Fact]
    public void LocalPack_InstallsThePackerInThatVersion()
    {
        var code = Code("scripts", "local-pack.ps1");

        var at = code.FindIndex(line => line.StartsWith("$vpkVersion = "));
        Assert.Equal(
            [
                "$vpkVersion = pwsh -NoProfile -File \"$PSScriptRoot/velopack-version.ps1\"",
                "if ($LASTEXITCODE -ne 0) { throw \"The version of vpk could not be read (exit $LASTEXITCODE)\" }",
            ],
            code[at..(at + 2)]);
        Assert.Contains("--version $vpkVersion ", Assert.Single(code, line => line.Contains("tool install -g vpk")));
    }

    private static List<string> Code(params string[] path) =>
        File.ReadAllLines(Path.Combine([RepoDir(), .. path]))
            .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToList();

    private static string RepoDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir.FullName;
    }

    /// <summary>Runs it as the release does.</summary>
    private static (int ExitCode, string Output, string Error) Run(params string[] arguments)
    {
        var start = new ProcessStartInfo("pwsh")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "-NoProfile", "-File", Path.Combine(RepoDir(), "scripts", "velopack-version.ps1") }.Concat(arguments))
            start.ArgumentList.Add(argument);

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
