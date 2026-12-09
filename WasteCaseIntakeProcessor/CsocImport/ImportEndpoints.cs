using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using WasteCaseIntakeProcessor.Authentication;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Load;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.CsocImport;

public static class ImportEndpoints
{
    /// <summary>Maps the import's routes inside the <c>/admin</c> group. The import is CSoC's today.</summary>
    public static void MapImportEndpoints(this IEndpointRouteBuilder admin)
    {
        var import = admin.MapGroup("/import");

        import.MapPost("/extract", StartExtract).RequireAuthorization(PolicyNames.Run);
        import.MapPost("/load", StartLoad).RequireAuthorization(PolicyNames.Run);
        import.MapGet("/runs/{runId}", GetRun).RequireAuthorization(PolicyNames.Read);
        import.MapDelete("/staging", DeleteStaging).RequireAuthorization(PolicyNames.Run);
    }

    private static async Task<IResult> StartExtract(
        HttpContext context,
        [FromServices] ExtractRuns runs,
        [FromServices] IOptions<WasteObligationsOptions> wasteObligations
    )
    {
        if (!wasteObligations.Value.HasReadAccess)
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                detail: "Waste Obligations is not configured."
            );

        var startedBy = context.User.FindFirstValue(Claims.ClientId) ?? "unknown";
        StagingRun? run;
        try
        {
            // Resolved here, not as a parameter: creating the store reaches Mongo, which may be unreachable. Not
            // cancelled with the request: a caller that disconnects mid-insert would leave a running record that no
            // background service picks up, holding the lock until its lease lapses.
            run = await context
                .RequestServices.GetRequiredService<IStagingRunStore>()
                .TryStart(CsocCaseIntakeMapper.CaseType, StagingRunKind.Extract, startedBy, CancellationToken.None);
        }
        catch (Exception exception) when (IsMongoUnavailable(exception))
        {
            return StagingUnavailable(context, exception);
        }

        if (run is null)
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: "An extract run is already in progress."
            );

        runs.Enqueue(new ExtractRun(run.Id, startedBy));

        // A relative reference (no leading '/'): it resolves against the request URL, so it keeps any gateway path
        // prefix in front of /admin. CIP can't build an absolute URL, as it only knows its own internal address.
        return Results.Accepted($"runs/{run.Id}", new { runId = run.Id });
    }

    // The load itself is the import's; this maps it for CSoC.
    private static Task<IResult> StartLoad(
        HttpContext context,
        [FromServices] LoadRuns runs,
        [FromServices] IOptions<CaseManagementOptions> caseManagement
    ) => LoadEndpoint.Start(context, CsocImportDefinition.Value, runs, caseManagement.Value);

    private static async Task<IResult> GetRun(string runId, HttpContext context, CancellationToken cancellationToken)
    {
        StagingRun? run;
        try
        {
            run = await context.RequestServices.GetRequiredService<IStagingRunStore>().Get(runId, cancellationToken);
        }
        catch (Exception exception) when (IsMongoUnavailable(exception))
        {
            return StagingUnavailable(context, exception);
        }

        return run is null
            ? Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: "No run with that id.")
            : Results.Ok(RunResponse.From(run));
    }

    // Deletes the CSoC import's staged cases of both case types (personal data) once the import is signed off.
    // Under the import's lock, as a run of its own, so it can't race an extract and leaves a record of what was
    // deleted. Run records are kept.
    private static async Task<IResult> DeleteStaging(HttpContext context, [FromServices] ILoggerFactory loggers)
    {
        var startedBy = context.User.FindFirstValue(Claims.ClientId) ?? "unknown";
        var logger = loggers.CreateLogger(typeof(ImportEndpoints));
        IStagingRunStore runs;
        StagingRun? run;
        try
        {
            // Not cancelled with the request, as in StartExtract: a run left running holds the lock until its lease lapses.
            runs = context.RequestServices.GetRequiredService<IStagingRunStore>();
            run = await runs.TryStart(
                CsocCaseIntakeMapper.CaseType,
                StagingRunKind.Delete,
                startedBy,
                CancellationToken.None
            );
        }
        catch (Exception exception) when (IsMongoUnavailable(exception))
        {
            return StagingUnavailable(context, exception);
        }

        if (run is null)
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: "A run is already in progress.");

        int deleted;
        try
        {
            deleted = await context
                .RequestServices.GetRequiredService<IStagingCaseStore>()
                .DeleteCaseTypes(CsocCaseIntakeMapper.ImportCaseTypes, CancellationToken.None);
        }
        catch (Exception exception)
        {
            await FinishFailed(runs, run.Id, exception, logger);
            if (IsMongoUnavailable(exception))
                return StagingUnavailable(context, exception);
            throw;
        }

        if (
            !await runs.FinishDelete(
                run.Id,
                StagingRunStatus.Succeeded,
                new DeleteCounts { Cases = deleted },
                error: null,
                CancellationToken.None
            ) && logger.IsEnabled(LogLevel.Warning)
        )
            logger.LogWarning("CSoC staging delete run {RunId} was no longer running when it finished", run.Id);

        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation(
                "CSoC staging delete run {RunId} by {StartedBy} deleted {Cases} staged cases",
                run.Id,
                startedBy,
                deleted
            );

        return Results.Ok(new { runId = run.Id, cases = deleted });
    }

    // Best effort: if Mongo is gone, the run stays running until its lease lapses and the next start interrupts it.
    private static async Task FinishFailed(IStagingRunStore runs, string runId, Exception exception, ILogger logger)
    {
        try
        {
            await runs.FinishDelete(
                runId,
                StagingRunStatus.Failed,
                delete: null,
                new StagingRunError { Type = exception.GetType().Name },
                CancellationToken.None
            );
        }
        catch (Exception finishException) when (IsMongoUnavailable(finishException))
        {
            logger.LogWarning(
                finishException,
                "CSoC staging delete run {RunId} could not be recorded as failed: {ErrorType}",
                runId,
                finishException.GetType().Name
            );
        }
    }

    // Server selection gives up with a TimeoutException; the driver's own errors are MongoExceptions.
    private static bool IsMongoUnavailable(Exception exception) => exception is MongoException or TimeoutException;

    private static IResult StagingUnavailable(HttpContext context, Exception exception)
    {
        context
            .RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(ImportEndpoints))
            .LogError(exception, "The staging database is unavailable: {ErrorType}", exception.GetType().Name);

        return Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            detail: "The staging database is unavailable."
        );
    }

    /// <summary>A run as the read endpoint returns it. No personal data.</summary>
    private sealed record RunResponse(
        string RunId,
        string CaseType,
        string Kind,
        string Status,
        string StartedBy,
        DateTime StartedAt,
        DateTime? FinishedAt,
        ExtractCounts? Extract,
        DeleteCounts? Delete,
        LoadCounts? Load,
        StagingCheck? Check,
        LoadCheck? LoadCheck,
        StagingRunError? Error
    )
    {
        public static RunResponse From(StagingRun run) =>
            new(
                run.Id,
                run.CaseType,
                run.Kind,
                run.Status.ToString(),
                run.StartedBy,
                run.StartedAt,
                run.FinishedAt,
                run.Extract,
                run.Delete,
                run.Load,
                run.Check,
                run.LoadCheck,
                run.Error
            );
    }
}
