using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WasteCaseIntakeProcessor.Utils.Metrics;
using MetricNames = WasteCaseIntakeProcessor.Utils.Metrics.Metrics;

namespace WasteCaseIntakeProcessor.Test.Utils.Metrics;

/// <summary>
/// Runs on its own: it switches the SDK to the Local environment and captures standard output, both process-wide.
/// </summary>
[CollectionDefinition(nameof(EmfExportCollection), DisableParallelization = true)]
public sealed class EmfExportCollection;

[Collection(nameof(EmfExportCollection))]
public class MetricsExporterExportTests
{
    private const string EnvironmentVariable = "AWS_EMF_ENVIRONMENT";

    [Fact]
    public void Init_writes_one_document_per_measurement_of_a_listed_metric_with_only_safe_dimensions()
    {
        var output = Capture(() =>
        {
            using var meter = new Meter(MetricNames.MeterName);
            meter
                .CreateGauge<int>(MetricNames.Names.StagingCases)
                .Record(
                    6,
                    new KeyValuePair<string, object?>("CaseType", "CSoC"),
                    new KeyValuePair<string, object?>("State", "SUBMITTED"),
                    new KeyValuePair<string, object?>("Result", "Pending"),
                    new KeyValuePair<string, object?>("Email", "someone@example.invalid")
                );
            meter.CreateCounter<int>("SomethingElse").Add(1);
            using var unrelated = new Meter("unrelated-meter");
            unrelated.CreateGauge<int>(MetricNames.Names.StagingCases).Record(1);
        });

        var document = Assert.Single(Documents(output));
        var directive = document.GetProperty("_aws").GetProperty("CloudWatchMetrics")[0];
        Assert.Equal("cip-export-test", directive.GetProperty("Namespace").GetString());
        Assert.Equal("StagingCases", directive.GetProperty("Metrics")[0].GetProperty("Name").GetString());
        Assert.Equal("Count", directive.GetProperty("Metrics")[0].GetProperty("Unit").GetString());
        Assert.Equal(
            ["Service", "CaseType", "State", "Result"],
            directive.GetProperty("Dimensions")[0].EnumerateArray().Select(name => name.GetString())
        );
        Assert.Equal(6, document.GetProperty("StagingCases").GetDouble());
        Assert.Equal(MetricNames.ServiceName, document.GetProperty("Service").GetString());
        Assert.Equal("SUBMITTED", document.GetProperty("State").GetString());
        Assert.DoesNotContain("someone@example.invalid", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Init_stops_writing_once_its_listener_is_disposed()
    {
        var output = Capture(
            () =>
            {
                using var meter = new Meter(MetricNames.MeterName);
                meter.CreateGauge<int>(MetricNames.Names.StagingCases).Record(1);
            },
            disposeFirst: true
        );

        Assert.Empty(Documents(output));
    }

    // Starts the exporter in the SDK's Local environment (documents to standard output), runs the recording (after
    // stopping the exporter, with disposeFirst), and returns what was written; the output and the environment are
    // restored afterwards.
    private static string Capture(Action record, bool disposeFirst = false)
    {
        var previousEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        var previousOut = Console.Out;
        using var output = new StringWriter();
        Environment.SetEnvironmentVariable(EnvironmentVariable, "Local");
        Console.SetOut(output);
        try
        {
            var exporter = MetricsExporter.Init(NullLoggerFactory.Instance, "cip-export-test");
            if (disposeFirst)
                exporter.Dispose();
            try
            {
                record();
            }
            finally
            {
                exporter.Dispose();
            }
        }
        finally
        {
            Console.SetOut(previousOut);
            Environment.SetEnvironmentVariable(EnvironmentVariable, previousEnvironment);
        }

        return output.ToString();
    }

    private static List<JsonElement> Documents(string output) =>
        [
            .. output
                .Split('\n')
                .Where(line => line.TrimStart().StartsWith('{'))
                .Select(line => JsonDocument.Parse(line).RootElement.Clone()),
        ];
}
