using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Staging;
using WasteCaseIntakeProcessor.Startup;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class ExtractBackgroundServiceTests
{
    private static readonly ExtractCounts s_counts = new()
    {
        TotalAtStart = 250,
        TotalAtEnd = 250,
        Fetched = 250,
        Pages = 3,
        Inserted = 200,
        Updated = 40,
        Unchanged = 8,
        Pending = 230,
        Invalid = 18,
        DeletedInSource = 2,
    };

    private static readonly string[] s_importStates = ["ACCEPTED", "CANCELLED", "SUBMITTED"];
    private static readonly string[] s_cancelledAfterAcceptanceStates = ["CANCELLED"];

    private readonly IDeclarationExtractor _extractor = Substitute.For<IDeclarationExtractor>();
    private readonly IStagingRunStore _store = Substitute.For<IStagingRunStore>();
    private readonly IDeclarationCheck _check = Substitute.For<IDeclarationCheck>();
    private readonly IStagingMetrics _metrics = Substitute.For<IStagingMetrics>();
    private readonly ExtractRuns _runs = new();
    private readonly LogCapture<ExtractBackgroundService> _log = new();

    public ExtractBackgroundServiceTests()
    {
        _store
            .Finish(
                Arg.Any<string>(),
                Arg.Any<StagingRunStatus>(),
                Arg.Any<ExtractCounts?>(),
                Arg.Any<StagingRunError?>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(true);
        _store.SaveCheck(Arg.Any<string>(), Arg.Any<StagingCheck>(), Arg.Any<CancellationToken>()).Returns(true);
        _check
            .Check(Arg.Any<string>(), Arg.Any<ExtractCounts>(), Arg.Any<CancellationToken>())
            .Returns(Check(allMatch: true));
    }

    [Fact]
    public async Task Run_when_extract_succeeds_records_the_counts_and_logs_the_summary()
    {
        ExtractReturns(s_counts);
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(() => _log.Entries.Any(e => e.Level == LogLevel.Information), "the summary log");
        await _store
            .Received(1)
            .Finish("run-1", StagingRunStatus.Succeeded, s_counts, null, Arg.Any<CancellationToken>());
        var summary = Assert.Single(_log.Entries);
        Assert.Contains("run-1", summary.Message, StringComparison.Ordinal);
        Assert.Contains("started by operator", summary.Message, StringComparison.Ordinal);
        Assert.Contains(
            "total 250 at start, 250 at end, fetched 250 in 3 pages",
            summary.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("staged 200 inserted, 40 updated, 8 unchanged;", summary.Message, StringComparison.Ordinal);
        Assert.Contains(
            "230 pending, 18 invalid, 2 no longer in Waste Obligations;",
            summary.Message,
            StringComparison.Ordinal
        );
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("page limit", 250, true, 250, "kept returning full pages")]
    [InlineData("total changed", 251, false, 250, "total changed during the run")]
    [InlineData("end total unknown", null, false, 250, "total at the end could not be read")]
    [InlineData("fewer read than the total", 250, false, 249, "read 249 declarations, but Waste Obligations has 250")]
    [InlineData("more read than the total", 250, false, 251, "read 251 declarations, but Waste Obligations has 250")]
    public async Task Run_when_the_read_may_have_missed_declarations_records_it_as_incomplete(
        string _,
        int? totalAtEnd,
        bool stoppedAtPageLimit,
        int fetched,
        string reason
    )
    {
        var counts = s_counts with
        {
            TotalAtEnd = totalAtEnd,
            StoppedAtPageLimit = stoppedAtPageLimit,
            Fetched = fetched,
            DeletedInSource = null,
        };
        ExtractReturns(counts);
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(() => _log.Entries.Count == 1, "the summary log");
        await _store
            .Received(1)
            .Finish("run-1", StagingRunStatus.Incomplete, counts, null, Arg.Any<CancellationToken>());
        var summary = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, summary.Level);
        // An incomplete run doesn't check for deleted declarations, so the line doesn't mention them.
        Assert.Contains("230 pending, 18 invalid;", summary.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("no longer in Waste Obligations", summary.Message, StringComparison.Ordinal);
        Assert.Contains("incomplete", summary.Message, StringComparison.Ordinal);
        Assert.Contains(reason, summary.Message, StringComparison.Ordinal);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_read_is_complete_checks_it_and_saves_the_check_before_recording_success()
    {
        ExtractReturns(s_counts);
        var check = Check(allMatch: true);
        _check.Check("run-1", s_counts, Arg.Any<CancellationToken>()).Returns(check);
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        Received.InOrder(() =>
        {
            _store.SaveCheck("run-1", check, Arg.Any<CancellationToken>());
            _store.Finish("run-1", StagingRunStatus.Succeeded, s_counts, null, Arg.Any<CancellationToken>());
        });
        Assert.DoesNotContain(_log.Entries, entry => entry.Level == LogLevel.Warning);
        _metrics
            .Received(1)
            .RecordStagedCases(
                "CSoC",
                Arg.Is<IReadOnlyCollection<string>>(states =>
                    states.Order(StringComparer.Ordinal).SequenceEqual(s_importStates)
                ),
                check.StagedByCaseType["CSoC"]
            );
        _metrics
            .Received(1)
            .RecordStagedCases(
                "CSoCCancelledAfterAcceptance",
                Arg.Is<IReadOnlyCollection<string>>(states => states.SequenceEqual(s_cancelledAfterAcceptanceStates)),
                check.StagedByCaseType["CSoCCancelledAfterAcceptance"]
            );
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_read_is_incomplete_doesnt_check_it()
    {
        ExtractReturns(s_counts with { TotalAtEnd = 251 });
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        await _check.DidNotReceiveWithAnyArgs().Check(default!, default!, TestContext.Current.CancellationToken);
        await _store.DidNotReceiveWithAnyArgs().SaveCheck(default!, default!, TestContext.Current.CancellationToken);
        _metrics.DidNotReceiveWithAnyArgs().RecordStagedCases(default!, default!, default!);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_check_finds_differences_still_succeeds_and_logs_a_warning_naming_them()
    {
        ExtractReturns(s_counts);
        _check
            .Check("run-1", s_counts, Arg.Any<CancellationToken>())
            .Returns(Check(allMatch: false, StagingCheckRow.Of("status", "Accepted", 5, 4)));
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(() => _log.Entries.Any(e => e.Level == LogLevel.Warning), "the warning");
        await _store
            .Received(1)
            .Finish("run-1", StagingRunStatus.Succeeded, s_counts, null, Arg.Any<CancellationToken>());
        var warning = Assert.Single(_log.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains("run-1", warning.Message, StringComparison.Ordinal);
        Assert.Contains("status Accepted: expected 5, found 4", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("staged cases", warning.Message, StringComparison.Ordinal);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_check_fails_records_a_failure_at_the_check_step_with_the_read_counts()
    {
        _extractor
            .Extract("run-1", Arg.Any<IProgress<ExtractCounts>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<IProgress<ExtractCounts>?>()!.Report(s_counts);
                return s_counts;
            });
        _check
            .Check("run-1", s_counts, Arg.Any<CancellationToken>())
            .Returns<StagingCheck>(_ =>
                throw new HttpRequestException("unavailable", null, HttpStatusCode.ServiceUnavailable)
            );
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(FinishWasCalled, "the failure to be recorded");
        await _store
            .Received(1)
            .Finish(
                "run-1",
                StagingRunStatus.Failed,
                s_counts,
                new StagingRunError
                {
                    Type = "HttpRequestException",
                    StatusCode = 503,
                    Step = "check",
                },
                Arg.Any<CancellationToken>()
            );
        Assert.Contains("failed at check", Assert.Single(_log.Entries).Message, StringComparison.Ordinal);
        _metrics.DidNotReceiveWithAnyArgs().RecordStagedCases(default!, default!, default!);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_saving_the_check_finds_the_run_taken_over_records_nothing()
    {
        ExtractReturns(s_counts);
        _store.SaveCheck("run-1", Arg.Any<StagingCheck>(), Arg.Any<CancellationToken>()).Returns(false);
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(() => _log.Entries.Count == 1, "the warning");
        Assert.Contains("another run has taken over", _log.Entries[0].Message, StringComparison.Ordinal);
        Assert.False(FinishWasCalled());
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_waste_obligations_fails_records_the_failure_with_the_counts_so_far()
    {
        var soFar = new ExtractCounts
        {
            TotalAtStart = 250,
            Fetched = 100,
            Pages = 1,
            Inserted = 100,
        };
        _extractor
            .Extract("run-1", Arg.Any<IProgress<ExtractCounts>?>(), Arg.Any<CancellationToken>())
            .Returns<ExtractCounts>(call =>
            {
                call.Arg<IProgress<ExtractCounts>?>()!.Report(soFar);
                throw new HttpRequestException(
                    "Response status code does not indicate success: 500",
                    null,
                    HttpStatusCode.InternalServerError
                );
            });
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        // The error is logged just before the outcome is recorded: wait for the record.
        await Eventually.True(FinishWasCalled, "the failure to be recorded");
        await _store
            .Received(1)
            .Finish(
                "run-1",
                StagingRunStatus.Failed,
                soFar,
                new StagingRunError
                {
                    Type = "HttpRequestException",
                    StatusCode = 500,
                    Step = "extract",
                },
                Arg.Any<CancellationToken>()
            );
        var error = Assert.Single(_log.Entries);
        Assert.Contains("run-1", error.Message, StringComparison.Ordinal);
        Assert.Contains("HttpRequestException", error.Message, StringComparison.Ordinal);
        Assert.Contains("500", error.Message, StringComparison.Ordinal);
        Assert.IsType<HttpRequestException>(error.Exception);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_a_timeout_cancels_the_read_records_a_failure_not_an_interruption()
    {
        _extractor
            .Extract(Arg.Any<string>(), Arg.Any<IProgress<ExtractCounts>?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TaskCanceledException("The request timed out."));
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        // The error is logged just before the outcome is recorded: wait for the record.
        await Eventually.True(FinishWasCalled, "the failure to be recorded");
        await _store
            .Received(1)
            .Finish(
                "run-1",
                StagingRunStatus.Failed,
                null,
                new StagingRunError { Type = "TaskCanceledException", Step = "extract" },
                Arg.Any<CancellationToken>()
            );
        Assert.IsType<TaskCanceledException>(Assert.Single(_log.Entries).Exception);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_lease_was_lost_records_nothing_and_logs_a_warning()
    {
        _extractor
            .Extract(Arg.Any<string>(), Arg.Any<IProgress<ExtractCounts>?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new StagingRunLostException("run-1"));
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(() => _log.Entries.Count == 1, "the warning");
        var warning = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("run-1", warning.Message, StringComparison.Ordinal);
        Assert.Contains("lease", warning.Message, StringComparison.Ordinal);
        await _store
            .DidNotReceiveWithAnyArgs()
            .Finish(default!, default, default, default, TestContext.Current.CancellationToken);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_host_stops_during_extract_records_the_run_as_interrupted()
    {
        var reading = new TaskCompletionSource();
        _extractor
            .Extract("run-1", Arg.Any<IProgress<ExtractCounts>?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                reading.TrySetResult();
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                return s_counts;
            });
        using var service = await StartService();
        _runs.Enqueue(new ExtractRun("run-1", "operator"));
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await service.StopAsync(TestContext.Current.CancellationToken);

        await _store
            .Received(1)
            .Finish("run-1", StagingRunStatus.Interrupted, null, null, Arg.Any<CancellationToken>());
        var stopped = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, stopped.Level);
        Assert.Contains("run-1", stopped.Message, StringComparison.Ordinal);
        Assert.Contains("stopped", stopped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_when_recording_the_result_fails_logs_it_and_takes_the_next_run()
    {
        ExtractReturns(s_counts);
        _store
            .Finish(
                "run-1",
                Arg.Any<StagingRunStatus>(),
                Arg.Any<ExtractCounts?>(),
                Arg.Any<StagingRunError?>(),
                Arg.Any<CancellationToken>()
            )
            .ThrowsAsync(new TimeoutException("Mongo is unreachable."));
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));
        _runs.Enqueue(new ExtractRun("run-2", "operator"));

        await Eventually.True(
            () => _store.ReceivedCalls().Any(call => Equals(call.GetArguments()[0], "run-2")),
            "the second run to be recorded"
        );
        var failure = Assert.Single(_log.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("run-1", failure.Message, StringComparison.Ordinal);
        Assert.IsType<TimeoutException>(failure.Exception);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_result_arrives_after_the_run_was_interrupted_logs_a_warning()
    {
        ExtractReturns(s_counts);
        _store
            .Finish(
                "run-1",
                Arg.Any<StagingRunStatus>(),
                Arg.Any<ExtractCounts?>(),
                Arg.Any<StagingRunError?>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(false);
        using var service = await StartService();

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(() => _log.Entries.Any(e => e.Level == LogLevel.Warning), "the warning");
        Assert.Contains(
            _log.Entries,
            entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("no longer running", StringComparison.Ordinal)
        );
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_waits_for_startup_before_extracting()
    {
        var startup = new ApplicationStartup();
        ExtractReturns(s_counts);
        using var service = await StartService(startup);
        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Task.Delay(200, TestContext.Current.CancellationToken);
        await _extractor.DidNotReceiveWithAnyArgs().Extract(default!, default, TestContext.Current.CancellationToken);

        startup.MarkStarted();
        await Eventually.True(() => _log.Entries.Count == 1, "the run after start-up");
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    private bool FinishWasCalled() =>
        _store.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(IStagingRunStore.Finish));

    [Fact]
    public async Task Run_renews_the_lease_on_a_timer_while_the_extract_runs_and_stops_after()
    {
        RenewLeaseReturns(true);
        _extractor
            .Extract("run-1", Arg.Any<IProgress<ExtractCounts>?>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await Task.Delay(400, TestContext.Current.CancellationToken);
                return s_counts;
            });
        using var service = await StartService(heartbeat: TimeSpan.FromMilliseconds(50));

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        var renewals = HeartbeatRenewals();
        Assert.True(renewals >= 3, $"expected the lease renewed during the run, got {renewals}");
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(renewals, HeartbeatRenewals());
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_the_heartbeat_finds_the_run_taken_over_stops_the_extract_and_records_nothing()
    {
        RenewLeaseReturns(false);
        var cancelled = new TaskCompletionSource();
        _extractor
            .Extract("run-1", Arg.Any<IProgress<ExtractCounts>?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var token = call.Arg<CancellationToken>();
                token.Register(() => cancelled.TrySetResult());
                await Task.Delay(Timeout.Infinite, token);
                return s_counts;
            });
        using var service = await StartService(heartbeat: TimeSpan.FromMilliseconds(50));

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await Eventually.True(() => _log.Entries.Count == 1, "the warning");
        var warning = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("lease", warning.Message, StringComparison.Ordinal);
        Assert.False(FinishWasCalled());
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_a_timed_renewal_fails_keeps_going()
    {
        _store
            .RenewLease("run-1", null, Arg.Any<CancellationToken>())
            .Returns(_ => throw new TimeoutException("Mongo is unreachable."), _ => Task.FromResult(true));
        _extractor
            .Extract("run-1", Arg.Any<IProgress<ExtractCounts>?>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await Task.Delay(300, TestContext.Current.CancellationToken);
                return s_counts;
            });
        using var service = await StartService(heartbeat: TimeSpan.FromMilliseconds(50));

        _runs.Enqueue(new ExtractRun("run-1", "operator"));

        await Eventually.True(FinishWasCalled, "the run to be recorded");
        await _store
            .Received(1)
            .Finish("run-1", StagingRunStatus.Succeeded, s_counts, null, Arg.Any<CancellationToken>());
        Assert.Contains(_log.Entries, entry => entry.Level == LogLevel.Warning && entry.Exception is TimeoutException);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    private static StagingCheck Check(bool allMatch, params StagingCheckRow[] differences) =>
        new()
        {
            AllMatch = allMatch,
            Rows = [StagingCheckRow.Of("staged", "cases", 250, 250), .. differences],
            Staged = new StagedRunCounts
            {
                Cases = 250,
                Status = new Dictionary<string, int>(),
                State = new Dictionary<string, int>(),
                InvalidReason = new Dictionary<string, int>(),
                Nation = new Dictionary<string, int>(),
            },
            InvalidIds = new Dictionary<string, StagedIdList>(),
            StagedByCaseType = new Dictionary<string, StagedRunCounts>
            {
                ["CSoC"] = StagedCases(249),
                ["CSoCCancelledAfterAcceptance"] = StagedCases(1),
            },
        };

    private static StagedRunCounts StagedCases(int cases) =>
        new()
        {
            Cases = cases,
            Status = new Dictionary<string, int>(),
            State = new Dictionary<string, int>(),
            InvalidReason = new Dictionary<string, int>(),
            Nation = new Dictionary<string, int>(),
        };

    private void RenewLeaseReturns(bool renewed) =>
        _store.RenewLease(Arg.Any<string>(), null, Arg.Any<CancellationToken>()).Returns(renewed);

    private int HeartbeatRenewals() =>
        _store.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IStagingRunStore.RenewLease));

    private void ExtractReturns(ExtractCounts counts) =>
        _extractor
            .Extract(Arg.Any<string>(), Arg.Any<IProgress<ExtractCounts>?>(), Arg.Any<CancellationToken>())
            .Returns(counts);

    private async Task<ExtractBackgroundService> StartService(
        ApplicationStartup? startup = null,
        TimeSpan? heartbeat = null
    )
    {
        if (startup is null)
        {
            startup = new ApplicationStartup();
            startup.MarkStarted();
        }

        var provider = new ServiceCollection()
            .AddSingleton(_extractor)
            .AddSingleton(_store)
            .AddSingleton(_check)
            .AddSingleton(_metrics)
            .BuildServiceProvider();
        var service = new ExtractBackgroundService(
            startup,
            _runs,
            provider.GetRequiredService<IServiceScopeFactory>(),
            _log,
            heartbeat ?? StagingRunStore.HeartbeatInterval
        );
        await service.StartAsync(TestContext.Current.CancellationToken);
        return service;
    }
}
