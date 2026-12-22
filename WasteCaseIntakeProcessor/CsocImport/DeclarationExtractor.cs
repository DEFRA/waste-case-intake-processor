using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.CsocImport;

public interface IDeclarationExtractor
{
    /// <summary>
    /// Reads every compliance declaration and stages the case it becomes under the run; after a complete read, marks
    /// the staged cases it didn't see as deleted in the source. Reports the counts after each page, so a run that fails
    /// part way can record how far it got.
    /// </summary>
    Task<ExtractCounts> Extract(string runId, IProgress<ExtractCounts>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Reads every compliance declaration from Waste Obligations, a page at a time, with no sort and no filter, so
/// Waste Obligations orders them by id and new ones land at the end; and stages the case each one becomes under the
/// CSoC case type. Renews the run's lease after reading each page, before staging it, and reads Waste Obligations'
/// total again at the end.
/// </summary>
public sealed class DeclarationExtractor(
    IWasteObligationsClient client,
    IStagingCaseStore cases,
    IStagingRunStore runs,
    ILogger<DeclarationExtractor> logger
) : IDeclarationExtractor
{
    private const int PageSize = ComplianceDeclarationSearch.MaximumPageSize;

    // Pages read beyond what the first page's total needs, for declarations added during the read. Past that, a run
    // that keeps getting full pages stops instead of paging forever.
    private const int PageLimitMargin = 10;

    public async Task<ExtractCounts> Extract(
        string runId,
        IProgress<ExtractCounts>? progress,
        CancellationToken cancellationToken
    )
    {
        var counts = new ExtractCounts();
        var tallies = new DeclarationTallies();
        var pageLimit = int.MaxValue;
        int read;
        do
        {
            if (counts.Pages >= pageLimit)
            {
                counts = counts with { StoppedAtPageLimit = true };
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var page = await client.SearchComplianceDeclarations(
                new ComplianceDeclarationSearch { Page = counts.Pages + 1, PageSize = PageSize },
                cancellationToken
            );
            if (counts.Pages == 0)
            {
                counts = counts with { TotalAtStart = page.Total };
                pageLimit = (int)Math.Ceiling(page.Total / (double)PageSize) + PageLimitMargin;
            }

            // Before staging: a run that another start has taken over must not write what it just read. The counts so
            // far go with it, so a read of the run shows progress.
            if (!await runs.RenewLease(runId, counts, cancellationToken))
                throw new StagingRunLostException(runId);

            counts = await Stage(runId, page, counts, tallies, cancellationToken);
            read = page.ComplianceDeclarations.Count;
            counts = counts with
            {
                Fetched = counts.Fetched + read,
                Pages = counts.Pages + 1,
                Tallies = tallies.Snapshot(),
            };
            progress?.Report(counts);
        } while (read == PageSize);

        counts = counts with { TotalAtEnd = await TotalAtEnd(runId, cancellationToken) };
        if (IncompleteReason(counts) is null)
        {
            if (!await runs.RenewLease(runId, counts, cancellationToken))
                throw new StagingRunLostException(runId);

            counts = counts with
            {
                DeletedInSource = await cases.MarkNotSeen(
                    CsocCaseIntakeMapper.ImportCaseTypes,
                    runId,
                    cancellationToken
                ),
            };
        }

        progress?.Report(counts);

        return counts;
    }

    /// <summary>Why the read may have missed declarations, or null if it didn't.</summary>
    public static string? IncompleteReason(ExtractCounts counts) =>
        counts switch
        {
            { StoppedAtPageLimit: true } => "Waste Obligations kept returning full pages past its total",
            { TotalAtEnd: null } => "Waste Obligations' total at the end could not be read",
            _ when counts.TotalAtEnd != counts.TotalAtStart => "Waste Obligations' total changed during the run",
            _ when counts.Fetched != counts.TotalAtEnd =>
                $"the run read {counts.Fetched} declarations, but Waste Obligations has {counts.TotalAtEnd}",
            _ => null,
        };

    // A failure is logged and leaves the total out: the run ends incomplete, not failed.
    private async Task<int?> TotalAtEnd(string runId, CancellationToken cancellationToken)
    {
        try
        {
            var end = await client.SearchComplianceDeclarations(
                new ComplianceDeclarationSearch { Page = 1, PageSize = 1 },
                cancellationToken
            );
            return end.Total;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                exception,
                "CSoC extract run {RunId} could not read Waste Obligations' total at the end: {ErrorType}, status {StatusCode}",
                runId,
                exception.GetType().Name,
                (exception as HttpRequestException)?.StatusCode is { } status ? (int)status : null
            );
            return null;
        }
    }

    private async Task<ExtractCounts> Stage(
        string runId,
        ComplianceDeclarationsPage page,
        ExtractCounts counts,
        DeclarationTallies tallies,
        CancellationToken cancellationToken
    )
    {
        foreach (var declaration in page.ComplianceDeclarations)
        {
            // Every declaration read, like Fetched: the check compares these with Waste Obligations' own totals.
            tallies.Add(declaration);

            // The check expects each valid declaration cancelled after it was accepted in CANCELLED_AFTER_REOPEN.
            var stagedCases = DeclarationCase.For(declaration, runId);
            if (stagedCases.Any(stagedCase => stagedCase.Status == StagedCaseStatus.Invalid))
                tallies.AddInvalid(declaration);
            else if (CsocCaseIntakeMapper.IsCancelledAfterAcceptance(declaration))
                tallies.AddCancelledAfterAcceptance(declaration);

            foreach (var stagedCase in stagedCases)
                counts = await StageCase(stagedCase, counts, cancellationToken);
        }

        return counts;
    }

    private async Task<ExtractCounts> StageCase(
        StagedCaseWrite stagedCase,
        ExtractCounts counts,
        CancellationToken cancellationToken
    )
    {
        var outcome = await cases.Upsert(stagedCase, cancellationToken);

        // Older: a newer version is staged, nothing was written; not counted.
        if (outcome == StagingUpsertOutcome.Older)
            return counts;

        counts = outcome switch
        {
            StagingUpsertOutcome.Inserted => counts with { Inserted = counts.Inserted + 1 },
            StagingUpsertOutcome.Updated => counts with { Updated = counts.Updated + 1 },
            _ => counts with { Unchanged = counts.Unchanged + 1 },
        };

        return stagedCase.Status == StagedCaseStatus.Pending
            ? counts with
            {
                Pending = counts.Pending + 1,
            }
            : counts with
            {
                Invalid = counts.Invalid + 1,
            };
    }
}
