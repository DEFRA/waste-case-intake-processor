using System.Net;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using WasteCaseIntakeProcessor.Load;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Test.Load;

public class LoadCheckerTests
{
    private static readonly ImportDefinition s_import = new(
        "Test",
        "TestCaseType",
        ["TestCaseType"],
        new Dictionary<string, IReadOnlyCollection<string>> { ["TestCaseType"] = ["ACCEPTED"] },
        "test-import",
        new ImportNoteAuthor("test-import", "Test import")
    );

    private readonly IStagingCaseStore _cases = Substitute.For<IStagingCaseStore>();
    private readonly ICaseManagementClient _client = Substitute.For<ICaseManagementClient>();

    [Fact]
    public async Task Check_when_every_case_is_loaded_in_its_state_matches_with_rows_per_total_state_and_nation()
    {
        SummaryIs(
            Summary(
                staged: Counts(2, ("ACCEPTED", 1), ("SUBMITTED", 1)),
                loaded: Counts(2, ("ACCEPTED", 1), ("SUBMITTED", 1))
            )
        );

        var check = await Checker().Check(s_import, "extract-1", Token);

        Assert.True(check.AllMatch);
        Assert.Equal(
            [
                ("total", "cases", 2, 2),
                ("state", "ACCEPTED", 1, 1),
                ("state", "SUBMITTED", 1, 1),
                ("nation", "ENGLAND", 2, 2),
            ],
            check.Rows.Select(row => (row.Dimension, row.Value, row.Expected, row.Actual))
        );
        await _cases
            .Received(1)
            .LoadSummary(s_import.CaseTypes, "extract-1", LoadChecker.MaxIds, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Check_when_a_case_isnt_loaded_doesnt_match_and_lists_it()
    {
        var notLoaded = new Dictionary<string, StagedIdList>
        {
            ["TestCaseType"] = new()
            {
                Count = 1,
                Ids = ["a"],
                Truncated = false,
            },
        };
        var mismatches = new StateMismatchList
        {
            Count = 1,
            Cases =
            [
                new StateMismatchCase
                {
                    CaseType = "TestCaseType",
                    SourceSystemId = "b",
                    State = "ACCEPTED",
                    CaseState = "SUBMITTED",
                },
            ],
            Truncated = false,
        };
        SummaryIs(
            Summary(staged: Counts(3, ("ACCEPTED", 3)), loaded: Counts(1, ("ACCEPTED", 1))) with
            {
                NotLoaded = notLoaded,
                StateMismatches = mismatches,
            }
        );

        var check = await Checker().Check(s_import, "extract-1", Token);

        Assert.False(check.AllMatch);
        Assert.Contains(
            check.Rows,
            row => row is { Dimension: "state", Value: "ACCEPTED", Expected: 3, Actual: 1, Match: false }
        );
        Assert.Same(notLoaded, check.NotLoaded);
        Assert.Same(mismatches, check.StateMismatches);
    }

    [Fact]
    public async Task Check_when_an_invalid_case_has_a_case_management_case_doesnt_match()
    {
        var loadedThenInvalid = new Dictionary<string, StagedIdList>
        {
            ["TestCaseType"] = new()
            {
                Count = 1,
                Ids = ["c"],
                Truncated = false,
            },
        };
        SummaryIs(
            Summary(staged: Counts(1, ("ACCEPTED", 1)), loaded: Counts(1, ("ACCEPTED", 1))) with
            {
                LoadedThenInvalid = loadedThenInvalid,
            }
        );

        var check = await Checker().Check(s_import, "extract-1", Token);

        Assert.False(check.AllMatch);
        Assert.Same(loadedThenInvalid, check.LoadedThenInvalid);
    }

    [Fact]
    public async Task Check_reads_case_management_totals_per_nation_as_the_import_for_information_only()
    {
        SummaryIs(Summary(staged: Counts(1, ("ACCEPTED", 1)), loaded: Counts(1, ("ACCEPTED", 1))));
        _client.CountCasesAsync("test-import", "ENGLAND", Arg.Any<CancellationToken>()).Returns(40);
        _client.CountCasesAsync("test-import", "WALES", Arg.Any<CancellationToken>()).Returns(3);
        _client.CountCasesAsync("test-import", "SCOTLAND", Arg.Any<CancellationToken>()).Returns(0);
        _client
            .CountCasesAsync("test-import", "N_IRELAND", Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Bad gateway", null, HttpStatusCode.BadGateway));

        var check = await Checker().Check(s_import, "extract-1", Token);

        Assert.True(check.AllMatch);
        Assert.Equal(
            [("ENGLAND", 40, null), ("N_IRELAND", null, "http-502"), ("SCOTLAND", 0, null), ("WALES", 3, null)],
            check
                .CaseManagementTotals.OrderBy(total => total.Key, StringComparer.Ordinal)
                .Select(total => (total.Key, total.Value.Cases, total.Value.Error))
        );
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private LoadChecker Checker() => new(_cases, _client);

    private void SummaryIs(StagedLoadSummary summary) =>
        _cases
            .LoadSummary(
                Arg.Any<IReadOnlyCollection<string>>(),
                Arg.Any<string>(),
                Arg.Any<int>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(summary);

    private static StagedLoadSummary Summary(StagedLoadCounts staged, StagedLoadCounts loaded) =>
        new()
        {
            Staged = staged,
            Loaded = loaded,
            NotLoaded = new Dictionary<string, StagedIdList>(),
            StateMismatches = new StateMismatchList
            {
                Count = 0,
                Cases = [],
                Truncated = false,
            },
            LoadedThenInvalid = new Dictionary<string, StagedIdList>(),
        };

    private static StagedLoadCounts Counts(int cases, params (string State, int Count)[] states) =>
        new()
        {
            Cases = cases,
            State = states.ToDictionary(state => state.State, state => state.Count, StringComparer.Ordinal),
            Nation = new Dictionary<string, int> { ["ENGLAND"] = cases },
        };
}
