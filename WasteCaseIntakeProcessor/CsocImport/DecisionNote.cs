using System.Globalization;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.CsocImport;

/// <summary>
/// The case note that records a decision made in Waste Obligations before the declaration was imported, built from
/// the last audit entry for its status. The note is dated when it is added, so the original email and date, when the
/// entry has them, are in the text.
/// </summary>
public static class DecisionNote
{
    /// <summary>The longest note Case Management accepts.</summary>
    public const int MaxLength = 4000;

    /// <summary>
    /// The note for an accepted or cancelled declaration; null for a submitted one or one with no audit entry for its
    /// status. Throws <see cref="IntakeEventProcessingException"/> with the reason when it can't be built.
    /// </summary>
    public static string? For(ComplianceDeclaration declaration)
    {
        var note = declaration.Status switch
        {
            null => throw new IntakeEventProcessingException("missing-status"),
            "Submitted" => null,
            "Accepted" => Decided(declaration, "Accepted"),
            "Cancelled" => Decided(declaration, "Cancelled") is { } decided
                ? $"{decided} Reason: {CancellationReason(declaration)}"
                : null,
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

    // "{status} by {email} on {time} before this case was imported.", leaving out what the entry doesn't have; the
    // time in UTC (ISO 8601, to the second). Null when there is no audit entry for the status.
    private static string? Decided(ComplianceDeclaration declaration, string status)
    {
        if (CsocCaseIntakeMapper.LastAuditEntry(declaration, status) is not { } entry)
            return null;

        var by = string.IsNullOrWhiteSpace(entry.User?.Email) ? "" : $" by {entry.User.Email}";
        var on = entry.Timestamp is { } timestamp
            ? $" on {timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}"
            : "";
        return $"{status}{by}{on} before this case was imported.";
    }

    private static string CancellationReason(ComplianceDeclaration declaration) =>
        CsocCaseIntakeMapper.LastAuditEntry(declaration, "Cancelled")?.Reason is { } reason
        && !string.IsNullOrWhiteSpace(reason)
            ? reason
            : throw new IntakeEventProcessingException("missing-cancellation-reason");
}
