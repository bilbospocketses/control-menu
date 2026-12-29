using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using ControlMenu.Modules;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Services.Archive;
using ControlMenu.Services.Verification;
using ControlMenu.Tests.Data;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Services;

/// <summary>
/// A tool with something of another Windows account in its folder is neither started nor changed, on
/// whatever way it is asked for, and the others go on working. Two made-up tools; what a program "says"
/// is the text in its file, and no program is started (<see cref="StandInPrograms"/>).
/// </summary>
public sealed class ForeignToolFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cm-foreign-").FullName;
    private readonly string _deps;
    private readonly InMemoryDbContextFactory _dbFactory = TestDbContextFactory.CreateFactory();
    private readonly Mock<IConfigurationService> _config = new();
    private readonly Mock<IHttpClientFactory> _http = new(MockBehavior.Strict);
    private readonly StandInPrograms _programs = new();
    private readonly StandInOwners _owners = new();
    private readonly IReadOnlyList<IToolModule> _modules;
    private readonly ForeignToolFiles _foreignFiles;

    public ForeignToolFilesTests()
    {
        _deps = Path.Combine(_root, "dependencies");
        _foreignFiles = new ForeignToolFiles(_owners, _deps, NullLogger<ForeignToolFiles>.Instance);
        _modules = [new FakeModule("tools", "Test", [Tool("one"), Tool("two")])];
        foreach (var name in new[] { "one", "two" })
        {
            Directory.CreateDirectory(Path.Combine(_deps, name, "lib"));
            File.WriteAllText(Exe(name), "out:version 1.0");
        }
    }

    public void Dispose()
    {
        _dbFactory.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private ModuleDependency Tool(string name) => new()
    {
        Name = name, ExecutableName = name, VersionCommand = $"{name} --version", VersionPattern = @"version ([\d.]+)",
        SourceType = UpdateSourceType.Manual, InstallPath = Path.Combine(_deps, name),
    };

    private string Exe(string name) => Path.Combine(_deps, name, InstallPathResolver.WithExecutableSuffix(name));

    private string Foreign(params string[] parts)
    {
        var path = Path.Combine([_deps, .. parts]);
        if (!Path.Exists(path)) File.WriteAllText(path, "foreign");
        _owners.Foreign.Add(path);
        return path;
    }

    private DependencyPathResolver Resolver() => new(_modules, _config.Object, _foreignFiles);

    private DependencyManagerService Manager()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _config.Object);
        var wsScrcpy = new WsScrcpyService(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            _http.Object, NullLogger<WsScrcpyService>.Instance);
        return new DependencyManagerService(_dbFactory, _modules, _programs, _http.Object, _config.Object, wsScrcpy,
            Mock.Of<IGo2RtcService>(), Resolver(), NullLogger<DependencyManagerService>.Instance,
            new StubArtifactVerifier(new VerificationResult(true, VerificationTier.PinnedHash, "SHA-256", "stub")), new ArchiveExtractor());
    }

    private Dictionary<string, string> AllFiles() =>
        Directory.GetFiles(_deps, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);

    public static TheoryData<string[]> Places => new(
        ["one", "version.dll"],     // beside the program
        ["one", "lib", "x.dll"],    // in a subfolder
        ["one"]);                   // the folder itself

    [Theory]
    [MemberData(nameof(Places))]
    public async Task TheToolIsRefused_WithTheFilesName_AndTheOtherOneWorks(string[] place)
    {
        var foreign = Foreign(place);

        var ex = await Assert.ThrowsAsync<ForeignToolFileException>(() => Resolver().ResolveAsync("tools", "one"));

        Assert.Equal(foreign, ex.File);
        Assert.Contains(foreign, ex.Message);
        Assert.Contains("delete it, or have an administrator do it, and start Control Menu again", ex.Message);
        Assert.Equal(Exe("two"), await Resolver().ResolveAsync("tools", "two"));
    }

    [Fact]
    public async Task AForeignFile_IsNamed_AlsoWhileTheProgramIsMissing()
    {
        File.Delete(Exe("one"));
        var foreign = Foreign("one", "note.txt");

        var ex = await Assert.ThrowsAsync<ForeignToolFileException>(() => Resolver().ResolveAsync("tools", "one"));

        Assert.Equal(foreign, ex.File);
    }

    [Fact]
    public async Task AForeignDependenciesFolder_RefusesEveryTool()
    {
        _owners.Foreign.Add(_deps);

        foreach (var name in new[] { "one", "two" })
            Assert.Equal(_deps, (await Assert.ThrowsAsync<ForeignToolFileException>(() => Resolver().ResolveAsync("tools", name))).File);
    }

    [Fact]
    public async Task ADllWhoseOwnerCannotBeRead_RefusesTheTool()
    {
        var dll = Path.Combine(_deps, "one", "version.dll");
        File.WriteAllText(dll, "whose?");
        _owners.Unreadable.Add(dll);

        Assert.Equal(dll, (await Assert.ThrowsAsync<ForeignToolFileException>(() => Resolver().ResolveAsync("tools", "one"))).File);
    }

    [Fact]
    public async Task AFolderTheUserChoseElsewhere_IsNotLookedAt()
    {
        var own = Directory.CreateDirectory(Path.Combine(_root, "my-tools")).FullName;
        var exe = Path.Combine(own, Path.GetFileName(Exe("one")));
        File.WriteAllText(exe, "out:version 2.0");
        _owners.Foreign.Add(own);
        _owners.Foreign.Add(exe);
        _config.Setup(c => c.GetSettingAsync("dep-path-one", It.IsAny<string?>())).ReturnsAsync(own);

        Assert.Equal(exe, await Resolver().ResolveAsync("tools", "one"));
        Assert.Empty(_owners.Looked);
    }

    [Fact]
    public async Task EachFolderIsLookedAtOncePerStart()
    {
        for (var i = 0; i < 3; i++) await Resolver().ResolveAsync("tools", "one");

        Assert.Equal(1, _owners.Looked.Count(path => path == Exe("one")));
        Assert.DoesNotContain(Exe("two"), _owners.Looked);
    }

    [Fact]
    public async Task AFolderThatIsNotThereYet_IsLookedAtOnceItIs()
    {
        Directory.Delete(Path.Combine(_deps, "one"), recursive: true);
        Assert.Null(_foreignFiles.Refusal("one", Path.Combine(_deps, "one")));

        Directory.CreateDirectory(Path.Combine(_deps, "one"));
        File.WriteAllText(Exe("one"), "out:version 1.0");
        Foreign("one", "version.dll");

        await Assert.ThrowsAsync<ForeignToolFileException>(() => Resolver().ResolveAsync("tools", "one"));
    }

    [Fact]
    public async Task AtTheAppsStart_ItIsNotAskedForItsVersion_AndTheOtherOneIs()
    {
        Foreign("one", "version.dll");

        await Manager().SyncDependenciesAsync();

        Assert.Equal([Exe("two")], _programs.Started);
        var versions = (await Manager().GetAllDependenciesAsync()).ToDictionary(d => d.Name, d => d.InstalledVersion);
        Assert.Equal(new() { ["one"] = null, ["two"] = "1.0" }, versions);
    }

    [Fact]
    public async Task ACheckForUpdates_SaysWhy()
    {
        var foreign = Foreign("one", "version.dll");

        var result = await Manager().CheckDependencyAsync(Row("one"));

        Assert.Equal(DependencyStatus.CheckFailed, result.Status);
        Assert.Contains(foreign, result.ErrorMessage);
        Assert.Empty(_programs.Started);
    }

    [Fact]
    public async Task AnUpdate_ChangesNothing_AndSaysWhy()
    {
        var foreign = Foreign("one", "version.dll");
        var before = AllFiles();

        var result = await Manager().DownloadAndInstallAsync(Row("one"), new AssetMatch("one.zip", "https://example.test/one.zip", 1, true));

        Assert.False(result.Success);
        Assert.Contains(foreign, result.ErrorMessage);
        Assert.Equal(before, AllFiles());
        _http.VerifyNoOtherCalls(); // not even downloaded
    }

    [Fact]
    public async Task APathTheUserEnters_IsRefusedToo_IfItLiesThere()
    {
        Foreign("one", "version.dll");

        Assert.Null(await Manager().ValidateManualPathAsync("one", "tools", Exe("one")));
        Assert.Empty(_programs.Started);
    }

    [Fact]
    public void OutsideWindows_TheAppsOwnRegistration_FindsNothingForeign_AndOnItNotMyOwn()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IHostApplicationLifetime>());
        services.AddControlMenuServices(new TestPathResolver(_root));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var resolver = scope.ServiceProvider.GetRequiredService<IDependencyPathResolver>();

        Assert.IsType<DependencyPathResolver>(resolver);
        Assert.Null(resolver.Refusal("one", Path.Combine(_deps, "one")));
        Assert.Same(provider.GetRequiredService<ForeignToolFiles>(), scope.ServiceProvider.GetRequiredService<ForeignToolFiles>());
    }

    private Guid Row(string name)
    {
        using var db = _dbFactory.CreateDbContext();
        var row = new Dependency { Id = Guid.NewGuid(), ModuleId = "tools", Name = name, SourceType = UpdateSourceType.Manual };
        db.Dependencies.Add(row);
        db.SaveChanges();
        return row.Id;
    }
}
