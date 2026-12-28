using ControlMenu.Common.Paths;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Tests.TestHelpers;

namespace ControlMenu.Tests.Modules.Jellyfin;

/// <summary>Which folders may be chosen for backups and logs. Nothing here touches the disk.</summary>
public class ChosenFolderTests
{
    private static readonly string Drive = OperatingSystem.IsWindows() ? @"C:\" : "/";
    private static readonly string Program = Path.Combine(Drive, "Program Files", "ControlMenu");
    private static readonly IDataPathResolver Installed =
        new InstalledPathResolver(Program, Path.Combine(Drive, "ProgramData", "ControlMenu"));

    [Theory]
    [InlineData("MyBackups")]
    [InlineData("C:MyBackups")]  // on drive C, from wherever the program is there
    [InlineData(@"\MyBackups")]  // on whatever drive the program runs from
    [InlineData(".")]
    public void APathThatIsNotFull_IsNotAcceptable_AndSaysWhatItMeans(string path)
    {
        var problem = ChosenFolder.Look(path, Installed);

        Assert.NotNull(problem);
        Assert.False(problem.IsFull);
        Assert.Equal(Path.GetFullPath(path), problem.FullPath);
        Assert.False(problem.InProgramFolder); // the tests do not run in there
    }

    [Fact]
    public void ARelativePath_ThatLeadsIntoTheProgramFolder_SaysSo()
    {
        var paths = new InstalledPathResolver(Directory.GetCurrentDirectory(), Path.Combine(Drive, "ProgramData", "ControlMenu"));

        Assert.Equal(new FolderProblem(Path.GetFullPath("MyBackups"), IsFull: false, InProgramFolder: true),
            ChosenFolder.Look("MyBackups", paths));
    }

    public static TheoryData<string> Inside => new(
        Program,
        Program + Path.DirectorySeparatorChar,
        Path.Combine(Program, "Backups"),                       // all of it, not only current
        Path.Combine(Program, "current", "Backups"),
        Path.Combine(Program, "..backups"),                     // a name, not the folder above
        Path.Combine(Drive, "Backups", "..", "Program Files", "ControlMenu", "x"));

    [Theory]
    [MemberData(nameof(Inside))]
    public void AFullPathInTheProgramFolder_IsNotAcceptable(string path)
    {
        var problem = ChosenFolder.Look(path, Installed);

        Assert.Equal(new FolderProblem(Path.GetFullPath(path), IsFull: true, InProgramFolder: true), problem);
    }

    public static TheoryData<string> Outside => new(
        Path.Combine(Drive, "Backups"),
        Path.Combine(Drive, "Program Files", "ControlMenu-Backups"),   // only begins like it
        Path.Combine(Program, "..", "Backups"),
        Path.Combine(Drive, "ProgramData", "ControlMenu", "jellyfin-backups"),
        OperatingSystem.IsWindows() ? @"\\nas\share\Backups" : "//nas/share/Backups");

    [Theory]
    [MemberData(nameof(Outside))]
    public void AFullPathOutsideTheProgramFolder_IsAcceptable(string path)
    {
        Assert.Null(ChosenFolder.Look(path, Installed));
    }

    [Fact]
    public void UpperAndLowerCase_CountAsTheSystemHasThem()
    {
        var problem = ChosenFolder.Look(Path.Combine(Drive, "PROGRAM FILES", "controlmenu", "x"), Installed);

        Assert.Equal(OperatingSystem.IsWindows(), problem is not null);
    }

    [Fact]
    public void WithoutAnInstallation_TheDefaultFoldersInTheProgramsOwnFolder_AreAcceptable()
    {
        var dev = new DevDataPathResolver(Program);

        Assert.Null(ChosenFolder.Look(OperationLogger.GetDefaultBackupDirectory(dev), dev));
        Assert.Null(ChosenFolder.Look(OperationLogger.GetDefaultLogDirectory(dev), dev));
        Assert.NotNull(ChosenFolder.Look("MyBackups", dev));
    }
}
