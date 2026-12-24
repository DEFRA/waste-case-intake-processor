using System.Text.Json;

namespace WasteCaseIntakeProcessor.Intake;

/// <summary>An event about a submission, from any source system. What it holds in After depends on the entity.</summary>
public sealed record IntakeEvent(
    string EventId,
    string EntityId,
    string? Entity,
    string? EventType,
    string? SchemaVersion,
    int? Version,
    JsonElement After = default,
    string? CorrelationId = null
)
{
    public static IntakeEvent Parse(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new IntakeEventProcessingException("invalid-event-envelope");
        }

        return new IntakeEvent(
            RequiredString(root, "eventId"),
            RequiredString(root, "entityId"),
            String(root, "entity"),
            String(root, "eventType"),
            String(root, "schemaVersion"),
            root.TryGetProperty("version", out var version)
            && version.ValueKind == JsonValueKind.Number
            && version.TryGetInt32(out var value)
                ? value
                : null,
            root.TryGetProperty("after", out var after) ? after.Clone() : default,
            String(root, "correlationId")
        );
    }

    private static string RequiredString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new IntakeEventProcessingException("invalid-event-envelope");

    private static string? String(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
