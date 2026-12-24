using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace WasteCaseIntakeProcessor.IntegrationTests;

/// <summary>The service under test, shared so that a stopped host can't take the next test's message.</summary>
public sealed class IntakeHost : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting(WebHostDefaults.EnvironmentKey, "Development");
        builder.UseSetting("WasteObligations:ClientId", "wiremock-reader");
        builder.UseSetting("WasteObligations:ClientSecret", "integration-test");
        builder.UseSetting("CaseManagement:AuthKey", "local-case-management-intake-key");
        builder.UseSetting("Mongo:DatabaseUri", "mongodb://127.0.0.1:27017");
    }
}
