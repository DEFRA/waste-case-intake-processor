using System.Security.Claims;
using MongoDB.Driver;
using WasteCaseIntakeProcessor.Authentication;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Load;

/// <summary>Starts an import's load run, which runs in the background under the import's lock.</summary>
public static class LoadEndpoint
{
    /// <summary>
    /// Starts a load of the import's latest extract, if it can load from it, and returns <c>202</c> with the run id;
    /// <c>409</c> with the reason if it can't or a run is in progress; <c>503</c> if Case Management isn't configured or
    /// the staging database can't be reached.
    /// </summary>
    public static async Task<IResult> Start(
        HttpContext context,
        ImportDefinition import,
        LoadRuns runs,
        CaseManagementOptions caseManagement
    )
    {
        if (!caseManagement.HasCreateAccess)
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                detail: "Case Management is not configured."
            );

        var startedBy = context.User.FindFirstValue(Claims.ClientId) ?? "unknown";
        StagingRun? extract;
        StagingRun? run;
        try
        {
            // Not cancelled with the request: a caller that disconnects mid-insert would leave a running record that
            // no background service picks up, holding the lock until its lease lapses.
            var store = context.RequestServices.GetRequiredService<IStagingRunStore>();
            extract = await store.LatestExtract(import.LockCaseType, CancellationToken.None);
            if (Refusal(extract) is { } refusal)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: refusal);

            // An extract started after the check above holds the lock until it ends, so this start fails.
            run = await store.TryStart(import.LockCaseType, StagingRunKind.Load, startedBy, CancellationToken.None);
        }
        catch (Exception exception) when (exception is MongoException or TimeoutException)
        {
            context
                .RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(LoadEndpoint))
                .LogError(exception, "The staging database is unavailable: {ErrorType}", exception.GetType().Name);
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                detail: "The staging database is unavailable."
            );
        }

        if (run is null)
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: "A run is already in progress.");

        runs.Enqueue(new LoadRun(import, run.Id, extract!.Id, startedBy));

        // Relative, as for extract runs, so it keeps any gateway path prefix in front of /admin.
        return Results.Accepted($"runs/{run.Id}", new { runId = run.Id });
    }

    /// <summary>Why a load can't start from this extract run, or null if it can.</summary>
    public static string? Refusal(StagingRun? extract) =>
        extract switch
        {
            null => "No extract has run. Run the extract first.",
            { Status: StagingRunStatus.Running } => $"Extract run {extract.Id} is still running.",
            { Status: not StagingRunStatus.Succeeded } =>
                $"The latest extract run {extract.Id} ended {extract.Status}. Load needs a succeeded extract; run the extract again.",
            { Check.AllMatch: true } => null,
            _ =>
                $"The latest extract run {extract.Id}'s check found differences. Load needs allMatch: true; explain the differences and run the extract again.",
        };
}
