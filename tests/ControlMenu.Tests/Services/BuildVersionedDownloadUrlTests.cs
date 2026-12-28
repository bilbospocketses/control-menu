using ControlMenu.Modules;
using ControlMenu.Services;

namespace ControlMenu.Tests.Services;

public class BuildVersionedDownloadUrlTests
{
    private static ModuleDependency Dep(string? assetPattern) => new()
    {
        Name = "tool",
        ExecutableName = "tool",
        VersionCommand = "--version",
        VersionPattern = @"[\d.]+",
        AssetPattern = assetPattern,
    };

    /// <summary>A line of the product list on sqlite's page.</summary>
    private static string Product(string file) => $"PRODUCT,3.45.1,2025/{file},4242,{new string('0', 64)}\n";

    [Fact]
    public void UsesDeclaredAssetPattern_NotHardcodedSqlitePattern()
    {
        // A non-sqlite dependency: the hardcoded sqlite-tools pattern would never match this,
        // so a successful resolve proves the dep's own AssetPattern drove the match.
        var page = Product("foo-42.zip");
        var url = DependencyManagerService.BuildVersionedDownloadUrl(page, Dep(@"foo-\d+\.zip"));
        Assert.Equal("https://sqlite.org/2025/foo-42.zip", url);
    }

    [Fact]
    public void FallsBackToSqlitePattern_WhenAssetPatternNull()
    {
        // The page has the files for all systems; the one for this system is taken.
        var page = Product("sqlite-tools-osx-x64-3450100.zip") + Product("sqlite-tools-linux-x64-3450100.zip")
            + Product("sqlite-tools-win-x64-3450100.zip");
        var here = OperatingSystem.IsWindows() ? "win" : "linux";
        var url = DependencyManagerService.BuildVersionedDownloadUrl(page, Dep(null));
        Assert.Equal($"https://sqlite.org/2025/sqlite-tools-{here}-x64-3450100.zip", url);
    }
}
