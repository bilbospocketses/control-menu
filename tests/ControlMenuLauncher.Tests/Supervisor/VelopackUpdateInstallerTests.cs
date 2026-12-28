using ControlMenu.Launcher.Supervisor;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;
using Xunit;

namespace ControlMenu.Launcher.Tests.Supervisor;

/// <summary>
/// What Update.exe is told to do. Velopack's real update manager runs here on a made-up installation
/// of 1.3.2; only the start of Update.exe is recorded instead of done.
/// </summary>
public sealed class VelopackUpdateInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-installer-" + Guid.NewGuid().ToString("N"));

    public VelopackUpdateInstallerTests() => Directory.CreateDirectory(Path.Combine(_root, "packages"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <param name="program">The program folder; the packages lie in <paramref name="root"/>.</param>
    private sealed class Installation(string root, VelopackAsset? downloaded, string? program = null)
        : TestVelopackLocator("ControlMenu", "1.3.2", Path.Combine(root, "packages"), Path.Combine(program ?? root, "current"),
            program ?? root, Path.Combine(root, "Update.exe"), "stable", null, downloaded), IProcessImpl
    {
        public List<string[]> Started { get; } = [];
        public override IProcessImpl Process => this;
        string IProcessImpl.GetCurrentProcessPath() => throw new NotSupportedException();
        uint IProcessImpl.GetCurrentProcessId() => 4711;
        void IProcessImpl.StartProcess(string exePath, IEnumerable<string> args, string workDir, bool showWindow) =>
            Started.Add([exePath, .. args]);
        void IProcessImpl.Exit(int exitCode) => throw new InvalidOperationException("the launcher ends by itself");
    }

    private Installation Installed(string? downloaded, string? program = null)
    {
        if (downloaded is null) return new Installation(_root, null, program);
        var package = $"ControlMenu-{downloaded}-stable-full.nupkg";
        File.WriteAllText(Path.Combine(_root, "packages", package), "a made-up package");
        return new Installation(_root, new VelopackAsset
        {
            PackageId = "ControlMenu",
            Version = SemanticVersion.Parse(downloaded),
            Type = VelopackAssetType.Full,
            FileName = package,
        }, program);
    }

    private static VelopackUpdateInstaller Installer(Installation installation, IUnpackFolderRights? rights = null) =>
        new(() => new UpdateManager(new SimpleFileSource(new DirectoryInfo("not used")), null, installation), () => installation, rights);

    /// <summary>A stand-in for Windows' list that notes what had been started when it was set.</summary>
    private sealed class Rights(Installation installation, bool areRight = false, Exception? failure = null) : IUnpackFolderRights
    {
        public List<(string Folder, int StartedBefore)> Set { get; } = [];
        public List<string> LookedAt { get; } = [];

        public bool AreRight(string folder)
        {
            LookedAt.Add(folder);
            return areRight;
        }

        void IUnpackFolderRights.Set(string folder)
        {
            Set.Add((folder, installation.Started.Count));
            if (failure is not null) throw failure;
        }
    }

    /// <summary>As where only administrators may write into the program folder: the packages lie elsewhere.</summary>
    private Installation InstalledForAdministrators()
    {
        File.WriteAllText(Path.Combine(_root, "Update.exe"), "a stand-in");
        return Installed("1.3.3", Path.Combine(_root, "Program Files", "ControlMenu"));
    }

    private void Start(Installation installation, Rights rights)
    {
        var installer = Installer(installation, rights);
        Assert.Equal("1.3.3", installer.PendingVersion());
        installer.StartInstallation();
    }

    [Fact]
    public void TheFolderToUnpackIn_HasItsRightsBeforeUpdateExeStarts()
    {
        var installation = InstalledForAdministrators();
        var rights = new Rights(installation);

        Start(installation, rights);

        var folder = Path.Combine(_root, "packages", "VelopackTemp");
        Assert.Equal([(folder, 0)], rights.Set);
        Assert.True(Directory.Exists(folder));
        Assert.Single(installation.Started);
    }

    [Fact]
    public void AFolderToUnpackInThatIsRight_IsLeftAlone()
    {
        // After an update it may belong to the administrators, and then only they could set it again.
        var installation = InstalledForAdministrators();
        var rights = new Rights(installation, areRight: true, new UnauthorizedAccessException("made up"));

        Start(installation, rights);

        Assert.Empty(rights.Set);
        Assert.Single(installation.Started);
    }

    [Fact]
    public void IfItsRightsCannotBeSet_NothingIsInstalled()
    {
        var installation = InstalledForAdministrators();
        var rights = new Rights(installation, failure: new UnauthorizedAccessException("made up"));

        // The supervisor writes it into the note and starts the app again: ChildSupervisorTests.
        Assert.Throws<UnauthorizedAccessException>(() => Start(installation, rights));

        Assert.Empty(installation.Started);
    }

    [Fact]
    public void PackagesInTheProgramFolder_HaveItsRightsByThemselves()
    {
        File.WriteAllText(Path.Combine(_root, "Update.exe"), "a stand-in");
        var installation = Installed("1.3.3");
        var rights = new Rights(installation);

        Start(installation, rights);

        Assert.Empty(rights.LookedAt);
        Assert.Empty(rights.Set);
        Assert.Single(installation.Started);
    }

    [Fact]
    public void StartInstallation_TellsUpdateExeToWait_InstallThatPackage_AndStartTheAppAgain()
    {
        File.WriteAllText(Path.Combine(_root, "Update.exe"), "a stand-in");
        var installation = Installed("1.3.3");
        var installer = Installer(installation);

        Assert.Equal("1.3.2", installer.InstalledVersion());
        Assert.Equal("1.3.3", installer.PendingVersion());
        installer.StartInstallation();

        // Neither --silent (it could not ask for anything) nor --norestart.
        Assert.Equal(
            [
                Path.Combine(_root, "Update.exe"), "apply",
                "--package", Path.Combine(_root, "packages", "ControlMenu-1.3.3-stable-full.nupkg"),
                "--waitPid", "4711",
                "--rootDir", _root,
                "--packageDir", Path.Combine(_root, "packages"),
            ],
            Assert.Single(installation.Started));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1.3.2")]
    [InlineData("1.3.1")]
    public void WithoutANewerPackage_NothingIsPending_AndNothingStarts(string? downloaded)
    {
        File.WriteAllText(Path.Combine(_root, "Update.exe"), "a stand-in");
        var installation = Installed(downloaded);
        var installer = Installer(installation);

        Assert.Null(installer.PendingVersion());
        Assert.Throws<InvalidOperationException>(installer.StartInstallation);
        Assert.Empty(installation.Started);
    }

    [Fact]
    public void WithoutUpdateExe_StartInstallationThrows()
    {
        var installer = Installer(Installed("1.3.3"));
        Assert.Equal("1.3.3", installer.PendingVersion());

        Assert.Throws<FileNotFoundException>(installer.StartInstallation);
    }
}
