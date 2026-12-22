using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace WasteCaseIntakeProcessor.Staging;

/// <summary>
/// One expected case worked out from a source record (for CSoC, one Waste Obligations declaration), as stored in
/// <see cref="StagingCaseStore.CollectionName"/>: the Case Management request that would create it, or why it can't be
/// created. Holds personal data until the import it belongs to is signed off.
/// </summary>
public sealed record StagedCase
{
    /// <summary>A case not seen in the latest complete run: the source no longer has its record.</summary>
    public const string DeletedInSourceReason = "deleted-in-source";

    public ObjectId Id { get; init; }

    /// <summary>Case Management's case type, e.g. <c>CSoC</c>.</summary>
    public required string CaseType { get; init; }

    public required string SourceSystemId { get; init; }

    /// <summary>The source record's version the case was worked out from.</summary>
    public required int SourceVersion { get; init; }

    [BsonRepresentation(BsonType.String)]
    public required StagedCaseStatus Status { get; init; }

    /// <summary>Why the case can't be created; set only when <see cref="StagedCaseStatus.Invalid"/>.</summary>
    public string? InvalidReason { get; init; }

    /// <summary>The Case Management state the case starts in; null when invalid.</summary>
    public string? State { get; init; }

    /// <summary>Case Management's <c>POST /cases</c> body, exactly as it would be sent; null when invalid.</summary>
    public BsonDocument? Request { get; init; }

    /// <summary>The notes to add once the case is created, in order; empty when none or when invalid.</summary>
    public IReadOnlyList<string> DecisionNotes { get; init; } = [];

    public required string LastSeenRunId { get; init; }

    /// <summary>The Case Management case a load created or found; kept when a later extract replaces the case.</summary>
    public string? CaseId { get; init; }

    /// <summary>The state Case Management returned for the case.</summary>
    public string? CaseState { get; init; }

    /// <summary>Whether all the case's decision notes are on it; kept when a later extract replaces the case.</summary>
    public bool NoteAdded { get; init; }

    /// <summary>Why the last load of the case failed.</summary>
    public string? LoadError { get; init; }
}

/// <summary>Where a staged case is.</summary>
public enum StagedCaseStatus
{
    /// <summary>Ready to be created in Case Management.</summary>
    Pending,

    /// <summary>Can't be created; see the reason.</summary>
    Invalid,

    /// <summary>A load created it in Case Management in its state.</summary>
    Created,

    /// <summary>Case Management already had it, in its state.</summary>
    AlreadyExists,

    /// <summary>Case Management has it in another state; left as it is.</summary>
    StateMismatch,

    /// <summary>The last load couldn't create it or add all its notes; the next load tries again.</summary>
    Failed,
}

/// <summary>What a load did with a staged case.</summary>
public sealed record StagedCaseOutcome(
    StagedCaseStatus Status,
    string? CaseId,
    string? CaseState,
    bool NoteAdded,
    string? LoadError
);

/// <summary>What a run worked out for one source record. Invalid when it has a reason.</summary>
public sealed record StagedCaseWrite(
    string CaseType,
    string SourceSystemId,
    int SourceVersion,
    string? InvalidReason,
    string? State,
    BsonDocument? Request,
    IReadOnlyList<string> DecisionNotes,
    string RunId
)
{
    public StagedCaseStatus Status => InvalidReason is null ? StagedCaseStatus.Pending : StagedCaseStatus.Invalid;
}

/// <summary>What staging did with a case.</summary>
public enum StagingUpsertOutcome
{
    /// <summary>New; staged for the first time.</summary>
    Inserted,

    /// <summary>Source version or what was worked out changed; replaced.</summary>
    Updated,

    /// <summary>No change; only the last run is updated.</summary>
    Unchanged,

    /// <summary>A newer version is staged; nothing written.</summary>
    Older,
}
