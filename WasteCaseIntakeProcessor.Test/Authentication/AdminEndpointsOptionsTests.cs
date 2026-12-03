using Microsoft.Extensions.Configuration;
using WasteCaseIntakeProcessor.Endpoints;

namespace WasteCaseIntakeProcessor.Test.Authentication;

public class AdminEndpointsOptionsTests
{
    [Fact]
    public void IsEnabled_when_not_set_is_false() =>
        Assert.False(AdminEndpointsOptions.IsEnabled(new ConfigurationBuilder().Build()));

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void IsEnabled_follows_the_setting(string value, bool expected) =>
        Assert.Equal(
            expected,
            AdminEndpointsOptions.IsEnabled(
                new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["AdminEndpoints:Enabled"] = value })
                    .Build()
            )
        );

    [Fact]
    public void Shipped_settings_switch_the_admin_endpoints_off_except_in_development()
    {
        Assert.False(AdminEndpointsOptions.IsEnabled(Settings("appsettings.json")));
        Assert.True(AdminEndpointsOptions.IsEnabled(Settings("appsettings.json", "appsettings.Development.json")));
    }

    private static IConfiguration Settings(params string[] files)
    {
        var builder = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory);
        foreach (var file in files)
            builder.AddJsonFile(file, optional: false);
        return builder.Build();
    }
}
