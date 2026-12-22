using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using WasteCaseIntakeProcessor.Load;
using WasteCaseIntakeProcessor.Staging;
using WasteCaseIntakeProcessor.Startup;
using WasteCaseIntakeProcessor.Test.CsocImport;

namespace WasteCaseIntakeProcessor.Test.Load;

public class LoadBackgroundServiceTests
{
    private static readonly ImportDefinition s_import = new(
        "Test",
        "TestCaseType",
        ["TestCaseType", "SecondTestCaseType"],
        new Dictionary<string, IReadOnlyCollection<string>>
        {
            ["TestCaseType"] = ["SUBMITTED", "ACCEPTED"],
            ["SecondTestCaseType"] = ["CANCELLED"],
        },
        "test-import",
        new ImportNoteAuthor("test-import", "Test import")
    );

    private readonly IStagingCaseStore _cases = Substitute.For<IStagingCaseStore>();
    private readonly IStagingRunStore _runStore = Substitute.For<IStagingRunStore>();
    private readonly IStagedCaseLoader _loader = Substitute.For<IStagedCaseLoader>();
    private readonly ILoadChecker _checker = Substitute.For<ILoadChecker>();
    private readonly IStagingMetrics _metrics = Substitute.For<IStagingMetrics>();
    private readonly LoadRuns _runs = new();
    private readonly LogCapture<LoadBackgroundService> _log = new();

    public LoadBackgroundServiceTests()
    {
        _checker
            .Check(Arg.Any<ImportDefinition>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Check(allMatch: true));
        _cases
            .CountRun(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Counts(0));
        _runStore.SaveLoadCheck(Arg.Any<string>(), Arg.Any<LoadCheck>(), Arg.Any<CancellationToken>()).Returns(true);
        _runStore.RenewLease(Arg.Any<string>(), null, Arg.Any<CancellationToken>()).Returns(true);
        _runStore
            .FinishLoad(
                Arg.Any<string>(),
                Arg.Any<StagingRunStatus>(),
                Arg.Any<LoadCounts>(),
                Arg.Any<StagingRunError?>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(true);
    }

    [Fact]
    public async Task Run_loads_each_case_of_the_extract_run_records_each_outcome_and_finishes_with_the_counts()
    {
        var submitted = Staged("a");
        var accepted = Staged("b");
        var mismatch = Staged("c");
        var failed = Staged("d");
        ToLoadReturns(submitted, accepted, mismatch, failed);
        LoaderReturns(submitted, Outcome(StagedCaseStatus.Created), notesAdded: 0);
        LoaderReturns(accepted, Outcome(StagedCaseStatus.AlreadyExists, noteAdded: true), notesAdded: 1);
        LoaderReturns(mismatch, Outcome(StagedCaseStatus.StateMismatch), notesAdded: 0);
        LoaderReturns(failed, Outcome(StagedCaseStatus.Failed, error: "http-500"), notesAdded: 0);
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        await _cases
            .Received(1)
            .ToLoad(
                Arg.Is<IReadOnlyCollection<string>>(types => types.SequenceEqual(s_import.CaseTypes)),
                "extract-1",
                Arg.Any<CancellationToken>()
            );
        await _cases
            .Received(1)
            .RecordOutcome(
                failed.Id,
                Outcome(StagedCaseStatus.Failed, error: "http-500"),
                Arg.Any<CancellationToken>()
            );
        await _cases
            .Received(4)
            .RecordOutcome(Arg.Any<ObjectId>(), Arg.Any<StagedCaseOutcome>(), Arg.Any<CancellationToken>());
        await _runStore
            .Received(1)
            .FinishLoad(
                "load-1",
                StagingRunStatus.Succeeded,
                new LoadCounts
                {
                    ExtractRunId = "extract-1",
                    Sent = 4,
                    Created = 1,
                    AlreadyExists = 1,
                    StateMismatch = 1,
                    Failed = 1,
                    NotesAdded = 1,
                },
                null,
                Arg.Any<CancellationToken>()
            );
        Assert.Contains(_log.Entries, entry =>
            entry.Message.Contains("Test load run load-1 started by operator finished", StringComparison.Ordinal)
        );
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_counts_each_note_a_load_added_not_each_case()
    {
        var twoNotes = Staged("a");
        ToLoadReturns(twoNotes);
        LoaderReturns(twoNotes, Outcome(StagedCaseStatus.Created, noteAdded: true), notesAdded: 2);
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        await _runStore
            .Received(1)
            .FinishLoad(
                "load-1",
                StagingRunStatus.Succeeded,
                new LoadCounts
                {
                    ExtractRunId = "extract-1",
                    Sent = 1,
                    Created = 1,
                    NotesAdded = 2,
                },
                null,
                Arg.Any<CancellationToken>()
            );
        Assert.Contains(_log.Entries, entry => entry.Message.Contains("2 notes added", StringComparison.Ordinal));
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_with_nothing_to_load_succeeds_with_zero_counts()
    {
        ToLoadReturns();
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        await _runStore
            .Received(1)
            .FinishLoad(
                "load-1",
                StagingRunStatus.Succeeded,
                new LoadCounts { ExtractRunId = "extract-1" },
                null,
                Arg.Any<CancellationToken>()
            );
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_checks_the_lease_before_each_case_and_loads_nothing_more_once_it_is_lost()
    {
        var first = Staged("a");
        var second = Staged("b");
        ToLoadReturns(first, second);
        LoaderReturns(first, Outcome(StagedCaseStatus.Created), notesAdded: 0);
        _runStore.RenewLease("load-1", null, Arg.Any<CancellationToken>()).Returns(true, false);
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(
            () => _log.Entries.Any(entry => entry.Message.Contains("lease lapsed", StringComparison.Ordinal)),
            "the run to stop"
        );
        Received.InOrder(() =>
        {
            _runStore.RenewLease("load-1", null, Arg.Any<CancellationToken>());
            _loader.Load(s_import, first, Arg.Any<CancellationToken>());
            _runStore.RenewLease("load-1", null, Arg.Any<CancellationToken>());
        });
        await _loader.DidNotReceive().Load(s_import, second, Arg.Any<CancellationToken>());
        Assert.False(FinishWasCalled());
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_lease_was_lost_before_the_first_case_loads_nothing()
    {
        ToLoadReturns(Staged("a"));
        _runStore.RenewLease("load-1", null, Arg.Any<CancellationToken>()).Returns(false);
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(
            () => _log.Entries.Any(entry => entry.Message.Contains("lease lapsed", StringComparison.Ordinal)),
            "the run to stop"
        );
        await _loader.DidNotReceiveWithAnyArgs().Load(default!, default!, TestContext.Current.CancellationToken);
        Assert.False(FinishWasCalled());
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_staging_fails_records_the_run_failed_with_the_counts_so_far_and_the_error_type()
    {
        var first = Staged("a");
        var second = Staged("b");
        ToLoadReturns(first, second);
        LoaderReturns(first, Outcome(StagedCaseStatus.Created), notesAdded: 0);
        LoaderReturns(second, Outcome(StagedCaseStatus.Created), notesAdded: 0);
        _cases
            .RecordOutcome(second.Id, Arg.Any<StagedCaseOutcome>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException());
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        await _runStore
            .Received(1)
            .FinishLoad(
                "load-1",
                StagingRunStatus.Failed,
                new LoadCounts
                {
                    ExtractRunId = "extract-1",
                    Sent = 1,
                    Created = 1,
                },
                new StagingRunError { Type = "TimeoutException", Step = "load" },
                Arg.Any<CancellationToken>()
            );
        _metrics.DidNotReceiveWithAnyArgs().RecordStagedCases(default!, default!, default!);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_service_stops_records_the_run_interrupted_with_the_counts_so_far()
    {
        var first = Staged("a");
        var second = Staged("b");
        ToLoadReturns(first, second);
        LoaderReturns(first, Outcome(StagedCaseStatus.Created), notesAdded: 0);
        var started = new TaskCompletionSource();
        _loader
            .Load(s_import, second, Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                return new StagedCaseLoad(Outcome(StagedCaseStatus.Created), 0);
            });
        var service = await StartService();
        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await service.StopAsync(TestContext.Current.CancellationToken);
        service.Dispose();

        await _runStore
            .Received(1)
            .FinishLoad(
                "load-1",
                StagingRunStatus.Interrupted,
                new LoadCounts
                {
                    ExtractRunId = "extract-1",
                    Sent = 1,
                    Created = 1,
                },
                null,
                Arg.Any<CancellationToken>()
            );
        _metrics.DidNotReceiveWithAnyArgs().RecordStagedCases(default!, default!, default!);
    }

    [Fact]
    public async Task Run_when_recording_the_end_fails_logs_it()
    {
        ToLoadReturns();
        _runStore
            .FinishLoad(
                Arg.Any<string>(),
                Arg.Any<StagingRunStatus>(),
                Arg.Any<LoadCounts>(),
                Arg.Any<StagingRunError?>(),
                Arg.Any<CancellationToken>()
            )
            .ThrowsAsync(new TimeoutException());
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(
            () => _log.Entries.Any(entry => entry.Message.Contains("recording it failed", StringComparison.Ordinal)),
            "the failure to be logged"
        );
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_run_was_taken_over_before_it_ended_logs_it()
    {
        ToLoadReturns();
        _runStore
            .FinishLoad(
                Arg.Any<string>(),
                Arg.Any<StagingRunStatus>(),
                Arg.Any<LoadCounts>(),
                Arg.Any<StagingRunError?>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(false);
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(
            () => _log.Entries.Any(entry => entry.Message.Contains("no longer running", StringComparison.Ordinal)),
            "the take-over to be logged"
        );
        _metrics.DidNotReceiveWithAnyArgs().RecordStagedCases(default!, default!, default!);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_staging_store_cant_be_created_records_the_run_failed_and_keeps_the_service_running()
    {
        using var service = await StartService(_ => throw new TimeoutException("Mongo unreachable"));

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        await _runStore
            .Received(1)
            .FinishLoad(
                "load-1",
                StagingRunStatus.Failed,
                new LoadCounts { ExtractRunId = "extract-1" },
                new StagingRunError { Type = "TimeoutException", Step = "load" },
                Arg.Any<CancellationToken>()
            );
        Assert.False(service.ExecuteTask!.IsCompleted);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_checks_the_load_and_saves_the_check_before_it_finishes()
    {
        ToLoadReturns();
        var check = Check(allMatch: true);
        _checker.Check(s_import, "extract-1", Arg.Any<CancellationToken>()).Returns(check);
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        Received.InOrder(() =>
        {
            _runStore.SaveLoadCheck("load-1", check, Arg.Any<CancellationToken>());
            _runStore.FinishLoad(
                "load-1",
                StagingRunStatus.Succeeded,
                Arg.Any<LoadCounts>(),
                null,
                Arg.Any<CancellationToken>()
            );
        });
        Assert.DoesNotContain(_log.Entries, entry =>
            entry.Message.Contains("found differences", StringComparison.Ordinal)
        );
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_check_finds_differences_succeeds_and_logs_a_warning()
    {
        ToLoadReturns();
        _checker
            .Check(Arg.Any<ImportDefinition>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(
                Check(allMatch: false) with
                {
                    NotLoaded = new Dictionary<string, StagedIdList>
                    {
                        ["TestCaseType"] = new()
                        {
                            Count = 2,
                            Ids = ["a", "b"],
                            Truncated = false,
                        },
                    },
                }
            );
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        await _runStore
            .Received(1)
            .FinishLoad(
                "load-1",
                StagingRunStatus.Succeeded,
                Arg.Any<LoadCounts>(),
                null,
                Arg.Any<CancellationToken>()
            );
        Assert.Contains(_log.Entries, entry =>
            entry.Level == LogLevel.Warning
            && entry.Message.Contains(
                "check found differences: 2 not loaded, 0 in another state, 0 invalid with a case",
                StringComparison.Ordinal
            )
        );
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_check_fails_records_the_run_failed_at_the_check()
    {
        ToLoadReturns();
        _checker
            .Check(Arg.Any<ImportDefinition>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException());
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        await _runStore
            .Received(1)
            .FinishLoad(
                "load-1",
                StagingRunStatus.Failed,
                Arg.Any<LoadCounts>(),
                new StagingRunError { Type = "TimeoutException", Step = "check" },
                Arg.Any<CancellationToken>()
            );
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_records_the_staged_cases_of_each_case_type_once_it_has_succeeded()
    {
        ToLoadReturns();
        var first = Counts(3);
        var second = Counts(1);
        CountRunReturns("TestCaseType", first);
        CountRunReturns("SecondTestCaseType", second);
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(
            () => _metrics.ReceivedCalls().Count() == 2,
            "the staged cases of both case types to be recorded"
        );
        Received.InOrder(() =>
        {
            _runStore.FinishLoad(
                "load-1",
                StagingRunStatus.Succeeded,
                Arg.Any<LoadCounts>(),
                null,
                Arg.Any<CancellationToken>()
            );
            _metrics.RecordStagedCases("TestCaseType", s_import.StatesByCaseType["TestCaseType"], first);
            _metrics.RecordStagedCases("SecondTestCaseType", s_import.StatesByCaseType["SecondTestCaseType"], second);
        });
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_counting_the_staged_cases_fails_records_the_run_failed_at_the_check()
    {
        ToLoadReturns();
        _cases
            .CountRun(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException());
        using var service = await StartService();

        _runs.Enqueue(new LoadRun(s_import, "load-1", "extract-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        await _runStore
            .Received(1)
            .FinishLoad(
                "load-1",
                StagingRunStatus.Failed,
                Arg.Any<LoadCounts>(),
                new StagingRunError { Type = "TimeoutException", Step = "check" },
                Arg.Any<CancellationToken>()
            );
        _metrics.DidNotReceiveWithAnyArgs().RecordStagedCases(default!, default!, default!);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    private static LoadCheck Check(bool allMatch) =>
        new()
        {
            AllMatch = allMatch,
            Rows = [],
            NotLoaded = new Dictionary<string, StagedIdList>(),
            StateMismatches = new StateMismatchList
            {
                Count = 0,
                Cases = [],
                Truncated = false,
            },
            LoadedThenInvalid = new Dictionary<string, StagedIdList>(),
            CaseManagementTotals = new Dictionary<string, CaseManagementTotal>(),
        };

    private static StagedRunCounts Counts(int cases) =>
        new()
        {
            Cases = cases,
            Status = new Dictionary<string, int>(),
            State = new Dictionary<string, int>(),
            InvalidReason = new Dictionary<string, int>(),
            Nation = new Dictionary<string, int>(),
        };

    private void CountRunReturns(string caseType, StagedRunCounts counts) =>
        _cases
            .CountRun(
                Arg.Is<IReadOnlyCollection<string>>(types => types.SequenceEqual(new[] { caseType })),
                "extract-1",
                Arg.Any<CancellationToken>()
            )
            .Returns(counts);

    private bool FinishWasCalled() =>
        _runStore.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(IStagingRunStore.FinishLoad));

    private void ToLoadReturns(params StagedCase[] stagedCases) =>
        _cases
            .ToLoad(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(stagedCases);

    private void LoaderReturns(StagedCase stagedCase, StagedCaseOutcome outcome, int notesAdded) =>
        _loader
            .Load(s_import, stagedCase, Arg.Any<CancellationToken>())
            .Returns(new StagedCaseLoad(outcome, notesAdded));

    private static StagedCaseOutcome Outcome(StagedCaseStatus status, bool noteAdded = false, string? error = null) =>
        new(status, status == StagedCaseStatus.Failed ? null : "case-1", "ACCEPTED", noteAdded, error);

    private static StagedCase Staged(string sourceSystemId) =>
        new()
        {
            Id = ObjectId.GenerateNewId(),
            CaseType = "TestCaseType",
            SourceSystemId = sourceSystemId,
            SourceVersion = 1,
            Status = StagedCaseStatus.Pending,
            State = "ACCEPTED",
            Request = new BsonDocument("caseType", "TestCaseType"),
            LastSeenRunId = "extract-1",
        };

    private async Task<LoadBackgroundService> StartService(Func<IServiceProvider, IStagingCaseStore>? cases = null)
    {
        var startup = new ApplicationStartup();
        startup.MarkStarted();
        var provider = new ServiceCollection()
            .AddSingleton(cases ?? (_ => _cases))
            .AddSingleton(_runStore)
            .AddSingleton(_loader)
            .AddSingleton(_checker)
            .AddSingleton(_metrics)
            .BuildServiceProvider();
        var service = new LoadBackgroundService(
            startup,
            _runs,
            provider.GetRequiredService<IServiceScopeFactory>(),
            _log
        );
        await service.StartAsync(TestContext.Current.CancellationToken);
        return service;
    }
}
