using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Services.CaseManagement;

namespace WasteCaseIntakeProcessor.Test.Services;

public class CaseManagementOptionsSetupTests
{
    [Fact]
    public void Configure_when_auth_key_missing_uses_AUTH_SHARED_SECRET_CASE_INTAKE()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["CaseManagement:ClientId"] = CaseManagementOptions.DefaultClientId,
                    ["CaseManagement:BaseUrl"] = "http://case-management/",
                    ["AUTH_SHARED_SECRET:CASE_INTAKE"] = "from-cdp-secret",
                }
            )
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IConfigureOptions<CaseManagementOptions>, CaseManagementOptionsSetup>();
        services
            .AddOptions<CaseManagementOptions>()
            .Bind(configuration.GetSection(CaseManagementOptions.SectionName));

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<CaseManagementOptions>>().Value;

        Assert.Equal("from-cdp-secret", options.AuthKey);
    }
}