using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using WasteCaseIntakeProcessor.Staging;
using MetricNames = WasteCaseIntakeProcessor.Utils.Metrics.Metrics;

namespace WasteCaseIntakeProcessor.Test.Staging;

public class StagingMetricsTests
{
    [Fact]
    public void RecordStagedCases_records_pending_cases_per_state_and_invalid_cases_with_only_bounded_tags()
    {
        using var provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var metrics = new StagingMetrics(provider.GetRequiredService<IMeterFactory>());
        var measurements = new List<(string Instrument, int Value, Dictionary<string, object?> Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == MetricNames.MeterName)
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>(
            (instrument, value, tags, _) =>
                measurements.Add(
                    (instrument.Name, value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value))
                )
        );
        listener.Start();

        metrics.RecordStagedCases(
            "CSoC",
            ["SUBMITTED", "ACCEPTED", "CANCELLED"],
            new StagedRunCounts
            {
                Cases = 13,
                Status = new Dictionary<string, int> { ["Pending"] = 12, ["Invalid"] = 1 },
                State = new Dictionary<string, int>
                {
                    ["SUBMITTED"] = 6,
                    ["ACCEPTED"] = 4,
                    ["CANCELLED"] = 2,
                },
                InvalidReason = new Dictionary<string, int> { ["missing-created"] = 1 },
                Nation = new Dictionary<string, int> { ["ENGLAND"] = 12 },
            }
        );

        Assert.All(measurements, measurement => Assert.Equal("StagingCases", measurement.Instrument));
        Assert.All(
            measurements,
            measurement => Assert.Equal(["CaseType", "Result", "State"], measurement.Tags.Keys.Order())
        );
        Assert.Equal(
            [
                ("ACCEPTED", "Pending", 4),
                ("CANCELLED", "Pending", 2),
                ("SUBMITTED", "Pending", 6),
                ("none", "Invalid", 1),
            ],
            measurements
                .Select(m => ((string)m.Tags["State"]!, (string)m.Tags["Result"]!, m.Value))
                .OrderBy(m => m.Item1, StringComparer.Ordinal)
        );
        Assert.All(measurements, measurement => Assert.Equal("CSoC", measurement.Tags["CaseType"]));
    }

    [Fact]
    public void RecordStagedCases_records_zero_for_a_known_state_and_for_invalid_when_the_run_has_none()
    {
        using var provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var metrics = new StagingMetrics(provider.GetRequiredService<IMeterFactory>());
        var invalid = new List<int>();
        var pending = new List<(string, int)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == MetricNames.MeterName)
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>(
            (_, value, tags, _) =>
            {
                var all = tags.ToArray();
                if (all.Any(tag => tag is { Key: "Result", Value: "Invalid" }))
                    invalid.Add(value);
                else
                    pending.Add(((string)all.Single(tag => tag.Key == "State").Value!, value));
            }
        );
        listener.Start();

        metrics.RecordStagedCases(
            "CSoC",
            ["SUBMITTED", "ACCEPTED", "CANCELLED"],
            new StagedRunCounts
            {
                Cases = 1,
                Status = new Dictionary<string, int> { ["Pending"] = 1 },
                State = new Dictionary<string, int> { ["SUBMITTED"] = 1 },
                InvalidReason = new Dictionary<string, int>(),
                Nation = new Dictionary<string, int>(),
            }
        );

        Assert.Equal([0], invalid);
        Assert.Equal(
            [("ACCEPTED", 0), ("CANCELLED", 0), ("SUBMITTED", 1)],
            pending.OrderBy(p => p.Item1, StringComparer.Ordinal)
        );
    }
}
