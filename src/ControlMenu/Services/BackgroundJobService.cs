using System.Diagnostics;
using ControlMenu.Data;
using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace ControlMenu.Services;

public class BackgroundJobService : IBackgroundJobService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    public BackgroundJobService(IDbContextFactory<AppDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public async Task<Job> CreateJobAsync(string moduleId, string jobType)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var job = new Job
        {
            Id = Guid.NewGuid(),
            ModuleId = moduleId,
            JobType = jobType,
            Status = JobStatus.Queued,
            // From the first moment, so that a second copy that starts now sees whose job it is.
            ProcessId = Environment.ProcessId
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return job;
    }

    public async Task<Job?> GetJobAsync(Guid id)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id);
    }

    public async Task StartJobAsync(Guid id, int processId)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var job = await db.Jobs.FindAsync(id);
        if (job is null) return;
        job.Status = JobStatus.Running;
        job.ProcessId = processId;
        job.StartedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    public async Task UpdateProgressAsync(Guid id, int progress, string? message = null)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var job = await db.Jobs.FindAsync(id);
        if (job is null) return;
        job.Progress = progress;
        job.ProgressMessage = message;
        await db.SaveChangesAsync();
    }

    public async Task CompleteJobAsync(Guid id, string? resultData = null)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var job = await db.Jobs.FindAsync(id);
        if (job is null) return;
        job.Status = JobStatus.Completed;
        job.Progress = 100;
        job.CompletedAt = DateTime.UtcNow;
        job.ResultData = resultData;
        await db.SaveChangesAsync();
    }

    public async Task FailJobAsync(Guid id, string errorMessage, string? resultData = null)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var job = await db.Jobs.FindAsync(id);
        if (job is null) return;
        job.Status = JobStatus.Failed;
        job.ErrorMessage = errorMessage;
        if (resultData is not null)
            job.ResultData = resultData;
        job.CompletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    public async Task FailUnfinishedJobAsync(Guid id, string errorMessage)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var job = await db.Jobs.FindAsync(id);
        if (job is null || job.Status is not (JobStatus.Queued or JobStatus.Running)) return;
        Fail(job, errorMessage);
        await db.SaveChangesAsync();
    }

    public async Task FailInterruptedJobsAsync()
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var unfinished = await db.Jobs
            .Where(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Running)
            .ToListAsync();
        foreach (var job in unfinished)
        {
            if (job.ProcessId is { } processId && IsOfLiveCopy(processId, job.StartedAt)) continue;
            Fail(job, "Control Menu was closed before the job finished.");
        }
        await db.SaveChangesAsync();
    }

    private static void Fail(Job job, string errorMessage)
    {
        job.Status = JobStatus.Failed;
        job.ErrorMessage = errorMessage;
        job.CompletedAt = DateTime.UtcNow;
    }

    internal virtual bool IsOfLiveCopy(int processId, DateTime? startedAt)
    {
        using var own = Process.GetCurrentProcess();
        return IsOfLiveCopy(processId, startedAt, own.Id, own.ProcessName);
    }

    /// <summary>
    /// Whether another copy of this program has the process id and had it when the job started. Our own
    /// id is no such copy: at the start of the app this process has no job yet, so the id was used before.
    /// </summary>
    internal static bool IsOfLiveCopy(int processId, DateTime? startedAt, int ownId, string ownName)
    {
        if (processId == ownId) return false;
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!string.Equals(process.ProcessName, ownName, StringComparison.OrdinalIgnoreCase)) return false;
            return startedAt is not { } started || process.StartTime.ToUniversalTime() <= started;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false; // no such process, or it has just ended
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return true; // a copy of another account: it runs, only its start time is not told
        }
    }

    public async Task RequestCancellationAsync(Guid id)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var job = await db.Jobs.FindAsync(id);
        if (job is null) return;
        job.CancellationRequested = true;
        await db.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<Job>> GetActiveJobsAsync()
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Jobs
            .Where(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Running)
            .OrderBy(j => j.StartedAt ?? DateTime.MaxValue)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IReadOnlyList<Job>> GetJobsByModuleAsync(string moduleId)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Jobs
            .Where(j => j.ModuleId == moduleId)
            .OrderByDescending(j => j.StartedAt ?? j.CompletedAt ?? DateTime.MinValue)
            .AsNoTracking()
            .ToListAsync();
    }
}
