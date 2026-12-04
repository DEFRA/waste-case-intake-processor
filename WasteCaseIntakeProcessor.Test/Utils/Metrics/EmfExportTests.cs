using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WasteCaseIntakeProcessor.Test.CsocImport;
using WasteCaseIntakeProcessor.Utils.Metrics;

namespace WasteCaseIntakeProcessor.Test.Utils.Metrics;

public class EmfExportTests
{
    private readonly LogCapture<EmfExportTests> _log = new();
    private readonly List<string> _started = [];

    [Fact]
    public void Start_when_switched_off_starts_nothing_and_logs_nothing()
    {
        Assert.False(Start(new EmfOptions { Enabled = false, Namespace = "waste-case-intake-processor" }));

        Assert.Empty(_started);
        Assert.Empty(_log.Entries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("set-automatically-when-deployed")]
    [InlineData("private namespace@example.invalid")]
    public void Start_when_switched_on_without_a_valid_namespace_logs_an_error_without_the_value_and_starts_nothing(
        string? value
    )
    {
        Assert.False(
            Start(
                new EmfOptions
                {
                    Enabled = true,
                    Namespace = value,
                    Environment = "Agent",
                }
            )
        );

        Assert.Empty(_started);
        var error = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Contains("AWS_EMF_NAMESPACE", error.Message, StringComparison.Ordinal);
        if (value is not null)
            Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_when_switched_on_with_a_valid_namespace_starts_the_exporter_with_it()
    {
        Assert.True(Start(new EmfOptions { Enabled = true, Namespace = "waste-case-intake-processor" }));

        Assert.Equal(["waste-case-intake-processor"], _started);
        Assert.Empty(_log.Entries);
    }

    private bool Start(EmfOptions options) =>
        EmfExport.Start(options, _log, NullLoggerFactory.Instance, (_, awsNamespace) => _started.Add(awsNamespace));
}
