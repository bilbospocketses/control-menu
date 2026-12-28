using ControlMenu.Data;
using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using ControlMenu.Services;
using ControlMenu.Tests.Data;

namespace ControlMenu.Tests.Services;

public class BackgroundJobServiceTests : IDisposable
{
    private readonly InMemoryDbContextFactory _dbFactory;
    private readonly BackgroundJobService _service;

    public BackgroundJobServiceTests()
    {
        _dbFactory = TestDbContextFactory.CreateFactory();
        _service = new BackgroundJobService(_dbFactory);
    }

    public void Dispose() => _dbFactory.Dispose();

    [Fact]
    public async Task CreateJobAsync_InsertsJobWithQueuedStatus()
    {
        var job = await _service.CreateJobAsync("jellyfin", "cast-crew-update");

        Assert.NotEqual(Guid.Empty, job.Id);
        Assert.Equal("jellyfin", job.ModuleId);
        Assert.Equal("cast-crew-update", job.JobType);
        Assert.Equal(JobStatus.Queued, job.Status);
    }

    [Fact]
    public async Task GetJobAsync_ReturnsJob_WhenExists()
    {
        var created = await _service.CreateJobAsync("jellyfin", "cast-crew-update");
        var retrieved = await _service.GetJobAsync(created.Id);

        Assert.NotNull(retrieved);
        Assert.Equal(created.Id, retrieved.Id);
    }

    [Fact]
    public async Task GetJobAsync_ReturnsNull_WhenNotFound()
    {
        var result = await _service.GetJobAsync(Guid.NewGuid());
        Assert.Null(result);
    }

    [Fact]
    public async Task UpdateProgressAsync_SetsProgressAndMessage()
    {
        var job = await _service.CreateJobAsync("jellyfin", "cast-crew-update");
        await _service.UpdateProgressAsync(job.Id, 42, "Processing person 42 of 100");

        var updated = await _service.GetJobAsync(job.Id);
        Assert.Equal(42, updated!.Progress);
        Assert.Equal("Processing person 42 of 100", updated.ProgressMessage);
    }

    [Fact]
    public async Task StartJobAsync_SetsRunningStatusAndPid()
    {
        var job = await _service.CreateJobAsync("jellyfin", "cast-crew-update");
        await _service.StartJobAsync(job.Id, 12345);

        var updated = await _service.GetJobAsync(job.Id);
        Assert.Equal(JobStatus.Running, updated!.Status);
        Assert.Equal(12345, updated.ProcessId);
        Assert.NotNull(updated.StartedAt);
    }

    [Fact]
    public async Task CompleteJobAsync_SetsCompletedStatus()
    {
        var job = await _service.CreateJobAsync("jellyfin", "test");
        await _service.StartJobAsync(job.Id, 123);
        await _service.CompleteJobAsync(job.Id);

        var updated = await _service.GetJobAsync(job.Id);
        Assert.Equal(JobStatus.Completed, updated!.Status);
        Assert.NotNull(updated.CompletedAt);
        Assert.Equal(100, updated.Progress);
    }

    [Fact]
    public async Task FailJobAsync_SetsFailedStatusWithError()
    {
        var job = await _service.CreateJobAsync("jellyfin", "test");
        await _service.StartJobAsync(job.Id, 123);
        await _service.FailJobAsync(job.Id, "Something went wrong");

        var updated = await _service.GetJobAsync(job.Id);
        Assert.Equal(JobStatus.Failed, updated!.Status);
        Assert.Equal("Something went wrong", updated.ErrorMessage);
        Assert.NotNull(updated.CompletedAt);
    }

    [Fact]
    public async Task RequestCancellationAsync_SetsCancellationFlag()
    {
        var job = await _service.CreateJobAsync("jellyfin", "test");
        await _service.StartJobAsync(job.Id, 123);
        await _service.RequestCancellationAsync(job.Id);

        var updated = await _service.GetJobAsync(job.Id);
        Assert.True(updated!.CancellationRequested);
    }

    [Fact]
    public async Task GetActiveJobsAsync_ReturnsOnlyRunningAndQueued()
    {
        var j1 = await _service.CreateJobAsync("jellyfin", "type1");
        var j2 = await _service.CreateJobAsync("jellyfin", "type2");
        var j3 = await _service.CreateJobAsync("jellyfin", "type3");
        await _service.StartJobAsync(j2.Id, 123);
        await _service.StartJobAsync(j3.Id, 456);
        await _service.CompleteJobAsync(j3.Id);

        var active = await _service.GetActiveJobsAsync();

        Assert.Equal(2, active.Count); // j1 (Queued) + j2 (Running)
        Assert.Contains(active, j => j.Id == j1.Id);
        Assert.Contains(active, j => j.Id == j2.Id);
    }

    [Fact]
    public async Task GetJobsByModuleAsync_FiltersCorrectly()
    {
        await _service.CreateJobAsync("jellyfin", "type1");
        await _service.CreateJobAsync("other", "type2");

        var jobs = await _service.GetJobsByModuleAsync("jellyfin");

        Assert.Single(jobs);
        Assert.Equal("jellyfin", jobs[0].ModuleId);
    }

    /// <summary>A service that starts while the process ids in <paramref name="live"/> are other running copies.</summary>
    private sealed class ServiceBeside(InMemoryDbContextFactory db, params int[] live) : BackgroundJobService(db)
    {
        internal override bool IsOfLiveCopy(int processId, DateTime? startedAt) => live.Contains(processId);
    }

    [Fact]
    public async Task FailInterruptedJobsAsync_FailsWhatAnEarlierRunLeft_AndNothingElse()
    {
        var queued = await _service.CreateJobAsync("jellyfin", "queued");
        var running = await _service.CreateJobAsync("jellyfin", "running");
        await _service.StartJobAsync(running.Id, 123);
        var done = await _service.CreateJobAsync("jellyfin", "done");
        await _service.CompleteJobAsync(done.Id);

        await new ServiceBeside(_dbFactory).FailInterruptedJobsAsync();

        Assert.Empty(await _service.GetActiveJobsAsync());
        foreach (var id in new[] { queued.Id, running.Id })
        {
            var job = await _service.GetJobAsync(id);
            Assert.Equal(JobStatus.Failed, job!.Status);
            Assert.Equal("Control Menu was closed before the job finished.", job.ErrorMessage);
            Assert.NotNull(job.CompletedAt);
        }
        var untouched = await _service.GetJobAsync(done.Id);
        Assert.Equal(JobStatus.Completed, untouched!.Status);
        Assert.Null(untouched.ErrorMessage);
    }

    [Fact]
    public async Task FailInterruptedJobsAsync_LeavesTheJobsOfAnotherRunningCopy()
    {
        // Queued by this process, so the row carries its id before the worker has started.
        var queued = await _service.CreateJobAsync("jellyfin", "queued");
        var running = await _service.CreateJobAsync("jellyfin", "running");
        await _service.StartJobAsync(running.Id, 456);

        await new ServiceBeside(_dbFactory, Environment.ProcessId, 456).FailInterruptedJobsAsync();

        Assert.Equal(JobStatus.Queued, (await _service.GetJobAsync(queued.Id))!.Status);
        Assert.Equal(JobStatus.Running, (await _service.GetJobAsync(running.Id))!.Status);
    }

    [Fact]
    public void IsOfLiveCopy_TellsARunningCopyFromAnythingElseWithItsNumber()
    {
        // This test process stands in for the other copy; the asking one is given another id.
        using var copy = System.Diagnostics.Process.GetCurrentProcess();
        var begun = copy.StartTime.ToUniversalTime();
        const int asking = -1;

        Assert.True(BackgroundJobService.IsOfLiveCopy(copy.Id, begun.AddMinutes(1), asking, copy.ProcessName));
        Assert.True(BackgroundJobService.IsOfLiveCopy(copy.Id, null, asking, copy.ProcessName));
        // The number was given anew: the job is older than the process, or another program has it.
        Assert.False(BackgroundJobService.IsOfLiveCopy(copy.Id, begun.AddMinutes(-1), asking, copy.ProcessName));
        Assert.False(BackgroundJobService.IsOfLiveCopy(copy.Id, begun.AddMinutes(1), asking, "another-program"));
        // Our own number, as in a container, where it is the same at every start.
        Assert.False(BackgroundJobService.IsOfLiveCopy(copy.Id, begun.AddMinutes(1), copy.Id, copy.ProcessName));
        Assert.False(BackgroundJobService.IsOfLiveCopy(int.MaxValue, begun, asking, copy.ProcessName));
    }

    [Fact]
    public async Task FailUnfinishedJobAsync_FailsAQueuedJob_AndKeepsAFinishedOne()
    {
        var queued = await _service.CreateJobAsync("jellyfin", "queued");
        var done = await _service.CreateJobAsync("jellyfin", "done");
        await _service.CompleteJobAsync(done.Id);

        await _service.FailUnfinishedJobAsync(queued.Id, "no key");
        await _service.FailUnfinishedJobAsync(done.Id, "too late");

        var failed = await _service.GetJobAsync(queued.Id);
        Assert.Equal(JobStatus.Failed, failed!.Status);
        Assert.Equal("no key", failed.ErrorMessage);
        Assert.NotNull(failed.CompletedAt);
        Assert.Equal(JobStatus.Completed, (await _service.GetJobAsync(done.Id))!.Status);
    }
}
