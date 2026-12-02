using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Authentication;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.CsocImport;

public static class CsocImportEndpoints
{
    /// <summary>Maps the CSoC import's routes inside the <c>/admin</c> group.</summary>
    public static void MapCsocImportEndpoints(this IEndpointRouteBuilder admin)
    {
        var import = admin.MapGroup("/csoc-import");

        import.MapPost("/extract", StartExtract).RequireAuthorization(PolicyNames.Run);

        import
            .MapGet(
                "/runs/{runId}",
                (string runId) =>
                    Results.Problem(
                        statusCode: StatusCodes.Status501NotImplemented,
                        detail: "Reading a run is not implemented yet."
                    )
            )
            .RequireAuthorization(PolicyNames.Read);
    }

    private static IResult StartExtract(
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
        if (!runs.TryStart(startedBy, out var run))
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: "An extract run is already in progress on this instance."
            );

        // A relative reference (no leading '/'): it resolves against the request URL, so it keeps any gateway path
        // prefix in front of /admin. CIP can't build an absolute URL, as it only knows its own internal address.
        return Results.Accepted($"runs/{run.RunId}", new { runId = run.RunId });
    }
}
