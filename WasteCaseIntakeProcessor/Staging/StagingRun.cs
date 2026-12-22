using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace WasteCaseIntakeProcessor.Staging;

/// <summary>
/// One run over a case type's staging data (an extract, a load or a delete), as stored in
/// <see cref="StagingRunStore.CollectionName"/>. Holds no personal data. While it is <see cref="StagingRunStatus.Running"/>
/// it is also the case type's lock: only one run per case type can be running, on any instance.
/// </summary>
public sealed record StagingRun
{
    /// <summary>The run id, stored as <c>_id</c>.</summary>
    public required string Id { get; init; }

    /// <summary>Case Management's case type, e.g. <c>CSoC</c>.</summary>
    public required string CaseType { get; init; }

    /// <summary>What the run does: <see cref="StagingRunKind"/>.</summary>
    public required string Kind { get; init; }

    [BsonRepresentation(BsonType.String)]
    public required StagingRunStatus Status { get; init; }

    /// <summary>The admin client that started the run.</summary>
    public required string StartedBy { get; init; }

    public required DateTime StartedAt { get; init; }

    public DateTime? FinishedAt { get; init; }

    /// <summary>
    /// While running: when the lock lapses unless the run renews it. A start after that marks this run
    /// <see cref="StagingRunStatus.Interrupted"/>, so an instance that stopped mid-run doesn't hold the lock for ever.
    /// </summary>
    public required DateTime LeaseExpiresAt { get; init; }

    /// <summary>
    /// An extract run's counts: so far while it runs (saved with each lease renewal), final once it has ended.
    /// </summary>
    public ExtractCounts? Extract { get; init; }

    /// <summary>A delete run's counts, once it has succeeded.</summary>
    public DeleteCounts? Delete { get; init; }

    /// <summary>A load run's counts, once it has ended.</summary>
    public LoadCounts? Load { get; init; }

    /// <summary>A complete extract's first check, once it has run.</summary>
    public StagingCheck? Check { get; init; }

    /// <summary>A complete load's check, once it has run.</summary>
    public LoadCheck? LoadCheck { get; init; }

    /// <summary>Why a <see cref="StagingRunStatus.Failed"/> run failed.</summary>
    public StagingRunError? Error { get; init; }
}

/// <summary>Where a staging run is.</summary>
public enum StagingRunStatus
{
    /// <summary>In progress; holds the case type's lock.</summary>
    Running,

    /// <summary>Finished; read every record.</summary>
    Succeeded,

    /// <summary>Finished, but may have missed records.</summary>
    Incomplete,

    /// <summary>Stopped by an error.</summary>
    Failed,

    /// <summary>Stopped early: the service stopped or the lease lapsed.</summary>
    Interrupted,
}

public static class StagingRunKind
{
    public const string Extract = "extract";

    public const string Delete = "delete";

    public const string Load = "load";
}

/// <summary>The steps of an extract or load run, as a failure records them.</summary>
public static class StagingRunStep
{
    public const string Extract = "extract";

    public const string Load = "load";

    public const string Check = "check";
}

/// <summary>
/// What a load run sent to Case Management and what came of it. All but the extract run and the notes count cases.
/// </summary>
public sealed record LoadCounts
{
    /// <summary>The extract run whose cases the load sent.</summary>
    public required string ExtractRunId { get; init; }

    /// <summary>The pending and failed cases sent.</summary>
    public int Sent { get; init; }

    public int Created { get; init; }

    public int AlreadyExists { get; init; }

    public int StateMismatch { get; init; }

    public int Failed { get; init; }

    /// <summary>Decision notes added by this run, counted per note, not per case.</summary>
    public int NotesAdded { get; init; }
}

/// <summary>What a delete run removed from the staging data.</summary>
public sealed record DeleteCounts
{
    /// <summary>The case type's staged cases deleted.</summary>
    public int Cases { get; init; }
}

/// <summary>What an extract run read and staged. Inserted, updated, unchanged, pending and invalid count cases.</summary>
public sealed record ExtractCounts
{
    /// <summary>The source system's total when the run started.</summary>
    public int TotalAtStart { get; init; }

    /// <summary>The source system's total when the run finished reading; null if it didn't get that far.</summary>
    public int? TotalAtEnd { get; init; }

    public int Fetched { get; init; }

    public int Pages { get; init; }

    public int Inserted { get; init; }

    public int Updated { get; init; }

    public int Unchanged { get; init; }

    /// <summary>Cases the run worked out as ready to be created.</summary>
    public int Pending { get; init; }

    /// <summary>Cases the run worked out as unable to be created.</summary>
    public int Invalid { get; init; }

    /// <summary>
    /// After a complete read: staged cases the run didn't see, as the source no longer has their records; null if the
    /// read wasn't complete.
    /// </summary>
    public int? DeletedInSource { get; init; }

    /// <summary>The source kept returning full pages well past its total, so the read stopped.</summary>
    public bool StoppedAtPageLimit { get; init; }

    /// <summary>
    /// The records read, counted per dimension and value (for CSoC: status, obligation year, registration type, country
    /// and regulator, and the status of those that can't become a case), to check against the source's own totals and the
    /// cases staged. Values are bounded, never free text.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>? Tallies { get; init; }
}

/// <summary>The error type, the step it stopped, and for an HTTP error its status code. Never a response body.</summary>
public sealed record StagingRunError
{
    public required string Type { get; init; }

    public int? StatusCode { get; init; }

    /// <summary>The step that failed: <c>extract</c> or <c>check</c>; null for a delete.</summary>
    public string? Step { get; init; }
}
