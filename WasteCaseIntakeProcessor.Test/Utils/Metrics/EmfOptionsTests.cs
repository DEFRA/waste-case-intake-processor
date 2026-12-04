using Microsoft.Extensions.Configuration;
using WasteCaseIntakeProcessor.Utils.Metrics;

namespace WasteCaseIntakeProcessor.Test.Utils.Metrics;

public class EmfOptionsTests
{
    [Fact]
    public void Defaults_are_off()
    {
        Assert.False(new EmfOptions().Enabled);
    }

    [Theory]
    [InlineData("waste-case-intake-processor", true)]
    [InlineData("WasteCaseIntakeProcessor", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("set-automatically-when-deployed", false)]
    [InlineData("private namespace@example.invalid", false)]
    public void HasValidNamespace_only_for_a_real_cloudwatch_namespace(string? value, bool valid)
    {
        Assert.Equal(valid, new EmfOptions { Namespace = value }.HasValidNamespace);
    }

    [Fact]
    public void HasValidNamespace_refuses_a_namespace_longer_than_cloudwatch_allows()
    {
        Assert.False(new EmfOptions { Namespace = new string('a', 1025) }.HasValidNamespace);
    }

    [Fact]
    public void EffectiveNamespace_locally_without_a_namespace_is_the_meter_name()
    {
        var options = new EmfOptions { Environment = "Local" };

        Assert.Equal(WasteCaseIntakeProcessor.Utils.Metrics.Metrics.MeterName, options.EffectiveNamespace);
        Assert.True(options.HasValidNamespace);
        Assert.Null(new EmfOptions { Environment = "Agent" }.EffectiveNamespace);
    }

    [Fact]
    public void Shipped_settings_switch_metrics_on_when_deployed_and_off_in_development()
    {
        Assert.True(Bind("appsettings.json").Enabled);
        Assert.False(Bind("appsettings.json", "appsettings.Development.json").Enabled);
    }

    private static EmfOptions Bind(params string[] files)
    {
        var builder = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory);
        foreach (var file in files)
            builder.AddJsonFile(file, optional: false);
        return builder.Build().Get<EmfOptions>()!;
    }
}
