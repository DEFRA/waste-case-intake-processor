using System.Diagnostics;
using WasteCaseIntakeProcessor.Startup;

namespace WasteCaseIntakeProcessor.CsocImport;

/// <summary>
/// Runs the extract runs started from the admin endpoint, one at a time, after start-up is complete. Logs one
/// summary per run. Errors are logged with the exception; the Waste Obligations client's errors carry the status
/// code, never the response body.
/// </summary>
public sealed class ExtractBackgroundService(
    ApplicationStartup startup,
    ExtractRuns runs,
    IServiceScopeFactory scopeFactory,
    ILogger<ExtractBackgroundService> logger
) : StartupBackgroundService(startup)
{
    protected override async Task ExecuteAfterStartup(CancellationToken stoppingToken)
    {
        await foreach (var run in runs.ReadAll(stoppingToken))
            await Process(run, stoppingToken);
    }

    private async Task Process(ExtractRun run, CancellationToken stoppingToken)
    {
        var duration = Stopwatch.StartNew();
        try
        {
            using var scope = scopeFactory.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<IDeclarationExtractor>().Extract(stoppingToken);

            if (result.StoppedAtPageLimit)
            {
                if (logger.IsEnabled(LogLevel.Warning))
                    logger.LogWarning(
                        "CSoC extract run {RunId} started by {StartedBy} stopped at the page limit: Waste Obligations total {Total}, fetched {Fetched} in {Pages} pages, {DurationMs} ms; Waste Obligations kept returning full pages past its total",
                        run.RunId,
                        run.StartedBy,
                        result.Total,
                        result.Fetched,
                        result.Pages,
                        duration.ElapsedMilliseconds
                    );
            }
            else if (logger.IsEnabled(LogLevel.Information))
                logger.LogInformation(
                    "CSoC extract run {RunId} started by {StartedBy} finished: Waste Obligations total {Total}, fetched {Fetched} in {Pages} pages, {DurationMs} ms",
                    run.RunId,
                    run.StartedBy,
                    result.Total,
                    result.Fetched,
                    result.Pages,
                    duration.ElapsedMilliseconds
                );
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(
                exception,
                "CSoC extract run {RunId} stopped after {DurationMs} ms because the service is stopping",
                run.RunId,
                duration.ElapsedMilliseconds
            );
        }
        catch (Exception exception)
        {
            // The Waste Obligations client's errors carry the status code, never the response body.
            logger.LogError(
                exception,
                "CSoC extract run {RunId} failed after {DurationMs} ms: {ErrorType}, status {StatusCode}",
                run.RunId,
                duration.ElapsedMilliseconds,
                exception.GetType().Name,
                (exception as HttpRequestException)?.StatusCode is { } status ? (int)status : null
            );
        }
        finally
        {
            runs.Finished();
        }
    }
}
