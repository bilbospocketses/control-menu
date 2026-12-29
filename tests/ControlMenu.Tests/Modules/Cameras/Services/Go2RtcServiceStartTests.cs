using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ControlMenu.Modules.Cameras.Entities;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Tests.Data;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Modules.Cameras.Services;

/// <summary>
/// When go2rtc is started and when it is not. Nothing real is started or ended: the process, the
/// port and the process list are stood in for; the version comes from a mocked command.
/// </summary>
public class Go2RtcServiceStartTests : IDisposable
{
    private const string BundledContent = "bundled go2rtc";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-go2rtc-" + Guid.NewGuid().ToString("N"));
    private readonly TestPathResolver _paths;
    private readonly string _ownExe;
    private readonly string _bundledExe;
    private string? _exe;
    private readonly List<string> _steps = [];
    private readonly Mock<ICameraService> _cameras = new();
    private readonly Mock<ICommandExecutor> _executor = new();
    private readonly CameraChangeNotifier _notifier = new();
    private readonly ListLogger _log = new();
    private readonly TestService _sut;

    public Go2RtcServiceStartTests()
    {
        _paths = new TestPathResolver(_root);
        Directory.CreateDirectory(_paths.GetConfigDir());
        _ownExe = Path.Combine(_paths.GetDependenciesDir(), "go2rtc", "go2rtc.exe");
        _bundledExe = Path.Combine(_paths.GetCurrentDir(), "seed", "dependencies", "go2rtc", "go2rtc.exe");
        _exe = _ownExe;

        _cameras.Setup(c => c.GetEnabledAsync()).Callback(() => _steps.Add("config")).ReturnsAsync(new List<Camera>());
        // The installed file's content is its version, so a replaced file reports a new one.
        _executor.Setup(e => e.ExecuteAsync(It.IsAny<string>(), "--version", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string exe, string _, string? _, CancellationToken _) => new CommandResult(
                0, File.ReadAllText(exe) == BundledContent ? "go2rtc version 1.9.14 (abc) windows/amd64" : File.ReadAllText(exe), "", false));

        var resolver = new Mock<IDependencyPathResolver>();
        resolver.Setup(r => r.ResolveAsync("cameras", "go2rtc", It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                OnFind?.Invoke();
                if (_foreignFile is not null) return Task.FromException<string>(new ForeignToolFileException("go2rtc", _foreignFile));
                return _exe is null
                    ? Task.FromException<string>(new DependencyNotInstalledException("cameras", "go2rtc", "none"))
                    : Task.FromResult(_exe);
            });

        var services = new ServiceCollection();
        services.AddSingleton(_cameras.Object);
        services.AddSingleton(_executor.Object);
        services.AddSingleton(resolver.Object);
        services.AddSingleton(new Mock<IDependencyManagerService>().Object);
        var lifetime = new Mock<IHostApplicationLifetime>();
        lifetime.Setup(l => l.ApplicationStopping).Returns(CancellationToken.None);

        _sut = new TestService(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            _log, _notifier, lifetime.Object, _paths, _steps);
    }

    private Action? OnFind { get; set; }
    private string? _foreignFile;

    public void Dispose()
    {
        _sut.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private static void Put(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static Camera Cam(int n, string? url) => new()
    {
        Id = Guid.Parse($"00000000-0000-0000-0000-00000000000{n}"), Name = $"Cam {n}", IpAddress = $"192.168.1.1{n}", RtspStreamUrl = url,
    };

    private string ConfigFile => Path.Combine(_paths.GetConfigDir(), "go2rtc.yaml");
    private static string OurSettings => Go2RtcService.BuildConfig([]);

    private static string Says(string version) => $"go2rtc version {version} (abc1234) windows/amd64";

    [Theory]
    [InlineData("1.9.12")]
    [InlineData("1.9.14")]
    [InlineData("1.9.14+dev.abc")]
    [InlineData("1.11.0")]
    [InlineData("2.0.0")]
    public async Task Starts_AVersionThatKnowsOurSettings(string version)
    {
        Put(_ownExe, Says(version));

        await _sut.StartAsync(default);

        Assert.Equal(["config", "spawn"], _steps);
        Assert.Equal(Go2RtcProblem.None, _sut.Problem);
    }

    [Theory]
    [InlineData("1.9.9")]
    [InlineData("1.9.11")]
    [InlineData("1.8.20")]
    public async Task DoesNotStart_AnOldVersion_InAFolderTheUserChose_AndLeavesItAlone(string version)
    {
        _exe = Path.Combine(_root, "users-own", "go2rtc.exe");
        Put(_exe, Says(version));
        Put(_bundledExe, BundledContent);

        await _sut.StartAsync(default);

        Assert.DoesNotContain("spawn", _steps);
        Assert.Equal(Go2RtcProblem.TooOld, _sut.Problem);
        Assert.Equal(Says(version), File.ReadAllText(_exe));
    }

    [Fact]
    public async Task DoesNotStart_WithAFileOfAnotherAccountBesideIt_AndReplacesNothing_AndTheAppGoesOn()
    {
        Put(_ownExe, Says("1.9.9")); // old enough to be replaced
        Put(_bundledExe, BundledContent);
        _foreignFile = Path.Combine(Path.GetDirectoryName(_ownExe)!, "version.dll");

        await _sut.StartAsync(default); // an exception here would end the app's start

        Assert.Empty(_steps);
        Assert.Equal(Go2RtcProblem.ForeignFile, _sut.Problem);
        Assert.Equal(_foreignFile, _sut.ForeignFile);
        Assert.Equal(Says("1.9.9"), File.ReadAllText(_ownExe));
        _executor.VerifyNoOtherCalls(); // not even asked for its version
    }

    [Theory]
    [InlineData("")]
    [InlineData("something else 1.9.14")]
    public async Task DoesNotStart_WhenTheVersionIsUnknown(string output)
    {
        Put(_ownExe, output);
        Put(_bundledExe, BundledContent);

        await _sut.StartAsync(default);

        Assert.DoesNotContain("spawn", _steps);
        Assert.Equal(Go2RtcProblem.VersionUnknown, _sut.Problem);
        Assert.Equal(output, File.ReadAllText(_ownExe));
    }

    [Theory]
    [InlineData("", "go2rtc version 1.11.0 (abc1234) windows/amd64", Go2RtcProblem.None)]
    [InlineData("", "go2rtc version 1.9.9 (abc1234) windows/amd64", Go2RtcProblem.TooOld)]
    [InlineData("nothing", "nothing", Go2RtcProblem.VersionUnknown)]
    [InlineData("go2rtc version ", "1.11.0", Go2RtcProblem.VersionUnknown)] // each text by itself
    public async Task ReadsTheVersion_AlsoFromTheErrorText(string output, string error, Go2RtcProblem expected)
    {
        Put(_ownExe, "any");
        _executor.Setup(e => e.ExecuteAsync(It.IsAny<string>(), "--version", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CommandResult(0, output, error, TimedOut: false));

        await _sut.StartAsync(default);

        Assert.Equal(expected, _sut.Problem);
        Assert.Equal(expected == Go2RtcProblem.None, _steps.Contains("spawn"));
    }

    [Theory]
    [InlineData("1.9.9", "1.9.14", false)]
    [InlineData("1.9.14", "1.9.9", true)]
    public async Task TheFileThatIsAsked_IsTheFileThatIsStarted_WhenThePathChangesInBetween(
        string before, string after, bool starts)
    {
        var first = Path.Combine(_root, "first", "go2rtc.exe");
        var second = Path.Combine(_root, "second", "go2rtc.exe");
        Put(first, Says(before));
        Put(second, Says(after));
        // The user saves another path right after the first look-up.
        var looks = 0;
        OnFind = () => _exe = ++looks == 1 ? first : second;

        await _sut.StartAsync(default);

        Assert.Equal(starts ? [first] : [], _sut.Started);
        _executor.Verify(e => e.ExecuteAsync(first, "--version", It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        _executor.Verify(e => e.ExecuteAsync(second, "--version", It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DoesNotStart_WhenTheProgramCannotBeRun()
    {
        Put(_ownExe, Says("1.9.14"));
        _executor.Setup(e => e.ExecuteAsync(It.IsAny<string>(), "--version", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new System.ComponentModel.Win32Exception("blocked"));

        await _sut.StartAsync(default);

        Assert.DoesNotContain("spawn", _steps);
        Assert.Equal(Go2RtcProblem.VersionUnknown, _sut.Problem);
    }

    [Fact]
    public async Task ReplacesAnOldVersion_InTheAppsOwnFolder_ThenStarts()
    {
        Put(_ownExe, Says("1.9.9"));
        Put(_bundledExe, BundledContent);

        await _sut.StartAsync(default);

        Assert.Equal(BundledContent, File.ReadAllText(_ownExe));
        Assert.Equal(["config", "spawn"], _steps);
        Assert.Equal(Go2RtcProblem.None, _sut.Problem);
        Assert.Equal([_ownExe], Directory.GetFiles(Path.GetDirectoryName(_ownExe)!));
    }

    [Fact]
    public async Task AskingForTheVersion_IsBounded()
    {
        // A go2rtc that never answers must not hold up the app's start for good. The time limit is
        // the one for all bundled tools; it reaches the command as a token that can be canceled,
        // though the caller gave none.
        Put(_ownExe, Says("1.9.14"));
        CancellationToken? given = null;
        _executor.Setup(e => e.ExecuteAsync(It.IsAny<string>(), "--version", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string _, string? _, CancellationToken token) => given = token)
            .ReturnsAsync(new CommandResult(-1, "", "Process timed out", TimedOut: true));

        await _sut.StartAsync(CancellationToken.None);

        Assert.True(given?.CanBeCanceled);
        Assert.DoesNotContain("spawn", _steps);
        Assert.Equal(Go2RtcProblem.VersionUnknown, _sut.Problem);
    }

    [Fact]
    public async Task DoesNotStart_AndKeepsTheOldFile_WhenTheReplacementHasTheWrongHash()
    {
        Put(_ownExe, Says("1.9.9"));
        Put(_bundledExe, BundledContent[..^3]);

        await _sut.StartAsync(default);

        Assert.DoesNotContain("spawn", _steps);
        Assert.Equal(Go2RtcProblem.ReplacementFailed, _sut.Problem);
        Assert.Equal(Says("1.9.9"), File.ReadAllText(_ownExe));
        Assert.Equal([_ownExe], Directory.GetFiles(Path.GetDirectoryName(_ownExe)!));
    }

    [Fact]
    public async Task DoesNotStart_AnOldVersion_WhenNothingIsBundled()
    {
        Put(_ownExe, Says("1.9.9"));

        await _sut.StartAsync(default);

        Assert.DoesNotContain("spawn", _steps);
        Assert.Equal(Go2RtcProblem.TooOld, _sut.Problem);
    }

    [Fact]
    public async Task DoesNotStart_AndEndsNobody_WhenAnotherProgramHasThePort()
    {
        Put(_ownExe, Says("1.9.14"));
        _sut.PortTaken = true;

        await _sut.StartAsync(default);

        Assert.DoesNotContain("spawn", _steps);
        Assert.Equal(Go2RtcProblem.PortTaken, _sut.Problem);
    }

    [Fact]
    public async Task StartsAgain_AndTheProblemIsGone_AfterAnUpdate()
    {
        _exe = Path.Combine(_root, "users-own", "go2rtc.exe");
        Put(_exe, Says("1.9.9"));
        await _sut.StartAsync(default);

        await _sut.StopAsync();
        Put(_exe, Says("1.11.0"));
        // Completes before it returns here: nothing in the test doubles really waits.
        _sut.Restart();
        await AsyncSignal.ArrivesAsync(_sut.Spawned.Task);

        Assert.Equal(Go2RtcProblem.None, _sut.Problem);
    }

    [Fact]
    public async Task TheSweepEndsOnlyAGo2RtcFromTheAppsOwnFolder()
    {
        Put(_ownExe, Says("1.9.14"));
        var ended = new List<int>();
        Go2RtcService.RunningHelper Helper(int id, string? path) => new(id, path, () => ended.Add(id));
        _sut.Running =
        [
            Helper(1, _ownExe),
            Helper(2, Path.Combine(_root, "users-own", "go2rtc.exe")),
            Helper(3, Path.Combine(_paths.GetDependenciesDir(), "go2rtc-mine", "go2rtc.exe")),
            Helper(4, null),
        ];

        await _sut.StartAsync(default);

        Assert.Equal([1], ended);
    }

    [Fact]
    public async Task AnOldHelperThatStillRuns_IsEndedBeforeItsFileIsReplaced()
    {
        // The case after installing over an older version by hand: the running program holds its file.
        Put(_ownExe, Says("1.9.9"));
        Put(_bundledExe, BundledContent);
        string? fileWhenEnded = null;
        _sut.Running = [new(1, _ownExe, () => fileWhenEnded = File.ReadAllText(_ownExe))];

        await _sut.StartAsync(default);

        Assert.Equal(Says("1.9.9"), fileWhenEnded);
        Assert.Equal(BundledContent, File.ReadAllText(_ownExe));
        Assert.Contains("spawn", _steps);
    }

    [Fact]
    public async Task TheFileThatGo2RtcReads_HoldsTheCameras_AndOnlyOurSettings()
    {
        var (withoutLogin, unreadable) = (Cam(4, null).Id, Cam(5, null).Id);
        _cameras.Setup(c => c.GetEnabledAsync()).ReturnsAsync(new List<Camera>
        {
            Cam(1, "rtsp://203.0.113.9/live?channel=1&subtype=0"), // names a foreign host and no port
            Cam(2, "http://192.168.1.12/video.mjpg"),              // not rtsp
            Cam(3, null),
            Cam(4, null),                                          // needs no login
            Cam(5, null),                                          // its login cannot be read
        });
        _cameras.Setup(c => c.GetCredentialsAsync(It.IsAny<Guid>())).ReturnsAsync(("admin", "p@ss: #1"));
        _cameras.Setup(c => c.GetCredentialsAsync(withoutLogin)).ReturnsAsync(("", ""));
        _cameras.Setup(c => c.GetCredentialsAsync(unreadable)).ReturnsAsync(((string, string)?)null);
        Put(_ownExe, Says("1.9.14"));

        await _sut.StartAsync(default);

        Assert.Equal("""
            streams:
              camera-00000000000000000000000000000001: 'rtsp://admin:p%40ss%3A%20%231@192.168.1.11:554/live?channel=1&subtype=0'
              camera-00000000000000000000000000000003: 'rtsp://admin:p%40ss%3A%20%231@192.168.1.13:554'
              camera-00000000000000000000000000000004: 'rtsp://192.168.1.14:554'

            """.ReplaceLineEndings("\n"),
            File.ReadAllText(Path.Combine(_paths.GetConfigDir(), "go2rtc.yaml")).ReplaceLineEndings("\n"));
    }

    /// <summary>
    /// One camera, with the real services and two accounts on one database: what is stored decides what go2rtc
    /// gets. A mock would hide the trap, because a secret that cannot be read looks like none.
    /// </summary>
    private async Task<string> StreamsForAsync(Func<CameraService, IConfigurationService, IConfigurationService, Guid, Task> store)
    {
        var keys = Path.Combine(_root, "keys");
        Directory.CreateDirectory(keys);
        using var other = new KeyRingAccount(keys);
        using var own = new KeyRingAccount(keys);
        using var db = TestDbContextFactory.CreateFactory();
        ConfigurationService Config(KeyRingAccount account) => new(db, account.Start(), NullLogger<ConfigurationService>.Instance);
        CameraService Cameras(IConfigurationService config) => new(db, config, Mock.Of<ICameraChangeNotifier>(), TimeProvider.System);
        var (ownConfig, otherConfig) = (Config(own), Config(other));
        var id = Cam(1, null).Id;
        await store(Cameras(otherConfig), ownConfig, otherConfig, id);
        var cameras = Cameras(ownConfig);
        if (await cameras.GetAsync(id) is null)
        {
            using var context = db.CreateDbContext();
            context.Cameras.Add(Cam(1, "rtsp://192.168.1.11:8554/live"));
            await context.SaveChangesAsync();
        }
        _cameras.Setup(c => c.GetEnabledAsync()).Returns(cameras.GetEnabledAsync);
        _cameras.Setup(c => c.GetCredentialsAsync(It.IsAny<Guid>())).Returns((Guid c) => cameras.GetCredentialsAsync(c));
        _cameras.Setup(c => c.IsLoginUnreadableAsync(It.IsAny<Guid>())).Returns((Guid c) => cameras.IsLoginUnreadableAsync(c));
        Put(_ownExe, Says("1.9.14"));

        await _sut.StartAsync(default);

        return string.Concat(File.ReadAllLines(ConfigFile).Where(line => line.Contains("camera-")).Select(line => line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..]));
    }

    [Theory]
    [InlineData(null, null, "'rtsp://192.168.1.11:8554/live'")]
    [InlineData("", "", "'rtsp://192.168.1.11:8554/live'")] // as 1.3.2 stored it
    [InlineData("admin", "", "'rtsp://admin:@192.168.1.11:8554/live'")]
    [InlineData("admin", "secret", "'rtsp://admin:secret@192.168.1.11:8554/live'")]
    public async Task WhatIsStored_DecidesTheLoginInTheStream(string? username, string? password, string stream) =>
        Assert.Equal(stream, await StreamsForAsync(async (_, own, _, id) =>
        {
            if (username is not null) await own.SetSecretAsync($"camera-{id:N}-username", username, "cameras");
            if (password is not null) await own.SetSecretAsync($"camera-{id:N}-password", password, "cameras");
        }));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ALoginThatCannotBeRead_NeverBecomesAStreamWithoutOne(bool username, bool password)
    {
        Assert.Empty(await StreamsForAsync(async (_, own, other, id) =>
        {
            // An empty other half: the one that would look most like "no login".
            await (username ? other : own).SetSecretAsync($"camera-{id:N}-username", username ? "admin" : "", "cameras");
            await (password ? other : own).SetSecretAsync($"camera-{id:N}-password", password ? "secret" : "", "cameras");
        }));

        Assert.Contains(_log.Lines, line => line.Contains("skipped") && line.Contains("its login cannot be read by this account"));
        Assert.DoesNotContain(_log.Lines, line => line.Contains("no credentials stored"));
    }

    [Fact]
    public async Task ACameraAddedWithoutALogin_KeepsItsStream_UnderAnotherAccount() =>
        Assert.Equal("'rtsp://192.168.1.11:8554/live'", await StreamsForAsync(async (cameras, _, _, _) =>
        {
            var camera = Cam(1, "rtsp://192.168.1.11:8554/live");
            camera.Enabled = true;
            await cameras.AddAsync(camera, "", "");
        }));

    [Fact]
    public async Task TheLimitsAreOnTheCommandLine_AfterTheFile_SoNoFileCanOpenIt()
    {
        // go2rtc only warns about a file that it cannot read, and the last value wins. So the limits must
        // not depend on the file, and must come after it.
        Put(_ownExe, Says("1.9.14"));
        _cameras.Setup(c => c.GetEnabledAsync()).ReturnsAsync(new List<Camera> { Cam(1, "rtsp://192.168.1.11/live:") });
        _cameras.Setup(c => c.GetCredentialsAsync(It.IsAny<Guid>())).ReturnsAsync(("admin", "secret"));

        await _sut.StartAsync(default);

        Assert.Equal(["-config", ConfigFile, "-config", Go2RtcService.Limits], Assert.Single(_sut.Arguments));
        Assert.Equal(["streams"], Regex.Matches(File.ReadAllText(ConfigFile), @"^(\w+):", RegexOptions.Multiline).Select(m => m.Groups[1].Value));
    }

    [Fact]
    public async Task ReplacesTheSettingsOfAnOlderVersion_BeforeTheFirstStart()
    {
        Put(_ownExe, Says("1.9.14"));
        File.WriteAllText(ConfigFile, "streams:\napi:\n  listen: \":1984\"\n");

        await _sut.StartAsync(default);

        Assert.Equal([OurSettings], _sut.SettingsAtStart);
    }

    [Fact]
    public async Task ACameraChangeWritesTheSettings_RightBeforeTheStart()
    {
        Put(_ownExe, Says("1.9.14"));
        _sut.Runs = true;
        // After the change itself was written, and before the start.
        OnFind = () => File.WriteAllText(ConfigFile, "somebody else's settings");

        await _sut.RegenerateConfigAsync();

        Assert.Equal([OurSettings], _sut.SettingsAtStart);
    }

    [Fact]
    public async Task AStartAfterAnUpdateWritesTheSettings_RightBeforeIt()
    {
        Put(_ownExe, Says("1.9.14"));
        OnFind = () => File.WriteAllText(ConfigFile, "somebody else's settings");

        _sut.Restart();
        await AsyncSignal.ArrivesAsync(_sut.Spawned.Task);

        Assert.Equal([OurSettings], _sut.SettingsAtStart);
    }

    [Fact]
    public async Task DoesNotStart_ButTheAppGoesOn_WhenTheSettingsCannotBeWritten()
    {
        Put(_ownExe, Says("1.9.14"));
        Directory.CreateDirectory(ConfigFile); // a folder of that name: no file can be written there

        await _sut.StartAsync(default); // an exception here would end the app

        Assert.Empty(_sut.Started);
        Assert.Single(_log.Errors, e => e is IOException or UnauthorizedAccessException);
    }

    [Fact]
    public async Task ARespawnWritesTheConfigAgainFirst()
    {
        Put(_ownExe, Says("1.9.14"));

        await _sut.RespawnAsync();

        Assert.Equal(["config", "spawn"], _steps);
    }

    [Fact]
    public async Task DoesNotStart_WhenTheAppStopsInTheMiddle()
    {
        Put(_ownExe, Says("1.9.14"));
        OnFind = () => _sut.StopAsync(default);

        await _sut.RespawnAsync();

        Assert.DoesNotContain("spawn", _steps);
    }

    [Fact]
    public void AFailedCameraChangeIsLogged()
    {
        _cameras.Setup(c => c.GetEnabledAsync()).Throws(new InvalidOperationException("database gone"));

        // Runs to its end inside this call: nothing in it waits.
        _notifier.NotifyChanged();

        Assert.Contains(_log.Errors, e => e is InvalidOperationException { Message: "database gone" });
    }

    [Theory]
    [InlineData("open rtsp://admin:secret@10.0.0.7/stream", "open rtsp://***@10.0.0.7/stream")]
    [InlineData("open rtsp://admin@10.0.0.7:554", "open rtsp://***@10.0.0.7:554")]
    [InlineData("rtsp://a:b@10.0.0.7/1 then http://c:d@10.0.0.8/2", "rtsp://***@10.0.0.7/1 then http://***@10.0.0.8/2")]
    [InlineData("rtsps://admin:p%40ss@10.0.0.7/stream", "rtsps://***@10.0.0.7/stream")]
    [InlineData("rtsp://admin:p@ss@10.0.0.7/stream", "rtsp://***@10.0.0.7/stream")]
    [InlineData("open rtsp://10.0.0.7:554/a@b", "open rtsp://10.0.0.7:554/a@b")]
    [InlineData("listen on 127.0.0.1:1984, ask someone@example.com", "listen on 127.0.0.1:1984, ask someone@example.com")]
    public void ALoginInALineOfGo2Rtc_IsNotLogged(string line, string expected)
    {
        _sut.LogOutput(line);
        _sut.LogErrorOutput(line);

        Assert.Equal([$"Debug go2rtc: {expected}", $"Warning go2rtc stderr: {expected}"], _log.Lines);
    }

    [Fact]
    public void TheHashTheAppExpects_IsTheOneTheInstallerBundles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var script = File.ReadAllText(Path.Combine(dir.FullName, "scripts", "dependencies", "fetch-go2rtc.ps1"));

        var hash = Regex.Match(script, @"\$ExeSha256 = '([0-9a-f]{64})'").Groups[1].Value;
        var version = Version.Parse(Regex.Match(script, @"\$Version = '([\d.]+)'").Groups[1].Value);

        Assert.Equal(_sut.RealBundledSha256, hash);
        Assert.True(version >= new Version(1, 9, 12), $"the bundled go2rtc {version} would not be started");
    }

    private sealed class TestService(
        IServiceScopeFactory scopes, ILogger<Go2RtcService> logger, ICameraChangeNotifier notifier,
        IHostApplicationLifetime lifetime, TestPathResolver paths, List<string> steps)
        : Go2RtcService(scopes, logger, notifier, lifetime, paths)
    {
        public bool PortTaken { get; set; }
        public IReadOnlyList<RunningHelper> Running { get; set; } = [];
        /// <summary>What a camera change and a respawn see; no process is behind it.</summary>
        public bool Runs { get; set; }
        public List<string> Started { get; } = [];
        public List<string> SettingsAtStart { get; } = [];
        public List<string[]> Arguments { get; } = [];
        public TaskCompletionSource Spawned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string RealBundledSha256 => base.BundledSha256;

        internal override string BundledSha256 =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(BundledContent)));

        internal override bool HelperRuns => Runs;

        internal override void SpawnProcess(string exePath)
        {
            steps.Add("spawn");
            Started.Add(exePath);
            var info = StartInfoFor(exePath);
            Assert.Equal(exePath, info.FileName);
            Arguments.Add([.. info.ArgumentList]);
            var settings = Path.Combine(paths.GetConfigDir(), "go2rtc.yaml");
            SettingsAtStart.Add(File.Exists(settings) ? File.ReadAllText(settings) : "no file");
            Spawned.TrySetResult();
        }

        internal override Task WaitForReadyAsync(CancellationToken ct = default) => Task.CompletedTask;
        internal override Task<bool> IsPortTakenAsync(CancellationToken ct) => Task.FromResult(PortTaken);
        internal override IReadOnlyList<RunningHelper> FindRunningHelpers() => Running;
    }

    private sealed class ListLogger : ILogger<Go2RtcService>
    {
        public List<Exception?> Errors { get; } = [];
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error) Errors.Add(exception);
            Lines.Add($"{logLevel} {formatter(state, exception)}");
        }
    }
}
