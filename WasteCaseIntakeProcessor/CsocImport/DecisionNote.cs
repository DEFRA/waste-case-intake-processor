using System.Globalization;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.CsocImport;

/// <summary>
/// The case note that records a decision made in Waste Obligations before the declaration was imported, built from
/// the last audit entry for its status. The note is dated when it is added, so the original email and date are in the
/// text.
/// </summary>
public static class DecisionNote
{
    /// <summary>The longest note Case Management accepts.</summary>
    public const int MaxLength = 4000;

    /// <summary>
    /// The note for an accepted or cancelled declaration; null for a submitted one. Throws
    /// <see cref="IntakeEventProcessingException"/> with the reason when it can't be built.
    /// </summary>
    public static string? For(ComplianceDeclaration declaration)
    {
        var note = declaration.Status switch
        {
            null => throw new IntakeEventProcessingException("missing-status"),
            "Submitted" => null,
            "Accepted" => $"Accepted by {Decided(declaration)} before this case was imported.",
            "Cancelled" =>
                $"Cancelled by {Decided(declaration)} before this case was imported. Reason: {CancellationReason(declaration)}",
            _ => throw new IntakeEventProcessingException("unknown-status"),
        };

        return note?.Length > MaxLength ? throw new IntakeEventProcessingException("decision-note-too-long") : note;
    }

    /// <summary>
    /// The acceptance note for a declaration cancelled after it was accepted: the accepted case's note, from the last
    /// acceptance in its audit. Throws <see cref="IntakeEventProcessingException"/> with the reason when it can't be
    /// built.
    /// </summary>
    public static string ForAcceptance(ComplianceDeclaration declaration) =>
        For(declaration with { Status = "Accepted" })!;

    // "{email} on {time}", the time in UTC (ISO 8601, to the second).
    private static string Decided(ComplianceDeclaration declaration)
    {
        var entry = DecisionEntry(declaration);
        if (string.IsNullOrWhiteSpace(entry.User?.Email) || entry.Timestamp is not { } timestamp)
            throw new IntakeEventProcessingException("incomplete-decision-audit");

        var time = timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        return $"{entry.User.Email} on {time}";
    }

    private static string CancellationReason(ComplianceDeclaration declaration) =>
        DecisionEntry(declaration).Reason is { } reason && !string.IsNullOrWhiteSpace(reason)
            ? reason
            : throw new IntakeEventProcessingException("missing-cancellation-reason");

    // The last audit entry for the declaration's status.
    private static DeclarationAuditEntry DecisionEntry(ComplianceDeclaration declaration) =>
        declaration.Audit?.LastOrDefault(entry =>
            string.Equals(entry.Action, declaration.Status, StringComparison.Ordinal)
        )
        ?? throw new IntakeEventProcessingException("missing-decision-audit");
}
