using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;

namespace ControlMenu.Tests.Scripts;

/// <summary>
/// scripts/assert-notices.ps1 keeps a package without the license texts, or with a part that they do not name,
/// out of a release. It is run for real with pwsh, on a made-up package with the repo's own two files.
/// </summary>
public sealed class NoticesTests : IDisposable
{
    private const string License = "LICENSE", Notices = "THIRD-PARTY-NOTICES.md";

    private readonly string _root = Directory.CreateTempSubdirectory("cm-notices-").FullName;
    private readonly Dictionary<string, byte[]> _files;

    public NoticesTests() => _files = new()
    {
        [License] = File.ReadAllBytes(Path.Combine(RepoDir(), License)),
        [Notices] = File.ReadAllBytes(Path.Combine(RepoDir(), Notices)),
        ["ControlMenu.deps.json"] = Packages("MailKit"),
        ["ControlMenuLauncher.deps.json"] = Packages("Velopack"),
        ["seed/dependencies/go2rtc/go2rtc.exe"] = [1],
        ["wwwroot/lib/bootstrap/dist/js/bootstrap.js"] = [1],
    };

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Package => Path.Combine(_root, "ControlMenu-9.9.9-stable-full.nupkg");

    [Fact]
    public void APackageWithBothFiles_AndOnlyNamedParts_Passes()
    {
        var (exitCode, output, error) = RunOnPackage();

        Assert.Equal("", error);
        Assert.Equal($"{Package} has the license texts, and each part in it is named", output.TrimEnd());
        Assert.Equal(0, exitCode);
    }

    [Theory]
    [InlineData(License)]
    [InlineData(Notices)]
    public void AMissingFile_IsRefused(string name)
    {
        _files.Remove(name);

        AssertRefused($"{Package} has no {name}.");
    }

    [Theory]
    [InlineData(License)]
    [InlineData(Notices)]
    public void AnEmptyFile_IsRefused(string name)
    {
        _files[name] = [];

        AssertRefused($"{name} in {Package} is empty.");
    }

    [Theory]
    [InlineData(License)]
    [InlineData(Notices)]
    public void AnotherText_IsRefused(string name)
    {
        _files[name] = [.. _files[name], (byte)'\n'];

        AssertRefused($"{name} in {Package} is not the one of the repo.");
    }

    [Theory]
    [InlineData("ControlMenu.deps.json")]
    [InlineData("ControlMenuLauncher.deps.json")]
    public void APackageThatIsNotNamed_IsRefusedByName(string list)
    {
        // The second one's name begins like that of a part that is named.
        _files[list] = Packages("Velopack", "Some.New.Package", "MailKit.More");

        AssertRefused("THIRD-PARTY-NOTICES.md does not name: MailKit.More, Some.New.Package");
    }

    [Theory]
    [InlineData("seed/dependencies/newtool")]
    [InlineData("wwwroot/lib/newlib")]
    public void AFolderThatIsNotNamed_IsRefusedByName(string folder)
    {
        _files[folder + "/file"] = [1];

        AssertRefused($"THIRD-PARTY-NOTICES.md does not name: {folder}");
    }

    [Theory]
    [InlineData("ControlMenu", "has no list of its packages")]
    [InlineData("seed/", "has nothing in seed/dependencies/")]
    [InlineData("wwwroot/", "has nothing in wwwroot/lib/")]
    public void APackageWithNothingToCompare_IsRefused(string start, string text)
    {
        foreach (var name in _files.Keys.Where(k => k.StartsWith(start)).ToList()) _files.Remove(name);

        AssertRefused($"{Package} {text}");
    }

    [Fact]
    public void AMissingPackage_IsRefused()
    {
        Assert.Contains("Name the package", Run().Error);

        var (exitCode, output, error) = Run(Package);

        Assert.Equal("", output);
        Assert.Contains($"{Package} is not there", error);
        Assert.Equal(1, exitCode);
    }

    [Fact]
    public void TheRelease_PutsBothFilesInBeforeThePack_AndLooksAtThePackageAfterIt()
    {
        var steps = Code(".github", "workflows", "release.yml");

        var copy = steps.IndexOf("run: Copy-Item LICENSE, THIRD-PARTY-NOTICES.md publish");
        var pack = steps.FindIndex(line => line.StartsWith("vpk pack"));
        var check = steps.IndexOf("run: pwsh -NoProfile -File scripts/assert-notices.ps1 Releases/ControlMenu-${{ needs.prepare.outputs.version }}-${{ needs.prepare.outputs.channel }}-full.nupkg");
        var folder = steps.FindLastIndex(line => line.Contains("msi-default-programfiles.ps1"));
        var attest = steps.FindIndex(line => line.StartsWith("uses: actions/attest-build-provenance@"));
        Assert.True(steps.FindLastIndex(line => line.StartsWith("dotnet publish ")) < copy && copy < pack, $"{copy} {pack}");
        Assert.True(pack < folder && folder < check && check < attest, $"{pack} {folder} {check} {attest}");
        // Nothing may let the run go on after a failure: no other key stands in the steps.
        foreach (var at in new[] { copy, check })
        {
            Assert.Equal("shell: pwsh", steps[at - 1]);
            Assert.StartsWith("- name: ", steps[at - 2]);
            Assert.StartsWith("- name: ", steps[at + 1]);
        }
    }

    [Fact]
    public void LocalPack_DoesTheSame()
    {
        var code = Code("scripts", "local-pack.ps1");

        var copy = code.IndexOf("Copy-Item \"$repo/LICENSE\", \"$repo/THIRD-PARTY-NOTICES.md\" $publishDir");
        var pack = code.FindIndex(line => line.StartsWith("vpk pack "));
        var check = code.IndexOf("pwsh -NoProfile -File \"$PSScriptRoot/assert-notices.ps1\" (Join-Path $releasesDir \"ControlMenu-$Version-stable-full.nupkg\")");
        Assert.True(code.FindLastIndex(line => line.StartsWith("& $dotnetExe publish ")) < copy && copy < pack, $"{copy} {pack}");
        Assert.True(code.FindLastIndex(line => line.Contains("msi-default-programfiles.ps1")) < check, $"{check}");
        Assert.Equal("if ($LASTEXITCODE -ne 0) { throw \"The license texts are not right (exit $LASTEXITCODE)\" }", code[check + 1]);
    }

    private static byte[] Packages(params string[] names) => System.Text.Encoding.UTF8.GetBytes(
        "{\"libraries\":{\"ControlMenu/9.9.9\":{\"type\":\"project\"},"
        + "\"runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.16\":{\"type\":\"runtimepack\"},"
        + string.Join(',', names.Select(n => $"\"{n}/1.0.0\":{{\"type\":\"package\"}}")) + "}}");

    private void AssertRefused(string text)
    {
        var (exitCode, output, error) = RunOnPackage();

        Assert.Equal("", output);
        Assert.Contains(text, error);
        Assert.Equal(1, exitCode);
    }

    private (int ExitCode, string Output, string Error) RunOnPackage()
    {
        using (var zip = ZipFile.Open(Package, ZipArchiveMode.Create))
        {
            foreach (var (name, bytes) in _files)
            {
                using var entry = zip.CreateEntry("lib/app/" + name).Open();
                entry.Write(bytes);
            }
        }
        return Run(Package);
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
        foreach (var argument in new[] { "-NoProfile", "-File", Path.Combine(RepoDir(), "scripts", "assert-notices.ps1") }.Concat(arguments))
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
