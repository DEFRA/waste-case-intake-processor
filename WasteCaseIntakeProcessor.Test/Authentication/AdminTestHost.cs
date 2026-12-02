using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WasteCaseIntakeProcessor.Authentication;
using WasteCaseIntakeProcessor.Endpoints;
using WasteCaseIntakeProcessor.Startup;

namespace WasteCaseIntakeProcessor.Test.Authentication;

/// <summary>
/// A small host with CIP's real admin access registration and <c>/admin</c> group, plus two probe endpoints, one per
/// role, so access can be tested before the group has real endpoints.
/// </summary>
internal static class AdminTestHost
{
    public const string ReadProbe = "/admin/probe/read";
    public const string RunProbe = "/admin/probe/run";

    public static async Task<WebApplication> Start(Dictionary<string, string?> settings, bool started = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddProblemDetails();
        builder.Services.AddAdminAccess(builder.Configuration);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();

        var admin = app.MapAdminEndpoints();
        admin.MapGet("/probe/read", () => "read").RequireAuthorization(PolicyNames.Read);
        admin.MapPost("/probe/run", () => "run").RequireAuthorization(PolicyNames.Run);

        if (started)
            app.Services.GetRequiredService<ApplicationStartup>().MarkStarted();

        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    public static Dictionary<string, string?> Client(string clientId, string secret, params string[] scopes)
    {
        var settings = new Dictionary<string, string?>
        {
            [$"Acl:Clients:{clientId}:Type"] = "ApiKey",
            [$"Acl:Clients:{clientId}:Secret"] = secret,
        };
        for (var i = 0; i < scopes.Length; i++)
            settings[$"Acl:Clients:{clientId}:Scopes:{i}"] = scopes[i];

        return settings;
    }

    public static AuthenticationHeaderValue Basic(string clientId, string secret) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));

    public static string NewSecret() => Guid.NewGuid().ToString("N");
}
