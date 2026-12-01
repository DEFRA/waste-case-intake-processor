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
                    ["CaseManagement:BaseUrl"] = "http://case-management/",
                    ["CaseManagement:ClientId"] = "case-intake-processor-csoc",
                }
            )
            .Build();

        var services = new ServiceCollection();
        services.AddCaseManagementClient(configuration);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<CaseManagementOptions>>().Value;
        var client = provider.GetRequiredService<ICaseManagementClient>();

        Assert.Equal("http://case-management/", options.BaseUrl);
        Assert.Equal("case-intake-processor-csoc", options.ClientId);
        Assert.IsType<CaseManagementClient>(client);
    }
}
