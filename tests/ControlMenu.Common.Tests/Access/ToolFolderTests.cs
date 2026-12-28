using ControlMenu.Common.Access;
using Xunit;

namespace ControlMenu.Common.Tests.Access;

/// <summary>What counts as something of another account among the tools.</summary>
public sealed class ToolFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cm-owners-").FullName;
    private readonly string _deps;
    private readonly StandInOwners _owners = new();
    private string? _link;

    public ToolFolderTests()
    {
        _deps = Path.Combine(_root, "dependencies");
        Put("go2rtc/go2rtc.exe");
        Put("go2rtc/lib/codec.dll");
        Put("go2rtc/lib/readme.txt");
        Put("platform-tools/adb.exe");
    }

    public void Dispose()
    {
        if (Directory.Exists(_link)) Directory.Delete(_link); // the link, not what it leads to: the call below fails on a junction
        Directory.Delete(_root, recursive: true);
    }

    private string At(string relative) => Path.Combine(_deps, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Put(string relative)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!);
        File.WriteAllText(At(relative), "a stand-in");
    }

    private string? Found(string toolDir) => ToolFolder.FirstForeign(_deps, toolDir, _owners);

    [Fact]
    public void ThingsOfMineAndOfTheAdministrators_AreFine()
    {
        _owners.Neutral.Add(At("go2rtc"));
        _owners.Neutral.Add(At("go2rtc/go2rtc.exe"));

        Assert.Null(Found(At("go2rtc")));
    }

    [Theory]
    [InlineData("go2rtc/go2rtc.exe")]
    [InlineData("go2rtc/lib/codec.dll")]
    [InlineData("go2rtc/lib/readme.txt")]
    [InlineData("go2rtc/lib")]
    [InlineData("go2rtc")]
    public void SomethingForeignInTheToolsFolder_IsFound_AndConcernsNoOtherTool(string foreign)
    {
        _owners.Foreign.Add(At(foreign));

        Assert.Equal(At(foreign), Found(At("go2rtc")));
        Assert.Null(Found(At("platform-tools")));
    }

    [Fact]
    public void AForeignDependenciesFolder_ConcernsEveryTool()
    {
        _owners.Foreign.Add(_deps);

        Assert.Equal(_deps, Found(At("go2rtc")));
        Assert.Equal(_deps, Found(At("platform-tools")));
        Assert.Equal(_deps, Found(At("not-there-yet")));
    }

    [Fact]
    public void AToolDeeperInTheFolder_IsHeldToTheWholeFolder()
    {
        // It can load what lies above it too.
        _owners.Foreign.Add(At("go2rtc/go2rtc.exe"));

        Assert.Equal(At("go2rtc/go2rtc.exe"), Found(At("go2rtc/lib")));
    }

    [Theory]
    [InlineData("go2rtc/go2rtc.exe", true)]
    [InlineData("go2rtc/lib/codec.dll", true)]
    [InlineData("go2rtc/lib", true)]
    [InlineData("go2rtc/lib/readme.txt", false)]
    public void AnOwnerThatCannotBeRead_CountsForAProgramADllAndAFolder(string unreadable, bool counts)
    {
        _owners.Unreadable.Add(At(unreadable));

        Assert.Equal(counts ? At(unreadable) : null, Found(At("go2rtc")));
    }

    [Fact]
    public void AFolderElsewhere_IsNotLookedAt()
    {
        var own = Directory.CreateDirectory(Path.Combine(_root, "dependencies-of-mine")).FullName;
        _owners.Foreign.Add(own);
        _owners.Foreign.Add(_deps);

        Assert.Null(Found(own));
    }

    [Theory]
    [InlineData("go2rtc", "go2rtc")]
    [InlineData("go2rtc/lib/x", "go2rtc")]
    [InlineData("", "")]
    [InlineData("..", null)]
    [InlineData("../dependencies-old/go2rtc", null)]
    public void TopOf_IsTheFolderRightUnderDependencies(string toolDir, string? expected)
    {
        Assert.Equal(expected is null ? null : Path.TrimEndingDirectorySeparator(At(expected)), ToolFolder.TopOf(_deps, At(toolDir)));
    }

    [Fact]
    public void ALinkInAFolder_IsNotFollowed()
    {
        // Round in circles otherwise. On Windows a junction, which needs no administrator rights.
        var round = _link = At("go2rtc/lib/round");
        if (OperatingSystem.IsWindows())
        {
            using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c mklink /J \"{round}\" \"{At("go2rtc")}\"")
                { UseShellExecute = false, CreateNoWindow = true })!;
            mklink.WaitForExit();
        }
        else
        {
            Directory.CreateSymbolicLink(round, At("go2rtc"));
        }
        Assert.True(Directory.Exists(Path.Combine(round, "lib")), "the link is not there");
        // Only by way of the link: the file itself is fine.
        _owners.Foreign.Add(Path.Combine(round, "go2rtc.exe"));

        Assert.Null(Found(At("go2rtc")));
    }

    [Fact]
    public void TheRealOne_ChangesNothingOutsideWindows_AndKnowsMyOwnFileOnIt()
    {
        var owner = FileOwners.OfThisComputer().OwnerOf(At("go2rtc/go2rtc.exe"));

        // An administrator's files belong to the administrators.
        if (OperatingSystem.IsWindows()) Assert.NotEqual(FileOwner.Foreign, owner);
        else Assert.Equal(FileOwner.Me, owner);
    }
}
