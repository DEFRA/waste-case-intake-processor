using System.Diagnostics.Metrics;
using WasteCaseIntakeProcessor.Utils.Metrics;

namespace WasteCaseIntakeProcessor.Staging;

public interface IStagingMetrics
{
    /// <summary>
    /// Records the cases a complete extract staged: pending cases per state they start in, 0 for a known state with none,
    /// and invalid cases (state <c>none</c>). A gauge: the latest value counts, not a sum over runs.
    /// </summary>
    void RecordStagedCases(string caseType, IReadOnlyCollection<string> states, StagedRunCounts counts);
}

public sealed class StagingMetrics : IStagingMetrics
{
    private const string NoState = "none";

    private readonly Gauge<int> _stagingCases;

    public StagingMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(Metrics.MeterName);
        _stagingCases = meter.CreateGauge<int>(
            Metrics.Names.StagingCases,
            description: "The cases the latest complete extract staged"
        );
    }

    public void RecordStagedCases(string caseType, IReadOnlyCollection<string> states, StagedRunCounts counts)
    {
        foreach (var state in states.Union(counts.State.Keys, StringComparer.Ordinal))
            Record(caseType, state, nameof(StagedCaseStatus.Pending), counts.State.GetValueOrDefault(state));

        Record(
            caseType,
            NoState,
            nameof(StagedCaseStatus.Invalid),
            counts.Status.GetValueOrDefault(nameof(StagedCaseStatus.Invalid))
        );
    }

    private void Record(string caseType, string state, string result, int count) =>
        _stagingCases.Record(
            count,
            new KeyValuePair<string, object?>(Metrics.Tags.CaseType, caseType),
            new KeyValuePair<string, object?>(Metrics.Tags.State, state),
            new KeyValuePair<string, object?>(Metrics.Tags.Result, result)
        );
}
