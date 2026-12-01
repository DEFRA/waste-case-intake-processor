using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Startup;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class ExtractBackgroundServiceTests
{
    private readonly IDeclarationExtractor _extractor = Substitute.For<IDeclarationExtractor>();
    private readonly ExtractRuns _runs = new();
    private readonly LogCapture<ExtractBackgroundService> _log = new();

    [Fact]
    public async Task Run_when_extract_succeeds_logs_the_summary_and_frees_the_slot()
    {
        _extractor.Extract(Arg.Any<CancellationToken>()).Returns(new ExtractResult(250, 249, 3));
        using var service = CreateService();
        await service.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(_runs.TryStart("operator", out var run));

        await Eventually.True(() => _log.Entries.Any(e => e.Level == LogLevel.Information), "the summary log");
        var summary = Assert.Single(_log.Entries);
        Assert.Contains(run.RunId, summary.Message, StringComparison.Ordinal);
        Assert.Contains("started by operator", summary.Message, StringComparison.Ordinal);
        Assert.Contains("total 250, fetched 249 in 3 pages", summary.Message, StringComparison.Ordinal);
        await Eventually.True(() => _runs.TryStart("operator", out _), "the slot to be free again");
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_waste_obligations_fails_logs_the_error_and_frees_the_slot()
    {
        _extractor
            .Extract(Arg.Any<CancellationToken>())
            .Returns<ExtractResult>(_ =>
                throw new HttpRequestException(
                    "Response status code does not indicate success: 500",
                    null,
                    HttpStatusCode.InternalServerError
                )
            );
        using var service = CreateService();
        await service.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(_runs.TryStart("operator", out var run));

        await Eventually.True(() => _log.Entries.Any(e => e.Level == LogLevel.Error), "the error log");
        var error = Assert.Single(_log.Entries);
        Assert.Contains(run.RunId, error.Message, StringComparison.Ordinal);
        Assert.Contains("HttpRequestException", error.Message, StringComparison.Ordinal);
        Assert.Contains("500", error.Message, StringComparison.Ordinal);
        Assert.IsType<HttpRequestException>(error.Exception);
        await Eventually.True(() => _runs.TryStart("operator", out _), "the slot to be free again");
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_a_timeout_cancels_the_read_logs_a_failure_not_a_stop_and_frees_the_slot()
    {
        _extractor
            .Extract(Arg.Any<CancellationToken>())
            .Returns<ExtractResult>(_ => throw new TaskCanceledException("The request timed out."));
        using var service = CreateService();
        await service.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(_runs.TryStart("operator", out var run));

        await Eventually.True(() => _log.Entries.Any(e => e.Level == LogLevel.Error), "the error log");
        var error = Assert.Single(_log.Entries);
        Assert.Contains(run.RunId, error.Message, StringComparison.Ordinal);
        Assert.IsType<TaskCanceledException>(error.Exception);
        await Eventually.True(() => _runs.TryStart("operator", out _), "the slot to be free again");
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_extract_stops_at_the_page_limit_logs_a_warning()
    {
        _extractor
            .Extract(Arg.Any<CancellationToken>())
            .Returns(new ExtractResult(150, 1200, 12, StoppedAtPageLimit: true));
        using var service = CreateService();
        await service.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(_runs.TryStart("operator", out var run));

        await Eventually.True(() => _log.Entries.Count == 1, "the summary log");
        var summary = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, summary.Level);
        Assert.Contains(run.RunId, summary.Message, StringComparison.Ordinal);
        Assert.Contains("page limit", summary.Message, StringComparison.Ordinal);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_when_host_stops_during_extract_logs_that_it_stopped()
    {
        var reading = new TaskCompletionSource();
        _extractor
            .Extract(Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                reading.TrySetResult();
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                return new ExtractResult(0, 0, 0);
            });
        using var service = CreateService();
        await service.StartAsync(TestContext.Current.CancellationToken);
        Assert.True(_runs.TryStart("operator", out var run));
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await service.StopAsync(TestContext.Current.CancellationToken);

        var stopped = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, stopped.Level);
        Assert.Contains(run.RunId, stopped.Message, StringComparison.Ordinal);
        Assert.Contains("stopped", stopped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_waits_for_startup_before_extracting()
    {
        var startup = new ApplicationStartup();
        _extractor.Extract(Arg.Any<CancellationToken>()).Returns(new ExtractResult(0, 0, 1));
        using var service = CreateService(startup);
        await service.StartAsync(TestContext.Current.CancellationToken);
        _runs.TryStart("operator", out _);

        await Task.Delay(200, TestContext.Current.CancellationToken);
        await _extractor.DidNotReceive().Extract(Arg.Any<CancellationToken>());

        startup.MarkStarted();
        await Eventually.True(() => _log.Entries.Count == 1, "the run after start-up");
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    private ExtractBackgroundService CreateService(ApplicationStartup? startup = null)
    {
        if (startup is null)
        {
            startup = new ApplicationStartup();
            startup.MarkStarted();
        }

        var provider = new ServiceCollection().AddSingleton(_extractor).BuildServiceProvider();
        return new ExtractBackgroundService(startup, _runs, provider.GetRequiredService<IServiceScopeFactory>(), _log);
    }
}
