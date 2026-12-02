using MongoDB.Bson;

namespace WasteCaseIntakeProcessor.Staging;

/// <summary>
/// One record read from a source system (for CSoC, one Waste Obligations declaration), as stored in
/// <see cref="StagingSourceRecordStore.CollectionName"/>. Not tied to a case type. Holds personal data until the import
/// it belongs to is signed off.
/// </summary>
public sealed record StagedSourceRecord
{
    public ObjectId Id { get; init; }

    /// <summary>Case Management's case type, e.g. <c>CSoC</c>.</summary>
    public required string CaseType { get; init; }

    public required string SourceSystemId { get; init; }

    public required int SourceVersion { get; init; }

    /// <summary>The source's status; null if the source sent none, so the record is still staged.</summary>
    public string? SourceStatus { get; init; }

    /// <summary>The record as the source system returned it.</summary>
    public required BsonDocument Payload { get; init; }

    public required string LastSeenRunId { get; init; }
}

/// <summary>What a run read for one source record.</summary>
public sealed record StagedSourceRecordWrite(
    string CaseType,
    string SourceSystemId,
    int SourceVersion,
    string? SourceStatus,
    BsonDocument Payload,
    string RunId
);

public enum StagingUpsertOutcome
{
    /// <summary>A record not staged before.</summary>
    Inserted,

    /// <summary>The source version, status or payload changed, so the record was replaced.</summary>
    Updated,

    /// <summary>Same version, status and payload; only the run that last saw it changed.</summary>
    Unchanged,

    /// <summary>A newer version is staged already, so nothing was written.</summary>
    Older,
}
