using System.Diagnostics;
using WasteCaseIntakeProcessor.Staging;
using WasteCaseIntakeProcessor.Startup;

namespace WasteCaseIntakeProcessor.Load;

/// <summary>
/// Runs the load runs started from the admin endpoint on this instance, one at a time, after start-up is complete:
/// sends each pending or failed case of the extract run to Case Management, records the outcome on the staged case and
/// the counts on the run, then checks the result, saves the check and records the metric. Renews the run's lease before
/// each case, which takes at most two Case Management calls, so a run that lost its lease while a call hung loads
/// nothing more.
/// </summary>
public sealed class LoadBackgroundService(
    ApplicationStartup startup,
    LoadRuns runs,
    IServiceScopeFactory scopeFactory,
    ILogger<LoadBackgroundService> logger
) : StartupBackgroundService(startup)
{
    // Recording an outcome while the service stops can't use the stopping token, which is already cancelled.
    private static readonly TimeSpan s_recordTimeout = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAfterStartup(CancellationToken stoppingToken)
    {
        await foreach (var run in runs.ReadAll(stoppingToken))
            await Process(run, stoppingToken);
    }

    private async Task Process(LoadRun run, CancellationToken stoppingToken)
    {
        var duration = Stopwatch.StartNew();
        var counts = new LoadCounts { ExtractRunId = run.ExtractRunId };
        using var scope = scopeFactory.CreateScope();
        var runStore = scope.ServiceProvider.GetRequiredService<IStagingRunStore>();
        var step = StagingRunStep.Load;
        try
        {
            // Inside the try: creating the staging store reaches Mongo, so a failure fails the run, not the service.
            var cases = scope.ServiceProvider.GetRequiredService<IStagingCaseStore>();
            var loader = scope.ServiceProvider.GetRequiredService<IStagedCaseLoader>();
            var toLoad = await cases.ToLoad(run.Import.CaseTypes, run.ExtractRunId, stoppingToken);
            foreach (var stagedCase in toLoad)
            {
                if (!await runStore.RenewLease(run.RunId, progress: null, stoppingToken))
                    throw new StagingRunLostException(run.RunId);
                var load = await loader.Load(run.Import, stagedCase, stoppingToken);
                await cases.RecordOutcome(stagedCase.Id, load.Outcome, stoppingToken);
                counts = Add(counts, load);
            }

            step = StagingRunStep.Check;
            var check = await scope
                .ServiceProvider.GetRequiredService<ILoadChecker>()
                .Check(run.Import, run.ExtractRunId, stoppingToken);
            var staged = await CountByCaseType(cases, run, stoppingToken);
            if (!await runStore.SaveLoadCheck(run.RunId, check, stoppingToken))
                throw new StagingRunLostException(run.RunId);
            LogDifferences(run, check);

            if (await Record(runStore, run, StagingRunStatus.Succeeded, counts, error: null))
            {
                LogFinished(run, counts, duration.ElapsedMilliseconds);
                RecordMetrics(scope, run.Import, staged);
            }
        }
        catch (StagingRunLostException exception)
        {
            logger.LogWarning(
                exception,
                "{Import} load run {RunId} stopped after {DurationMs} ms: its lease lapsed and another run has taken over",
                run.Import.Name,
                run.RunId,
                duration.ElapsedMilliseconds
            );
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(
                exception,
                "{Import} load run {RunId} stopped after {DurationMs} ms because the service is stopping",
                run.Import.Name,
                run.RunId,
                duration.ElapsedMilliseconds
            );
            await Record(runStore, run, StagingRunStatus.Interrupted, counts, error: null);
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "{Import} load run {RunId} failed at {Step} after {DurationMs} ms: {ErrorType}",
                run.Import.Name,
                run.RunId,
                step,
                duration.ElapsedMilliseconds,
                exception.GetType().Name
            );
            await Record(
                runStore,
                run,
                StagingRunStatus.Failed,
                counts,
                new StagingRunError { Type = exception.GetType().Name, Step = step }
            );
        }
    }

    private static async Task<Dictionary<string, StagedRunCounts>> CountByCaseType(
        IStagingCaseStore cases,
        LoadRun run,
        CancellationToken cancellationToken
    )
    {
        var staged = new Dictionary<string, StagedRunCounts>(StringComparer.Ordinal);
        foreach (var caseType in run.Import.CaseTypes)
            staged[caseType] = await cases.CountRun([caseType], run.ExtractRunId, cancellationToken);
        return staged;
    }

    private static void RecordMetrics(
        IServiceScope scope,
        ImportDefinition import,
        Dictionary<string, StagedRunCounts> staged
    )
    {
        var metrics = scope.ServiceProvider.GetRequiredService<IStagingMetrics>();
        foreach (var (caseType, counts) in staged)
            metrics.RecordStagedCases(caseType, import.StatesByCaseType[caseType], counts);
    }

    private static LoadCounts Add(LoadCounts counts, StagedCaseLoad load) =>
        counts with
        {
            Sent = counts.Sent + 1,
            Created = counts.Created + (load.Outcome.Status == StagedCaseStatus.Created ? 1 : 0),
            AlreadyExists = counts.AlreadyExists + (load.Outcome.Status == StagedCaseStatus.AlreadyExists ? 1 : 0),
            StateMismatch = counts.StateMismatch + (load.Outcome.Status == StagedCaseStatus.StateMismatch ? 1 : 0),
            Failed = counts.Failed + (load.Outcome.Status == StagedCaseStatus.Failed ? 1 : 0),
            NotesAdded = counts.NotesAdded + (load.NoteAddedNow ? 1 : 0),
        };

    /// <summary>Records the outcome. True if it was recorded; a failure to record is logged, not thrown.</summary>
    private async Task<bool> Record(
        IStagingRunStore runStore,
        LoadRun run,
        StagingRunStatus status,
        LoadCounts counts,
        StagingRunError? error
    )
    {
        try
        {
            using var timeout = new CancellationTokenSource(s_recordTimeout);
            var recorded = await runStore.FinishLoad(run.RunId, status, counts, error, timeout.Token);
            if (!recorded)
                logger.LogWarning(
                    "{Import} load run {RunId} ended {Status}, but it is no longer running: its lease lapsed and another run has taken over",
                    run.Import.Name,
                    run.RunId,
                    status
                );

            return recorded;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "{Import} load run {RunId} ended {Status}, but recording it failed: {ErrorType}",
                run.Import.Name,
                run.RunId,
                status,
                exception.GetType().Name
            );
            return false;
        }
    }

    // A difference is a finding, not a failure: the run has succeeded and the check is on its record.
    private void LogDifferences(LoadRun run, LoadCheck check)
    {
        if (!check.AllMatch && logger.IsEnabled(LogLevel.Warning))
            logger.LogWarning(
                "{Import} load run {RunId} check found differences: {NotLoaded} not loaded, {StateMismatches} in another state, {LoadedThenInvalid} invalid with a case",
                run.Import.Name,
                run.RunId,
                check.NotLoaded.Values.Sum(ids => ids.Count),
                check.StateMismatches.Count,
                check.LoadedThenInvalid.Values.Sum(ids => ids.Count)
            );
    }

    private void LogFinished(LoadRun run, LoadCounts counts, long durationMs)
    {
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation(
                "{Import} load run {RunId} started by {StartedBy} finished: extract run {ExtractRunId}, sent {Sent}; {Created} created, {AlreadyExists} already existed, {StateMismatch} in another state, {Failed} failed; {NotesAdded} notes added; {DurationMs} ms",
                run.Import.Name,
                run.RunId,
                run.StartedBy,
                counts.ExtractRunId,
                counts.Sent,
                counts.Created,
                counts.AlreadyExists,
                counts.StateMismatch,
                counts.Failed,
                counts.NotesAdded,
                durationMs
            );
    }
}
