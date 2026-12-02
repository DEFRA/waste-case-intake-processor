using WasteCaseIntakeProcessor.Authentication;
using WasteCaseIntakeProcessor.Startup;

namespace WasteCaseIntakeProcessor.Endpoints;

public static class AdminEndpoints
{
    /// <summary>
    /// Maps the <c>/admin</c> group: any admin client may reach it, each endpoint adds the role it needs, and every
    /// call is refused with <c>503</c> until start-up is complete, as in waste-obligations-notifications.
    /// </summary>
    public static RouteGroupBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin").RequireAuthorization(PolicyNames.Admin);
        admin.AddEndpointFilter(
            async (context, next) =>
                context.HttpContext.RequestServices.GetRequiredService<ApplicationStartup>().IsStarted
                    ? await next(context)
                    : Results.Problem(
                        statusCode: StatusCodes.Status503ServiceUnavailable,
                        detail: "Application startup is incomplete."
                    )
        );

        return admin;
    }
}
