using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Services.CaseManagement;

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
}
