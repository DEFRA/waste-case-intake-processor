using System.Text.Json;
using System.Text.Json.Serialization;

namespace WasteCaseIntakeProcessor.Services.CaseManagement;

public sealed record CaseCreationResult(string CaseId, bool IdempotentReplay);

public sealed record CaseIntakeRequest(
    string CaseType,
    string SourceSystemId,
    CompletionEventIntakeRequest CompletionEvent,
    string Nation,
    string OrgId,
    string ProducerType,
    IReadOnlyDictionary<string, CaseDisplayFieldWire> DisplayData,
    string? Source = null,
    // Bulk load only; left out of live intake's body.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InitialState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CreatedAt = null
);

public sealed record CompletionEventIntakeRequest(string EventType, JsonElement Payload);

public sealed record CaseDisplayFieldWire(string Value, string Type);

public sealed record CaseResponseWire(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("caseType")] string CaseType,
    [property: JsonPropertyName("stateId")] string StateId
);
