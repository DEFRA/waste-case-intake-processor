using System.Diagnostics.Metrics;
using WasteCaseIntakeProcessor.Utils.Metrics;

namespace WasteCaseIntakeProcessor.Staging;

public interface IStagingMetrics
{
    /// <summary>
    /// Records the cases a complete extract staged: the cases that aren't invalid per state they start in and status
    /// (pending, or a load's outcome), 0 for each status of a known state with none, and invalid cases (state
    /// <c>none</c>). A gauge: the latest value counts, not a sum over runs.
    /// </summary>
    void RecordStagedCases(string caseType, IReadOnlyCollection<string> states, StagedRunCounts counts);
}

public sealed class StagingMetrics : IStagingMetrics
{
    private const string NoState = "none";

    // Every status a case that isn't invalid can have, so each is recorded, 0 included, and no gauge keeps a stale value.
    private static readonly string[] s_validStatuses =
    [
        nameof(StagedCaseStatus.Pending),
        nameof(StagedCaseStatus.Created),
        nameof(StagedCaseStatus.AlreadyExists),
        nameof(StagedCaseStatus.StateMismatch),
        nameof(StagedCaseStatus.Failed),
    ];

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
        foreach (var state in states.Union(counts.StatusByState.Keys, StringComparer.Ordinal))
        {
            var byStatus = counts.StatusByState.GetValueOrDefault(state) ?? new Dictionary<string, int>();
            foreach (var status in s_validStatuses)
                Record(caseType, state, status, byStatus.GetValueOrDefault(status));
        }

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
