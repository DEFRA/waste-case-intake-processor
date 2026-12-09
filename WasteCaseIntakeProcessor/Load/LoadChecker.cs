using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Load;

public interface ILoadChecker
{
    /// <summary>
    /// Checks the extract run's staged cases against what the load left on them, and reads Case Management's totals per
    /// nation for information.
    /// </summary>
    Task<LoadCheck> Check(ImportDefinition import, string extractRunId, CancellationToken cancellationToken);
}

public sealed class LoadChecker(IStagingCaseStore cases, ICaseManagementClient caseManagement) : ILoadChecker
{
    /// <summary>The most ids listed per difference, as in the extract's check.</summary>
    public const int MaxIds = 1000;

    public async Task<LoadCheck> Check(
        ImportDefinition import,
        string extractRunId,
        CancellationToken cancellationToken
    )
    {
        var summary = await cases.LoadSummary(import.CaseTypes, extractRunId, MaxIds, cancellationToken);

        var totals = new Dictionary<string, CaseManagementTotal>(StringComparer.Ordinal);
        foreach (var nation in CaseManagementNations.All)
            totals[nation] = await Total(import, nation, cancellationToken);

        return new LoadCheck
        {
            AllMatch = summary.Loaded.Cases == summary.Staged.Cases && summary.LoadedThenInvalid.Count == 0,
            Rows =
            [
                StagingCheckRow.Of("total", "cases", summary.Staged.Cases, summary.Loaded.Cases),
                .. Rows("state", summary.Staged.State, summary.Loaded.State),
                .. Rows("nation", summary.Staged.Nation, summary.Loaded.Nation),
            ],
            NotLoaded = summary.NotLoaded,
            StateMismatches = summary.StateMismatches,
            LoadedThenInvalid = summary.LoadedThenInvalid,
            CaseManagementTotals = totals,
        };
    }

    // Information only: a failure is recorded, not thrown.
    private async Task<CaseManagementTotal> Total(
        ImportDefinition import,
        string nation,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return new CaseManagementTotal
            {
                Cases = await caseManagement.CountCasesAsync(import.NoteAuthor.UserId, nation, cancellationToken),
            };
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new CaseManagementTotal { Error = StagedCaseLoader.Describe(exception) };
        }
    }

    private static IEnumerable<StagingCheckRow> Rows(
        string dimension,
        IReadOnlyDictionary<string, int> staged,
        IReadOnlyDictionary<string, int> loaded
    ) =>
        staged
            .Keys.Union(loaded.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(value =>
                StagingCheckRow.Of(dimension, value, staged.GetValueOrDefault(value), loaded.GetValueOrDefault(value))
            );
}
