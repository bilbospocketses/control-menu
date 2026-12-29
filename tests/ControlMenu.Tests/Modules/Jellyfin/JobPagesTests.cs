using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using ControlMenu.Modules.Jellyfin.Pages;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;

namespace ControlMenu.Tests.Modules.Jellyfin;

/// <summary>What the two pages with a background job, Cast &amp; Crew and Media Cards, do when something fails.</summary>
public class JobPagesTests : BunitContext, IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly Mock<IBackgroundJobService> _jobs = new();
    private readonly WarningCounter _log = new();
    private readonly Mock<IJellyfinDirectoryResolver> _directories = new();

    private string Chosen => Path.Combine(_temp, "chosen");

    public JobPagesTests()
    {
        Directory.CreateDirectory(_temp);
        var jellyfin = new Mock<IJellyfinService>();
        jellyfin.Setup(j => j.GetApiConfigAsync()).ReturnsAsync(new JellyfinApiConfig("http://jf:8096", "key", "user"));
        jellyfin.Setup(j => j.GetMediaCardTargetsAsync(It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new MediaCardTarget("lib-movies", "Movies", "movies", "CollectionFolder", true, true, null)]);
        _jobs.Setup(j => j.GetJobsByModuleAsync("jellyfin")).ReturnsAsync([]);

        Services.AddSingleton(jellyfin.Object);
        Services.AddSingleton(_jobs.Object);
        Services.AddSingleton<ILogger<CastCrewUpdate>>(new Logger<CastCrewUpdate>(_log));
        Services.AddSingleton<ILogger<MediaCards>>(new Logger<MediaCards>(_log));
        Services.AddSingleton<IDataPathResolver>(new TestPathResolver(_temp));
        _directories.Setup(d => d.GetLogDirectoryAsync()).ReturnsAsync(Chosen);
        Services.AddSingleton(_directories.Object);
        Services.AddSingleton(Mock.Of<IHostApplicationLifetime>());
    }

    // The timer's callback is async void: an exception that leaves PollAsync ends the whole program.

    [Fact]
    public async Task CastCrew_APollThatFails_IsLogged_AndEndsNothing()
    {
        var cut = Render<CastCrewUpdate>();
        _jobs.Setup(j => j.GetJobsByModuleAsync("jellyfin")).ThrowsAsync(new InvalidOperationException("database is locked"));

        await cut.Instance.PollAsync();

        Assert.Equal(["database is locked"], _log.Warnings);
    }

    [Fact]
    public async Task MediaCards_APollThatFails_IsLogged_AndEndsNothing()
    {
        var cut = Render<MediaCards>();
        _jobs.Setup(j => j.GetJobsByModuleAsync("jellyfin")).ThrowsAsync(new InvalidOperationException("database is locked"));

        await cut.Instance.PollAsync();

        Assert.Equal(["database is locked"], _log.Warnings);
    }

    // No IConfigurationService is registered here, so each job fails before its worker runs.

    [Fact]
    public async Task CastCrew_AJobThatFailsBeforeItsWorkerRuns_IsMarkedAsFailed()
    {
        var (jobId, failed) = ExpectFailure("cast-crew-update");
        var cut = Render<CastCrewUpdate>();

        cut.Find(".start-panel button").Click();

        Assert.Equal(jobId, await AsyncSignal.ArrivesAsync(failed));
    }

    [Fact]
    public async Task MediaCards_AJobThatFailsBeforeItsWorkerRuns_IsMarkedAsFailed()
    {
        var (jobId, failed) = ExpectFailure("media-card-refresh");
        var cut = Render<MediaCards>();
        cut.Find("tbody input[type=checkbox]").Change(true);

        cut.Find("button.btn-primary.btn-lg").Click();

        Assert.Equal(jobId, await AsyncSignal.ArrivesAsync(failed));
    }

    [Fact]
    public async Task CastCrew_LogsIntoTheChosenFolder_AndShowsWhatIsThere()
    {
        var started = ExpectAStart("cast-crew-update");
        var cut = Render<CastCrewUpdate>();

        cut.Find(".start-panel button").Click();
        await AsyncSignal.ArrivesAsync(started);

        await AssertTheLogIsInTheChosenFolder("cast-crew-update", cut.Instance.PollAsync, () => cut.Markup);
    }

    [Fact]
    public async Task MediaCards_LogsIntoTheChosenFolder_AndShowsWhatIsThere()
    {
        var started = ExpectAStart("media-card-refresh");
        var cut = Render<MediaCards>();
        cut.Find("tbody input[type=checkbox]").Change(true);

        cut.Find("button.btn-primary.btn-lg").Click();
        await AsyncSignal.ArrivesAsync(started);

        await AssertTheLogIsInTheChosenFolder("media-card-refresh", cut.Instance.PollAsync, () => cut.Markup);
    }

    // Cast & Crew's box shows how the newest job ended. Start is offered below it.

    private static readonly DateTime Ended = new(2026, 1, 2, 3, 4, 0, DateTimeKind.Utc);
    private static readonly string EndedText = Ended.ToLocalTime().ToString("g");

    private static Job CastCrewJob(JobStatus status, string? result = null, string? error = null, bool canceled = false) => new()
    {
        Id = Guid.NewGuid(), ModuleId = "jellyfin", JobType = "cast-crew-update", Status = status, StartedAt = Ended.AddHours(-2),
        CompletedAt = status == JobStatus.Running ? null : Ended, ResultData = result, ErrorMessage = error, CancellationRequested = canceled,
    };

    /// <summary>The page is open while the job runs, and then finds what there is now, newest first.</summary>
    private async Task<IRenderedComponent<CastCrewUpdate>> PageAfterAsync(params Job[] now)
    {
        _jobs.Setup(j => j.GetJobsByModuleAsync("jellyfin")).ReturnsAsync([CastCrewJob(JobStatus.Running)]);
        var cut = Render<CastCrewUpdate>();
        Assert.Empty(cut.FindAll(".start-panel, .job-complete, .job-failed"));
        _jobs.Setup(j => j.GetJobsByModuleAsync("jellyfin")).ReturnsAsync(now);
        await cut.Instance.PollAsync();
        return cut;
    }

    private static void AssertStartIsOffered(IRenderedComponent<CastCrewUpdate> cut) =>
        Assert.False(cut.Find(".start-panel button").HasAttribute("disabled"));

    [Theory]
    [InlineData("""{"Total":95,"Processed":95,"Errors":0,"LastProcessedIndex":95}""", "Update completed at {0}.")]
    [InlineData("""{"Total":95,"Processed":90,"Errors":5,"LastProcessedIndex":95}""", "Update finished at {0}. 5 of 95 images could not be requested; the log says why.")]
    [InlineData(null, "Update completed at {0}.")]
    [InlineData("not JSON", "Update completed at {0}.")]
    public async Task CastCrew_AJobThatGotThrough_SaysHowManyFailed(string? result, string text)
    {
        var cut = await PageAfterAsync(CastCrewJob(JobStatus.Completed, result), CastCrewJob(JobStatus.Failed, error: "an older one"));

        Assert.Equal(string.Format(text, EndedText), cut.Find(".job-complete").TextContent.Trim());
        Assert.Empty(cut.FindAll(".job-failed"));
        AssertStartIsOffered(cut);
    }

    [Fact]
    public async Task CastCrew_AJobThatFailed_SaysWhy()
    {
        const string refused = "Jellyfin refused the API key (401). Check it in Settings > Jellyfin, then start the job again.";

        var cut = await PageAfterAsync(CastCrewJob(JobStatus.Failed, error: refused), CastCrewJob(JobStatus.Completed));

        Assert.Equal(refused, cut.Find(".job-failed").TextContent.Trim());
        Assert.Empty(cut.FindAll(".job-complete"));
        AssertStartIsOffered(cut);
    }

    [Fact]
    public async Task CastCrew_AJobThatWasCanceled_HasNoBox_AndNoOlderOneTakesItsPlace()
    {
        var cut = await PageAfterAsync(CastCrewJob(JobStatus.Failed, error: "Canceled after processing 4 of 95. Resume supported.", canceled: true),
            CastCrewJob(JobStatus.Completed));

        Assert.Empty(cut.FindAll(".job-panel"));
        AssertStartIsOffered(cut);
    }

    [Fact]
    public async Task CastCrew_WhileAJobRuns_NoOlderResultIsShown()
    {
        var cut = await PageAfterAsync(CastCrewJob(JobStatus.Running), CastCrewJob(JobStatus.Completed));

        Assert.Equal("Running", Assert.Single(cut.FindAll(".job-panel .job-status-badge")).TextContent.Trim());
        Assert.Empty(cut.FindAll(".start-panel, .job-complete, .job-failed"));
    }

    /// <summary>A job that gets as far as its start, which comes right after its log is made, and ends there.</summary>
    private Task ExpectAStart(string jobType)
    {
        Services.AddSingleton(Mock.Of<IConfigurationService>());
        Services.AddSingleton(Mock.Of<IEmailService>());
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _jobs.Setup(j => j.CreateJobAsync("jellyfin", jobType)).ReturnsAsync(new Job { Id = Guid.NewGuid(), ModuleId = "jellyfin", JobType = jobType });
        _jobs.Setup(j => j.StartJobAsync(It.IsAny<Guid>(), It.IsAny<int>())).ThrowsAsync(new InvalidOperationException("ended here"));
        _jobs.Setup(j => j.FailUnfinishedJobAsync(It.IsAny<Guid>(), "ended here")).Callback(() => ended.TrySetResult()).Returns(Task.CompletedTask);
        return ended.Task;
    }

    private async Task AssertTheLogIsInTheChosenFolder(string jobType, Func<Task> poll, Func<string> markup)
    {
        var log = Assert.Single(Directory.GetFiles(Chosen));
        Assert.StartsWith(jobType + "_", Path.GetFileName(log));
        File.AppendAllLines(log, ["DONE seen on the page"]);
        await poll();
        Assert.Contains("DONE seen on the page", markup());
    }

    private (Guid JobId, Task<Guid> Failed) ExpectFailure(string jobType)
    {
        var job = new Job { Id = Guid.NewGuid(), ModuleId = "jellyfin", JobType = jobType };
        var failed = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        _jobs.Setup(j => j.CreateJobAsync("jellyfin", jobType)).ReturnsAsync(job);
        _jobs.Setup(j => j.FailUnfinishedJobAsync(It.IsAny<Guid>(), It.Is<string>(m => m.Contains(nameof(IConfigurationService)))))
            .Callback((Guid id, string _) => failed.TrySetResult(id)).Returns(Task.CompletedTask);
        return (job.Id, failed.Task);
    }

    public new void Dispose()
    {
        base.Dispose();
        try { Directory.Delete(_temp, recursive: true); } catch { /* best effort */ }
    }

    private sealed class WarningCounter : ILoggerFactory, ILogger
    {
        public List<string> Warnings { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning && exception is not null) Warnings.Add(exception.Message);
        }
    }
}
