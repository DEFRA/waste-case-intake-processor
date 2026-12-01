using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace WasteCaseIntakeProcessor.Test.Authentication;

public class AdminAccessApplicationTests
{
    [Fact]
    public async Task Application_when_acl_not_configured_starts_and_health_ignores_credentials()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory([]);
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.TryAddWithoutValidation("Authorization", "Basic not-base64!");

        var response = await http.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Application_when_acl_entry_malformed_still_starts()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory(
            new Dictionary<string, string?>
            {
                ["Acl:Clients:broken:Type"] = "Bogus",
                ["Acl:Clients:broken:Scopes"] = "admin:run",
                ["Acl:Clients:no-secret:Type"] = "ApiKey",
                ["Acl:Clients"] = "not-a-section",
            }
        );
        using var http = factory.CreateClient();
        // Well-formed credentials make the handler read the Acl, so a binding failure would show up as a 500.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Authorization = AdminTestHost.Basic("broken", AdminTestHost.NewSecret());

        var response = await http.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateFactory(Dictionary<string, string?> settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AWS:ServiceURL", "http://localhost:4566");
            builder.UseSetting("AWS:Region", "eu-west-2");
            builder.UseSetting("IntakeEventConsumer:ProcessingEnabled", "false");
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
        });
}
