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
}
