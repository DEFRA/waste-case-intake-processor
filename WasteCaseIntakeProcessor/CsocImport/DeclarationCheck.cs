using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.CsocImport;

public interface IDeclarationCheck
{
    /// <summary>
    /// The first check of a complete extract: Waste Obligations' own totals against what the run read, what it read
    /// against what it staged, the staged cases broken down, and the invalid cases' ids. Only reads.
    /// </summary>
    Task<StagingCheck> Check(string runId, ExtractCounts counts, CancellationToken cancellationToken);
}

/// <summary>
/// Asks Waste Obligations for its totals (page size 1) with each filter it supports, one at a time: each status,
/// registration type and country, and each obligation year the run read. Each dimension also gets an <c>other</c> row:
/// the total less the filtered totals, against the run's missing and unknown values. Waste Obligations can't filter by
/// regulator, so regulators are only counted on the run. Then the cases staged against the declarations read, in total
/// and per state.
/// </summary>
public sealed class DeclarationCheck(IWasteObligationsClient client, IStagingCaseStore cases) : IDeclarationCheck
{
    /// <summary>The most ids listed per invalid reason; the count is always exact.</summary>
    public const int MaxIds = 1000;

    private const string Other = "other";

    public async Task<StagingCheck> Check(string runId, ExtractCounts counts, CancellationToken cancellationToken)
    {
        var total = counts.TotalAtEnd
            ?? throw new InvalidOperationException("The check needs a complete read's total.");
        var tallies = counts.Tallies ?? new Dictionary<string, IReadOnlyDictionary<string, int>>();
        var rows = new List<StagingCheckRow> { StagingCheckRow.Of("total", "all", total, counts.Fetched) };

        await Compare(
            rows,
            DeclarationTallies.Status,
            total,
            tallies,
            Enum.GetValues<ComplianceDeclarationStatus>()
                .Select(status =>
                    (
                        status.ToString(),
                        new ComplianceDeclarationSearch
                        {
                            Page = 1,
                            PageSize = 1,
                            Status = status,
                        }
                    )
                ),
            cancellationToken
        );
        await Compare(
            rows,
            DeclarationTallies.RegistrationType,
            total,
            tallies,
            Enum.GetValues<RegistrationType>()
                .Select(type =>
                    (
                        type.ToString(),
                        new ComplianceDeclarationSearch
                        {
                            Page = 1,
                            PageSize = 1,
                            RegistrationType = type,
                        }
                    )
                ),
            cancellationToken
        );
        await Compare(
            rows,
            DeclarationTallies.Country,
            total,
            tallies,
            Enum.GetValues<BusinessCountry>()
                .Select(country =>
                    (
                        BusinessCountryCodes.For(country),
                        new ComplianceDeclarationSearch
                        {
                            Page = 1,
                            PageSize = 1,
                            Country = country,
                        }
                    )
                ),
            cancellationToken
        );
        await Compare(
            rows,
            DeclarationTallies.ObligationYear,
            total,
            tallies,
            YearsRead(tallies)
                .Select(year =>
                    (
                        year.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        new ComplianceDeclarationSearch
                        {
                            Page = 1,
                            PageSize = 1,
                            ObligationYear = year,
                        }
                    )
                ),
            cancellationToken
        );

        // One case per declaration read, invalid or not.
        var staged = await cases.CountRun(CsocCaseIntakeMapper.ImportCaseTypes, runId, cancellationToken);
        rows.Add(StagingCheckRow.Of("staged", "cases", counts.Fetched, staged.Cases));
        rows.AddRange(StateRows(tallies, staged));

        var stagedByCaseType = new Dictionary<string, StagedRunCounts>(StringComparer.Ordinal);
        foreach (var caseType in CsocCaseIntakeMapper.ImportCaseTypes)
            stagedByCaseType[caseType] = await cases.CountRun([caseType], runId, cancellationToken);

        return new StagingCheck
        {
            AllMatch = rows.TrueForAll(row => row.Match),
            Rows = rows,
            Staged = staged,
            InvalidIds = await cases.InvalidIds(CsocCaseIntakeMapper.ImportCaseTypes, MaxIds, cancellationToken),
            StagedByCaseType = stagedByCaseType,
        };
    }

    private async Task Compare(
        List<StagingCheckRow> rows,
        string dimension,
        int total,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> tallies,
        IEnumerable<(string Value, ComplianceDeclarationSearch Search)> filters,
        CancellationToken cancellationToken
    )
    {
        var read = tallies.GetValueOrDefault(dimension) ?? new Dictionary<string, int>();
        var filtered = 0;
        foreach (var (value, search) in filters)
        {
            var sourceTotal = (await client.SearchComplianceDeclarations(search, cancellationToken)).Total;
            filtered += sourceTotal;
            rows.Add(StagingCheckRow.Of(dimension, value, sourceTotal, read.GetValueOrDefault(value)));
        }

        rows.Add(
            StagingCheckRow.Of(
                dimension,
                Other,
                total - filtered,
                read.GetValueOrDefault(DeclarationTallies.Missing) + read.GetValueOrDefault(DeclarationTallies.Unknown)
            )
        );
    }

    // Per status: the pending cases staged in its state against the declarations read with it, less those that can't
    // become a case. A declaration cancelled after it was accepted counts in CANCELLED_AFTER_REOPEN, not CANCELLED.
    private static IEnumerable<StagingCheckRow> StateRows(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> tallies,
        StagedRunCounts staged
    )
    {
        var read = tallies.GetValueOrDefault(DeclarationTallies.Status) ?? new Dictionary<string, int>();
        var invalid = tallies.GetValueOrDefault(DeclarationTallies.InvalidStatus) ?? new Dictionary<string, int>();
        var cancelledAfterAcceptance = tallies.GetValueOrDefault(DeclarationTallies.CancelledAfterAcceptance)
            ?? new Dictionary<string, int>();
        foreach (var status in Enum.GetNames<ComplianceDeclarationStatus>())
        {
            var state = CsocCaseIntakeMapper.ImportState(status)
                ?? throw new InvalidOperationException($"No Case Management state for status {status}.");
            yield return StagingCheckRow.Of(
                "state",
                state,
                read.GetValueOrDefault(status)
                    - invalid.GetValueOrDefault(status)
                    - cancelledAfterAcceptance.GetValueOrDefault(status),
                staged.State.GetValueOrDefault(state)
            );
        }

        yield return StagingCheckRow.Of(
            "state",
            CsocCaseIntakeMapper.CancelledAfterReopenState,
            cancelledAfterAcceptance.Values.Sum(),
            staged.State.GetValueOrDefault(CsocCaseIntakeMapper.CancelledAfterReopenState)
        );
    }

    private static IEnumerable<int> YearsRead(IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> tallies) =>
        (tallies.GetValueOrDefault(DeclarationTallies.ObligationYear) ?? new Dictionary<string, int>())
            .Keys.Select(value =>
                int.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var year) ? year : (int?)null
            )
            .OfType<int>()
            .Order();
}
