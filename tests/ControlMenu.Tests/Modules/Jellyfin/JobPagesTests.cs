using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Data.Entities;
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
