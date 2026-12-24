using System.Text.Json;
using System.Text.RegularExpressions;

namespace WasteCaseIntakeProcessor.Intake;

public static partial class ComplianceDeclarationAnalyticsIds
{
    public const string Prefix = "cdec_";

    [GeneratedRegex("^[a-f0-9]{24}$", RegexOptions.CultureInvariant)]
    private static partial Regex DeclarationObjectIdRegex();

    /// <summary>
    /// Maps a Waste Obligations analytics <c>entityId</c> to the declaration id used on
    /// <c>GET organisations/&#123;org&#125;/compliance-declarations/&#123;id&#125;</c>.
    /// </summary>
    public static string ToReadId(string analyticsEntityId)
    {
        if (!analyticsEntityId.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new IntakeEventProcessingException("invalid-entity-id");
        }

        var declarationId = analyticsEntityId[Prefix.Length..];
        if (declarationId.Length == 0 || !DeclarationObjectIdRegex().IsMatch(declarationId))
        {
            throw new IntakeEventProcessingException("invalid-entity-id");
        }

        return declarationId;
    }

    /// <summary>The declaration's organisation, or null when the event doesn't say.</summary>
    public static Guid? OrganisationId(IntakeEvent intakeEvent) =>
        Property(Property(intakeEvent.After, "organisation"), "id") is { ValueKind: JsonValueKind.String } id
        && Guid.TryParse(id.GetString(), out var organisationId)
            ? organisationId
            : null;

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;
}
