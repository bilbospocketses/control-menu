using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using ControlMenu.Services.Update;

namespace ControlMenu.Tests.Scripts;

/// <summary>
/// scripts/assert-no-test-feed.ps1 keeps a build with a test feed out of a release. It is run for real
/// with pwsh, against the ControlMenu.dll of this build and against made-up ones.
/// </summary>
public sealed class NoTestFeedTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cm-feed-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Dll => Path.Combine(_root, "ControlMenu.dll");

    /// <summary>An assembly with nothing in it but its name and this metadata.</summary>
    private void MakeAssembly(string name, params (string Key, string? Value)[] metadata)
    {
        var constructor = typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!;
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly,
            metadata.Select(m => new CustomAttributeBuilder(constructor, [m.Key, m.Value])));
        assembly.DefineDynamicModule(name);
        assembly.Save(Dll);
    }

    private void AssertRefused(string because)
    {
        var (exitCode, output, error) = Run(_root);

        Assert.Equal("", output);
        Assert.Contains(because, error);
        Assert.Equal(1, exitCode);
    }

    [Theory]
    [InlineData(@"C:\cm-feed")]
    [InlineData("https://example.test/feed")]
    [InlineData("")]
    public void ABuildWithAFeed_IsRefused_AndTheFeedIsNamed(string feed)
    {
        MakeAssembly("ControlMenu", ("Something", "else"), (VelopackUpdateService.FeedMetadataKey, feed));

        AssertRefused($"{Dll} carries the test feed '{feed}'");
    }

    [Fact]
    public void AMissingFile_IsRefused()
    {
        AssertRefused($"{Dll} is not there");
    }

    [Fact]
    public void AMissingFolderName_IsRefused()
    {
        var (exitCode, _, error) = Run();

        Assert.Contains("Name the published folder", error);
        Assert.Equal(1, exitCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a program at all")]
    public void AFileThatIsNoAssembly_IsRefused(string content)
    {
        File.WriteAllText(Dll, content);

        AssertRefused($"{Dll} is no .NET assembly");
    }

    [Fact]
    public void AnAssemblyThatIsCutOff_IsRefused()
    {
        var whole = File.ReadAllBytes(typeof(VelopackUpdateService).Assembly.Location);
        File.WriteAllBytes(Dll, whole[..(whole.Length / 2)]);

        AssertRefused("assert-no-test-feed: ");
    }

    [Fact]
    public void AFileThatCannotBeRead_IsRefused()
    {
        MakeAssembly("ControlMenu");
        using var inUse = new FileStream(Dll, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        AssertRefused(Dll);
    }

    [Fact]
    public void AnotherAssembly_IsRefused()
    {
        MakeAssembly("ControlMenuLauncher");

        AssertRefused($"{Dll} is the assembly ControlMenuLauncher and not ControlMenu");
    }

    [Fact]
    public void ThisBuild_HasNoFeed_AndTheFileIsNamed()
    {
        // The key itself is in the code of this file.
        File.Copy(typeof(VelopackUpdateService).Assembly.Location, Dll);

        var (exitCode, output, error) = Run(_root);

        Assert.Equal("", error);
        Assert.Equal($"No test feed in {Dll}", output.TrimEnd());
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public void TheRelease_CallsItAfterTheLastPublish_AndRightBeforeThePack()
    {
        var steps = File.ReadAllLines(Path.Combine(RepoDir(), ".github", "workflows", "release.yml"))
            .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToList();

        var call = Assert.Single(steps, line => line.Contains("assert-no-test-feed.ps1"));
        Assert.Equal("run: pwsh -NoProfile -File scripts/assert-no-test-feed.ps1 publish", call);
        var at = steps.IndexOf(call);
        Assert.Equal("shell: pwsh", steps[at - 1]);
        Assert.True(steps.FindLastIndex(line => line.StartsWith("dotnet publish ", StringComparison.Ordinal)) is var publish and >= 0 && publish < at);
        Assert.Equal("- name: vpk pack (PerMachine MSI)", steps[at + 1]);
        // Nothing may let the run go on after it.
        Assert.StartsWith("- name: ", steps[at - 2]);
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
    private static (int ExitCode, string Output, string Error) Run(params string[] arguments)
    {
        var start = new ProcessStartInfo("pwsh")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "-NoProfile", "-File", Path.Combine(RepoDir(), "scripts", "assert-no-test-feed.ps1") }.Concat(arguments))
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
