using System.Threading.Channels;

namespace WasteCaseIntakeProcessor.Load;

/// <summary>A load run to process: its import, its id, the extract run whose cases it sends, and who started it.</summary>
public sealed record LoadRun(ImportDefinition Import, string RunId, string ExtractRunId, string StartedBy);

/// <summary>
/// Hands the load runs this instance started to <see cref="LoadBackgroundService"/>. Which run may start is decided by
/// the run record's lock in Mongo, not here.
/// </summary>
public sealed class LoadRuns
{
    private readonly Channel<LoadRun> _queue = Channel.CreateUnbounded<LoadRun>(
        new UnboundedChannelOptions { SingleReader = true }
    );

    public void Enqueue(LoadRun run)
    {
        // As for extract runs: can't fail with an unbounded channel that is never completed.
        if (!_queue.Writer.TryWrite(run))
            throw new InvalidOperationException($"Load run {run.RunId} could not be handed over.");
    }

    public IAsyncEnumerable<LoadRun> ReadAll(CancellationToken cancellationToken) =>
        _queue.Reader.ReadAllAsync(cancellationToken);
}
