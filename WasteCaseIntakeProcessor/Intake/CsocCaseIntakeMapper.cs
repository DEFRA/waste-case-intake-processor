using System.Globalization;
using System.Text.Json;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.WasteObligations;

namespace WasteCaseIntakeProcessor.Intake;

public static class CsocCaseIntakeMapper
{
    public const string CaseType = "CSoC";
    public const string CompletionEventType = "csoc.case.concluded";
    private const string SubmittedStatus = "Submitted";

    private static readonly IReadOnlyDictionary<string, string> RegulatorToNation = new Dictionary<string, string>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["The Environment Agency"] = "ENGLAND",
        ["Environment Agency"] = "ENGLAND",
        ["Natural Resources Wales"] = "WALES",
        ["Scottish Environment Protection Agency"] = "SCOTLAND",
        ["Northern Ireland Environment Agency"] = "N_IRELAND",
        ["EA"] = "ENGLAND",
        ["NRW"] = "WALES",
        ["SEPA"] = "SCOTLAND",
        ["NIEA"] = "N_IRELAND",
    };

    public static bool IsSubmitted(ComplianceDeclaration declaration) =>
        string.Equals(declaration.Status, SubmittedStatus, StringComparison.Ordinal);

    public static CaseIntakeRequest Map(ComplianceDeclaration declaration)
    {
        var organisation =
            declaration.Organisation ?? throw new IntakeEventProcessingException("invalid-declaration-payload");

        if (organisation.Id is not { } organisationId)
        {
            throw new IntakeEventProcessingException("invalid-declaration-payload");
        }

        var nation = MapNation(organisation.Regulator);
        var producerType = MapProducerType(organisation.RegistrationType);

        return new CaseIntakeRequest(
            CaseType,
            declaration.Id,
            BuildCompletionEvent(),
            nation,
            organisationId.ToString("D"),
            producerType,
            BuildDisplayData(declaration, organisation)
        );
    }

    public static string MapNation(string? regulator)
    {
        if (regulator is null or { Length: 0 })
        {
            throw new IntakeEventProcessingException("unknown-regulator");
        }

        var trimmed = regulator.Trim();
        if (RegulatorToNation.TryGetValue(trimmed, out var nation))
        {
            return nation;
        }

        throw new IntakeEventProcessingException("unknown-regulator");
    }

    public static string MapProducerType(string? registrationType) =>
        registrationType switch
        {
            "DirectProducer" => "DIRECT_PRODUCER",
            "ComplianceScheme" => "COMPLIANCE_SCHEME",
            _ => throw new IntakeEventProcessingException("unknown-registration-type"),
        };

    private static IReadOnlyDictionary<string, CaseDisplayFieldWire> BuildDisplayData(
        ComplianceDeclaration declaration,
        DeclarationOrganisation organisation
    )
    {
        var organisationName = organisation.RegistrationType switch
        {
            "DirectProducer" => organisation.Name,
            "ComplianceScheme" => organisation.SchemeOperatorName,
            _ => null,
        };

        if (string.IsNullOrWhiteSpace(organisationName))
        {
            throw new IntakeEventProcessingException("invalid-declaration-payload");
        }

        var display = new Dictionary<string, CaseDisplayFieldWire>(StringComparer.Ordinal)
        {
            ["organisationName"] = new(organisationName, "string"),
        };

        if (declaration.ObligationCoveragePercentage is { } percentage)
        {
            display["percentageMet"] = new(percentage.ToString(CultureInfo.InvariantCulture), "number");
        }

        if (ResolveSubmittedAt(declaration) is { } submittedAt)
        {
            display["dateSubmitted"] = new(submittedAt, "date");
        }

        return display;
    }

    private static string? ResolveSubmittedAt(ComplianceDeclaration declaration)
    {
        var submitted = declaration.Audit?.FirstOrDefault(static entry =>
            string.Equals(entry.Action, SubmittedStatus, StringComparison.Ordinal)
        );

        if (submitted?.Timestamp is { } auditTime)
        {
            return auditTime.ToString("O", CultureInfo.InvariantCulture);
        }

        return declaration.Created?.ToString("O", CultureInfo.InvariantCulture);
    }

    private static CompletionEventIntakeRequest BuildCompletionEvent()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "status": "{{state.callbackStatus}}",
              "reason": "{{decision.reason}}",
              "user": {
                "id": "{{actor.id}}",
                "email": "{{actor.email}}",
                "name": "{{actor.name}}"
              }
            }
            """
        );

        return new CompletionEventIntakeRequest(CompletionEventType, document.RootElement.Clone());
    }
}
