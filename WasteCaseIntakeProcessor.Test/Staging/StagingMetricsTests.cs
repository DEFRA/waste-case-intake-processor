using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using WasteCaseIntakeProcessor.Staging;
using MetricNames = WasteCaseIntakeProcessor.Utils.Metrics.Metrics;

namespace WasteCaseIntakeProcessor.Test.Staging;

public class StagingMetricsTests
{
    [Fact]
    public void RecordStagedCases_records_cases_per_state_by_status_and_invalid_cases_with_only_bounded_tags()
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
                Status = new Dictionary<string, int>
                {
                    ["Pending"] = 6,
                    ["Created"] = 3,
                    ["AlreadyExists"] = 1,
                    ["StateMismatch"] = 1,
                    ["Failed"] = 1,
                    ["Invalid"] = 1,
                },
                State = new Dictionary<string, int>
                {
                    ["SUBMITTED"] = 6,
                    ["ACCEPTED"] = 4,
                    ["CANCELLED"] = 2,
                },
                StatusByState = new Dictionary<string, IReadOnlyDictionary<string, int>>
                {
                    ["SUBMITTED"] = new Dictionary<string, int> { ["Pending"] = 6 },
                    ["ACCEPTED"] = new Dictionary<string, int> { ["Created"] = 3, ["Failed"] = 1 },
                    ["CANCELLED"] = new Dictionary<string, int> { ["AlreadyExists"] = 1, ["StateMismatch"] = 1 },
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
                ("ACCEPTED", "AlreadyExists", 0),
                ("ACCEPTED", "Created", 3),
                ("ACCEPTED", "Failed", 1),
                ("ACCEPTED", "Pending", 0),
                ("ACCEPTED", "StateMismatch", 0),
                ("CANCELLED", "AlreadyExists", 1),
                ("CANCELLED", "Created", 0),
                ("CANCELLED", "Failed", 0),
                ("CANCELLED", "Pending", 0),
                ("CANCELLED", "StateMismatch", 1),
                ("SUBMITTED", "AlreadyExists", 0),
                ("SUBMITTED", "Created", 0),
                ("SUBMITTED", "Failed", 0),
                ("SUBMITTED", "Pending", 6),
                ("SUBMITTED", "StateMismatch", 0),
                ("none", "Invalid", 1),
            ],
            measurements
                .Select(m => ((string)m.Tags["State"]!, (string)m.Tags["Result"]!, m.Value))
                .OrderBy(m => m.Item1, StringComparer.Ordinal)
                .ThenBy(m => m.Item2, StringComparer.Ordinal)
        );
        Assert.All(measurements, measurement => Assert.Equal("CSoC", measurement.Tags["CaseType"]));
    }

    [Fact]
    public void RecordStagedCases_records_zero_for_each_status_of_a_known_state_and_for_invalid_when_the_run_has_none()
    {
        using var provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var metrics = new StagingMetrics(provider.GetRequiredService<IMeterFactory>());
        var invalid = new List<int>();
        var valid = new List<(string, string, int)>();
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
                    valid.Add(
                        (
                            (string)all.Single(tag => tag.Key == "State").Value!,
                            (string)all.Single(tag => tag.Key == "Result").Value!,
                            value
                        )
                    );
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
                StatusByState = new Dictionary<string, IReadOnlyDictionary<string, int>>
                {
                    ["SUBMITTED"] = new Dictionary<string, int> { ["Pending"] = 1 },
                },
            }
        );

        Assert.Equal([0], invalid);
        Assert.Equal(15, valid.Count);
        Assert.Equal([("SUBMITTED", "Pending", 1)], valid.Where(v => v.Item3 != 0));
        Assert.Equal(
            ["AlreadyExists", "Created", "Failed", "Pending", "StateMismatch"],
            valid.Select(v => v.Item2).Distinct().Order(StringComparer.Ordinal)
        );
    }
}
