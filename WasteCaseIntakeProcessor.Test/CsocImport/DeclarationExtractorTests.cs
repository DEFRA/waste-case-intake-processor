using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class DeclarationExtractorTests
{
    private const string RunId = "run-1";

    private readonly IWasteObligationsClient _client = Substitute.For<IWasteObligationsClient>();
    private readonly IStagingSourceRecordStore _staging = Substitute.For<IStagingSourceRecordStore>();
    private readonly IStagingRunStore _runs = Substitute.For<IStagingRunStore>();
    private readonly LogCapture<DeclarationExtractor> _log = new();
    private readonly List<ExtractCounts> _progress = [];
    private int? _totalAtEnd;
    private Exception? _totalAtEndFails;

    public DeclarationExtractorTests()
    {
        _staging
            .Upsert(Arg.Any<StagedSourceRecordWrite>(), Arg.Any<CancellationToken>())
            .Returns(StagingUpsertOutcome.Inserted);
        _runs.RenewLease(RunId, Arg.Any<ExtractCounts?>(), Arg.Any<CancellationToken>()).Returns(true);
    }

    [Fact]
    public async Task Extract_stages_each_declaration_as_received_under_the_csoc_case_type()
    {
        Respond(
            Declarations.Of(
                total: 2,
                page: 1,
                """{ "id": "aaa", "version": 3, "status": "Accepted", "obligationStatus": "Met", "audit": [{ "action": "Accepted" }] }""",
                """{ "status": "Submitted", "version": 1, "id": "bbb" }"""
            )
        );

        await Extract();

        var writes = StagedWrites();
        Assert.Equal(2, writes.Count);
        Assert.All(writes, write => Assert.Equal(CsocCaseIntakeMapper.CaseType, write.CaseType));
        Assert.All(writes, write => Assert.Equal(RunId, write.RunId));
        Assert.Equal(
            ("aaa", 3, "Accepted"),
            (writes[0].SourceSystemId, writes[0].SourceVersion, writes[0].SourceStatus)
        );
        Assert.Equal(
            ("bbb", 1, "Submitted"),
            (writes[1].SourceSystemId, writes[1].SourceVersion, writes[1].SourceStatus)
        );
        Assert.Equal(
            BsonDocument.Parse(
                """{ "id": "aaa", "version": 3, "status": "Accepted", "obligationStatus": "Met", "audit": [{ "action": "Accepted" }] }"""
            ),
            writes[0].Payload
        );
        // Waste Obligations' field order, as the payload comparison depends on it.
        Assert.Equal(["status", "version", "id"], writes[1].Payload.Names);
    }

    [Fact]
    public async Task Extract_counts_what_staging_did_with_each_declaration()
    {
        Respond(Declarations.Page(4, total: 4));
        _staging
            .Upsert(Arg.Any<StagedSourceRecordWrite>(), Arg.Any<CancellationToken>())
            .Returns(
                StagingUpsertOutcome.Inserted,
                StagingUpsertOutcome.Updated,
                StagingUpsertOutcome.Unchanged,
                StagingUpsertOutcome.Older
            );

        var counts = await Extract();

        Assert.Equal((1, 1, 1), (counts.Inserted, counts.Updated, counts.Unchanged));
        Assert.Equal(4, counts.Fetched);
    }

    [Fact]
    public async Task Extract_when_a_declaration_has_no_status_stages_it_without_one()
    {
        Respond(
            Declarations.Of(
                total: 2,
                page: 1,
                """{ "id": "aaa", "version": 1 }""",
                """{ "id": "bbb", "version": 1, "status": "Submitted" }"""
            )
        );

        var counts = await Extract();

        var writes = StagedWrites();
        Assert.Equal(["aaa", "bbb"], writes.Select(write => write.SourceSystemId));
        Assert.Null(writes[0].SourceStatus);
        Assert.Equal(BsonDocument.Parse("""{ "id": "aaa", "version": 1 }"""), writes[0].Payload);
        Assert.Equal((2, 2), (counts.Fetched, counts.Inserted));
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task Extract_when_one_short_page_returns_the_counts()
    {
        Respond(Declarations.Page(3, total: 3));

        var counts = await Extract();

        Assert.Equal(
            new ExtractCounts
            {
                TotalAtStart = 3,
                TotalAtEnd = 3,
                Fetched = 3,
                Pages = 1,
                Inserted = 3,
            },
            counts
        );
    }

    [Fact]
    public async Task Extract_when_several_pages_reads_until_the_short_page()
    {
        Respond(Declarations.Page(100, 250, 1), Declarations.Page(100, 250, 2), Declarations.Page(50, 250, 3));

        var counts = await Extract();

        Assert.Equal((250, 250, 3), (counts.TotalAtStart, counts.Fetched, counts.Pages));
        await _staging.Received(250).Upsert(Arg.Any<StagedSourceRecordWrite>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Extract_when_last_page_is_full_reads_the_empty_page_after_it()
    {
        Respond(Declarations.Page(100, 100, 1), Declarations.Page(0, 100, 2));

        var counts = await Extract();

        Assert.Equal((100, 100, 2), (counts.TotalAtStart, counts.Fetched, counts.Pages));
    }

    [Fact]
    public async Task Extract_when_waste_obligations_is_empty_returns_zero()
    {
        Respond(Declarations.Page(0, 0));

        var counts = await Extract();

        Assert.Equal((0, 0, 1), (counts.TotalAtStart, counts.Fetched, counts.Pages));
    }

    [Fact]
    public async Task Extract_when_total_changes_during_the_read_reports_both_totals_and_what_was_read()
    {
        Respond(Declarations.Page(100, 150, 1), Declarations.Page(49, 149, 2));
        _totalAtEnd = 148;

        var counts = await Extract();

        Assert.Equal((150, 148, 149), (counts.TotalAtStart, counts.TotalAtEnd, counts.Fetched));
    }

    [Fact]
    public async Task Extract_when_waste_obligations_keeps_returning_full_pages_stops_at_the_page_limit()
    {
        _client
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>())
            .Returns(call => Declarations.Page(100, 150, call.Arg<ComplianceDeclarationSearch>().Page));

        var counts = await Extract();

        // ceil(150 / 100) = 2 pages expected, plus a margin of 10 for declarations added during the read.
        Assert.Equal(
            (150, 1200, 12, true),
            (counts.TotalAtStart, counts.Fetched, counts.Pages, counts.StoppedAtPageLimit)
        );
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

        var counts = await Extract();

        Assert.Equal((100, 300, 300, 4), (counts.TotalAtStart, counts.TotalAtEnd, counts.Fetched, counts.Pages));
        Assert.False(counts.StoppedAtPageLimit);
    }

    [Fact]
    public async Task Extract_when_reading_the_total_at_the_end_fails_still_returns_the_counts_without_it()
    {
        Respond(Declarations.Page(3, total: 3));
        _totalAtEndFails = new HttpRequestException(
            "Response status code does not indicate success: 503",
            null,
            System.Net.HttpStatusCode.ServiceUnavailable
        );

        var counts = await Extract();

        Assert.Equal((3, null, 3, 3), (counts.TotalAtStart, counts.TotalAtEnd, counts.Fetched, counts.Inserted));
        var warning = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains(RunId, warning.Message, StringComparison.Ordinal);
        Assert.Contains("503", warning.Message, StringComparison.Ordinal);
        Assert.IsType<HttpRequestException>(warning.Exception);
    }

    [Fact]
    public async Task Extract_when_cancelled_while_reading_the_total_at_the_end_stops()
    {
        using var cancellation = new CancellationTokenSource();
        _client
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (call.Arg<ComplianceDeclarationSearch>().PageSize != 1)
                    return Declarations.Page(3, total: 3);

                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Extractor().Extract(RunId, null, cancellation.Token)
        );
        await _staging.Received(3).Upsert(Arg.Any<StagedSourceRecordWrite>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Extract_asks_for_pages_of_100_in_order_with_no_filters_then_reads_the_total_again()
    {
        Respond(Declarations.Page(100, 150, 1), Declarations.Page(50, 150, 2));

        await Extract();

        var searches = _client
            .ReceivedCalls()
            .Select(call => (ComplianceDeclarationSearch)call.GetArguments()[0]!)
            .ToList();
        Assert.Equal(
            [
                new ComplianceDeclarationSearch { Page = 1, PageSize = 100 },
                new ComplianceDeclarationSearch { Page = 2, PageSize = 100 },
                new ComplianceDeclarationSearch { Page = 1, PageSize = 1 },
            ],
            searches
        );
    }

    [Fact]
    public async Task Extract_renews_the_lease_after_each_page_and_reports_progress()
    {
        Respond(Declarations.Page(100, 150, 1), Declarations.Page(50, 150, 2));

        await Extract();

        await _runs.Received(2).RenewLease(RunId, Arg.Any<ExtractCounts?>(), Arg.Any<CancellationToken>());
        Assert.Equal([100, 150, 150], _progress.Select(progress => progress.Fetched));
        Assert.Null(_progress[0].TotalAtEnd);
        Assert.Equal(150, _progress[^1].TotalAtEnd);
    }

    [Fact]
    public async Task Extract_saves_the_counts_so_far_each_time_it_renews_the_lease()
    {
        Respond(Declarations.Page(100, 150, 1), Declarations.Page(50, 150, 2));

        await Extract();

        var saved = _runs
            .ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IStagingRunStore.RenewLease))
            .Select(call => (ExtractCounts)call.GetArguments()[1]!)
            .ToList();
        Assert.Equal(
            [(150, 0, 0), (150, 100, 1)],
            saved.Select(counts => (counts.TotalAtStart, counts.Fetched, counts.Pages))
        );
        Assert.Equal(100, saved[1].Inserted);
    }

    [Fact]
    public async Task Extract_when_the_lease_was_lost_stops_reading()
    {
        Respond(Declarations.Page(100, 300, 1), Declarations.Page(100, 300, 2));
        _runs.RenewLease(RunId, Arg.Any<ExtractCounts?>(), Arg.Any<CancellationToken>()).Returns(false);

        var exception = await Assert.ThrowsAsync<StagingRunLostException>(Extract);

        Assert.Contains(RunId, exception.Message, StringComparison.Ordinal);
        await _client
            .Received(1)
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Extract_when_the_lease_was_lost_stages_nothing_from_the_page_it_just_read()
    {
        // A run that another start has taken over must not write the page it read: the other run may already have
        // staged newer versions of those records.
        Respond(Declarations.Page(3, total: 3));
        _runs.RenewLease(RunId, Arg.Any<ExtractCounts?>(), Arg.Any<CancellationToken>()).Returns(false);

        await Assert.ThrowsAsync<StagingRunLostException>(Extract);

        await _staging.DidNotReceiveWithAnyArgs().Upsert(default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Extract_when_staging_fails_stops_with_the_error()
    {
        Respond(Declarations.Page(3, total: 3));
        _staging
            .Upsert(Arg.Any<StagedSourceRecordWrite>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException("Mongo is unreachable."));

        await Assert.ThrowsAsync<TimeoutException>(Extract);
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
            Extractor().Extract(RunId, null, cancellation.Token)
        );
        await _client
            .Received(1)
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>());
    }

    private Task<ExtractCounts> Extract() =>
        Extractor().Extract(RunId, new Recorder(_progress), TestContext.Current.CancellationToken);

    private DeclarationExtractor Extractor() => new(_client, _staging, _runs, _log);

    private List<StagedSourceRecordWrite> StagedWrites() =>
        [
            .. _staging
                .ReceivedCalls()
                .Where(call => call.GetMethodInfo().Name == nameof(IStagingSourceRecordStore.Upsert))
                .Select(call => (StagedSourceRecordWrite)call.GetArguments()[0]!),
        ];

    // The pages in order; the read of the total at the end (page size 1) gets the last page's total, unless set or
    // made to fail.
    private void Respond(params ComplianceDeclarationsPage[] pages)
    {
        var queue = new Queue<ComplianceDeclarationsPage>(pages);
        _client
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (call.Arg<ComplianceDeclarationSearch>().PageSize != 1)
                    return queue.Dequeue();

                if (_totalAtEndFails is not null)
                    throw _totalAtEndFails;

                return Declarations.Page(0, _totalAtEnd ?? pages[^1].Total);
            });
    }

    private sealed class Recorder(List<ExtractCounts> progress) : IProgress<ExtractCounts>
    {
        public void Report(ExtractCounts value) => progress.Add(value);
    }
}
