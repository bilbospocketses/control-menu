using System.Runtime.Versioning;
using ControlMenu.Services;

namespace ControlMenu.Tests.Services;

public partial class WindowsArpTableProviderTests
{
    [Fact]
    [SupportedOSPlatform("windows")]
    public void Read_OnWindows_MarshalsWithoutThrowing()
    {
        // P/Invoke smoke — exercises the real GetIpNetTable
        var entries = WindowsArpTableProvider.Read();
        Assert.NotNull(entries); // may be empty on a sparse runner, but must marshal without throwing
    }
}
