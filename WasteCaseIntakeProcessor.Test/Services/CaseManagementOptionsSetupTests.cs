using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Services.CaseManagement;

namespace WasteCaseIntakeProcessor.Test.Services;

public class CaseManagementOptionsSetupTests
{
    [Fact]
    public void PostConfigure_when_auth_key_missing_uses_AUTH_SHARED_SECRET_CASE_INTAKE()
    {
        var options = Resolve(
            new Dictionary<string, string?>
            {
                ["CaseManagement:ClientId"] = CaseManagementOptions.DefaultClientId,
                ["CaseManagement:BaseUrl"] = "https://case-management/",
                ["AUTH_SHARED_SECRET:CASE_INTAKE"] = "from-cdp-secret",
            }
        );

        Assert.Equal("from-cdp-secret", options.AuthKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("set-automatically-when-deployed")]
    public void PostConfigure_when_auth_key_blank_or_placeholder_uses_fallback(string boundAuthKey)
    {
        // Regression: the fallback must survive Bind, which would otherwise overwrite it with a blank/placeholder value.
        var options = Resolve(
            new Dictionary<string, string?>
            {
                ["CaseManagement:ClientId"] = CaseManagementOptions.DefaultClientId,
                ["CaseManagement:BaseUrl"] = "https://case-management/",
                ["CaseManagement:AuthKey"] = boundAuthKey,
                ["AUTH_SHARED_SECRET:CASE_INTAKE"] = "from-cdp-secret",
            }
        );

        Assert.Equal("from-cdp-secret", options.AuthKey);
    }

    [Fact]
    public void PostConfigure_when_auth_key_set_keeps_bound_value()
    {
        var options = Resolve(
            new Dictionary<string, string?>
            {
                ["CaseManagement:ClientId"] = CaseManagementOptions.DefaultClientId,
                ["CaseManagement:BaseUrl"] = "https://case-management/",
                ["CaseManagement:AuthKey"] = "explicit-key",
                ["AUTH_SHARED_SECRET:CASE_INTAKE"] = "from-cdp-secret",
            }
        );

        Assert.Equal("explicit-key", options.AuthKey);
    }

    private static CaseManagementOptions Resolve(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddOptions<CaseManagementOptions>().Bind(configuration.GetSection(CaseManagementOptions.SectionName));
        services.AddSingleton<IPostConfigureOptions<CaseManagementOptions>, CaseManagementOptionsSetup>();

        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<CaseManagementOptions>>().Value;
    }
}
