using System.Diagnostics;
using WasteCaseIntakeProcessor.Staging;
using WasteCaseIntakeProcessor.Startup;

namespace WasteCaseIntakeProcessor.CsocImport;

/// <summary>
/// Runs the extract runs started from the admin endpoint on this instance, one at a time, after start-up is
/// complete, and records each run's outcome in its run record. Logs one summary per run. Errors are logged with the
/// exception; the Waste Obligations client's errors carry the status code, never the response body.
/// </summary>
public sealed class ExtractBackgroundService(
    ApplicationStartup startup,
    ExtractRuns runs,
    IServiceScopeFactory scopeFactory,
    ILogger<ExtractBackgroundService> logger
) : StartupBackgroundService(startup)
{
    // Recording an outcome while the service stops can't use the stopping token, which is already cancelled.
    private static readonly TimeSpan s_recordTimeout = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAfterStartup(CancellationToken stoppingToken)
    {
        await foreach (var run in runs.ReadAll(stoppingToken))
            await Process(run, stoppingToken);
    }

    private async Task Process(ExtractRun run, CancellationToken stoppingToken)
    {
        var duration = Stopwatch.StartNew();
        var progress = new LatestCounts();
        using var scope = scopeFactory.CreateScope();
        try
        {
            var counts = await scope
                .ServiceProvider.GetRequiredService<IDeclarationExtractor>()
                .Extract(run.RunId, progress, stoppingToken);

            var incomplete = IncompleteReason(counts);
            var status = incomplete is null ? StagingRunStatus.Succeeded : StagingRunStatus.Incomplete;
            if (await Record(scope, run, status, counts, error: null))
                LogFinished(run, counts, incomplete, duration.ElapsedMilliseconds);
        }
        catch (StagingRunLostException exception)
        {
            logger.LogWarning(
                exception,
                "CSoC extract run {RunId} stopped after {DurationMs} ms: its lease lapsed and another run has taken over",
                run.RunId,
                duration.ElapsedMilliseconds
            );
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(
                exception,
                "CSoC extract run {RunId} stopped after {DurationMs} ms because the service is stopping",
                run.RunId,
                duration.ElapsedMilliseconds
            );
            await Record(scope, run, StagingRunStatus.Interrupted, progress.Latest, error: null);
        }
        catch (Exception exception)
        {
            var statusCode = (exception as HttpRequestException)?.StatusCode is { } status ? (int)status : (int?)null;

            // The Waste Obligations client's errors carry the status code, never the response body.
            logger.LogError(
                exception,
                "CSoC extract run {RunId} failed after {DurationMs} ms: {ErrorType}, status {StatusCode}",
                run.RunId,
                duration.ElapsedMilliseconds,
                exception.GetType().Name,
                statusCode
            );
            await Record(
                scope,
                run,
                StagingRunStatus.Failed,
                progress.Latest,
                new StagingRunError { Type = exception.GetType().Name, StatusCode = statusCode }
            );
        }
    }

    /// <summary>Records the outcome. True if it was recorded; a failure to record is logged, not thrown.</summary>
    private async Task<bool> Record(
        IServiceScope scope,
        ExtractRun run,
        StagingRunStatus status,
        ExtractCounts? counts,
        StagingRunError? error
    )
    {
        try
        {
            using var timeout = new CancellationTokenSource(s_recordTimeout);
            var recorded = await scope
                .ServiceProvider.GetRequiredService<IStagingRunStore>()
                .Finish(run.RunId, status, counts, error, timeout.Token);
            if (!recorded)
                logger.LogWarning(
                    "CSoC extract run {RunId} ended {Status}, but it is no longer running: its lease lapsed and another run has taken over",
                    run.RunId,
                    status
                );

            return recorded;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "CSoC extract run {RunId} ended {Status}, but recording it failed: {ErrorType}",
                run.RunId,
                status,
                exception.GetType().Name
            );
            return false;
        }
    }

    // Why the run may have missed declarations, or null if it didn't.
    private static string? IncompleteReason(ExtractCounts counts) =>
        counts switch
        {
            { StoppedAtPageLimit: true } => "Waste Obligations kept returning full pages past its total",
            { TotalAtEnd: null } => "Waste Obligations' total at the end could not be read",
            _ when counts.TotalAtEnd != counts.TotalAtStart => "Waste Obligations' total changed during the run",
            _ => null,
        };

    private void LogFinished(ExtractRun run, ExtractCounts counts, string? incomplete, long durationMs)
    {
        if (incomplete is not null)
        {
            if (logger.IsEnabled(LogLevel.Warning))
                logger.LogWarning(
                    "CSoC extract run {RunId} started by {StartedBy} is incomplete ({Reason}): Waste Obligations total {TotalAtStart} at start, {TotalAtEnd} at end, fetched {Fetched} in {Pages} pages; staged {Inserted} inserted, {Updated} updated, {Unchanged} unchanged; {DurationMs} ms",
                    run.RunId,
                    run.StartedBy,
                    incomplete,
                    counts.TotalAtStart,
                    counts.TotalAtEnd,
                    counts.Fetched,
                    counts.Pages,
                    counts.Inserted,
                    counts.Updated,
                    counts.Unchanged,
                    durationMs
                );
        }
        else if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation(
                "CSoC extract run {RunId} started by {StartedBy} finished: Waste Obligations total {TotalAtStart} at start, {TotalAtEnd} at end, fetched {Fetched} in {Pages} pages; staged {Inserted} inserted, {Updated} updated, {Unchanged} unchanged; {DurationMs} ms",
                run.RunId,
                run.StartedBy,
                counts.TotalAtStart,
                counts.TotalAtEnd,
                counts.Fetched,
                counts.Pages,
                counts.Inserted,
                counts.Updated,
                counts.Unchanged,
                durationMs
            );
    }

    // Keeps the counts the extractor last reported, synchronously (Progress<T> would post them to the thread pool).
    private sealed class LatestCounts : IProgress<ExtractCounts>
    {
        public ExtractCounts? Latest { get; private set; }

        public void Report(ExtractCounts value) => Latest = value;
    }
}
