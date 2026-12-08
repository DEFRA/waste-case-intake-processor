namespace WasteCaseIntakeProcessor.Staging;

/// <summary>
/// The first check of a complete extract, stored on its run: the source's own totals against what the run read, what
/// the run read against what it staged, the run's staged cases broken down, and the ids of the cases that can't be
/// created. A mismatch is a finding to look at; it doesn't fail the run. Holds no personal data.
/// </summary>
public sealed record StagingCheck
{
    /// <summary>True when every row matches.</summary>
    public required bool AllMatch { get; init; }

    public required IReadOnlyList<StagingCheckRow> Rows { get; init; }

    /// <summary>The cases this run staged (saw), broken down.</summary>
    public required StagedRunCounts Staged { get; init; }

    /// <summary>
    /// The import's invalid cases by reason, including those deleted in the source: the exact count and the first
    /// <see cref="StagedIdList.Ids"/> source ids.
    /// </summary>
    public required IReadOnlyDictionary<string, StagedIdList> InvalidIds { get; init; }

    /// <summary>
    /// The cases this run staged, broken down per case type. Empty on runs recorded before it existed.
    /// </summary>
    public IReadOnlyDictionary<string, StagedRunCounts> StagedByCaseType { get; init; } =
        new Dictionary<string, StagedRunCounts>(StringComparer.Ordinal);
}

/// <summary>One comparison: a dimension's value, what was expected and what was found.</summary>
public sealed record StagingCheckRow
{
    /// <summary>What is counted, e.g. <c>status</c>, or <c>staged</c> for the cases staged.</summary>
    public required string Dimension { get; init; }

    /// <summary>The value counted, e.g. <c>Accepted</c>; <c>other</c> for what no filter covers.</summary>
    public required string Value { get; init; }

    /// <summary>The source's own total; for <c>staged</c>, the records the run read.</summary>
    public required int Expected { get; init; }

    /// <summary>What the run read; for <c>staged</c>, the cases it staged.</summary>
    public required int Actual { get; init; }

    public required bool Match { get; init; }

    public static StagingCheckRow Of(string dimension, string value, int expected, int actual) =>
        new()
        {
            Dimension = dimension,
            Value = value,
            Expected = expected,
            Actual = actual,
            Match = expected == actual,
        };
}

/// <summary>The cases one run staged: all of them, and by status, state, invalid reason and nation.</summary>
public sealed record StagedRunCounts
{
    public required int Cases { get; init; }

    public required IReadOnlyDictionary<string, int> Status { get; init; }

    /// <summary>Cases that aren't invalid, by the Case Management state they start in.</summary>
    public required IReadOnlyDictionary<string, int> State { get; init; }

    /// <summary>Invalid cases by reason.</summary>
    public required IReadOnlyDictionary<string, int> InvalidReason { get; init; }

    /// <summary>Cases that aren't invalid, by the nation in their Case Management request.</summary>
    public required IReadOnlyDictionary<string, int> Nation { get; init; }

    /// <summary>Cases that aren't invalid, by the state they start in and then by status (pending or a load's outcome).</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> StatusByState { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal);
}

/// <summary>Source ids, at most a set number of them, with the exact count.</summary>
public sealed record StagedIdList
{
    public required int Count { get; init; }

    /// <summary>The first ids, in order.</summary>
    public required IReadOnlyList<string> Ids { get; init; }

    /// <summary>True when there are more than <see cref="Ids"/> holds.</summary>
    public required bool Truncated { get; init; }
}
