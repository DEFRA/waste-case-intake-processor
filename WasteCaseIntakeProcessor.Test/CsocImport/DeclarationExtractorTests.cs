using NSubstitute;
using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class DeclarationExtractorTests
{
    private readonly IWasteObligationsClient _client = Substitute.For<IWasteObligationsClient>();

    [Fact]
    public async Task Extract_when_one_short_page_returns_total_and_count()
    {
        Respond(Declarations.Page(3, total: 3));

        var result = await new DeclarationExtractor(_client).Extract(TestContext.Current.CancellationToken);

        Assert.Equal(new ExtractResult(Total: 3, Fetched: 3, Pages: 1), result);
    }

    [Fact]
    public async Task Extract_when_several_pages_reads_until_the_short_page()
    {
        Respond(Declarations.Page(100, 250, 1), Declarations.Page(100, 250, 2), Declarations.Page(50, 250, 3));

        var result = await new DeclarationExtractor(_client).Extract(TestContext.Current.CancellationToken);

        Assert.Equal(new ExtractResult(Total: 250, Fetched: 250, Pages: 3), result);
        await _client
            .Received(3)
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Extract_when_last_page_is_full_reads_the_empty_page_after_it()
    {
        Respond(Declarations.Page(100, 100, 1), Declarations.Page(0, 100, 2));

        var result = await new DeclarationExtractor(_client).Extract(TestContext.Current.CancellationToken);

        Assert.Equal(new ExtractResult(Total: 100, Fetched: 100, Pages: 2), result);
    }

    [Fact]
    public async Task Extract_when_waste_obligations_is_empty_returns_zero()
    {
        Respond(Declarations.Page(0, 0));

        var result = await new DeclarationExtractor(_client).Extract(TestContext.Current.CancellationToken);

        Assert.Equal(new ExtractResult(Total: 0, Fetched: 0, Pages: 1), result);
    }

    [Fact]
    public async Task Extract_when_total_changes_during_the_read_reports_the_first_total_and_what_was_read()
    {
        Respond(Declarations.Page(100, 150, 1), Declarations.Page(49, 149, 2));

        var result = await new DeclarationExtractor(_client).Extract(TestContext.Current.CancellationToken);

        Assert.Equal(new ExtractResult(Total: 150, Fetched: 149, Pages: 2), result);
    }

    [Fact]
    public async Task Extract_when_waste_obligations_keeps_returning_full_pages_stops_at_the_page_limit()
    {
        _client
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>())
            .Returns(call => Declarations.Page(100, 150, call.Arg<ComplianceDeclarationSearch>().Page));

        var result = await new DeclarationExtractor(_client).Extract(TestContext.Current.CancellationToken);

        // ceil(150 / 100) = 2 pages expected, plus a margin of 10 for declarations added during the read.
        Assert.Equal(new ExtractResult(Total: 150, Fetched: 1200, Pages: 12, StoppedAtPageLimit: true), result);
    }

    [Fact]
    public async Task Extract_when_declarations_are_added_during_the_read_reads_them_within_the_margin()
    {
        Respond(
            Declarations.Page(100, 100, 1),
            Declarations.Page(100, 300, 2),
            Declarations.Page(100, 300, 3),
            Declarations.Page(0, 300, 4)
        );

        var result = await new DeclarationExtractor(_client).Extract(TestContext.Current.CancellationToken);

        Assert.Equal(new ExtractResult(Total: 100, Fetched: 300, Pages: 4), result);
    }

    [Fact]
    public async Task Extract_asks_for_pages_of_100_in_order_with_no_filters()
    {
        Respond(Declarations.Page(100, 150, 1), Declarations.Page(50, 150, 2));

        await new DeclarationExtractor(_client).Extract(TestContext.Current.CancellationToken);

        var searches = _client
            .ReceivedCalls()
            .Select(call => (ComplianceDeclarationSearch)call.GetArguments()[0]!)
            .ToList();
        Assert.Equal(
            [
                new ComplianceDeclarationSearch { Page = 1, PageSize = 100 },
                new ComplianceDeclarationSearch { Page = 2, PageSize = 100 },
            ],
            searches
        );
    }

    [Fact]
    public async Task Extract_when_cancelled_stops()
    {
        using var cancellation = new CancellationTokenSource();
        _client
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cancellation.Cancel();
                return Declarations.Page(100, 300, 1);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DeclarationExtractor(_client).Extract(cancellation.Token)
        );
        await _client
            .Received(1)
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>());
    }

    private void Respond(params ComplianceDeclarationsPage[] pages)
    {
        var queue = new Queue<ComplianceDeclarationsPage>(pages);
        _client
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>())
            .Returns(_ => queue.Dequeue());
    }
}
