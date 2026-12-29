using System.Net;
using ControlMenu.Data;
using ControlMenu.Data.Enums;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Modules.Jellyfin.Workers;
using ControlMenu.Services;
using ControlMenu.Tests.Data;
using ControlMenu.Tests.TestHelpers;
using Moq;

namespace ControlMenu.Tests.Modules.Jellyfin;

public class CastCrewUpdateWorkerTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly Mock<IJellyfinService> _mockJellyfin = new();
    private readonly Mock<IBackgroundJobService> _mockJobService;
    private readonly Mock<IEmailService> _mockEmail = new();
    private readonly Mock<IConfigurationService> _mockConfig = new();
    private static readonly JellyfinApiConfig TestApiConfig = new("http://localhost:8096", "test-key", "test-user");

    public CastCrewUpdateWorkerTests()
    {
        _db = TestDbContextFactory.Create();
        _mockJobService = new Mock<IBackgroundJobService>();
        _mockJellyfin.Setup(j => j.GetApiConfigAsync()).ReturnsAsync(TestApiConfig);
        _mockConfig.Setup(c => c.GetSettingAsync("notification-email", It.IsAny<string?>())).ReturnsAsync("test@example.com");
        _mockEmail.Setup(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, (string?)null));
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task ExecuteAsync_ProcessesAllPersonsWithParallelism()
    {
        var persons = Enumerable.Range(1, 20)
            .Select(i => new JellyfinPerson($"id-{i}", $"Person {i}"))
            .ToList();

        _mockJellyfin.Setup(j => j.GetPersonsMissingImagesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(persons);

        var processedIds = new System.Collections.Concurrent.ConcurrentBag<string>();
        _mockJellyfin.Setup(j => j.TriggerPersonImageDownloadAsync(It.IsAny<string>(), It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()))
            .Returns<string, JellyfinApiConfig, CancellationToken>(async (id, _, ct) =>
            {
                await Task.Delay(10, ct); // simulate network
                processedIds.Add(id);
            });

        var jobId = Guid.NewGuid();
        _mockJobService.Setup(j => j.GetJobAsync(jobId))
            .ReturnsAsync(new ControlMenu.Data.Entities.Job
            {
                Id = jobId, ModuleId = "jellyfin", JobType = "cast-crew-update",
                Status = JobStatus.Running
            });

        var worker = new CastCrewUpdateWorker(_mockJellyfin.Object, _mockJobService.Object, _mockEmail.Object, _mockConfig.Object);

        // A hang guard, not a cancel: a cancellation token on a timer would cut a slow but correct
        // run short and fail it on the assertions below.
        await AsyncSignal.ArrivesAsync(worker.ExecuteAsync(jobId, CancellationToken.None));

        Assert.Equal(20, processedIds.Count);
        _mockJobService.Verify(j => j.CompleteJobAsync(jobId, It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_RespectsCancellation()
    {
        var persons = Enumerable.Range(1, 100)
            .Select(i => new JellyfinPerson($"id-{i}", $"Person {i}"))
            .ToList();

        _mockJellyfin.Setup(j => j.GetPersonsMissingImagesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(persons);

        // The fourth person cancels the job, so that no clock decides how far it gets.
        using var cts = new CancellationTokenSource();
        var processedCount = 0;
        _mockJellyfin.Setup(j => j.TriggerPersonImageDownloadAsync(It.IsAny<string>(), It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (Interlocked.Increment(ref processedCount) == 4) cts.Cancel();
                return Task.CompletedTask;
            });

        var jobId = Guid.NewGuid();
        _mockJobService.Setup(j => j.GetJobAsync(jobId))
            .ReturnsAsync(new ControlMenu.Data.Entities.Job
            {
                Id = jobId, ModuleId = "jellyfin", JobType = "cast-crew-update",
                Status = JobStatus.Running
            });

        var worker = new CastCrewUpdateWorker(_mockJellyfin.Object, _mockJobService.Object, _mockEmail.Object, _mockConfig.Object);

        await AsyncSignal.ArrivesAsync(worker.ExecuteAsync(jobId, cts.Token));

        Assert.InRange(processedCount, 1, 99);
        _mockJobService.Verify(j => j.FailJobAsync(jobId, It.IsAny<string>(), It.IsAny<string?>()), Times.Once);
        _mockJobService.Verify(j => j.FailJobAsync(jobId, "Canceled. Resume supported on next run.", It.IsAny<string?>()), Times.Once);
        _mockJobService.Verify(j => j.CompleteJobAsync(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AJobThatIsStoppedOnThePage_SaysSo_InTheJobAndInTheMail()
    {
        _mockJellyfin.Setup(j => j.GetPersonsMissingImagesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([new JellyfinPerson("id-1", "Person 1")]);
        var jobId = Guid.NewGuid();
        _mockJobService.Setup(j => j.GetJobAsync(jobId)).ReturnsAsync(new ControlMenu.Data.Entities.Job
        {
            Id = jobId, ModuleId = "jellyfin", JobType = "cast-crew-update", Status = JobStatus.Running, CancellationRequested = true,
        });
        var worker = new CastCrewUpdateWorker(_mockJellyfin.Object, _mockJobService.Object, _mockEmail.Object, _mockConfig.Object);

        await AsyncSignal.ArrivesAsync(worker.ExecuteAsync(jobId, CancellationToken.None));

        const string message = "Canceled after processing 0 of 1. Resume supported.";
        _mockJobService.Verify(j => j.FailJobAsync(jobId, message, It.IsAny<string?>()), Times.Once);
        _mockEmail.Verify(e => e.SendAsync("test@example.com", "Cast & Crew Update — Canceled",
            $"Cast & Crew image update has canceled.\n\n{message}", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("own@example.com", "general@example.com", "own@example.com")]
    [InlineData("", "general@example.com", "general@example.com")]
    [InlineData(null, "general@example.com", "general@example.com")]
    [InlineData("", "", null)]
    public async Task TheMail_GoesToTheOwnAddress_ElseToTheGeneralOne(string? own, string general, string? expected)
    {
        _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-castcrew-notify-email", It.IsAny<string?>())).ReturnsAsync(own);
        _mockConfig.Setup(c => c.GetSettingAsync("notification-email", It.IsAny<string?>())).ReturnsAsync(general);
        _mockJellyfin.Setup(j => j.GetPersonsMissingImagesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([new JellyfinPerson("id-1", "Person 1")]);
        var worker = new CastCrewUpdateWorker(_mockJellyfin.Object, _mockJobService.Object, _mockEmail.Object, _mockConfig.Object);

        await AsyncSignal.ArrivesAsync(worker.ExecuteAsync(Guid.NewGuid(), CancellationToken.None));

        string[] to = expected is null ? [] : [expected];
        Assert.Equal(to, _mockEmail.Invocations.Where(i => i.Method.Name == nameof(IEmailService.SendAsync)).Select(i => i.Arguments[0]));
    }

    [Fact]
    public async Task ExecuteAsync_ReportsProgress()
    {
        var persons = Enumerable.Range(1, 10)
            .Select(i => new JellyfinPerson($"id-{i}", $"Person {i}"))
            .ToList();

        _mockJellyfin.Setup(j => j.GetPersonsMissingImagesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(persons);
        _mockJellyfin.Setup(j => j.TriggerPersonImageDownloadAsync(It.IsAny<string>(), It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var jobId = Guid.NewGuid();
        _mockJobService.Setup(j => j.GetJobAsync(jobId))
            .ReturnsAsync(new ControlMenu.Data.Entities.Job
            {
                Id = jobId, ModuleId = "jellyfin", JobType = "cast-crew-update",
                Status = JobStatus.Running
            });

        var worker = new CastCrewUpdateWorker(_mockJellyfin.Object, _mockJobService.Object, _mockEmail.Object, _mockConfig.Object);

        await AsyncSignal.ArrivesAsync(worker.ExecuteAsync(jobId, CancellationToken.None));

        // Verify progress was reported at least once
        _mockJobService.Verify(
            j => j.UpdateProgressAsync(jobId, It.IsAny<int>(), It.IsAny<string>()),
            Times.AtLeastOnce);

        // Verify completion
        _mockJobService.Verify(j => j.CompleteJobAsync(jobId, It.IsAny<string>()), Times.Once);
    }

    // What Jellyfin answers.

    private readonly Guid _jobId = Guid.NewGuid();
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _asked = new();

    /// <summary>A run over people "id-1" and so on; <paramref name="answer"/> gets each one's id.</summary>
    private Task RunAsync(int people, Func<string, HttpStatusCode> answer, CancellationToken ct = default, TimeProvider? clock = null, OperationLogger? log = null)
    {
        _mockJellyfin.Setup(j => j.GetPersonsMissingImagesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. Enumerable.Range(1, people).Select(i => new JellyfinPerson($"id-{i}", $"Person {i}"))]);
        _mockJellyfin.Setup(j => j.TriggerPersonImageDownloadAsync(It.IsAny<string>(), It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()))
            .Returns((string id, JellyfinApiConfig _, CancellationToken _) =>
            {
                _asked.Enqueue(id);
                var code = answer(id);
                return code == HttpStatusCode.NoContent ? Task.CompletedTask
                    : Task.FromException(new HttpRequestException($"answered {(int)code}", null, code));
            });
        return Worker(clock, log).ExecuteAsync(_jobId, ct);
    }

    private CastCrewUpdateWorker Worker(TimeProvider? clock = null, OperationLogger? log = null) =>
        new(_mockJellyfin.Object, _mockJobService.Object, _mockEmail.Object, _mockConfig.Object, log, clock);

    /// <summary>What the job's log says about causes, without the times.</summary>
    private static async Task<string[]> CausesInTheLogAsync(Func<OperationLogger, Task> run)
    {
        var folder = Directory.CreateTempSubdirectory("cm-causes-").FullName;
        try
        {
            string file;
            using (var log = OperationLogger.Create("cast-crew-update", null, folder, folder))
            {
                file = log.FilePath;
                await AsyncSignal.ArrivesAsync(run(log));
            }
            return [.. (await File.ReadAllLinesAsync(file)).Where(l => l.Contains(" could not be requested: ")).Select(l => l[(l.IndexOf(' ', 11) + 1)..])];
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task EachCause_IsInTheLogOnce_WithItsCount()
    {
        var causes = await CausesInTheLogAsync(log => RunAsync(30, id => id switch
        {
            "id-7" => HttpStatusCode.BadRequest,
            _ when id.EndsWith('5') => HttpStatusCode.NotFound,
            _ => HttpStatusCode.NoContent,
        }, log: log));

        Assert.Equal(["FAIL  3 could not be requested: answered 404", "FAIL  1 could not be requested: answered 400"], causes);
    }

    [Fact]
    public async Task WithoutAFailure_TheLogNamesNoCause() =>
        Assert.Empty(await CausesInTheLogAsync(log => RunAsync(3, _ => HttpStatusCode.NoContent, log: log)));

    [Fact]
    public async Task ACancel_IsNoCause()
    {
        using var cts = new CancellationTokenSource();
        _mockJellyfin.Setup(j => j.GetPersonsMissingImagesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([new JellyfinPerson("id-1", "Person 1")]);
        _mockJellyfin.Setup(j => j.TriggerPersonImageDownloadAsync(It.IsAny<string>(), It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()))
            .Returns((string _, JellyfinApiConfig _, CancellationToken ct) =>
            {
                cts.Cancel();
                return Task.FromCanceled(ct);
            });

        Assert.Empty(await CausesInTheLogAsync(log => Worker(log: log).ExecuteAsync(_jobId, cts.Token)));
    }

    [Fact]
    public async Task ARequestWithoutAnAnswerInTime_IsNamedAsThat()
    {
        var clock = new TimerCountingTimeProvider();
        _mockJellyfin.Setup(j => j.GetPersonsMissingImagesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([new JellyfinPerson("id-1", "Person 1")]);
        _mockJellyfin.Setup(j => j.TriggerPersonImageDownloadAsync(It.IsAny<string>(), It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("A task was canceled."));

        var causes = await CausesInTheLogAsync(async log =>
        {
            var run = Worker(clock, log).ExecuteAsync(_jobId, CancellationToken.None);
            for (var wait = 1; wait <= 2; wait++)
            {
                await clock.TimersArmedAsync(wait);
                clock.Advance(TimeSpan.FromSeconds(2 * wait));
            }
            await run;
        });

        Assert.Equal(["FAIL  1 could not be requested: Jellyfin did not answer in time"], causes);
    }

    private void AssertEndedOnceWith(string message)
    {
        _mockJobService.Verify(j => j.FailJobAsync(_jobId, message, It.IsAny<string?>()), Times.Once);
        _mockJobService.Verify(j => j.FailJobAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string?>()), Times.Once);
        _mockJobService.Verify(j => j.CompleteJobAsync(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never);
        _mockEmail.Verify(e => e.SendAsync("test@example.com", "Cast & Crew Update — Failed", It.Is<string>(b => b.Contains(message)), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Single(_mockEmail.Invocations);
    }

    private static string KeyRefused(HttpStatusCode code) =>
        $"Jellyfin refused the API key ({(int)code}). Check it in Settings > Jellyfin, then start the job again.";

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ARefusedKey_EndsTheJobAtOnce(HttpStatusCode code)
    {
        await AsyncSignal.ArrivesAsync(RunAsync(100, _ => code));

        Assert.InRange(_asked.Count, 1, 4);
        AssertEndedOnceWith(KeyRefused(code));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task AKeyRefusedAtTheFirstCall_SaysTheSame(HttpStatusCode code)
    {
        _mockJellyfin.Setup(j => j.GetPersonsMissingImagesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Response status code does not indicate success", null, code));

        await AsyncSignal.ArrivesAsync(Worker().ExecuteAsync(_jobId, CancellationToken.None));

        _mockJellyfin.Verify(j => j.TriggerPersonImageDownloadAsync(It.IsAny<string>(), It.IsAny<JellyfinApiConfig>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertEndedOnceWith(KeyRefused(code));
    }

    [Fact]
    public async Task AMissingPerson_IsNotAskedAgain()
    {
        await AsyncSignal.ArrivesAsync(RunAsync(2, id => id == "id-1" ? HttpStatusCode.NotFound : HttpStatusCode.NoContent));

        Assert.Equal(["id-1", "id-2"], _asked.Order());
        _mockJobService.Verify(j => j.CompleteJobAsync(_jobId, It.Is<string>(d => d.Contains("\"Processed\":1,\"Errors\":1"))), Times.Once);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task AServerError_IsTriedThreeTimes(HttpStatusCode code)
    {
        var clock = new TimerCountingTimeProvider();

        var run = RunAsync(1, _ => code, clock: clock);
        for (var wait = 1; wait <= 2; wait++)
        {
            await clock.TimersArmedAsync(wait);
            Assert.Equal(wait, _asked.Count);
            clock.Advance(TimeSpan.FromSeconds(2 * wait));
        }
        await AsyncSignal.ArrivesAsync(run);

        Assert.Equal(3, _asked.Count);
        AssertEndedOnceWith("0 of 1 persons succeeded — all 1 updates failed");
    }

    [Fact]
    public async Task CanceledWhileTheKeyIsRefused_EndsOnce()
    {
        using var cts = new CancellationTokenSource();

        await AsyncSignal.ArrivesAsync(RunAsync(100, _ =>
        {
            cts.Cancel();
            return HttpStatusCode.Unauthorized;
        }, cts.Token));

        _mockJobService.Verify(j => j.FailJobAsync(_jobId, It.IsAny<string>(), It.IsAny<string?>()), Times.Once);
        _mockJobService.Verify(j => j.CompleteJobAsync(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never);
    }
}
