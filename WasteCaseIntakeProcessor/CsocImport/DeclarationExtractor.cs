using MongoDB.Bson;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.CsocImport;

public interface IDeclarationExtractor
{
    /// <summary>
    /// Reads every compliance declaration and stages it under the run. Reports the counts after each page, so a
    /// run that fails part way can record how far it got.
    /// </summary>
    Task<ExtractCounts> Extract(string runId, IProgress<ExtractCounts>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Reads every compliance declaration from Waste Obligations, a page at a time, with no sort and no filter, so
/// Waste Obligations orders them by id and new ones land at the end; and stages each one, as received, under the
/// CSoC case type. Renews the run's lease after each page, and reads Waste Obligations' total again at the end (for
/// the record only).
/// </summary>
public sealed class DeclarationExtractor(
    IWasteObligationsClient client,
    IStagingSourceRecordStore staging,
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

            counts = await Stage(runId, page, counts, cancellationToken);
            read = page.ComplianceDeclarations.Count;
            counts = counts with { Fetched = counts.Fetched + read, Pages = counts.Pages + 1 };
            progress?.Report(counts);

            if (!await runs.RenewLease(runId, cancellationToken))
                throw new StagingRunLostException(runId);
        } while (read == PageSize);

        counts = counts with { TotalAtEnd = await TotalAtEnd(runId, cancellationToken) };
        progress?.Report(counts);

        return counts;
    }

    // For the record only: everything has been staged by now, so a failure here is logged and leaves the total out
    // rather than failing the run.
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
        CancellationToken cancellationToken
    )
    {
        if (page.ReceivedJson.Count != page.ComplianceDeclarations.Count)
            throw new InvalidOperationException("The page's declarations and their JSON don't line up.");

        for (var i = 0; i < page.ComplianceDeclarations.Count; i++)
        {
            var declaration = page.ComplianceDeclarations[i];
            if (declaration.Status is null)
            {
                // Waste Obligations always sets a status; staged records need one until missing statuses can be
                // staged for validate to mark invalid.
                logger.LogWarning(
                    "CSoC extract run {RunId} skipped declaration {DeclarationId}: it has no status",
                    runId,
                    declaration.Id
                );
                counts = counts with { SkippedNoStatus = counts.SkippedNoStatus + 1 };
                continue;
            }

            var outcome = await staging.Upsert(
                new StagedSourceRecordWrite(
                    CsocCaseIntakeMapper.CaseType,
                    declaration.Id,
                    declaration.Version,
                    declaration.Status,
                    BsonDocument.Parse(page.ReceivedJson[i].GetRawText()),
                    runId
                ),
                cancellationToken
            );
            counts = outcome switch
            {
                StagingUpsertOutcome.Inserted => counts with { Inserted = counts.Inserted + 1 },
                StagingUpsertOutcome.Updated => counts with { Updated = counts.Updated + 1 },
                _ => counts with { Unchanged = counts.Unchanged + 1 },
            };
        }

        return counts;
    }
}
