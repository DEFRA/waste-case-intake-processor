using System.Globalization;
using System.Text.Json;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Intake;

public static class CsocCaseIntakeMapper
{
    public const string CaseType = "CSoC";
    public const string IntakeSource = "waste-obligations";
    public const string ImportSource = "csoc-import";
    public const string CompletionEventType = "csoc.case.concluded";

    /// <summary>The state an imported declaration cancelled after it was accepted starts in.</summary>
    public const string CancelledAfterReopenState = "CANCELLED_AFTER_REOPEN";

    private const string IntakeSourceName = "Waste Obligations";
    private const string SubmittedStatus = "Submitted";
    private const string AcceptedStatus = "Accepted";
    private const string CancelledStatus = "Cancelled";

    private static readonly Dictionary<string, string> RegulatorToNation = new(StringComparer.OrdinalIgnoreCase)
    {
        ["The Environment Agency"] = CaseManagementNations.England,
        ["Environment Agency"] = CaseManagementNations.England,
        ["Natural Resources Wales"] = CaseManagementNations.Wales,
        ["Scottish Environment Protection Agency"] = CaseManagementNations.Scotland,
        ["Northern Ireland Environment Agency"] = CaseManagementNations.NorthernIreland,
    };

    private static readonly Dictionary<string, string> StatusToState = new(StringComparer.Ordinal)
    {
        [SubmittedStatus] = "SUBMITTED",
        [AcceptedStatus] = "ACCEPTED",
        [CancelledStatus] = "CANCELLED",
    };

    /// <summary>The Case Management state an imported declaration with this status starts in, or null.</summary>
    public static string? ImportState(string status) => StatusToState.GetValueOrDefault(status);

    public static bool IsSubmitted(ComplianceDeclaration declaration) =>
        string.Equals(declaration.Status, SubmittedStatus, StringComparison.Ordinal);

    public static CaseIntakeRequest Map(ComplianceDeclaration declaration)
    {
        var organisation = declaration.Organisation
            ?? throw new IntakeEventProcessingException("invalid-declaration-payload");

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
            BuildDisplayData(declaration, organisation),
            IntakeSource
        );
    }

    /// <summary>
    /// The request that imports an existing declaration: <see cref="Map"/>'s, started in the state of its status (in
    /// <see cref="CancelledAfterReopenState"/> if it was cancelled after it was accepted), with its <c>created</c> kept
    /// as the submission time and <see cref="ImportSource"/> as its source, so imported cases can be told apart from
    /// live intake's.
    /// </summary>
    public static CaseIntakeRequest MapForImport(ComplianceDeclaration declaration)
    {
        var (status, state) = StatusAndState(declaration);

        if (declaration.Created is not { } created)
        {
            throw new IntakeEventProcessingException("missing-created");
        }

        var request = Map(declaration) with
        {
            InitialState = IsCancelledAfterAcceptance(declaration) ? CancelledAfterReopenState : state,
            CreatedAt = created,
            Source = ImportSource,
        };

        return ClosedBy(request, declaration, status);
    }

    /// <summary><see cref="MapForImport"/> for live intake: the case starts in the declaration's current state.</summary>
    public static CaseIntakeRequest MapInCurrentState(ComplianceDeclaration declaration) =>
        MapForImport(declaration) with
        {
            Source = IntakeSource,
        };

    /// <summary>The acceptance or cancellation of a declaration, with who, when and why from its audit.</summary>
    public static CaseSourceChangeRequest MapDecision(ComplianceDeclaration declaration)
    {
        var (status, state) = StatusAndState(declaration);
        var entry = LastAuditEntry(declaration, status);

        return new CaseSourceChangeRequest(
            CaseType,
            declaration.Id,
            state,
            ValueOrNull(entry?.Reason),
            ValueOrNull(entry?.User?.Id),
            ValueOrNull(entry?.User?.Name),
            entry?.Timestamp
        );
    }

    /// <summary>The note for a case created already cancelled, or null when no reason was given.</summary>
    public static LateCaseNote? CancellationNote(ComplianceDeclaration declaration) =>
        declaration.Status == CancelledStatus
        && ValueOrNull(LastAuditEntry(declaration, CancelledStatus)?.Reason) is { } reason
            ? new LateCaseNote(
                $"Cancelled before this case was created. Reason: {reason}",
                IntakeSource,
                IntakeSourceName
            )
            : null;

    /// <summary>The declaration's last audit entry for the status (the one that records that decision), or null.</summary>
    public static DeclarationAuditEntry? LastAuditEntry(ComplianceDeclaration declaration, string status) =>
        declaration.Audit?.LastOrDefault(entry => string.Equals(entry.Action, status, StringComparison.Ordinal));

    /// <summary>The case types the CSoC import stages: <see cref="CaseType"/>.</summary>
    public static IReadOnlyList<string> ImportCaseTypes { get; } = [CaseType];

    /// <summary>The Case Management states an imported case of each import case type can start in.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> ImportStatesByCaseType { get; } =
        new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal)
        {
            [CaseType] = [.. StatusToState.Values, CancelledAfterReopenState],
        };

    /// <summary>
    /// Whether the declaration was cancelled after it had been accepted: it then starts in
    /// <see cref="CancelledAfterReopenState"/>.
    /// </summary>
    public static bool IsCancelledAfterAcceptance(ComplianceDeclaration declaration) =>
        string.Equals(declaration.Status, CancelledStatus, StringComparison.Ordinal)
        && declaration.Audit?.Any(entry => string.Equals(entry.Action, AcceptedStatus, StringComparison.Ordinal))
            == true;

    private static (string Status, string State) StatusAndState(ComplianceDeclaration declaration)
    {
        if (declaration.Status is not { } status)
        {
            throw new IntakeEventProcessingException("missing-status");
        }

        if (!StatusToState.TryGetValue(status, out var state))
        {
            throw new IntakeEventProcessingException("unknown-status");
        }

        return (status, state);
    }

    private static string? ValueOrNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    // A case that starts closed by this status gets who closed it and when, from the last audit entry for it; a
    // missing user id or name is left out.
    private static CaseIntakeRequest ClosedBy(
        CaseIntakeRequest request,
        ComplianceDeclaration declaration,
        string status
    )
    {
        if (string.Equals(status, SubmittedStatus, StringComparison.Ordinal))
        {
            return request;
        }

        var entry = LastAuditEntry(declaration, status);

        return request with
        {
            ClosedById = ValueOrNull(entry?.User?.Id),
            ClosedByName = ValueOrNull(entry?.User?.Name),
            ClosedAt = entry?.Timestamp,
        };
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

    /// <summary>The regulator as the mapper knows it (its usual spelling), or null if it isn't one it can map.</summary>
    public static string? KnownRegulator(string? regulator) =>
        regulator is null
            ? null
            : RegulatorToNation.Keys.FirstOrDefault(known =>
                string.Equals(known, regulator.Trim(), StringComparison.OrdinalIgnoreCase)
            );

    public static string MapProducerType(string? registrationType) =>
        registrationType switch
        {
            "DirectProducer" => "DIRECT_PRODUCER",
            "ComplianceScheme" => "COMPLIANCE_SCHEME",
            _ => throw new IntakeEventProcessingException("unknown-registration-type"),
        };

    private static Dictionary<string, CaseDisplayFieldWire> BuildDisplayData(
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

        if (string.IsNullOrWhiteSpace(organisationName) || declaration.ObligationYear is not { } obligationYear)
        {
            throw new IntakeEventProcessingException("invalid-declaration-payload");
        }

        var display = new Dictionary<string, CaseDisplayFieldWire>(StringComparer.Ordinal)
        {
            ["organisationName"] = new(organisationName, "string"),
            ["obligationYear"] = new(obligationYear.ToString(CultureInfo.InvariantCulture), "number"),
        };

        if (!string.IsNullOrWhiteSpace(organisation.ReferenceNumber))
        {
            display["organisationReference"] = new(organisation.ReferenceNumber, "string");
        }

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
