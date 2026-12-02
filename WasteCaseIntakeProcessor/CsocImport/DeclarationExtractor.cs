using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.CsocImport;

public interface IDeclarationExtractor
{
    Task<ExtractResult> Extract(CancellationToken cancellationToken);
}

/// <param name="Total">Waste Obligations' total from the first page.</param>
/// <param name="Fetched">Declarations read. Differs from <paramref name="Total"/> if declarations were added or
/// deleted during the read.</param>
/// <param name="Pages">Pages read.</param>
/// <param name="StoppedAtPageLimit">True if the read stopped because Waste Obligations kept returning full pages well
/// past its total.</param>
public sealed record ExtractResult(int Total, int Fetched, int Pages, bool StoppedAtPageLimit = false);

/// <summary>
/// Reads every compliance declaration from Waste Obligations, a page at a time, with no sort and no filter, so
/// Waste Obligations orders them by id and new ones land at the end.
/// </summary>
public sealed class DeclarationExtractor(IWasteObligationsClient client) : IDeclarationExtractor
{
    private const int PageSize = ComplianceDeclarationSearch.MaximumPageSize;

    // Pages read beyond what the first page's total needs, for declarations added during the read. Past that, a run
    // that keeps getting full pages stops instead of paging forever.
    private const int PageLimitMargin = 10;

    public async Task<ExtractResult> Extract(CancellationToken cancellationToken)
    {
        int? total = null;
        var pageLimit = int.MaxValue;
        var fetched = 0;
        var pages = 0;
        int count;
        do
        {
            if (pages >= pageLimit)
                return new ExtractResult(total!.Value, fetched, pages, StoppedAtPageLimit: true);

            cancellationToken.ThrowIfCancellationRequested();
            var page = await client.SearchComplianceDeclarations(
                new ComplianceDeclarationSearch { Page = pages + 1, PageSize = PageSize },
                cancellationToken
            );
            if (total is null)
            {
                total = page.Total;
                pageLimit = (int)Math.Ceiling(page.Total / (double)PageSize) + PageLimitMargin;
            }

            count = page.ComplianceDeclarations.Count;
            fetched += count;
            pages++;
        } while (count == PageSize);

        return new ExtractResult(total.Value, fetched, pages);
    }
}
