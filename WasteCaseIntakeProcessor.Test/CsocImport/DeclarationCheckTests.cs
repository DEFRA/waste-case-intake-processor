using NSubstitute;
using NSubstitute.ExceptionExtensions;
using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class DeclarationCheckTests
{
    private const string RunId = "run-7";

    private readonly IWasteObligationsClient _client = Substitute.For<IWasteObligationsClient>();
    private readonly IStagingCaseStore _cases = Substitute.For<IStagingCaseStore>();
    private readonly Dictionary<string, int> _wasteObligationsTotals = new(StringComparer.Ordinal);

    public DeclarationCheckTests()
    {
        _client
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>())
            .Returns(call =>
                Declarations.Page(
                    0,
                    _wasteObligationsTotals.GetValueOrDefault(Key(call.Arg<ComplianceDeclarationSearch>()))
                )
            );
        _cases
            .CountRun(CsocCaseIntakeMapper.ImportCaseTypes, RunId, Arg.Any<CancellationToken>())
            .Returns(Staged(cases: 10, ("SUBMITTED", 6), ("ACCEPTED", 3), ("CANCELLED", 1)));
        CountRunOf(CsocCaseIntakeMapper.CaseType)
            .Returns(Staged(cases: 10, ("SUBMITTED", 6), ("ACCEPTED", 3), ("CANCELLED", 1)));
        _cases
            .InvalidIds(CsocCaseIntakeMapper.ImportCaseTypes, DeclarationCheck.MaxIds, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, StagedIdList>());
    }

    [Fact]
    public async Task Check_when_waste_obligations_the_read_and_staging_agree_every_row_matches()
    {
        WasteObligationsHas(
            ("status=Submitted", 6),
            ("status=Accepted", 3),
            ("status=Cancelled", 1),
            ("registrationType=DirectProducer", 7),
            ("registrationType=ComplianceScheme", 3),
            ("country=GB-ENG", 8),
            ("country=GB-WLS", 1),
            ("obligationYear=2025", 4),
            ("obligationYear=2026", 6)
        );

        var check = await Check(Read());

        Assert.True(check.AllMatch);
        Assert.Equal(
            [
                ("total", "all", 10, 10),
                ("status", "Submitted", 6, 6),
                ("status", "Accepted", 3, 3),
                ("status", "Cancelled", 1, 1),
                ("status", "other", 0, 0),
                ("registrationType", "DirectProducer", 7, 7),
                ("registrationType", "ComplianceScheme", 3, 3),
                ("registrationType", "other", 0, 0),
                ("country", "GB-ENG", 8, 8),
                ("country", "GB-NIR", 0, 0),
                ("country", "GB-SCT", 0, 0),
                ("country", "GB-WLS", 1, 1),
                ("country", "other", 1, 1),
                ("obligationYear", "2025", 4, 4),
                ("obligationYear", "2026", 6, 6),
                ("obligationYear", "other", 0, 0),
                ("staged", "cases", 10, 10),
                ("state", "SUBMITTED", 6, 6),
                ("state", "ACCEPTED", 3, 3),
                ("state", "CANCELLED", 1, 1),
                ("state", "CANCELLED_AFTER_REOPEN", 0, 0),
            ],
            check.Rows.Select(row => (row.Dimension, row.Value, row.Expected, row.Actual))
        );
        Assert.All(check.Rows, row => Assert.True(row.Match));
    }

    [Fact]
    public async Task Check_when_one_value_differs_flags_only_that_row_and_its_remainder()
    {
        WasteObligationsHas(
            ("status=Submitted", 6),
            ("status=Accepted", 4),
            ("status=Cancelled", 1),
            ("registrationType=DirectProducer", 7),
            ("registrationType=ComplianceScheme", 3),
            ("country=GB-ENG", 8),
            ("country=GB-WLS", 1),
            ("obligationYear=2025", 4),
            ("obligationYear=2026", 6)
        );

        var check = await Check(Read());

        Assert.False(check.AllMatch);
        Assert.Equal(
            [("status", "Accepted", 4, 3), ("status", "other", -1, 0)],
            check.Rows.Where(row => !row.Match).Select(row => (row.Dimension, row.Value, row.Expected, row.Actual))
        );
    }

    [Fact]
    public async Task Check_counts_missing_and_unknown_values_in_the_remainder_row()
    {
        WasteObligationsHas(("status=Submitted", 8));
        var read = Read() with
        {
            Tallies = Tallies(
                status: [("Submitted", 8), ("missing", 1), ("unknown", 1)],
                registrationType: [("missing", 10)],
                country: [("missing", 10)],
                obligationYear: [("missing", 10)]
            ),
        };

        var check = await Check(read);

        var status = check.Rows.Where(row => row.Dimension == "status").ToList();
        Assert.Equal(("other", 2, 2), (status[^1].Value, status[^1].Expected, status[^1].Actual));
        Assert.All(status, row => Assert.True(row.Match));
        Assert.DoesNotContain(check.Rows, row => row.Dimension == "obligationYear" && row.Value != "other");
    }

    [Fact]
    public async Task Check_when_the_run_staged_fewer_cases_than_it_read_flags_the_staged_row()
    {
        _cases
            .CountRun(CsocCaseIntakeMapper.ImportCaseTypes, RunId, Arg.Any<CancellationToken>())
            .Returns(Staged(cases: 9, ("SUBMITTED", 6), ("ACCEPTED", 3), ("CANCELLED", 1)));

        var check = await Check(Read());

        var staged = Assert.Single(check.Rows, row => row.Dimension == "staged");
        Assert.Equal(("cases", 10, 9, false), (staged.Value, staged.Expected, staged.Actual, staged.Match));
        Assert.False(check.AllMatch);
    }

    [Fact]
    public async Task Check_compares_pending_cases_per_state_with_the_declarations_read_less_the_invalid_ones()
    {
        var read = Read() with
        {
            Tallies = Tallies(
                status: [("Submitted", 6), ("Accepted", 3), ("Cancelled", 1)],
                registrationType: [("DirectProducer", 7), ("ComplianceScheme", 3)],
                country: [("GB-ENG", 8), ("GB-WLS", 1), ("missing", 1)],
                obligationYear: [("2025", 4), ("2026", 6)],
                invalidStatus: [("Accepted", 1)]
            ),
        };
        _cases
            .CountRun(CsocCaseIntakeMapper.ImportCaseTypes, RunId, Arg.Any<CancellationToken>())
            .Returns(Staged(cases: 10, ("SUBMITTED", 6), ("ACCEPTED", 2), ("CANCELLED", 1)));

        var matching = await Check(read);

        Assert.Equal(
            [
                ("SUBMITTED", 6, 6, true),
                ("ACCEPTED", 2, 2, true),
                ("CANCELLED", 1, 1, true),
                ("CANCELLED_AFTER_REOPEN", 0, 0, true),
            ],
            matching
                .Rows.Where(row => row.Dimension == "state")
                .Select(row => (row.Value, row.Expected, row.Actual, row.Match))
        );

        // A declaration read as Submitted staged in the wrong state.
        _cases
            .CountRun(CsocCaseIntakeMapper.ImportCaseTypes, RunId, Arg.Any<CancellationToken>())
            .Returns(Staged(cases: 10, ("SUBMITTED", 5), ("ACCEPTED", 3), ("CANCELLED", 1)));

        var wrong = await Check(read);

        Assert.False(wrong.AllMatch);
        Assert.Equal(
            [("SUBMITTED", 6, 5), ("ACCEPTED", 2, 3)],
            wrong
                .Rows.Where(row => row.Dimension == "state" && !row.Match)
                .Select(row => (row.Value, row.Expected, row.Actual))
        );
    }

    [Fact]
    public async Task Check_expects_one_case_in_cancelled_after_reopen_for_each_declaration_accepted_then_cancelled()
    {
        WasteObligationsHas(
            ("status=Submitted", 4),
            ("status=Accepted", 2),
            ("status=Cancelled", 4),
            ("registrationType=DirectProducer", 7),
            ("registrationType=ComplianceScheme", 3),
            ("country=GB-ENG", 8),
            ("country=GB-WLS", 1),
            ("obligationYear=2025", 4),
            ("obligationYear=2026", 6)
        );
        // Of the 4 cancelled: 1 can't become a case, 2 were accepted first, 1 wasn't.
        var read = Read() with
        {
            Tallies = Tallies(
                status: [("Submitted", 4), ("Accepted", 2), ("Cancelled", 4)],
                registrationType: [("DirectProducer", 7), ("ComplianceScheme", 3)],
                country: [("GB-ENG", 8), ("GB-WLS", 1), ("missing", 1)],
                obligationYear: [("2025", 4), ("2026", 6)],
                invalidStatus: [("Cancelled", 1)],
                cancelledAfterAcceptance: [("Cancelled", 2)]
            ),
        };
        _cases
            .CountRun(CsocCaseIntakeMapper.ImportCaseTypes, RunId, Arg.Any<CancellationToken>())
            .Returns(
                Staged(cases: 10, ("SUBMITTED", 4), ("ACCEPTED", 2), ("CANCELLED", 1), ("CANCELLED_AFTER_REOPEN", 2))
            );

        var check = await Check(read);

        Assert.True(check.AllMatch);
        Assert.Equal(
            [
                ("staged", "cases", 10, 10),
                ("state", "SUBMITTED", 4, 4),
                ("state", "ACCEPTED", 2, 2),
                ("state", "CANCELLED", 1, 1),
                ("state", "CANCELLED_AFTER_REOPEN", 2, 2),
            ],
            check
                .Rows.Where(row => row.Dimension is "staged" or "state")
                .Select(row => (row.Dimension, row.Value, row.Expected, row.Actual))
        );
        // One pending case per valid declaration: the 10 read less the 1 invalid.
        Assert.Equal(9, check.Rows.Where(row => row.Dimension == "state").Sum(row => row.Expected));

        // The accepted-then-cancelled declarations staged as plain cancelled cases.
        _cases
            .CountRun(CsocCaseIntakeMapper.ImportCaseTypes, RunId, Arg.Any<CancellationToken>())
            .Returns(Staged(cases: 10, ("SUBMITTED", 4), ("ACCEPTED", 2), ("CANCELLED", 3)));

        var wrong = await Check(read);

        Assert.False(wrong.AllMatch);
        Assert.Equal(
            [("CANCELLED", 1, 3), ("CANCELLED_AFTER_REOPEN", 2, 0)],
            wrong
                .Rows.Where(row => row.Dimension == "state" && !row.Match)
                .Select(row => (row.Value, row.Expected, row.Actual))
        );
    }

    [Fact]
    public async Task Check_carries_the_staged_counts_of_the_csoc_case_type_only()
    {
        var csoc = Staged(cases: 10, ("SUBMITTED", 6), ("ACCEPTED", 3), ("CANCELLED_AFTER_REOPEN", 1));
        CountRunOf(CsocCaseIntakeMapper.CaseType).Returns(csoc);

        var check = await Check(Read());

        Assert.Equal(["CSoC"], check.StagedByCaseType.Keys);
        Assert.Same(csoc, check.StagedByCaseType["CSoC"]);
    }

    [Fact]
    public async Task Check_asks_waste_obligations_for_totals_only_with_page_size_1_one_filter_at_a_time_and_never_by_regulator()
    {
        await Check(Read());

        var searches = _client
            .ReceivedCalls()
            .Select(call => (ComplianceDeclarationSearch)call.GetArguments()[0]!)
            .ToList();
        Assert.Equal(11, searches.Count);
        Assert.All(searches, search => Assert.Equal((1, 1), (search.Page, search.PageSize)));
        Assert.All(searches, search =>
            Assert.Equal(
                1,
                new object?[] { search.Status, search.ObligationYear, search.RegistrationType, search.Country }.Count(
                    filter => filter is not null
                )
            )
        );
        Assert.Equal(
            [2025, 2026],
            searches.Where(search => search.ObligationYear is not null).Select(s => s.ObligationYear!.Value)
        );
    }

    [Fact]
    public async Task Check_carries_the_staged_counts_and_the_invalid_ids()
    {
        var ids = new Dictionary<string, StagedIdList>
        {
            ["deleted-in-source"] = new()
            {
                Count = 1,
                Ids = ["gone"],
                Truncated = false,
            },
        };
        _cases.InvalidIds(CsocCaseIntakeMapper.ImportCaseTypes, 1000, Arg.Any<CancellationToken>()).Returns(ids);

        var check = await Check(Read());

        Assert.Equal(10, check.Staged.Cases);
        Assert.Same(ids, check.InvalidIds);
        Assert.Equal(1000, DeclarationCheck.MaxIds);
    }

    [Fact]
    public async Task Check_when_waste_obligations_fails_throws()
    {
        _client
            .SearchComplianceDeclarations(Arg.Any<ComplianceDeclarationSearch>(), Arg.Any<CancellationToken>())
            .Throws(new HttpRequestException("unavailable", null, System.Net.HttpStatusCode.ServiceUnavailable));

        await Assert.ThrowsAsync<HttpRequestException>(() => Check(Read()));
    }

    private Task<StagingCheck> Check(ExtractCounts counts) =>
        new DeclarationCheck(_client, _cases).Check(RunId, counts, TestContext.Current.CancellationToken);

    private void WasteObligationsHas(params (string Filter, int Total)[] totals)
    {
        foreach (var (filter, total) in totals)
            _wasteObligationsTotals[filter] = total;
    }

    // Ten declarations read: 6 submitted, 3 accepted, 1 cancelled; 7 direct producers; 8 in England, 1 in Wales and 1
    // with no country; 4 for 2025 and 6 for 2026.
    private static ExtractCounts Read() =>
        new()
        {
            TotalAtStart = 10,
            TotalAtEnd = 10,
            Fetched = 10,
            Pages = 1,
            Tallies = Tallies(
                status: [("Submitted", 6), ("Accepted", 3), ("Cancelled", 1)],
                registrationType: [("DirectProducer", 7), ("ComplianceScheme", 3)],
                country: [("GB-ENG", 8), ("GB-WLS", 1), ("missing", 1)],
                obligationYear: [("2025", 4), ("2026", 6)]
            ),
        };

    private static Dictionary<string, IReadOnlyDictionary<string, int>> Tallies(
        (string, int)[] status,
        (string, int)[] registrationType,
        (string, int)[] country,
        (string, int)[] obligationYear,
        (string, int)[]? invalidStatus = null,
        (string, int)[]? cancelledAfterAcceptance = null
    ) =>
        new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal)
        {
            ["invalidStatus"] = Counts(invalidStatus ?? []),
            ["cancelledAfterAcceptance"] = Counts(cancelledAfterAcceptance ?? []),
            ["status"] = Counts(status),
            ["registrationType"] = Counts(registrationType),
            ["country"] = Counts(country),
            ["obligationYear"] = Counts(obligationYear),
            ["regulator"] = Counts([("Environment Agency", 10)]),
        };

    // The store's count of one case type for the run.
    private Task<StagedRunCounts> CountRunOf(string caseType) =>
        _cases.CountRun(
            Arg.Is<IReadOnlyCollection<string>>(caseTypes => caseTypes.SequenceEqual(new[] { caseType })),
            RunId,
            Arg.Any<CancellationToken>()
        );

    private static Dictionary<string, int> Counts((string Value, int Count)[] counts) =>
        counts.ToDictionary(count => count.Value, count => count.Count, StringComparer.Ordinal);

    private static StagedRunCounts Staged(int cases, params (string Value, int Count)[] states) =>
        new()
        {
            Cases = cases,
            Status = new Dictionary<string, int> { ["Pending"] = cases },
            State = Counts(states),
            InvalidReason = new Dictionary<string, int>(),
            Nation = new Dictionary<string, int>(),
        };

    private static string Key(ComplianceDeclarationSearch search) =>
        search switch
        {
            { Status: { } status } => $"status={status}",
            { RegistrationType: { } type } => $"registrationType={type}",
            { Country: { } country } => $"country={BusinessCountryCodes.For(country)}",
            { ObligationYear: { } year } => $"obligationYear={year}",
            _ => "none",
        };
}
