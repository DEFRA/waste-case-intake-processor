using System.Text.Json;
using System.Text.Json.Serialization;

namespace WasteCaseIntakeProcessor.Services.CaseManagement;

/// <summary>The case Case Management created or already had, with its state, nation and timeline (newest first).</summary>
public sealed record CaseCreationResult(
    string CaseId,
    bool IdempotentReplay,
    string StateId,
    string Nation,
    IReadOnlyList<CaseTimelineEntry> Timeline
);

/// <summary>One timeline entry: its action (such as <c>case-created</c>), its details and the state after it.</summary>
public sealed record CaseTimelineEntry(
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("details")] IReadOnlyDictionary<string, string?> Details,
    [property: JsonPropertyName("stateId")] string? StateId
);

/// <summary>Who Case Management records as making a change, and the nation they act in.</summary>
public sealed record CaseManagementActor(string UserId, string Name, string Nation);

/// <summary>A submission's new state, in Case Management's own state names, and who changed it, when and why.</summary>
public sealed record CaseSourceChangeRequest(
    string CaseType,
    string SourceSystemId,
    string SubmissionState,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChangedById = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChangedByName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ChangedAt = null
);

public sealed record CaseSourceChangeResult(string CaseId, string StateId, bool Unchanged);

public sealed record CaseNoteRequest(string Text, string ActorName);

/// <summary>The nations Case Management scopes cases by.</summary>
public static class CaseManagementNations
{
    public const string England = "ENGLAND";
    public const string Wales = "WALES";
    public const string Scotland = "SCOTLAND";
    public const string NorthernIreland = "N_IRELAND";

    public static readonly IReadOnlyList<string> All = [England, Wales, Scotland, NorthernIreland];
}

public sealed record CaseListWire([property: JsonPropertyName("totalCount")] int TotalCount);

public sealed record CaseIntakeRequest(
    string CaseType,
    string SourceSystemId,
    CompletionEventIntakeRequest CompletionEvent,
    string Nation,
    string OrgId,
    string ProducerType,
    IReadOnlyDictionary<string, CaseDisplayFieldWire> DisplayData,
    string? Source = null,
    // Only for a declaration already decided.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InitialState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CreatedAt = null,
    // Only for a case that starts closed: who closed it and when.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ClosedById = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ClosedByName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ClosedAt = null
);

public sealed record CompletionEventIntakeRequest(string EventType, JsonElement Payload);

public sealed record CaseDisplayFieldWire(string Value, string Type);

public sealed record CaseResponseWire(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("caseType")] string CaseType,
    [property: JsonPropertyName("stateId")] string StateId,
    [property: JsonPropertyName("nation")] string Nation,
    [property: JsonPropertyName("timeline")] IReadOnlyList<CaseTimelineEntry>? Timeline
);
