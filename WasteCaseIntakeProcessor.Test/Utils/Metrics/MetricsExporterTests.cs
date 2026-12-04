using WasteCaseIntakeProcessor.Utils.Metrics;
using MetricNames = WasteCaseIntakeProcessor.Utils.Metrics.Metrics;

namespace WasteCaseIntakeProcessor.Test.Utils.Metrics;

public class MetricsExporterTests
{
    [Theory]
    [InlineData("Defra.WasteCaseIntakeProcessor", "StagingCases", true)]
    [InlineData("Defra.WasteCaseIntakeProcessor", "SomethingElse", false)]
    [InlineData("WasteCaseIntakeProcessor", "StagingCases", false)]
    [InlineData("unrelated-meter", "StagingCases", false)]
    public void IsExported_only_for_the_services_meter_and_listed_metrics(string meter, string name, bool exported)
    {
        Assert.Equal(exported, MetricsExporter.IsExported(meter, name));
    }

    [Fact]
    public void Dimensions_keep_only_listed_tags_with_safe_values_and_add_the_service()
    {
        KeyValuePair<string, object?>[] tags =
        [
            new("CaseType", "CSoC"),
            new("State", "ACCEPTED"),
            new("Result", "Pending"),
            new("Email", "someone@example.invalid"),
        ];

        Assert.Equal(
            [("Service", MetricNames.ServiceName), ("CaseType", "CSoC"), ("State", "ACCEPTED"), ("Result", "Pending")],
            MetricsExporter.Dimensions(tags)
        );
    }

    [Theory]
    [InlineData("someone@example.invalid")]
    [InlineData("Acme Packaging Ltd")]
    [InlineData("")]
    [InlineData(null)]
    public void Dimensions_drop_a_listed_tag_whose_value_isnt_a_plain_code(string? value)
    {
        KeyValuePair<string, object?>[] tags = [new("CaseType", "CSoC"), new("State", value)];

        Assert.Equal([("Service", MetricNames.ServiceName), ("CaseType", "CSoC")], MetricsExporter.Dimensions(tags));
    }
}
