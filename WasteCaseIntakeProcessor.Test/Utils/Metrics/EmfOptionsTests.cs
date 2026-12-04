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
}
