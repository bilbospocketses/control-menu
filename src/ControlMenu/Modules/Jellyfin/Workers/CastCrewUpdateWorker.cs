using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;

namespace ControlMenu.Modules.Jellyfin.Workers;

public class CastCrewUpdateWorker
{
    private const int MaxConcurrency = 4;
    private const int MaxRetries = 3;
    private const int RetryDelayMs = 2000;
    private const int BatchSize = 20;
    private const int LogProgressEveryNBatches = 5;

    private readonly IJellyfinService _jellyfin;
    private readonly IBackgroundJobService _jobService;
    private readonly IEmailService _email;
    private readonly IConfigurationService _config;
    private readonly OperationLogger? _logger;
    private readonly TimeProvider _clock;

    public CastCrewUpdateWorker(IJellyfinService jellyfinService, IBackgroundJobService jobService,
        IEmailService emailService, IConfigurationService configService, OperationLogger? logger = null, TimeProvider? clock = null)
    {
        _jellyfin = jellyfinService;
        _jobService = jobService;
        _email = emailService;
        _config = configService;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task ExecuteAsync(Guid jobId, CancellationToken cancellationToken)
    {
        try
        {
            // Resolve API config once up front
            _logger?.Step("Resolving Jellyfin API configuration");
            var apiConfig = await _jellyfin.GetApiConfigAsync();
            _logger?.Ok($"API: {apiConfig.BaseUrl}, userId: {apiConfig.UserId ?? "not set"}");

            // Fetch all persons missing images
            _logger?.Step("Fetching persons missing images from Jellyfin API");
            var allPersons = await _jellyfin.GetPersonsMissingImagesAsync(cancellationToken);

            if (allPersons.Count == 0)
            {
                _logger?.Done("No persons missing images — nothing to do");
                await _jobService.CompleteJobAsync(jobId,
                    JsonSerializer.Serialize(new { Total = 0, Processed = 0, Errors = 0 }));
                return;
            }

            _logger?.Ok($"Found {allPersons.Count:N0} persons missing images");

            // Check for resume — skip already-processed persons
            var job = await _jobService.GetJobAsync(jobId);
            var startIndex = 0;
            if (job?.ResultData is not null)
            {
                try
                {
                    var resumeData = JsonSerializer.Deserialize<ResumeData>(job.ResultData);
                    startIndex = resumeData?.LastProcessedIndex ?? 0;
                }
                catch { /* fresh start */ }
            }

            if (startIndex > 0)
                _logger?.Step($"Resuming from index {startIndex:N0} ({allPersons.Count - startIndex:N0} remaining)");

            var persons = allPersons.Skip(startIndex).ToList();
            var totalOverall = allPersons.Count;
            var processed = 0;
            var errors = 0;

            using var semaphore = new SemaphoreSlim(MaxConcurrency);
            // Stops the job's other requests once one of them shows that none can succeed.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            string? reasonToEnd = null;
            var causes = new ConcurrentDictionary<string, int>();

            // Process in batches
            var batchNumber = 0;
            for (var batchStart = 0; batchStart < persons.Count; batchStart += BatchSize)
            {
                // Check cancellation
                if (cancellationToken.IsCancellationRequested)
                    break;

                var checkJob = await _jobService.GetJobAsync(jobId);
                if (checkJob?.CancellationRequested == true)
                    break;

                var batch = persons.Skip(batchStart).Take(BatchSize).ToList();
                var tasks = batch.Select(async person =>
                {
                    try { await semaphore.WaitAsync(stop.Token); }
                    catch (OperationCanceledException) when (Volatile.Read(ref reasonToEnd) is not null) { return; }
                    try
                    {
                        await ProcessPersonWithRetryAsync(person, apiConfig, stop.Token);
                        Interlocked.Increment(ref processed);
                    }
                    catch (OperationCanceledException) when (Volatile.Read(ref reasonToEnd) is not null)
                    {
                        // Cut off, not failed.
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref errors);
                        if (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
                            causes.AddOrUpdate(ex is OperationCanceledException ? "Jellyfin did not answer in time" : ex.Message, 1, (_, n) => n + 1);
                        if (ReasonToEnd(ex) is { } reason && Interlocked.CompareExchange(ref reasonToEnd, reason, null) is null)
                            stop.Cancel();
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                });

                await Task.WhenAll(tasks);
                if (reasonToEnd is not null) break;
                batchNumber++;

                // Update progress
                var currentIndex = startIndex + batchStart + batch.Count;
                var progress = (int)((double)currentIndex / totalOverall * 100);
                var message = $"Processing person {currentIndex:N0} of {totalOverall:N0}";

                await _jobService.UpdateProgressAsync(jobId, Math.Min(progress, 99), message);

                if (batchNumber % LogProgressEveryNBatches == 0)
                    _logger?.Step($"Progress: {currentIndex:N0}/{totalOverall:N0} ({progress}%) — {processed:N0} succeeded, {errors:N0} failed");
            }

            // Thousands of people can fail for one reason: a line for each cause, not for each person.
            foreach (var (cause, count) in causes.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal))
                _logger?.Fail($"{count:N0} could not be requested: {cause}");

            // Save final state
            var resultData = JsonSerializer.Serialize(new
            {
                Total = totalOverall,
                Processed = processed,
                Errors = errors,
                LastProcessedIndex = startIndex + processed + errors
            });

            if (reasonToEnd is not null)
            {
                await EndAsync(jobId, reasonToEnd, resultData);
            }
            else if (cancellationToken.IsCancellationRequested ||
                (await _jobService.GetJobAsync(jobId))?.CancellationRequested == true)
            {
                var cancelMsg = $"Canceled after processing {processed:N0} of {totalOverall:N0}. Resume supported.";
                _logger?.Fail(cancelMsg);
                await _jobService.FailJobAsync(jobId, cancelMsg, resultData);
                await SendNotificationAsync("Canceled", cancelMsg);
            }
            else if (processed == 0 && errors > 0)
            {
                var failMsg = $"0 of {totalOverall:N0} persons succeeded — all {errors:N0} updates failed";
                await EndAsync(jobId, failMsg, resultData);
            }
            else
            {
                var summary = $"{processed:N0} succeeded, {errors:N0} failed out of {totalOverall:N0} total";
                _logger?.Done($"Completed: {summary}");
                await _jobService.CompleteJobAsync(jobId, resultData);
                await SendNotificationAsync("Completed", summary);
            }
        }
        catch (OperationCanceledException)
        {
            _logger?.Fail("Canceled by token");
            try
            {
                await _jobService.FailJobAsync(jobId, "Canceled. Resume supported on next run.");
            }
            catch { /* best effort — scope may be disposed */ }
        }
        catch (Exception ex) when (ReasonToEnd(ex) is not null)
        {
            await EndAsync(jobId, ReasonToEnd(ex)!, resultData: null);
        }
        catch (Exception ex)
        {
            _logger?.Fail($"Unexpected error: {ex.Message}");
            await _jobService.FailJobAsync(jobId, ex.Message);
        }
    }

    private async Task EndAsync(Guid jobId, string message, string? resultData)
    {
        _logger?.Fail(message);
        await _jobService.FailJobAsync(jobId, message, resultData);
        await SendNotificationAsync("Failed", message);
    }

    /// <summary>What to tell the user if every further request would fail in the same way, or null.</summary>
    private static string? ReasonToEnd(Exception ex) => ex switch
    {
        JellyfinRedirectException leadsOn => leadsOn.Message,
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } refused =>
            $"Jellyfin refused the API key ({(int)refused.StatusCode}). Check it in Settings > Jellyfin, then start the job again.",
        _ => null,
    };

    /// <summary>An answer 4xx stays the same, but for the two that ask for another try.</summary>
    private static bool IsWorthAnotherTry(Exception ex) => ex is not HttpRequestException { StatusCode: { } code }
        || (int)code is < 400 or > 499 || code is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;

    private async Task ProcessPersonWithRetryAsync(JellyfinPerson person, JellyfinApiConfig apiConfig, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxRetries; attempt++)
        {
            try
            {
                await _jellyfin.TriggerPersonImageDownloadAsync(person.Id, apiConfig, ct);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // don't retry job cancellations — but do retry per-request timeouts
            }
            catch (Exception ex) when (attempt < MaxRetries && ReasonToEnd(ex) is null && IsWorthAnotherTry(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(RetryDelayMs * attempt), _clock, ct);
            }
        }
    }

    private async Task SendNotificationAsync(string status, string details)
    {
        try
        {
            var to = await _config.GetSettingAsync("jellyfin-castcrew-notify-email");
            if (string.IsNullOrWhiteSpace(to)) to = await _config.GetSettingAsync("notification-email");
            if (string.IsNullOrEmpty(to)) return;

            var subject = $"Cast & Crew Update — {status}";
            var body = $"Cast & Crew image update has {status.ToLowerInvariant()}.\n\n{details}";
            await _email.SendAsync(to, subject, body);
        }
        catch
        {
            // Best effort — don't fail the job over a notification
        }
    }

    private record ResumeData(int LastProcessedIndex);
}
