using Microsoft.Extensions.Logging;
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
    private readonly IStagingCaseStore _cases = Substitute.For<IStagingCaseStore>();
    private readonly IStagingRunStore _runs = Substitute.For<IStagingRunStore>();
    private readonly LogCapture<DeclarationExtractor> _log = new();
    private readonly List<ExtractCounts> _progress = [];
    private int? _totalAtEnd;
    private Exception? _totalAtEndFails;

    public DeclarationExtractorTests()
    {
        _cases.Upsert(Arg.Any<StagedCaseWrite>(), Arg.Any<CancellationToken>()).Returns(StagingUpsertOutcome.Inserted);
        _runs.RenewLease(RunId, Arg.Any<ExtractCounts?>(), Arg.Any<CancellationToken>()).Returns(true);
    }

    [Fact]
    public async Task Extract_stages_the_case_each_declaration_becomes_under_the_run()
    {
        Respond(Declarations.Of(total: 2, page: 1, Valid("aaa", 3, "Accepted"), Valid("bbb", 1, "Submitted")));

        await Extract();

        var writes = StagedWrites();
        Assert.Equal(2, writes.Count);
        Assert.All(writes, write => Assert.Equal(CsocCaseIntakeMapper.CaseType, write.CaseType));
        Assert.All(writes, write => Assert.Equal(RunId, write.RunId));
        Assert.All(writes, write => Assert.Equal(StagedCaseStatus.Pending, write.Status));
        Assert.Equal(
            [("aaa", 3, "ACCEPTED"), ("bbb", 1, "SUBMITTED")],
            writes.Select(write => (write.SourceSystemId, write.SourceVersion, write.State))
        );
        Assert.NotNull(writes[0].DecisionNote);
        Assert.Null(writes[1].DecisionNote);
    }

    [Fact]
    public async Task Extract_stages_and_counts_both_cases_of_a_declaration_accepted_then_cancelled()
    {
        Respond(Declarations.Of(total: 2, page: 1, CancelledAfterAcceptance("aaa", 5), Valid("bbb", 1, "Submitted")));

        var counts = await Extract();

        var writes = StagedWrites();
        Assert.Equal(
            [
                ("aaa", CsocCaseIntakeMapper.CaseType, "ACCEPTED"),
                ("aaa", CsocCaseIntakeMapper.CancelledAfterAcceptanceCaseType, "CANCELLED"),
                ("bbb", CsocCaseIntakeMapper.CaseType, "SUBMITTED"),
            ],
            writes.Select(write => (write.SourceSystemId, write.CaseType, write.State))
        );
        Assert.Equal((2, 3, 3, 0), (counts.Fetched, counts.Inserted, counts.Pending, counts.Invalid));
        Assert.Equal(1, counts.Tallies!["cancelledAfterAcceptance"]["Cancelled"]);
    }

    [Fact]
    public async Task Extract_doesnt_tally_a_declaration_accepted_then_cancelled_that_cant_become_its_cases()
    {
        var incomplete = CancelledAfterAcceptance("aaa", 5)
            .Replace("\"user\": { \"email\": \"first@ea.test\" }", "\"user\": {}", StringComparison.Ordinal);
        Respond(Declarations.Of(total: 1, page: 1, incomplete));

        var counts = await Extract();

        Assert.Equal((0, 1), (counts.Pending, counts.Invalid));
        Assert.Empty(counts.Tallies!["cancelledAfterAcceptance"]);
        Assert.Equal(1, counts.Tallies["invalidStatus"]["Cancelled"]);
    }

    [Fact]
    public async Task Extract_stages_a_declaration_that_cant_become_a_case_as_invalid_and_carries_on()
    {
        Respond(Declarations.Of(total: 2, page: 1, """{ "id": "aaa", "version": 1 }""", Valid("bbb", 1, "Submitted")));

        var counts = await Extract();

        var writes = StagedWrites();
        Assert.Equal(["aaa", "bbb"], writes.Select(write => write.SourceSystemId));
        Assert.Equal("missing-status", writes[0].InvalidReason);
        Assert.Equal((2, 1, 1), (counts.Fetched, counts.Pending, counts.Invalid));
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task Extract_counts_what_cases_did_with_each_case_and_leaves_out_older_ones()
    {
        Respond(
            Declarations.Of(
                total: 4,
                page: 1,
                Valid("a", 1, "Submitted"),
                Valid("b", 1, "Submitted"),
                """{ "id": "c", "version": 1 }""",
                Valid("d", 1, "Submitted")
            )
        );
        _cases
            .Upsert(Arg.Any<StagedCaseWrite>(), Arg.Any<CancellationToken>())
            .Returns(
                StagingUpsertOutcome.Inserted,
                StagingUpsertOutcome.Updated,
                StagingUpsertOutcome.Unchanged,
                StagingUpsertOutcome.Older
            );

        var counts = await Extract();

        Assert.Equal((1, 1, 1), (counts.Inserted, counts.Updated, counts.Unchanged));
        Assert.Equal((2, 1), (counts.Pending, counts.Invalid));
        Assert.Equal(4, counts.Fetched);
    }

    [Fact]
    public async Task Extract_tallies_every_declaration_it_reads_including_older_and_invalid_ones()
    {
        Respond(
            Declarations.Of(
                total: 3,
                page: 1,
                Valid("a", 1, "Accepted"),
                """{ "id": "b", "version": 1, "status": "Cancelled" }""",
                Valid("c", 1, "Submitted")
            )
        );
        _cases
            .Upsert(Arg.Any<StagedCaseWrite>(), Arg.Any<CancellationToken>())
            .Returns(StagingUpsertOutcome.Older, StagingUpsertOutcome.Inserted, StagingUpsertOutcome.Inserted);

        var counts = await Extract();

        var tallies = counts.Tallies!;
        Assert.Equal(1, tallies["status"]["Accepted"]);
        Assert.Equal(1, tallies["status"]["Cancelled"]);
        Assert.Equal(1, tallies["status"]["Submitted"]);
        Assert.Equal(2, tallies["regulator"]["Environment Agency"]);
        Assert.Equal(1, tallies["regulator"]["missing"]);
        Assert.Equal(3, tallies["obligationYear"].Values.Sum());
        Assert.Equal(1, Assert.Single(tallies["invalidStatus"], count => count.Key == "Cancelled").Value);
        Assert.Single(tallies["invalidStatus"]);
    }

    [Fact]
    public async Task Extract_saves_the_tallies_so_far_with_the_counts_each_time_it_renews_the_lease()
    {
        Respond(Declarations.Page(100, 150, 1), Declarations.Page(50, 150, 2));

        await Extract();

        var saved = _runs
            .ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IStagingRunStore.RenewLease))
            .Select(call => (ExtractCounts)call.GetArguments()[1]!)
            .ToList();
        Assert.Equal(
            [0, 100, 150],
            saved.Select(counts => counts.Tallies?["status"].GetValueOrDefault("Submitted") ?? 0)
        );
    }

    [Fact]
    public async Task Extract_after_a_complete_read_renews_the_lease_and_marks_the_cases_it_did_not_see()
    {
        Respond(Declarations.Page(3, total: 3));
        _cases.MarkNotSeen(CsocCaseIntakeMapper.ImportCaseTypes, RunId, Arg.Any<CancellationToken>()).Returns(2);

        var counts = await Extract();

        Assert.Equal(2, counts.DeletedInSource);
        Assert.Equal(2, _progress[^1].DeletedInSource);
        Received.InOrder(() =>
        {
            _runs.RenewLease(
                RunId,
                Arg.Is<ExtractCounts?>(saved => saved!.TotalAtEnd == 3),
                Arg.Any<CancellationToken>()
            );
            _cases.MarkNotSeen(CsocCaseIntakeMapper.ImportCaseTypes, RunId, Arg.Any<CancellationToken>());
        });
    }

    public static TheoryData<string> IncompleteReads =>
        ["page limit", "no total at end", "total changed", "read fewer"];

    [Theory]
    [MemberData(nameof(IncompleteReads))]
    public async Task Extract_after_an_incomplete_read_marks_nothing(string cause)
    {
        switch (cause)
        {
            case "page limit":
                _client
                    .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>())
                    .Returns(call => Declarations.Page(100, 150, call.Arg<ComplianceDeclarationSearch>().Page));
                break;
            case "no total at end":
                Respond(Declarations.Page(3, total: 3));
                _totalAtEndFails = new HttpRequestException("unavailable");
                break;
            case "total changed":
                Respond(Declarations.Page(3, total: 3));
                _totalAtEnd = 4;
                break;
            default:
                Respond(Declarations.Page(3, total: 4));
                _totalAtEnd = 4;
                break;
        }

        var counts = await Extract();

        Assert.NotNull(DeclarationExtractor.IncompleteReason(counts));
        Assert.Null(counts.DeletedInSource);
        await _cases.DidNotReceiveWithAnyArgs().MarkNotSeen(default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Extract_when_the_lease_was_lost_before_marking_marks_nothing()
    {
        Respond(Declarations.Page(3, total: 3));
        _runs
            .RenewLease(RunId, Arg.Is<ExtractCounts?>(saved => saved!.TotalAtEnd != null), Arg.Any<CancellationToken>())
            .Returns(false);

        await Assert.ThrowsAsync<StagingRunLostException>(Extract);

        await _cases.DidNotReceiveWithAnyArgs().MarkNotSeen(default!, default!, TestContext.Current.CancellationToken);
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
                Invalid = 3,
                DeletedInSource = 0,
            },
            counts with
            {
                Tallies = null,
            }
        );
        Assert.Equal(3, counts.Tallies!["status"]["Submitted"]);
    }

    [Fact]
    public async Task Extract_when_several_pages_reads_until_the_short_page()
    {
        Respond(Declarations.Page(100, 250, 1), Declarations.Page(100, 250, 2), Declarations.Page(50, 250, 3));

        var counts = await Extract();

        Assert.Equal((250, 250, 3), (counts.TotalAtStart, counts.Fetched, counts.Pages));
        await _cases.Received(250).Upsert(Arg.Any<StagedCaseWrite>(), Arg.Any<CancellationToken>());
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
        await _cases.Received(3).Upsert(Arg.Any<StagedCaseWrite>(), Arg.Any<CancellationToken>());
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
    public async Task Extract_renews_the_lease_after_each_page_and_before_marking_and_reports_progress()
    {
        Respond(Declarations.Page(100, 150, 1), Declarations.Page(50, 150, 2));

        await Extract();

        await _runs.Received(3).RenewLease(RunId, Arg.Any<ExtractCounts?>(), Arg.Any<CancellationToken>());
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
            [(150, 0, 0), (150, 100, 1), (150, 150, 2)],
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

        await _cases.DidNotReceiveWithAnyArgs().Upsert(default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Extract_when_cases_fails_stops_with_the_error()
    {
        Respond(Declarations.Page(3, total: 3));
        _cases
            .Upsert(Arg.Any<StagedCaseWrite>(), Arg.Any<CancellationToken>())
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

    private DeclarationExtractor Extractor() => new(_client, _cases, _runs, _log);

    private List<StagedCaseWrite> StagedWrites() =>
        [
            .. _cases
                .ReceivedCalls()
                .Where(call => call.GetMethodInfo().Name == nameof(IStagingCaseStore.Upsert))
                .Select(call => (StagedCaseWrite)call.GetArguments()[0]!),
        ];

    // A declaration that becomes a case: every field the mapper and the decision note need.
    private static string Valid(string id, int version, string status) =>
        $$"""
            {
              "id": "{{id}}", "version": {{version}}, "created": "2025-11-03T09:15:00Z", "status": "{{status}}",
              "obligationYear": 2026,
              "organisation": {
                "id": "5dbef606-3611-42f4-b39f-cad828badc12", "registrationType": "DirectProducer",
                "regulator": "Environment Agency", "name": "Acme Packaging Ltd"
              },
              "audit": [
                { "action": "Submitted", "timestamp": "2025-11-03T09:15:00Z", "user": { "email": "producer@acme.test" } },
                { "action": "Accepted", "timestamp": "2026-02-10T14:30:00Z", "user": { "email": "regulator@ea.test" } }
              ]
            }
            """;

    // A declaration accepted and then cancelled: it becomes two cases.
    private static string CancelledAfterAcceptance(string id, int version) =>
        $$"""
            {
              "id": "{{id}}", "version": {{version}}, "created": "2025-11-03T09:15:00Z", "status": "Cancelled",
              "obligationYear": 2026,
              "organisation": {
                "id": "5dbef606-3611-42f4-b39f-cad828badc12", "registrationType": "DirectProducer",
                "regulator": "Environment Agency", "name": "Acme Packaging Ltd"
              },
              "audit": [
                {
                  "action": "Submitted", "timestamp": "2025-11-03T09:15:00Z",
                  "user": { "email": "producer@acme.test" }
                },
                { "action": "Accepted", "timestamp": "2026-02-10T14:30:00Z", "user": { "email": "first@ea.test" } },
                {
                  "action": "Cancelled", "timestamp": "2026-03-02T08:00:00Z", "user": { "email": "second@ea.test" },
                  "reason": "Paid twice"
                }
              ]
            }
            """;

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
