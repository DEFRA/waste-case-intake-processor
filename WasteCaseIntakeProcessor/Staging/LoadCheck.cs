namespace WasteCaseIntakeProcessor.Staging;

/// <summary>
/// The check after a load: the extract run's staged cases against what the load left on them, and Case Management's
/// own totals for information. Holds no personal data.
/// </summary>
public sealed record LoadCheck
{
    /// <summary>
    /// True only when every case that isn't invalid is loaded in its state and no invalid case has a Case Management case.
    /// </summary>
    public required bool AllMatch { get; init; }

    /// <summary>Staged against loaded: in total, per state and per nation.</summary>
    public required IReadOnlyList<StagingCheckRow> Rows { get; init; }

    /// <summary>Cases still pending or failed, by case type.</summary>
    public required IReadOnlyDictionary<string, StagedIdList> NotLoaded { get; init; }

    /// <summary>Cases Case Management has in another state, with both states.</summary>
    public required StateMismatchList StateMismatches { get; init; }

    /// <summary>Invalid cases that have a Case Management case (loaded, then invalid on a later extract), by case type.</summary>
    public required IReadOnlyDictionary<string, StagedIdList> LoadedThenInvalid { get; init; }

    /// <summary>Case Management's case totals per nation, for information; they don't change <see cref="AllMatch"/>.</summary>
    public required IReadOnlyDictionary<string, CaseManagementTotal> CaseManagementTotals { get; init; }
}

/// <summary>Case Management's total for one nation, or why it couldn't be read.</summary>
public sealed record CaseManagementTotal
{
    public int? Cases { get; init; }

    public string? Error { get; init; }
}

/// <summary>What a load left on an extract run's staged cases, read for the check after the load.</summary>
public sealed record StagedLoadSummary
{
    /// <summary>The cases that aren't invalid.</summary>
    public required StagedLoadCounts Staged { get; init; }

    /// <summary>The cases created or found in Case Management in their state.</summary>
    public required StagedLoadCounts Loaded { get; init; }

    public required IReadOnlyDictionary<string, StagedIdList> NotLoaded { get; init; }

    public required StateMismatchList StateMismatches { get; init; }

    public required IReadOnlyDictionary<string, StagedIdList> LoadedThenInvalid { get; init; }
}

/// <summary>Cases in total, by the state they start in and by nation.</summary>
public sealed record StagedLoadCounts
{
    public required int Cases { get; init; }

    public required IReadOnlyDictionary<string, int> State { get; init; }

    public required IReadOnlyDictionary<string, int> Nation { get; init; }
}

/// <summary>State mismatches, at most a set number of them, with the exact count.</summary>
public sealed record StateMismatchList
{
    public required int Count { get; init; }

    /// <summary>The first cases, in case type and source id order.</summary>
    public required IReadOnlyList<StateMismatchCase> Cases { get; init; }

    /// <summary>True when there are more than <see cref="Cases"/> holds.</summary>
    public required bool Truncated { get; init; }
}

/// <summary>One state mismatch: the state staged and the state Case Management has.</summary>
public sealed record StateMismatchCase
{
    public required string CaseType { get; init; }

    public required string SourceSystemId { get; init; }

    public string? State { get; init; }

    public string? CaseState { get; init; }
}
