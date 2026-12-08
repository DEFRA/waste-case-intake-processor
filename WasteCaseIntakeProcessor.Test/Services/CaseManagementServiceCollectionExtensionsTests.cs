using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Test.Intake;

namespace WasteCaseIntakeProcessor.Test.Services;

public class CaseManagementServiceCollectionExtensionsTests
{
    [Fact]
    public void AddCaseManagementClient_when_configured_registers_typed_client()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["CaseManagement:BaseUrl"] = "https://case-management/",
                    ["CaseManagement:ClientId"] = CaseManagementOptions.DefaultClientId,
                }
            )
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddCaseManagementClient(configuration);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<CaseManagementOptions>>().Value;
        var client = provider.GetRequiredService<ICaseManagementClient>();

        Assert.Equal("https://case-management/", options.BaseUrl);
        Assert.Equal(CaseManagementOptions.DefaultClientId, options.ClientId);
        Assert.IsType<CaseManagementClient>(client);
    }

    [Fact]
    public void AddCaseManagementClient_when_base_url_is_placeholder_registers_without_uri_error()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["CaseManagement:BaseUrl"] = "set-automatically-when-deployed",
                    ["CaseManagement:ClientId"] = CaseManagementOptions.DefaultClientId,
                }
            )
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddCaseManagementClient(configuration);

        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<ICaseManagementClient>();

        Assert.IsType<CaseManagementClient>(client);
    }

    [Fact]
    public async Task AddCaseManagementClient_logs_the_request_without_the_body_or_the_auth_key()
    {
        var authKey = Guid.NewGuid().ToString("N");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["CaseManagement:BaseUrl"] = "https://case-management.test/",
                    ["CaseManagement:ClientId"] = CaseManagementOptions.DefaultClientId,
                    ["CaseManagement:AuthKey"] = authKey,
                }
            )
            .Build();
        using var logs = new ListLoggerProvider();
        var handler = new StubHttpMessageHandler().RespondWith(
            HttpStatusCode.Created,
            """{ "id": "case-1", "stateId": "SUBMITTED", "nation": "ENGLAND" }"""
        );
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddCaseManagementClient(configuration);
        services
            .AddHttpClient<ICaseManagementClient, CaseManagementClient>()
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        using var provider = services.BuildServiceProvider();
        using var payload = JsonDocument.Parse("""{ "status": "{{state.callbackStatus}}" }""");

        await provider
            .GetRequiredService<ICaseManagementClient>()
            .CreateCaseAsync(
                new CaseIntakeRequest(
                    "CSoC",
                    "source-1",
                    new CompletionEventIntakeRequest("csoc.case.concluded", payload.RootElement.Clone()),
                    "ENGLAND",
                    Guid.NewGuid().ToString("D"),
                    "DIRECT_PRODUCER",
                    new Dictionary<string, CaseDisplayFieldWire>()
                ),
                TestContext.Current.CancellationToken
            );

        var messages = string.Join(Environment.NewLine, logs.Messages);
        Assert.Contains(
            "Sending HTTP request POST https://case-management.test/cases",
            messages,
            StringComparison.Ordinal
        );
        Assert.Contains("201", messages, StringComparison.Ordinal);
        Assert.DoesNotContain("source-1", messages, StringComparison.Ordinal);
        Assert.DoesNotContain(authKey, messages, StringComparison.Ordinal);
    }
}
