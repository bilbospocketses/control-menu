using System.ComponentModel;
using System.Diagnostics;

namespace ControlMenu.Tests.Scripts;

/// <summary>
/// scripts/assert-aspnetcore-version.ps1 keeps a build with an old ASP.NET Core out of a release. It is run
/// for real with pwsh, against made-up copies of the file that a self-contained publish writes.
/// </summary>
public sealed class AspNetCoreVersionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cm-aspnet-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Config => Path.Combine(_root, "ControlMenu.runtimeconfig.json");

    /// <summary>As the publish writes it; <paramref name="version"/> is the JSON value, quotes included.</summary>
    private void WriteConfig(string version) => File.WriteAllText(Config, $$"""
        {
          "runtimeOptions": {
            "tfm": "net10.0",
            "includedFrameworks": [
              { "name": "Microsoft.NETCore.App", "version": "10.0.99" },
              { "name": "Microsoft.AspNetCore.App", "version": {{version}} }
            ]
          }
        }
        """);

    private void AssertRefused(string because)
    {
        var (exitCode, output, error) = Run(_root);

        Assert.Equal("", output);
        Assert.Contains(because, error);
        Assert.Equal(1, exitCode);
    }

    [Theory]
    [InlineData("10.0.11")]
    [InlineData("10.0.9")] // As text it would be above 10.0.16.
    [InlineData("9.0.99")]
    public void AnOlderVersion_IsRefused_AndNamed(string version)
    {
        WriteConfig($"\"{version}\"");

        AssertRefused($"{Config} carries Microsoft.AspNetCore.App {version}, older than 10.0.16");
    }

    [Theory]
    [InlineData("10.0.16")]
    [InlineData("10.0.17")]
    [InlineData("10.0.100")]
    [InlineData("10.1.0")]
    public void ThisVersionOrANewerOne_Passes_AndIsNamed(string version)
    {
        WriteConfig($"\"{version}\"");

        var (exitCode, output, error) = Run(_root);

        Assert.Equal("", error);
        Assert.Equal($"Microsoft.AspNetCore.App {version} in {Config}", output.TrimEnd());
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public void AMissingFolderName_IsRefused()
    {
        var (exitCode, _, error) = Run();

        Assert.Contains("Name the published folder", error);
        Assert.Equal(1, exitCode);
    }

    [Fact]
    public void AMissingFile_IsRefused()
    {
        AssertRefused($"{Config} is not there");
    }

    [Theory]
    [InlineData("not JSON at all")]
    [InlineData("""{ "runtimeOptions": { "includedFrameworks": [""")]
    public void AFileThatIsNoJson_IsRefused(string content)
    {
        File.WriteAllText(Config, content);

        AssertRefused($"{Config} is no valid JSON");
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "runtimeOptions": {} }""")]
    [InlineData("""{ "runtimeOptions": { "includedFrameworks": [] } }""")]
    [InlineData("""{ "runtimeOptions": { "includedFrameworks": [{ "name": "Microsoft.NETCore.App", "version": "10.0.16" }] } }""")]
    // Not self-contained: what runs is then the computer's own.
    [InlineData("""{ "runtimeOptions": { "framework": { "name": "Microsoft.AspNetCore.App", "version": "10.0.16" } } }""")]
    public void AFileWithoutTheEntry_IsRefused(string content)
    {
        File.WriteAllText(Config, content);

        AssertRefused($"{Config} names Microsoft.AspNetCore.App 0 times under includedFrameworks, not once");
    }

    [Fact]
    public void TheEntryTwice_IsRefused()
    {
        File.WriteAllText(Config, """
            { "runtimeOptions": { "includedFrameworks": [
              { "name": "Microsoft.AspNetCore.App", "version": "10.0.16" },
              { "name": "Microsoft.AspNetCore.App", "version": "10.0.11" }
            ] } }
            """);

        AssertRefused($"{Config} names Microsoft.AspNetCore.App 2 times under includedFrameworks, not once");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("10.1")]
    public void AnEntryWithoutAVersion_IsRefused(string version)
    {
        WriteConfig(version);

        AssertRefused($"{Config} names no version of Microsoft.AspNetCore.App");
    }

    [Theory]
    [InlineData("newest")]
    [InlineData("11")]
    [InlineData("10.1")]
    [InlineData("10.0.17.1")]
    [InlineData("10.0.17-preview.1")]
    [InlineData("10.0.99999999999")]
    public void AVersionThatCannotBeRead_IsRefused(string version)
    {
        WriteConfig($"\"{version}\"");

        AssertRefused($"{Config} names the version '{version}' of Microsoft.AspNetCore.App, which cannot be read");
    }

    [Fact]
    public void TheRelease_CallsItOnce_AfterTheLastPublish_AndBeforeTheTestFeedCheck()
    {
        var steps = File.ReadAllLines(Path.Combine(RepoDir(), ".github", "workflows", "release.yml"))
            .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToList();

        var call = Assert.Single(steps, line => line.Contains("assert-aspnetcore-version.ps1"));
        Assert.Equal("run: pwsh -NoProfile -File scripts/assert-aspnetcore-version.ps1 publish", call);
        var at = steps.IndexOf(call);
        Assert.Equal("shell: pwsh", steps[at - 1]);
        // Nothing may let the run go on after it, and nothing may switch it off.
        Assert.StartsWith("- name: ", steps[at - 2]);
        Assert.StartsWith("- name: ", steps[at + 1]);
        Assert.True(steps.FindLastIndex(line => line.StartsWith("dotnet publish ", StringComparison.Ordinal)) is var publish and >= 0 && publish < at);
        Assert.True(steps.FindIndex(line => line.Contains("assert-no-test-feed.ps1")) > at);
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
        foreach (var argument in new[] { "-NoProfile", "-File", Path.Combine(RepoDir(), "scripts", "assert-aspnetcore-version.ps1") }.Concat(arguments))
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
