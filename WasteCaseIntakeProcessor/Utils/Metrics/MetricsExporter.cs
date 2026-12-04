using System.Diagnostics.Metrics;
using System.Text.RegularExpressions;
using Amazon.CloudWatch.EMF.Logger;
using Amazon.CloudWatch.EMF.Model;
using Microsoft.Extensions.Logging.Abstractions;

namespace WasteCaseIntakeProcessor.Utils.Metrics;

/// <summary>
/// Writes each measurement of the service's listed metrics as one CloudWatch embedded metric format document. Only
/// listed dimensions with plain code values are kept, so no free text or personal data reaches CloudWatch. Best effort:
/// a failure is logged, and metrics pending at process exit may be lost.
/// </summary>
public static partial class MetricsExporter
{
    private static readonly string[] s_metrics = [Metrics.Names.StagingCases];
    private static readonly string[] s_dimensions = [Metrics.Tags.CaseType, Metrics.Tags.State, Metrics.Tags.Result];
    private static ILogger Logger { get; set; } = NullLogger.Instance;
    private static string s_namespace = string.Empty;

    /// <summary>Starts exporting; disposing the returned listener stops it.</summary>
    public static IDisposable Init(ILoggerFactory loggerFactory, string awsNamespace)
    {
        Logger = loggerFactory.CreateLogger(nameof(MetricsExporter));
        s_namespace = awsNamespace;
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (IsExported(instrument.Meter.Name, instrument.Name))
                    meterListener.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<int>(OnMeasurement);
        listener.SetMeasurementEventCallback<long>(OnMeasurement);
        listener.SetMeasurementEventCallback<double>(OnMeasurement);
        // A started listener stays registered with the runtime until it is disposed.
        listener.Start();

        return listener;
    }

    public static bool IsExported(string meterName, string instrumentName) =>
        meterName == Metrics.MeterName && s_metrics.Contains(instrumentName, StringComparer.Ordinal);

    /// <summary>The service, then the listed tags whose values are plain codes, in the order given.</summary>
    public static IReadOnlyList<(string Name, string Value)> Dimensions(
        ReadOnlySpan<KeyValuePair<string, object?>> tags
    )
    {
        var dimensions = new List<(string, string)> { (Metrics.Tags.Service, Metrics.ServiceName) };
        foreach (var tag in tags)
        {
            if (
                s_dimensions.Contains(tag.Key, StringComparer.Ordinal)
                && tag.Value?.ToString() is { } value
                && PlainCode().IsMatch(value)
            )
                dimensions.Add((tag.Key, value));
        }

        return dimensions;
    }

    private static void OnMeasurement<T>(
        Instrument instrument,
        T measurement,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state
    )
    {
        try
        {
            using var metricsLogger = new MetricsLogger(NullLoggerFactory.Instance);
            metricsLogger.SetNamespace(s_namespace);
            var dimensions = new DimensionSet();
            foreach (var (name, value) in Dimensions(tags))
                dimensions.AddDimension(name, value);
            metricsLogger.SetDimensions(dimensions);
            metricsLogger.PutMetric(instrument.Name, Convert.ToDouble(measurement), Unit.COUNT);
            // SDK 2.2.0 flushes on Dispose; an explicit Flush would write a second, empty document.
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Metrics export failed ({ErrorType})", exception.GetType().Name);
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex PlainCode();
}
