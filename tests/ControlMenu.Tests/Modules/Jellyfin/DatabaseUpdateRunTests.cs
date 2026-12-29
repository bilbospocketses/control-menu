using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Modules.Jellyfin.Pages;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Modules.Jellyfin;

/// <summary>
/// Whole runs of the DB Date Update page: with the real service over a fake docker, where what
/// counts is which container is stopped, and with a fake service, where it is what the page says.
/// In one collection with the page's other tests, because only one update can run in a process.
/// </summary>
[Collection(nameof(DatabaseUpdate))]
public class DatabaseUpdateRunTests : BunitContext, IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string> _settings = [];
    private readonly Mock<IConfigurationService> _config = new();
    private readonly List<string> _commands = [];
    private readonly Mock<IJellyfinService> _jellyfin = new();

    private string Logs => OperationLogger.GetDefaultLogDirectory(new TestPathResolver(_temp));

    public DatabaseUpdateRunTests()
    {
        Directory.CreateDirectory(Path.Combine(_temp, "data"));
        _config.Setup(c => c.GetSettingAsync(It.IsAny<string>(), It.IsAny<string?>()))
            .ReturnsAsync((string key, string? _) => _settings.GetValueOrDefault(key));
        _config.Setup(c => c.SetSettingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback((string key, string value, string? _) => _settings[key] = value).Returns(Task.CompletedTask);
        _config.Setup(c => c.DeleteSettingAsync(It.IsAny<string>(), It.IsAny<string?>()))
            .Callback((string key, string? _) => _settings.Remove(key)).Returns(Task.CompletedTask);
        Services.AddSingleton(_config.Object);
        Services.AddSingleton<IDataPathResolver>(new TestPathResolver(_temp));
        Services.AddSingleton<IJellyfinDirectoryResolver>(new JellyfinDirectoryResolver(_config.Object, new TestPathResolver(_temp)));
    }

    /// <summary>The real service. Each of the containers has its own name as its id.</summary>
    private void UseRealService(string compose, params string[] containers)
    {
        var composePath = Path.Combine(_temp, "docker-compose.yml");
        File.WriteAllText(composePath, compose.Replace("DIR", _temp));
        _settings["jellyfin-compose-path"] = composePath;
        var db = Path.Combine(_temp, "data", "jellyfin.db");
        File.WriteAllText(db, "");
        _settings["jellyfin-db-path"] = db;

        var executor = new Mock<ICommandExecutor>();
        executor.Setup(e => e.ExecuteAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string command, IReadOnlyList<string> args, string? _, CancellationToken _) =>
            {
                _commands.Add($"{command} {string.Join(' ', args)}");
                var output = args[0] switch
                {
                    "ps" => string.Join('\n', containers.Where(c => args[3] == $"name=^/{c}$"
                        || (!args[3].Contains('^') && c.Contains(args[3]["name=".Length..])))),
                    "inspect" => "healthy",
                    _ => ""
                };
                return new CommandResult(0, output + "\n", "", false);
            });
        var resolver = new Mock<IDependencyPathResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("sqlite3");
        var directories = new Mock<IJellyfinDirectoryResolver>();
        directories.Setup(d => d.GetBackupDirectoryAsync()).ReturnsAsync(Path.Combine(_temp, "backups"));
        Services.AddSingleton<IJellyfinService>(new JellyfinService(
            executor.Object, _config.Object, Mock.Of<IHttpClientFactory>(), resolver.Object, directories.Object));
    }

    /// <summary>A service in which everything works, for a container called "jellyfin".</summary>
    private void UseFakeService()
    {
        _jellyfin.Setup(j => j.PreflightDateUpdateAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _jellyfin.Setup(j => j.GetContainerIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync("jellyfin");
        _jellyfin.Setup(j => j.StopContainerAsync("jellyfin", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _jellyfin.Setup(j => j.BackupDatabaseAsync(It.IsAny<OperationLogger?>(), It.IsAny<CancellationToken>())).ReturnsAsync("a.db");
        _jellyfin.Setup(j => j.UpdateDateCreatedAsync(It.IsAny<OperationLogger?>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _jellyfin.Setup(j => j.StartContainerAsync("jellyfin", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _jellyfin.Setup(j => j.WaitForContainerReadyAsync("jellyfin", It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        Services.AddSingleton(_jellyfin.Object);
    }

    private static void Start(IRenderedComponent<DatabaseUpdate> cut) => cut.Find("button.btn-primary").Click();

    private static void WaitForTheEnd(IRenderedComponent<DatabaseUpdate> cut) =>
        cut.WaitForStateOrHung(() => cut.FindAll(".error-panel").Count > 0
            || cut.Markup.Contains("All checks passed") || cut.Markup.Contains("Some steps failed"));

    private string[] Stopped() => [.. _commands.Where(c => c.StartsWith("docker stop")).Select(c => c.Split(' ')[^1])];

    [Fact]
    public void AWrongStoredName_IsReplacedByTheOneInTheFile_BeforeAnythingIsStopped()
    {
        // What an earlier version stored for a file indented by four spaces.
        _settings["jellyfin-container-name"] = "cloudflared";
        UseRealService("""
            services:
                jellyfin:
                    container_name: jellyfin
                    volumes:
                        - DIR:/config
                tunnel:
                    container_name: cloudflared
            """, "jellyfin", "cloudflared");

        var cut = Render<DatabaseUpdate>();
        Start(cut);
        WaitForTheEnd(cut);

        Assert.Equal(["jellyfin"], Stopped());
        Assert.Equal("jellyfin", _settings["jellyfin-container-name"]);
        Assert.Contains("All checks passed", cut.Markup);
    }

    [Fact]
    public void AFileThatIsNoLongerReadWithCertainty_StopsNothing_ChangesNothing_AndNamesTheWayOut()
    {
        _settings["jellyfin-container-name"] = "jellyfin-backup";
        UseRealService("""
            services:
              jellyfin:
                container_name: jellyfin
                volumes:
                  - DIR:/config
              jellyfin-backup:
                container_name: jellyfin-backup
                volumes:
                  - DIR:/config
            """, "jellyfin", "jellyfin-backup");
        var before = _settings.ToDictionary();

        var cut = Render<DatabaseUpdate>();
        Start(cut);
        WaitForTheEnd(cut);

        Assert.Empty(_commands);
        Assert.Equal(before, _settings);
        Assert.Empty(Directory.GetFiles(Path.Combine(_temp, "backups")));
        var error = cut.Find(".error-panel").TextContent;
        Assert.Contains("More than one service in the compose file could be Jellyfin: jellyfin, jellyfin-backup", error);
        Assert.Contains("make a copy", error);
    }

    [Fact]
    public void WhenThePreflightFindsAnotherProblem_TheStoredNameIsNotTouched()
    {
        _settings["jellyfin-container-name"] = "cloudflared";
        UseRealService("services:\n  jellyfin:\n    container_name: jellyfin\n    volumes:\n      - DIR:/config\n", "jellyfin", "cloudflared");
        File.Delete(_settings["jellyfin-db-path"]);

        var cut = Render<DatabaseUpdate>();
        Start(cut);
        WaitForTheEnd(cut);

        Assert.Empty(_commands);
        Assert.Equal("cloudflared", _settings["jellyfin-container-name"]);
        Assert.Contains("database was not found", cut.Find(".error-panel").TextContent);
    }

    [Theory]
    [InlineData(true, "jellyfin")]
    [InlineData(false, "jellyfin", "media-jellyfin-1")]
    [InlineData(false, "media-jellyfin-1")]
    [InlineData(false)]
    public void WithoutAContainerName_JellyfinIsAssumedOnlyWhenNoOtherContainerCouldBeMeant(bool runs, params string[] containers)
    {
        UseRealService("services:\n  jellyfin:\n    volumes:\n      - DIR:/config\n", containers);

        var cut = Render<DatabaseUpdate>();
        Start(cut);
        WaitForTheEnd(cut);

        Assert.Equal(runs ? ["jellyfin"] : [], Stopped());
        Assert.Equal(!runs, cut.Markup.Contains("Add a container_name"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenJellyfinCannotBeStartedAgain_ThePageAndTheLogSaySo(bool afterAnError)
    {
        UseFakeService();
        _jellyfin.Setup(j => j.StartContainerAsync("jellyfin", It.IsAny<CancellationToken>())).ReturnsAsync(false);
        if (afterAnError)
            _jellyfin.Setup(j => j.UpdateDateCreatedAsync(It.IsAny<OperationLogger?>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new IOException("disk error"));

        var cut = Render<DatabaseUpdate>();
        Start(cut);
        WaitForTheEnd(cut);

        var error = cut.Find(".error-panel").TextContent;
        Assert.Contains("Jellyfin is NOT running", error);
        Assert.Contains("docker start jellyfin", error);
        Assert.Equal(afterAnError, error.Contains("disk error"));
        var log = File.ReadAllText(Assert.Single(Directory.GetFiles(OperationLogger.GetDefaultLogDirectory(new TestPathResolver(_temp)))));
        Assert.DoesNotContain("restarted", log);
        Assert.Contains("NOT running", log);
    }

    [Fact]
    public async Task ASecondStart_WhileAnUpdateRuns_OnlySaysSo_AndTheNextOneAfterItRuns()
    {
        UseFakeService();
        var stopping = new TaskCompletionSource<bool>();
        _jellyfin.Setup(j => j.StopContainerAsync("jellyfin", It.IsAny<CancellationToken>())).Returns(stopping.Task);
        var first = Render<DatabaseUpdate>();
        var second = Render<DatabaseUpdate>(); // the page after a reload, or in another tab

        try
        {
            Start(first);
            Start(second);
            second.WaitForStateOrHung(() => second.FindAll(".error-panel").Count > 0 || _jellyfin.Invocations.Count(i => i.Method.Name == nameof(IJellyfinService.StopContainerAsync)) > 1);

            Assert.Contains("already running", second.Markup);
            _jellyfin.Verify(j => j.StopContainerAsync("jellyfin", It.IsAny<CancellationToken>()), Times.Once);
        }
        finally
        {
            stopping.SetException(new IOException("docker is gone")); // the lock is let go on an error, too
        }
        first.WaitForStateOrHung(() => first.Markup.Contains("docker is gone"));

        _jellyfin.Setup(j => j.StopContainerAsync("jellyfin", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        await second.Find("button.btn-primary").ClickAsync(new());
        second.WaitForStateOrHung(() => second.Markup.Contains("All checks passed"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterARunThatBrokeOff_ThePageSaysThatJellyfinMayBeOff(bool finished)
    {
        UseFakeService();
        using (var log = OperationLogger.Create("db-date-update", null, Logs, Logs))
        {
            log.Step("Running SQL update");
            if (finished) log.Done("All steps completed successfully");
        }

        var cut = Render<DatabaseUpdate>();

        Assert.Equal(!finished, cut.Markup.Contains("did not finish"));
    }

    [Fact]
    public void TheRunLogsIntoTheChosenFolder_AndThePageShowsIt()
    {
        UseFakeService();
        var chosen = _settings["jellyfin-log-directory"] = Path.Combine(_temp, "chosen");
        var cut = Render<DatabaseUpdate>();

        Start(cut);
        WaitForTheEnd(cut);

        Assert.Single(Directory.GetFiles(chosen));
        cut.WaitForStateOrHung(() => cut.Markup.Contains("status-badge status-ok"));
        Assert.Contains("status-badge status-ok", Render<DatabaseUpdate>().Markup); // and after a reload
    }

    public new void Dispose()
    {
        base.Dispose();
        try { Directory.Delete(_temp, recursive: true); } catch { /* best effort */ }
    }
}
