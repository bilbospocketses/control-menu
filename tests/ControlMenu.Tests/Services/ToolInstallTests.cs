using System.Net;
using System.IO.Compression;
using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using ControlMenu.Modules;
using ControlMenu.Modules.AndroidDevices;
using ControlMenu.Modules.Cameras;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Modules.Imaging;
using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Modules.Jellyfin;
using ControlMenu.Services;
using ControlMenu.Services.Archive;
using ControlMenu.Services.Verification;
using ControlMenu.Tests.Data;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Services;

/// <summary>
/// Installs and updates of the tools, from the download to the files in the tool's folder. The
/// declarations are the real ones; the archives are made up, and no program is started: what a
/// program "says" is the text in its file (see <see cref="StandInPrograms"/>).
/// </summary>
public class ToolInstallTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cm-tools-").FullName;
    private readonly InMemoryDbContextFactory _dbFactory = TestDbContextFactory.CreateFactory();
    private readonly Mock<IConfigurationService> _config = new();
    private readonly Mock<IHttpClientFactory> _http = new();
    private readonly Mock<IGo2RtcService> _go2Rtc = new();
    private readonly StandInPrograms _programs = new();
    private IArtifactVerifier _verifier =
        new StubArtifactVerifier(new VerificationResult(true, VerificationTier.PinnedHash, "SHA-256", "stub"));

    public void Dispose()
    {
        _dbFactory.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    // --- what the tests are made of ---

    private string ToolDir(string name) => Path.Combine(_root, "dependencies", name);

    /// <summary>The app's own declaration of a tool, with its folder under the test's.</summary>
    private ModuleDependency Declared(IToolModule module, string name) =>
        module.Dependencies.Single(d => d.Name == name) with { InstallPath = ToolDir(name) };

    private void Installed(string tool, params (string Name, string Content)[] files)
    {
        Directory.CreateDirectory(ToolDir(tool));
        foreach (var (name, content) in files) File.WriteAllText(Path.Combine(ToolDir(tool), name), content);
    }

    private Dictionary<string, string> FilesOf(string tool) =>
        Directory.GetFiles(ToolDir(tool)).ToDictionary(f => Path.GetFileName(f), File.ReadAllText);

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        return ms.ToArray();
    }

    private DependencyPathResolver Resolver(string moduleId, ModuleDependency dep) =>
        new([new FakeModule(moduleId, "Test", [dep])], _config.Object, StandInOwners.NothingForeign);

    private DependencyManagerService Service(string moduleId, ModuleDependency dep)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _config.Object);
        var wsScrcpy = new WsScrcpyService(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            _http.Object, NullLogger<WsScrcpyService>.Instance);
        IReadOnlyList<IToolModule> modules = [new FakeModule(moduleId, "Test", [dep])];
        return new DependencyManagerService(_dbFactory, modules, _programs, _http.Object, _config.Object, wsScrcpy,
            _go2Rtc.Object, Resolver(moduleId, dep),
            NullLogger<DependencyManagerService>.Instance, _verifier, new ArchiveExtractor());
    }

    private Guid Row(string moduleId, ModuleDependency dep, string? latest = null, string? downloadUrl = null)
    {
        using var db = _dbFactory.CreateDbContext();
        var row = new Dependency
        {
            Id = Guid.NewGuid(), ModuleId = moduleId, Name = dep.Name, SourceType = dep.SourceType,
            Status = DependencyStatus.UpdateAvailable, InstalledVersion = "0.0.1", LatestKnownVersion = latest,
            DownloadUrl = downloadUrl
        };
        db.Dependencies.Add(row);
        db.SaveChanges();
        return row.Id;
    }

    private Dependency Row(Guid id)
    {
        using var db = _dbFactory.CreateDbContext();
        return db.Dependencies.Find(id)!;
    }

    private Task<UpdateResult> InstallAsync(string moduleId, ModuleDependency dep, byte[] archive, Guid? row = null, bool allowUnverified = false)
    {
        _http.Setup(f => f.CreateClient("dependency-updates")).Returns(() => new HttpClient(new MockBinaryHttpHandler(archive)));
        var url = $"https://{dep.AllowedHosts[0]}/download/tool.zip";
        return Service(moduleId, dep).DownloadAndInstallAsync(
            row ?? Row(moduleId, dep), new AssetMatch("tool.zip", url, archive.Length, AutoSelected: true), allowUnverified);
    }

    // --- go2rtc: newer ones have another name in the download, and say their version elsewhere ---

    private ModuleDependency Go2Rtc => Declared(new CamerasModule(), "go2rtc");

    [Theory]
    [InlineData("go2rtc.exe", "out:go2rtc version 1.9.14 (a) windows/amd64", "1.9.14")]
    [InlineData("go2rtc_windows_amd64.exe", "err:go2rtc version 1.11.0 (a) windows/amd64", "1.11.0")]
    public async Task Go2RtcIsInstalledAsGo2RtcExe_WhateverItsNameInTheDownload(string nameInZip, string says, string version)
    {
        Installed("go2rtc", ("go2rtc.exe", "out:go2rtc version 1.9.12"));
        var row = Row("cameras", Go2Rtc);

        var result = await InstallAsync("cameras", Go2Rtc, Zip((nameInZip, says)), row);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(version, result.NewVersion);
        Assert.Equal(version, Row(row).InstalledVersion);
        Assert.Equal(says, FilesOf("go2rtc")["go2rtc.exe"]);
        Assert.DoesNotContain("go2rtc_windows_amd64.exe", FilesOf("go2rtc").Keys);
        _go2Rtc.Verify(g => g.Restart(), Times.Once); // the start checks the version again
    }

    [Fact]
    public async Task TheVersionIsReadFromTheErrorTextToo_AtTheStartAndForAPathTheUserEnters()
    {
        Installed("go2rtc", ("go2rtc.exe", "err:go2rtc version 1.11.0 (a) windows/amd64"));
        var service = Service("cameras", Go2Rtc);

        await service.SyncDependenciesAsync();
        var atTheStart = Assert.Single(await service.GetAllDependenciesAsync()).InstalledVersion;
        var entered = await service.ValidateManualPathAsync("go2rtc", "cameras", Path.Combine(ToolDir("go2rtc"), "go2rtc.exe"));

        Assert.Equal(("1.11.0", "1.11.0"), (atTheStart, entered?.Version));
    }

    // --- ImageMagick: only ever with our policy.xml ---

    private const string OpenPolicy = "<policymap></policymap>";

    private ModuleDependency Magick => Declared(new ImagingModule(), "magick");

    private static string MagickExe => InstallPathResolver.WithExecutableSuffix("magick");

    private static string OurPolicy =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Modules", "Imaging", "Resources", "magick-policy.xml"));

    private static byte[] MagickArchive(string version) =>
        Zip((MagickExe, $"out:Version: ImageMagick {version} Q8 x64"), ("policy.xml", OpenPolicy), ("colors.xml", "new"));

    /// <summary>The policy.xml that lay beside ImageMagick at each start of it.</summary>
    private List<string?> PoliciesAtStart()
    {
        var seen = new List<string?>();
        _programs.OnStart = exe =>
        {
            var policy = Path.Combine(Path.GetDirectoryName(exe)!, "policy.xml");
            seen.Add(File.Exists(policy) ? File.ReadAllText(policy) : null);
        };
        return seen;
    }

    private void UserChoseFolder(string tool, string dir) =>
        _config.Setup(c => c.GetSettingAsync($"dep-path-{tool}", It.IsAny<string?>())).ReturnsAsync(dir);

    [Fact]
    public async Task AnUpdateOfImageMagick_HasOurPolicy_BeforeItsFirstStartAndAfterwards()
    {
        Installed("magick", (MagickExe, "out:Version: ImageMagick 7.1.2-25"), ("policy.xml", OurPolicy));
        var policies = PoliciesAtStart();

        var result = await InstallAsync("imaging", Magick, MagickArchive("7.1.2-26"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal([OurPolicy], policies);
        Assert.Equal(OurPolicy, FilesOf("magick")["policy.xml"]);
        Assert.Contains("7.1.2-26", FilesOf("magick")[MagickExe]);
    }

    [Fact]
    public async Task WithoutOurPolicy_ImageMagickIsNotInstalled_AndTheOldOneStays()
    {
        Installed("magick", (MagickExe, "old"), ("policy.xml", "old policy"));
        var dep = Magick with { OwnFiles = new Dictionary<string, string> { ["policy.xml"] = Path.Combine(_root, "not-there.xml") } };

        var result = await InstallAsync("imaging", dep, MagickArchive("7.1.2-26"));

        Assert.False(result.Success);
        Assert.Empty(_programs.Started);
        Assert.Equal(new() { [MagickExe] = "old", ["policy.xml"] = "old policy" }, FilesOf("magick"));
    }

    [Theory]
    [InlineData(OpenPolicy)]
    [InlineData(null)]
    public async Task AnInstalledImageMagick_GetsOurPolicyAtTheStart_BeforeItRuns(string? policy)
    {
        Installed("magick", (MagickExe, "out:Version: ImageMagick 7.1.2-25"));
        if (policy is not null) Installed("magick", ("policy.xml", policy));
        var policies = PoliciesAtStart();

        await Service("imaging", Magick).SyncDependenciesAsync();

        Assert.Equal([OurPolicy], policies);
        Assert.Equal(new() { [MagickExe] = "out:Version: ImageMagick 7.1.2-25", ["policy.xml"] = OurPolicy }, FilesOf("magick"));
    }

    [Fact]
    public async Task InAFolderTheUserChose_ThePolicyIsLeftAlone_AndImageMagickRuns()
    {
        Installed("mine", (MagickExe, "out:Version: ImageMagick 7.1.2-25"), ("policy.xml", "my own"));
        UserChoseFolder("magick", ToolDir("mine"));

        await Service("imaging", Magick).SyncDependenciesAsync();
        var exe = await Resolver("imaging", Magick).ResolveAsync("imaging", "magick");

        Assert.Equal("my own", FilesOf("mine")["policy.xml"]);
        Assert.Equal([exe], _programs.Started);
    }

    [Fact]
    public async Task IfOurPolicyCannotBePutThere_ImageMagickIsNotStarted_AndTheImagingToolsSaySo()
    {
        Installed("magick", (MagickExe, "out:Version: ImageMagick 7.1.2-25"));
        Directory.CreateDirectory(Path.Combine(ToolDir("magick"), "policy.xml")); // no file can get this name

        await Service("imaging", Magick).SyncDependenciesAsync(); // an exception here would end the app
        var images = new ImageService(_programs, Resolver("imaging", Magick), new TestPathResolver(_root));
        var ex = await Record.ExceptionAsync(() => images.GetInfoAsync([1]));

        Assert.Empty(_programs.Started);
        Assert.Contains("policy.xml", ex?.Message);
    }

    // --- an update that fails leaves the tool as it was ---

    private static readonly string[] AdbFiles =
        [InstallPathResolver.WithExecutableSuffix("adb"), "AdbWinApi.dll", "AdbWinUsbApi.dll", "libwinpthread-1.dll", "source.properties"];

    private ModuleDependency Adb => Declared(new AndroidDevicesModule(), "adb");

    private static string AdbSays(string version) => $"out:Android Debug Bridge version 1.0.41\nVersion {version}-1";

    private static (string Name, string Content)[] AdbOf(string version) =>
        AdbFiles.Select((name, i) => (name, i == 0 ? AdbSays(version) : $"{name} {version}")).ToArray();

    private static byte[] AdbArchive(string version) =>
        Zip(AdbOf(version).Select(f => ("platform-tools/" + f.Name, f.Content)).ToArray());

    [Fact]
    public async Task AnUpdate_ExchangesAllFilesOfTheTool_AndLeavesNoCopiesBehind()
    {
        Installed("adb", [.. AdbOf("35.0.2"), ("mine.txt", "mine")]);

        var result = await InstallAsync("android-devices", Adb, AdbArchive("37.0.1"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal([.. AdbOf("37.0.1").Order(), ("mine.txt", "mine")],
            FilesOf("adb").Select(f => (f.Key, f.Value)).OrderBy(f => f.Key == "mine.txt").ThenBy(f => f));
    }

    [Fact]
    public async Task IfOneFileOfTheToolIsInUse_AllOfThemStayTheOldOnes()
    {
        Installed("adb", AdbOf("35.0.2"));
        var third = Path.Combine(ToolDir("adb"), AdbFiles[2]);
        FileStream? inUse = null;
        if (OperatingSystem.IsWindows())
        {
            inUse = new FileStream(third, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        else // an open file stops nobody here; a folder of that name does
        {
            File.Delete(third);
            Directory.CreateDirectory(third);
        }

        UpdateResult result;
        using (inUse)
            result = await InstallAsync("android-devices", Adb, AdbArchive("37.0.1"));

        Assert.False(result.Success);
        Assert.Equal(AdbOf("35.0.2").Where(f => OperatingSystem.IsWindows() || f.Name != AdbFiles[2]).Order(),
            FilesOf("adb").Select(f => (f.Key, f.Value)).Order());
    }

    [Fact]
    public async Task ANewProgramThatDoesNotTellItsVersion_IsNotInstalled()
    {
        Installed("adb", AdbOf("35.0.2"));
        var row = Row("android-devices", Adb);

        var result = await InstallAsync("android-devices", Adb, Zip((AdbFiles[0], "out:something else")), row);

        Assert.False(result.Success);
        Assert.Equal(UpdateOutcome.Failed, result.Outcome);
        Assert.Equal(AdbOf("35.0.2").Order(), FilesOf("adb").Select(f => (f.Key, f.Value)).Order());
        Assert.Equal(("0.0.1", DependencyStatus.UpdateAvailable), (Row(row).InstalledVersion, Row(row).Status));
    }

    [Theory]
    [InlineData("after an update")]
    [InlineData("after one that failed")]
    [InlineData("after a second one")]
    public async Task FilesOfTheUser_InAFolderTheyChose_StayAsTheyAre(string when)
    {
        (string Name, string Content)[] theirs = [("policy.xml.old", "my settings of last year"), ("policy.xml.new", "my next ones"), ("colors.xml.new", "my colors")];
        Installed("mine", [(MagickExe, "out:Version: ImageMagick 7.1.2-25"), ("policy.xml", "x"), ("colors.xml", "x"), .. theirs]);
        UserChoseFolder("magick", ToolDir("mine"));
        var row = Row("imaging", Magick);
        if (when == "after one that failed") Directory.CreateDirectory(Path.Combine(ToolDir("mine"), "locale.xml")); // no file can get this name

        var result = await InstallAsync("imaging", Magick, Zip((MagickExe, "out:Version: ImageMagick 7.1.2-26"),
            ("policy.xml", OpenPolicy), ("colors.xml", "new"), ("locale.xml", "new")), row);
        Assert.Equal(when != "after one that failed", result.Success);
        if (when == "after a second one")
            Assert.True((await InstallAsync("imaging", Magick, MagickArchive("7.1.2-27"), row)).Success);

        Assert.Equal(theirs.Order(), FilesOf("mine").Where(f => theirs.Any(t => t.Name == f.Key)).Select(f => (f.Key, f.Value)).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCopyThatAnOldVersionKept_GoesWithAnUpdate_OnlyInTheAppsOwnFolder(bool chosenByUser)
    {
        var folder = chosenByUser ? "mine" : "magick";
        Installed(folder, (MagickExe, "out:Version: ImageMagick 7.1.2-25"), (MagickExe + ".bak", "kept"), ("colors.xml.bak", "never ours"));
        if (chosenByUser) UserChoseFolder("magick", ToolDir(folder));

        var result = await InstallAsync("imaging", Magick, MagickArchive("7.1.2-26"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(chosenByUser, FilesOf(folder).ContainsKey(MagickExe + ".bak"));
        Assert.True(FilesOf(folder).ContainsKey("colors.xml.bak"));
    }

    [Fact]
    public void TheToolsOwnProgram_IsTheLastFileOfAnUpdate()
    {
        // So an update that is cut off still shows the old version, and is offered again.
        Installed("download", AdbOf("37.0.1"));

        // Each file once as the program: one of them is the last on the disk by chance.
        foreach (var name in AdbFiles)
        {
            var files = DependencyManagerService.FilesToInstall(Path.Combine(ToolDir("download"), name));

            Assert.Equal(name, files[^1].Name);
            Assert.Equal(AdbFiles.Order(), files.Select(f => f.Name).Order());
        }
    }

    [Fact]
    public async Task ARelease_ThatIsNewerThanTheLastCheck_IsJudgedByItsOwnVersion()
    {
        // The last check found 1.9.14, whose hash is known. Meanwhile there is 1.11.0.
        _verifier = new ArtifactVerifier(_signatures, new HttpClient(new ThrowingHttpHandler()));
        var row = Row("cameras", Go2Rtc, latest: "1.9.14");
        var archive = Zip(("go2rtc_windows_amd64.exe", "err:go2rtc version 1.11.0"));
        _http.Setup(f => f.CreateClient("github-api")).Returns(() => new HttpClient(new MockHttpHandler(
            """{"tag_name": "v1.11.0", "assets": [{"name": "go2rtc_win64.zip", "browser_download_url": "https://github.com/x/go2rtc_win64.zip", "size": 1}]}""")));
        _http.Setup(f => f.CreateClient("dependency-updates")).Returns(() => new HttpClient(new MockBinaryHttpHandler(archive)));
        var service = Service("cameras", Go2Rtc);

        var asset = await service.ResolveDownloadAssetAsync(row);
        var result = await service.DownloadAndInstallAsync(row, asset!);

        Assert.Equal((UpdateOutcome.NeedsUnverifiedConfirmation, "1.11.0"), (result.Outcome, result.ConfirmVersion));
    }

    [Fact]
    public async Task AnImageMagickThatWasNeverThereAndNeverChecked_IsComparedWithItsKnownHash()
    {
        // The release says 7.1.2-25. The name of the file alone would give 7.1.2, for which no hash is known.
        _verifier = new ArtifactVerifier(_signatures, new HttpClient(new ThrowingHttpHandler()));
        _http.Setup(f => f.CreateClient("github-api")).Returns(() => new HttpClient(new MockHttpHandler(
            """{"tag_name": "7.1.2-25", "assets": [{"name": "ImageMagick-7.1.2-25-portable-Q8-x64.7z", "browser_download_url": "https://github.com/x/ImageMagick-7.1.2-25-portable-Q8-x64.7z", "size": 1}]}""")));
        _http.Setup(f => f.CreateClient("dependency-updates")).Returns(() => new HttpClient(new MockBinaryHttpHandler([1, 2, 3])));
        var service = Service("imaging", Magick);
        await service.SyncDependenciesAsync();
        var row = Assert.Single(await service.GetAllDependenciesAsync());
        Assert.Equal((null, null), (row.InstalledVersion, row.LatestKnownVersion));

        var asset = await service.ResolveDownloadAssetAsync(row.Id);
        var result = await service.DownloadAndInstallAsync(row.Id, asset!);

        // These three bytes are not ImageMagick, so the comparison with the known hash refuses them.
        Assert.Equal(UpdateOutcome.Failed, result.Outcome);
        Assert.Contains($"expected {Magick.KnownHashes["7.1.2-25"]}", result.ErrorMessage);
    }

    [Theory]
    [InlineData("the tool is not in the database")]
    [InlineData("it has no folder")]
    [InlineData("the address is gone")]
    [InlineData("the program is not in the download")]
    public async Task AnUpdateThatFails_IsCalledFailed(string why)
    {
        var dep = why == "it has no folder" ? Go2Rtc with { InstallPath = null } : Go2Rtc;
        var row = why == "the tool is not in the database" ? Guid.NewGuid() : Row("cameras", dep);
        _http.Setup(f => f.CreateClient("dependency-updates")).Returns(() => new HttpClient(why == "the address is gone"
            ? new MockHttpHandler("", HttpStatusCode.NotFound)
            : new MockBinaryHttpHandler(Zip(("readme.txt", "x")))));

        var result = await Service("cameras", dep).DownloadAndInstallAsync(row,
            new AssetMatch("tool.zip", "https://github.com/download/tool.zip", 1, AutoSelected: true));

        Assert.Equal((false, UpdateOutcome.Failed), (result.Success, result.Outcome));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task AfterAnUpdateThatFailed_TheOldGo2RtcIsThere_AndRunsAgainIfItRan(bool ran, int starts)
    {
        const string old = "out:go2rtc version 1.9.12";
        Installed("go2rtc", ("go2rtc.exe", old));
        Directory.CreateDirectory(Path.Combine(ToolDir("go2rtc"), "readme.txt")); // no file can get this name
        _go2Rtc.Setup(g => g.IsRunning).Returns(ran);
        string? atTheStart = null;
        _go2Rtc.Setup(g => g.Restart()).Callback(() => atTheStart = FilesOf("go2rtc").GetValueOrDefault("go2rtc.exe"));

        var result = await InstallAsync("cameras", Go2Rtc,
            Zip(("go2rtc_windows_amd64.exe", "err:go2rtc version 1.11.0"), ("readme.txt", "new")));

        Assert.False(result.Success);
        Assert.Equal(new() { ["go2rtc.exe"] = old }, FilesOf("go2rtc"));
        _go2Rtc.Verify(g => g.Restart(), Times.Exactly(starts)); // the start checks the version again
        Assert.Equal(ran ? old : null, atTheStart);
    }

    // --- which version is newer ---

    [Theory]
    [InlineData("magick", "7.1.2-25", "7.1.2-26", true)]
    [InlineData("magick", "7.1.2-25", "7.1.3-0", true)]
    [InlineData("magick", "7.1.2-25", "7.1.10-1", true)]
    [InlineData("magick", "7.1.2-9", "7.1.2-10", true)]
    [InlineData("magick", "7.1.2-25", "7.1.2-25", false)]
    [InlineData("magick", "7.1.2-26", "7.1.2-25", false)]
    [InlineData("magick", "7.1.10-1", "7.1.2-25", false)]
    [InlineData("vtracer", "1.0.0-alpha.3", "1.0.0", true)]
    [InlineData("vtracer", "1.0.0-alpha.3", "1.0.0-alpha.10", true)]
    [InlineData("vtracer", "1.0.0-alpha.3", "1.0.0-beta", true)]
    [InlineData("vtracer", "0.6.4", "1.0.0-alpha.3", true)]
    [InlineData("vtracer", "1.0.0-alpha.3", "1.0.0-alpha.3", false)]
    [InlineData("vtracer", "1.0.0", "1.0.0-alpha.3", false)]
    [InlineData("vtracer", "1.0.0", "0.6.4", false)]
    public async Task AnUpdateIsOffered_ExactlyWhenTheVersionIsNewer(string tool, string installed, string latest, bool offered)
    {
        var dep = Declared(new ImagingModule(), tool);
        Installed(tool, (InstallPathResolver.WithExecutableSuffix(tool), $"out:{(tool == "magick" ? "Version: ImageMagick" : tool)} {installed}"));
        _http.Setup(f => f.CreateClient("github-api"))
            .Returns(() => new HttpClient(new MockHttpHandler($$"""{"tag_name": "{{latest}}", "assets": []}""")));

        var result = await Service("imaging", dep).CheckDependencyAsync(Row("imaging", dep));

        Assert.Equal((installed, latest), (result.InstalledVersion, result.LatestVersion));
        Assert.Equal(offered ? DependencyStatus.UpdateAvailable : DependencyStatus.UpToDate, result.Status);
    }

    [Theory]
    [InlineData("""{"assets": []}""")]
    [InlineData("""{"tag_name": "", "assets": []}""")]
    public async Task AReleaseWithoutAVersion_IsAFailedCheck(string answer)
    {
        Installed("go2rtc", ("go2rtc.exe", "out:go2rtc version 1.9.14"));
        _http.Setup(f => f.CreateClient("github-api")).Returns(() => new HttpClient(new MockHttpHandler(answer)));
        var row = Row("cameras", Go2Rtc, latest: "1.9.14");

        await Service("cameras", Go2Rtc).CheckDependencyAsync(row);

        Assert.Equal((DependencyStatus.CheckFailed, "1.9.14"), (Row(row).Status, Row(row).LatestKnownVersion));
    }

    // --- adb: Google's list also has previews, which are not for everybody ---

    /// <summary>The names of the channels and both entries of platform-tools, as published: first the
    /// preview 37.0.4, then the stable 37.0.3.</summary>
    private static readonly string AdbList =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "adb-list-2026-12-25.excerpt.xml"));

    private const string AdbAddressBefore = "https://dl.google.com/android/repository/platform-tools_r37.0.2-of-an-earlier-check.zip";

    private async Task<Dependency> CheckAdbAsync(string list)
    {
        Installed("adb", AdbOf("37.0.2"));
        _http.Setup(f => f.CreateClient("dependency-updates")).Returns(() => new HttpClient(new MockHttpHandler(list)));
        var row = Row("android-devices", Adb, latest: "37.0.2", downloadUrl: AdbAddressBefore);
        await Service("android-devices", Adb).CheckDependencyAsync(row);
        return Row(row);
    }

    [Theory]
    [InlineData(true)] // the list as it is
    [InlineData(false)]
    public async Task OnlyAStableAdbIsOffered_WhereverThePreviewIsInTheList(bool previewFirst)
    {
        const string entry = "  <remotePackage ";
        int first = AdbList.IndexOf(entry), second = AdbList.LastIndexOf(entry);
        var list = previewFirst ? AdbList : AdbList[..first] + AdbList[second..] + AdbList[first..second];

        var row = await CheckAdbAsync(list);

        Assert.Equal((DependencyStatus.UpdateAvailable, "37.0.3"), (row.Status, row.LatestKnownVersion));
        Assert.Equal($"https://dl.google.com/android/repository/platform-tools_r37.0.3-{(OperatingSystem.IsWindows() ? "win" : "linux")}.zip", row.DownloadUrl);
    }

    [Fact]
    public async Task WithoutAStableAdbInTheList_TheCheckSaysSo_AndTheAddressStays()
    {
        var row = await CheckAdbAsync(AdbList.Replace("<channelRef ref=\"channel-0\"/>", "<channelRef ref=\"channel-1\"/>"));

        Assert.Equal((DependencyStatus.CheckFailed, "37.0.2", AdbAddressBefore), (row.Status, row.LatestKnownVersion, row.DownloadUrl));
    }

    [Fact]
    public void TheScriptForTheKnownHashes_ReadsTheListLikeTheApp_AndTakesTheFileOfThatVersion()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var script = File.ReadAllText(Path.Combine(dir.FullName, "scripts", "update-dependency-hashes.ps1"));
        var addressOnWindows = Adb.DownloadUrlTemplate!.Replace("-linux.zip", "-win.zip");

        Assert.Contains($"'{Adb.VersionCheckPattern}'", script);
        Assert.Contains($"Get-RemoteHash -Url \"{addressOnWindows.Replace("{version}", "${adbVersion}")}\"", script);
    }

    // --- a download without a known hash: the signatures of its programs decide ---

    private readonly StandInSignatures _signatures = new();

    /// <summary>An update to a version whose hash is not known, checked by the real verifier.</summary>
    private Task<UpdateResult> InstallSignedAdbAsync(bool allowUnverified = false, byte[]? archive = null)
    {
        Installed("adb", AdbOf("35.0.2"));
        _verifier = new ArtifactVerifier(_signatures, new HttpClient(new ThrowingHttpHandler()));
        return InstallAsync("android-devices", Adb, archive ?? AdbArchive("37.0.1"), Row("android-devices", Adb, latest: "37.0.1"), allowUnverified);
    }

    private void AssertOldAdbIsThere_AndNothingWasStarted()
    {
        Assert.Empty(_programs.Started);
        Assert.Equal(AdbOf("35.0.2").Order(), FilesOf("adb").Select(f => (f.Key, f.Value)).Order());
    }

    [Fact]
    public async Task AnAdbSignedByGoogle_IsInstalledWithoutAWarning_AfterEveryProgramOfItWasChecked()
    {
        List<string>? checkedBeforeTheFirstStart = null;
        _programs.OnStart = _ => checkedBeforeTheFirstStart ??= [.. _signatures.Inspected];

        var result = await InstallSignedAdbAsync();

        Assert.True(result.Success, $"{result.Outcome}: {result.ErrorMessage}");
        Assert.Equal(AdbFiles[..4].Order(), checkedBeforeTheFirstStart?.Order());
    }

    [Theory]
    [InlineData(0, true, "CN=Somebody Else", false)]
    [InlineData(0, true, "CN=Somebody Else", true)]
    [InlineData(2, true, "CN=Somebody Else", false)]
    [InlineData(2, true, "CN=Somebody Else", true)]
    [InlineData(3, false, "CN=Google LLC", false)] // changed after it was signed
    [InlineData(3, false, "CN=Google LLC", true)]
    [InlineData(1, false, null, false)] // not signed, although the others are
    [InlineData(1, false, null, true)]
    public async Task OneProgramWithAWrongSignature_IsRefused_AlsoWithInstallAnyway(int file, bool trusted, string? signer, bool installAnyway)
    {
        _signatures.Of[AdbFiles[file]] = new AuthenticodeInfo(signer is not null, trusted, signer);

        var result = await InstallSignedAdbAsync(installAnyway);

        Assert.Equal((false, UpdateOutcome.Failed), (result.Success, result.Outcome));
        Assert.Contains(AdbFiles[file], result.ErrorMessage);
        AssertOldAdbIsThere_AndNothingWasStarted();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnsignedDllInASubfolder_IsRefusedToo(bool installAnyway)
    {
        // Windows can load a DLL from a folder below that of the program.
        _signatures.Of["below.dll"] = new AuthenticodeInfo(false, false, null);
        var archive = Zip([.. AdbOf("37.0.1").Select(f => ("platform-tools/" + f.Name, f.Content)), ("platform-tools/more/below.dll", "x")]);

        var result = await InstallSignedAdbAsync(installAnyway, archive);

        Assert.Equal((false, UpdateOutcome.Failed), (result.Success, result.Outcome));
        Assert.Contains("below.dll", result.ErrorMessage);
        AssertOldAdbIsThere_AndNothingWasStarted();
    }

    [Fact]
    public async Task IfNoProgramIsSigned_TheWarningComes_BeforeAnythingIsStarted()
    {
        // As on Linux, where nothing can be said about signatures.
        foreach (var name in AdbFiles) _signatures.Of[name] = new AuthenticodeInfo(false, false, null);

        var result = await InstallSignedAdbAsync();

        Assert.Equal((false, UpdateOutcome.NeedsUnverifiedConfirmation), (result.Success, result.Outcome));
        AssertOldAdbIsThere_AndNothingWasStarted();
        Assert.True((await InstallSignedAdbAsync(allowUnverified: true)).Success);
    }

    [Fact]
    public async Task IfNoSignatureCouldBeRead_TheSameWarningComes_WithTheCause()
    {
        foreach (var name in AdbFiles) _signatures.Of[name] = new AuthenticodeInfo(false, false, null, "The file is in use");

        var result = await InstallSignedAdbAsync();

        Assert.Equal((false, UpdateOutcome.NeedsUnverifiedConfirmation, "CN=Google LLC"), (result.Success, result.Outcome, result.ConfirmMissingSigner));
        AssertOldAdbIsThere_AndNothingWasStarted();
        Assert.Equal("The file is in use", result.ConfirmSignatureProblem);
        Assert.True((await InstallSignedAdbAsync(allowUnverified: true)).Success);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheWarning_KnowsWhetherTheMakerPublishesChecksums(bool publishes)
    {
        _verifier = new ArtifactVerifier(_signatures, new HttpClient(new ThrowingHttpHandler())); // the list cannot be read
        var (module, dep) = publishes ? ("imaging", Magick) : ("cameras", Go2Rtc);

        var result = await InstallAsync(module, dep, Zip(("x", "x")), Row(module, dep, latest: "99.0.0"));

        Assert.Equal((UpdateOutcome.NeedsUnverifiedConfirmation, publishes), (result.Outcome, result.ConfirmChecksumPublished));
        Assert.Equal(publishes, result.ConfirmChecksumProblem?.StartsWith("Control Menu could not read the maker's list of checksums: ") == true);
    }

    // --- sqlite's address is on its page, with the year in it ---

    private static readonly string SqlitePage =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sqlite-download-2026-12-25.html"));

    private static readonly string SqliteFile = $"sqlite-tools-{(OperatingSystem.IsWindows() ? "win" : "linux")}-x64-3550000.zip";

    private const string SqliteAddressBefore = "https://sqlite.org/2026/sqlite-tools-of-an-earlier-check.zip";

    private ModuleDependency Sqlite => Declared(new JellyfinModule(), "sqlite3");

    /// <summary>Looks for updates of an installed sqlite3 with this page; gives what the row has afterwards.</summary>
    private async Task<Dependency> CheckSqliteAsync(string page, string installed)
    {
        Installed("sqlite3", (InstallPathResolver.WithExecutableSuffix("sqlite3"), $"out:{installed} 2026-04-01"));
        _http.Setup(f => f.CreateClient("dependency-updates")).Returns(() => new HttpClient(new MockHttpHandler(page)));
        var row = Row("jellyfin", Sqlite, latest: "3.54.0", downloadUrl: SqliteAddressBefore);
        await Service("jellyfin", Sqlite).CheckDependencyAsync(row);
        return Row(row);
    }

    [Theory]
    [InlineData("2026")] // the page as it is
    [InlineData("2027")]
    public async Task SqlitesAddress_HasTheYearFromThePage(string year)
    {
        var row = await CheckSqliteAsync(SqlitePage.Replace("PRODUCT,3.55.0,2026/", $"PRODUCT,3.55.0,{year}/"), "3.53.0");

        Assert.Equal((DependencyStatus.UpdateAvailable, "3.55.0"), (row.Status, row.LatestKnownVersion));
        Assert.Equal($"https://sqlite.org/{year}/{SqliteFile}", row.DownloadUrl);
    }

    public static TheoryData<string> PagesOfNoUse => ["no list", "our file is not in it", "another address", "another host"];

    [Theory]
    [MemberData(nameof(PagesOfNoUse))]
    public async Task WhenSqlitesPageCannotBeUsed_TheCheckSaysSo_AndTheAddressStays(string what)
    {
        var page = what switch
        {
            "no list" => SqlitePage.Replace("PRODUCT,", ""),
            "our file is not in it" => SqlitePage.Replace(SqliteFile, "other.zip"),
            "another address" => SqlitePage.Replace("2026/" + SqliteFile, "https://somebody.example/2026/" + SqliteFile),
            _ => SqlitePage.Replace("2026/" + SqliteFile, "//somebody.example/2026/" + SqliteFile)
        };

        var row = await CheckSqliteAsync(page, "3.53.0");

        Assert.Equal((DependencyStatus.CheckFailed, "3.54.0", SqliteAddressBefore), (row.Status, row.LatestKnownVersion, row.DownloadUrl));
    }

    [Theory]
    [InlineData(true, DependencyStatus.UpToDate)]
    [InlineData(false, DependencyStatus.CheckFailed)] // nothing was read, so nothing is known
    public async Task TheNewestSqlite_IsUpToDate_OnlyIfThePageSaysSo(bool withList, DependencyStatus status)
    {
        var row = await CheckSqliteAsync(withList ? SqlitePage : SqlitePage.Replace("PRODUCT,", ""), "3.55.0");

        Assert.Equal(status, row.Status);
    }

    [Fact]
    public async Task SqliteCanBeInstalledTheFirstTime_WithoutThePage()
    {
        var service = Service("jellyfin", Sqlite);
        await service.SyncDependenciesAsync();
        var id = Assert.Single(await service.GetAllDependenciesAsync()).Id;
        _http.Setup(f => f.CreateClient("dependency-updates")).Returns(() => new HttpClient(new ThrowingHttpHandler()));
        await service.CheckDependencyAsync(id);
        Assert.Equal((DependencyStatus.CheckFailed, Sqlite.DownloadUrl), (Row(id).Status, Row(id).DownloadUrl));

        var result = await InstallAsync("jellyfin", Sqlite,
            Zip((InstallPathResolver.WithExecutableSuffix("sqlite3"), "out:3.53.0 2026-04-01")), id);

        Assert.Equal("3.53.0", result.NewVersion);
    }

    // --- where a download comes from ---

    private ModuleDependency Potrace => Declared(new ImagingModule(), "potrace");

    private static readonly byte[] PotraceArchive = Zip(("potrace-1.16.win64/" + InstallPathResolver.WithExecutableSuffix("potrace"), "out:potrace 1.16."));

    /// <summary>The answer to a download, after a redirect to <paramref name="from"/>.</summary>
    private void DownloadAnswers(string from, HttpStatusCode status, HttpContent content) =>
        _http.Setup(f => f.CreateClient("dependency-updates")).Returns(() => new HttpClient(new RedirectedAnswer(new Uri(from), status, content)));

    private Task<UpdateResult> DownloadPotraceAsync(Guid row, string fileName = "potrace.zip") =>
        Service("imaging", Potrace).DownloadAndInstallAsync(row, new AssetMatch(fileName, Potrace.DownloadUrl!, 1, AutoSelected: true));

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.OK)]
    public async Task ARedirect_IsNotKeptAsTheAddress(HttpStatusCode status)
    {
        var row = Row("imaging", Potrace, downloadUrl: Potrace.DownloadUrl);
        DownloadAnswers("https://a-mirror.dl.sourceforge.net/potrace.zip", status, new ByteArrayContent(PotraceArchive));

        var result = await DownloadPotraceAsync(row);

        Assert.Equal(status == HttpStatusCode.OK, result.Success);
        Assert.Equal(Potrace.DownloadUrl, Row(row).DownloadUrl);
    }

    [Fact]
    public async Task AToolWithAFixedAddress_GetsItFromTheProgramAtEachStart()
    {
        var row = Row("imaging", Potrace, downloadUrl: "https://a-mirror.dl.sourceforge.net/gone.zip");

        await Service("imaging", Potrace).SyncDependenciesAsync();

        Assert.Equal(Potrace.DownloadUrl, Row(row).DownloadUrl);
    }

    [Fact]
    public async Task AToolWhoseAddressDependsOnTheVersion_KeepsTheOneOfTheLastCheck()
    {
        const string checkedAddress = "https://dl.google.com/android/repository/platform-tools_r37.0.1-win.zip";
        var row = Row("android-devices", Adb, downloadUrl: checkedAddress);

        await Service("android-devices", Adb).SyncDependenciesAsync();

        Assert.Equal(checkedAddress, Row(row).DownloadUrl);
    }

    [Theory]
    [InlineData("https://somebody.example/potrace.zip", HttpStatusCode.OK)]
    [InlineData("http://potrace.sourceforge.net/potrace.zip", HttpStatusCode.OK)]
    [InlineData("https://potrace.sourceforge.net/gone", HttpStatusCode.NotFound)]
    public async Task ADownloadFromElsewhereOrWithAnError_IsClosed_WithoutReadingIt(string from, HttpStatusCode status)
    {
        var content = new WatchedContent();
        DownloadAnswers(from, status, content);

        var result = await DownloadPotraceAsync(Row("imaging", Potrace));

        Assert.False(result.Success);
        Assert.Equal((false, true), (content.WasRead, content.WasClosed));
    }

    [Fact]
    public async Task ANameWithAPath_StaysInTheFolderOfTheDownload()
    {
        var name = $"escaped-{Guid.NewGuid():N}.zip";
        DownloadAnswers(Potrace.DownloadUrl!, HttpStatusCode.OK, new ByteArrayContent(PotraceArchive));

        var result = await DownloadPotraceAsync(Row("imaging", Potrace), "../" + name);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "ControlMenu", name)));
    }

    // --- a program that never answers ---

    [Fact]
    public async Task EveryQuestionForAVersion_EndsAProgramThatDoesNotAnswer()
    {
        Installed("go2rtc", ("go2rtc.exe", "out:go2rtc version 1.9.14"));
        var service = Service("cameras", Go2Rtc);

        await service.SyncDependenciesAsync(); // while the app starts
        await service.ValidateManualPathAsync("go2rtc", "cameras", Path.Combine(ToolDir("go2rtc"), "go2rtc.exe"));
        await InstallAsync("cameras", Go2Rtc, Zip(("go2rtc.exe", "out:go2rtc version 1.9.15")),
            (await service.GetAllDependenciesAsync())[0].Id); // the first start of a new one

        Assert.Equal((3, 0), (_programs.Started.Count, _programs.StartedWithoutALimit));
    }
}

internal sealed class RedirectedAnswer(Uri from, HttpStatusCode status, HttpContent content) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(status)
        {
            Content = content,
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, from)
        });
}

internal sealed class WatchedContent : HttpContent
{
    public bool WasRead { get; private set; }
    public bool WasClosed { get; private set; }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        WasRead = true;
        return Task.CompletedTask;
    }

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    protected override void Dispose(bool disposing)
    {
        WasClosed = true;
        base.Dispose(disposing);
    }
}

/// <summary>Stands in for the signatures: every program is signed by Google unless a test says otherwise.</summary>
internal sealed class StandInSignatures : IAuthenticodeInspector
{
    public Dictionary<string, AuthenticodeInfo> Of { get; } = [];
    public List<string> Inspected { get; } = [];

    public AuthenticodeInfo Inspect(string filePath)
    {
        var name = Path.GetFileName(filePath);
        Inspected.Add(name);
        // As on Windows: an archive has no signature.
        return name.EndsWith(".zip") ? new(false, false, null) : Of.GetValueOrDefault(name, new(true, true, "CN=Google LLC"));
    }
}

/// <summary>
/// Stands in for every program: a file that reads "out:..." or "err:..." writes the rest to its
/// output or its error text; any other file ends with an error. Remembers what was started.
/// </summary>
internal sealed class StandInPrograms : ICommandExecutor
{
    public List<string> Started { get; } = [];
    /// <summary>How many nobody would have ended if they had not answered.</summary>
    public int StartedWithoutALimit { get; private set; }
    /// <summary>Looks on at each start.</summary>
    public Action<string>? OnStart { get; set; }

    public Task<CommandResult> ExecuteAsync(string command, string? arguments = null, string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        Started.Add(command);
        if (!cancellationToken.CanBeCanceled) StartedWithoutALimit++;
        OnStart?.Invoke(command);
        var says = File.ReadAllText(command);
        return Task.FromResult(says[..Math.Min(4, says.Length)] switch
        {
            "out:" => new CommandResult(0, says[4..], "", false),
            "err:" => new CommandResult(0, "", says[4..], false),
            _ => new CommandResult(1, "", "not a program", false)
        });
    }

    public Task<CommandResult> ExecuteAsync(string command, IReadOnlyList<string> argumentList, string? workingDirectory = null,
        CancellationToken cancellationToken = default) => ExecuteAsync(command, string.Join(' ', argumentList), workingDirectory, cancellationToken);

    public Task<CommandResult> ExecuteAsync(CommandDefinition definition, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
