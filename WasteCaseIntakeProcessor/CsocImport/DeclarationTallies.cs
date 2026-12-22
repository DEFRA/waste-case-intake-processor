using System.Globalization;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.CsocImport;

/// <summary>
/// Counts the declarations a run reads, per dimension and value, for the check against Waste Obligations' own totals.
/// A value Waste Obligations can filter by is counted as Waste Obligations stores it (a country by its code); anything else is counted as unknown, and a missing
/// value as missing, so the counts stay bounded and hold no free text.
/// </summary>
public sealed class DeclarationTallies
{
    public const string Status = "status";
    public const string ObligationYear = "obligationYear";
    public const string RegistrationType = "registrationType";
    public const string Country = "country";
    public const string Regulator = "regulator";
    public const string InvalidStatus = "invalidStatus";
    public const string CancelledAfterAcceptance = "cancelledAfterAcceptance";

    public const string Missing = "missing";
    public const string Unknown = "unknown";

    private static readonly string[] s_statuses = Enum.GetNames<ComplianceDeclarationStatus>();
    private static readonly string[] s_registrationTypes = Enum.GetNames<RegistrationType>();
    private static readonly string[] s_countries = [.. BusinessCountryCodes.All];

    private readonly Dictionary<string, Dictionary<string, int>> _counts = new(StringComparer.Ordinal)
    {
        [Status] = new(StringComparer.Ordinal),
        [ObligationYear] = new(StringComparer.Ordinal),
        [RegistrationType] = new(StringComparer.Ordinal),
        [Country] = new(StringComparer.Ordinal),
        [Regulator] = new(StringComparer.Ordinal),
        [InvalidStatus] = new(StringComparer.Ordinal),
        [CancelledAfterAcceptance] = new(StringComparer.Ordinal),
    };

    public void Add(ComplianceDeclaration declaration)
    {
        var organisation = declaration.Organisation;
        Count(Status, OneOf(declaration.Status, s_statuses));
        Count(ObligationYear, declaration.ObligationYear?.ToString(CultureInfo.InvariantCulture) ?? Missing);
        Count(RegistrationType, OneOf(organisation?.RegistrationType, s_registrationTypes));
        Count(Country, OneOf(organisation?.BusinessCountry, s_countries));
        Count(
            Regulator,
            string.IsNullOrWhiteSpace(organisation?.Regulator)
                ? Missing
                : CsocCaseIntakeMapper.KnownRegulator(organisation.Regulator) ?? Unknown
        );
    }

    /// <summary>
    /// Counts a declaration that can't become a case by its status, so the check can expect the pending cases per state
    /// to be those read less these.
    /// </summary>
    public void AddInvalid(ComplianceDeclaration declaration) =>
        Count(InvalidStatus, OneOf(declaration.Status, s_statuses));

    /// <summary>
    /// Counts a declaration cancelled after it was accepted that became a case in <c>CANCELLED_AFTER_REOPEN</c>, by its
    /// status, so the check can expect it there rather than in <c>CANCELLED</c>.
    /// </summary>
    public void AddCancelledAfterAcceptance(ComplianceDeclaration declaration) =>
        Count(CancelledAfterAcceptance, OneOf(declaration.Status, s_statuses));

    /// <summary>A copy of the counts so far, per dimension and value.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Snapshot() =>
        _counts.ToDictionary(
            dimension => dimension.Key,
            dimension =>
                (IReadOnlyDictionary<string, int>)new Dictionary<string, int>(dimension.Value, StringComparer.Ordinal),
            StringComparer.Ordinal
        );

    // Exact, as Waste Obligations matches its filters.
    private static string OneOf(string? value, string[] known)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Missing;

        return known.Contains(value, StringComparer.Ordinal) ? value : Unknown;
    }

    private void Count(string dimension, string value)
    {
        var counts = _counts[dimension];
        counts[value] = counts.GetValueOrDefault(value) + 1;
    }
}
