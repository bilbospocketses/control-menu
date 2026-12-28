using ControlMenu.Common.Paths;
using Xunit;

namespace ControlMenu.Common.Tests.Paths;

public class PathResolverTests
{
    /// <summary>A path of the system the test runs on; the other one's has no folders in it here.</summary>
    private static string Here(string windows, string linux) => OperatingSystem.IsWindows() ? windows : linux;

    [Fact]
    public void DeriveInstallRoot_FromExeUnderCurrentSubdir_ReturnsParentOfCurrent()
    {
        var exe = Here(@"C:\Program Files\ControlMenu\current\ControlMenuLauncher.exe", "/opt/ControlMenu/current/ControlMenuLauncher.exe");
        var root = PathResolver.DeriveInstallRoot(exe);
        Assert.Equal(Here(@"C:\Program Files\ControlMenu", "/opt/ControlMenu"), root);
    }

    [Fact]
    public void DeriveInstallRoot_FromExeUnderArbitraryDevPath_ReturnsParentDir()
    {
        // Dev mode: exe lives at <repo>/src/ControlMenuLauncher/bin/Release/net10.0/ControlMenuLauncher.exe.
        // The "install root" semantic is "exe.parent().parent()" — for dev that
        // resolves to the bin folder's grandparent (Release/), which is fine
        // because no AppConfig lives there and the lenient loader returns
        // defaults in dev. Mirrors paths.rs::compute install_root derivation.
        var exe = Here(@"C:\repo\src\ControlMenuLauncher\bin\Release\net10.0\ControlMenuLauncher.exe",
            "/repo/src/ControlMenuLauncher/bin/Release/net10.0/ControlMenuLauncher.exe");
        var root = PathResolver.DeriveInstallRoot(exe);
        Assert.Equal(Here(@"C:\repo\src\ControlMenuLauncher\bin\Release", "/repo/src/ControlMenuLauncher/bin/Release"), root);
    }

    [Fact]
    public void DeriveInstallRoot_NullOrEmpty_Throws()
    {
        Assert.Throws<ArgumentException>(() => PathResolver.DeriveInstallRoot(null!));
        Assert.Throws<ArgumentException>(() => PathResolver.DeriveInstallRoot(string.Empty));
    }

    [Fact]
    public void DeriveInstallRoot_ExeWithNoGrandparent_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => PathResolver.DeriveInstallRoot(Here(@"C:\foo.exe", "/foo.exe")));

        // It has a folder; what is missing is the one above.
        Assert.Contains("exeDir has no parent", ex.Message);
    }
}
