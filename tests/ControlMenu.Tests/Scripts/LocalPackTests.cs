using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ControlMenu.Tests.Scripts;

/// <summary>
/// scripts/local-pack.ps1 must not make an MSI without the bundled tools. The check it calls is run
/// for real with pwsh, against made-up tool folders; the pack script itself is only read, because
/// running it publishes the app and downloads the tools.
/// </summary>
public class LocalPackTests : IDisposable
{
    // Folder and file name as each scripts/dependencies/fetch-*.ps1 stages them.
    private static readonly (string Name, string Folder, string Exe)[] Tools =
    [
        ("adb", "platform-tools", "adb.exe"),
        ("sqlite3", "sqlite3", "sqlite3.exe"),
        ("go2rtc", "go2rtc", "go2rtc.exe"),
        ("ImageMagick", "magick", "magick.exe"),
        ("vtracer", "vtracer", "vtracer.exe"),
        ("potrace", "potrace", "potrace.exe"),
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-local-pack-" + Guid.NewGuid().ToString("N"));
    private readonly string _staged;

    public LocalPackTests()
    {
        _staged = Path.Combine(_root, "publish", "seed", "dependencies");
        foreach (var (_, folder, exe) in Tools)
        {
            Directory.CreateDirectory(Path.Combine(_staged, folder));
            File.WriteAllText(Path.Combine(_staged, folder, exe), "stand-in");
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    public static TheoryData<string> ToolNames => new(Tools.Select(t => t.Name));

    [Fact]
    public void AllSixToolsPresent_Passes()
    {
        var (exitCode, error) = RunCheck();

        Assert.Equal("", error);
        Assert.Equal(0, exitCode);
    }

    [Theory]
    [MemberData(nameof(ToolNames))]
    public void OneToolMissing_FailsAndNamesOnlyThatOne(string missing)
    {
        // The folder stays, as after a download that unpacked without its program.
        var tool = Tools.Single(t => t.Name == missing);
        File.Delete(Path.Combine(_staged, tool.Folder, tool.Exe));

        var (exitCode, error) = RunCheck();

        Assert.Equal(1, exitCode);
        Assert.Equal([missing], NamedIn(error));
    }

    [Fact]
    public void WholeFolderMissing_FailsAndNamesAllSix()
    {
        Directory.Delete(_staged, recursive: true);

        var (exitCode, error) = RunCheck();

        Assert.Equal(1, exitCode);
        Assert.Equal(Tools.Select(t => t.Name), NamedIn(error));
    }

    [Fact]
    public void LocalPack_StagesAndChecksTheToolsBetweenPublishAndPack()
    {
        string[] steps =
        [
            "& $dotnetExe publish \"$repo/src/ControlMenu/ControlMenu.csproj\"",
            "& $dotnetExe publish \"$repo/src/ControlMenuLauncher/ControlMenuLauncher.csproj\"",
            "& $dotnetExe publish \"$repo/src/ControlMenuTray/ControlMenuTray.csproj\"",
            "& \"$PSScriptRoot/stage-seed.ps1\"",
            "Assert-CmBundledTools ",
            "vpk pack ",
        ];

        // Only lines that start at the margin: those run always, in this order, and a throw in one
        // of them ends the script. A line in a function, an if or a try is indented.
        var found = LocalPackCode()
            .Select(line => steps.FirstOrDefault(step => line.StartsWith(step, StringComparison.Ordinal)))
            .OfType<string>();

        Assert.Equal(steps, found);
    }

    [Fact]
    public void LocalPack_GivesTheMsiItsDefaultFolderRightAfterThePack_AndLooksAtIt()
    {
        var code = LocalPackCode().Where(line => line.Length > 0).ToList();

        var packed = code.FindIndex(line => line.StartsWith("if ($LASTEXITCODE -ne 0) { throw \"vpk pack failed ", StringComparison.Ordinal));
        Assert.True(packed > 0);
        Assert.Equal(
            [
                "$msi = Join-Path $releasesDir 'ControlMenu-stable.msi'",
                "pwsh -NoProfile -File \"$PSScriptRoot/msi-default-programfiles.ps1\" $msi",
                "if ($LASTEXITCODE -ne 0) { throw \"The MSI could not be given its default folder (exit $LASTEXITCODE)\" }",
                "pwsh -NoProfile -File \"$PSScriptRoot/msi-default-programfiles.ps1\" $msi -Check",
                "if ($LASTEXITCODE -ne 0) { throw \"The MSI has not got its default folder (exit $LASTEXITCODE)\" }",
            ],
            code.Skip(packed + 1).Take(5));
    }

    [Fact]
    public void LocalPack_GivesTheVersionToEveryPublish()
    {
        // A backtick at the end of a line continues it on the next.
        var publishes = string.Join('\n', LocalPackCode()).Replace("`\n", " ").Split('\n')
            .Where(line => line.Contains("$dotnetExe publish", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(3, publishes.Count);
        Assert.All(publishes, line => Assert.Contains(" /p:Version=$Version", line));
    }

    [Fact]
    public void LocalPack_NeverUsesTheDotnetOnThePath()
    {
        // "dotnet" as a command: first in a line, or after an operator. A text may still name it.
        Assert.DoesNotContain(LocalPackCode(), line => Regex.IsMatch(line, @"(^|[=|;&({])\s*dotnet\s"));
        Assert.Equal(3, LocalPackCode().Count(line => line.Contains("& $dotnetExe tool ", StringComparison.Ordinal)));
    }

    private static string[] NamedIn(string error) =>
        Tools.Select(t => t.Name).Where(name => error.Contains($"  {name}: ", StringComparison.Ordinal)).ToArray();

    private static string[] LocalPackCode() =>
        File.ReadAllLines(Path.Combine(ScriptsDir(), "local-pack.ps1"))
            .Where(line => !line.TrimStart().StartsWith('#'))
            .ToArray();

    private static string ScriptsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "scripts");
    }

    private (int ExitCode, string Error) RunCheck()
    {
        var start = new ProcessStartInfo("pwsh")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        // The paths go in the environment, so that no character in them needs quoting. The message is
        // written plainly, because pwsh would color it and break its lines.
        start.ArgumentList.Add(
            "$ErrorActionPreference = 'Stop'; "
            + "try { . $env:CM_TEST_CHECK; Assert-CmBundledTools -StageRoot $env:CM_TEST_STAGED } "
            + "catch { [Console]::Error.Write($_.Exception.Message); exit 1 }");
        start.Environment["CM_TEST_CHECK"] = Path.Combine(ScriptsDir(), "assert-bundled-tools.ps1");
        start.Environment["CM_TEST_STAGED"] = _staged;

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
            output.GetAwaiter().GetResult();
            return (process.ExitCode, error);
        }
    }
}
