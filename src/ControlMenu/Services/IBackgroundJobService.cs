using ControlMenu.Data.Entities;

namespace ControlMenu.Services;

public interface IBackgroundJobService
{
    Task<Job> CreateJobAsync(string moduleId, string jobType);
    Task<Job?> GetJobAsync(Guid id);
    Task StartJobAsync(Guid id, int processId);
    Task UpdateProgressAsync(Guid id, int progress, string? message = null);
    Task CompleteJobAsync(Guid id, string? resultData = null);
    Task FailJobAsync(Guid id, string errorMessage, string? resultData = null);

    /// <summary>Fails the job only if it is still queued or running; a finished one keeps its result.</summary>
    Task FailUnfinishedJobAsync(Guid id, string errorMessage);

    /// <summary>
    /// For the start of the app: fails the jobs that an earlier run left queued or running. Nothing
    /// works on them any more, and as long as one is there, its page offers no Start. A job of another
    /// copy of Control Menu that still runs on the same database is left alone.
    /// </summary>
    Task FailInterruptedJobsAsync();

    Task RequestCancellationAsync(Guid id);
    Task<IReadOnlyList<Job>> GetActiveJobsAsync();
    Task<IReadOnlyList<Job>> GetJobsByModuleAsync(string moduleId);
}
