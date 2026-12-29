using System.Runtime.Versioning;
using ControlMenu.Launcher.Supervisor;
using Xunit;

namespace ControlMenu.Launcher.Tests.Supervisor;

/// <summary>The one the launcher uses. Every other row hands in rights of its own.</summary>
public sealed class RealUpdateInstallerTests
{
    [Fact]
    [SupportedOSPlatform("windows")]
    public void TheRealOne_SetsTheRightsOfTheUnpackFolder() =>
        Assert.IsType<WindowsUnpackFolderRights>(new VelopackUpdateInstaller().UnpackRights);
}
