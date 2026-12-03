using System.Threading.Channels;

namespace WasteCaseIntakeProcessor.CsocImport;

public sealed record ExtractRun(string RunId, string StartedBy);

/// <summary>
/// Hands the extract runs this instance started to <see cref="ExtractBackgroundService"/>. Which run may start is
/// decided by the run record's lock in Mongo, not here.
/// </summary>
public sealed class ExtractRuns
{
    private readonly Channel<ExtractRun> _queue = Channel.CreateUnbounded<ExtractRun>(
        new UnboundedChannelOptions { SingleReader = true }
    );

    public void Enqueue(ExtractRun run)
    {
        // Can't fail with an unbounded channel that is never completed. If it ever did, the run's lease lapses and
        // the next start takes over.
        if (!_queue.Writer.TryWrite(run))
            throw new InvalidOperationException($"Extract run {run.RunId} could not be handed over.");
    }

    public IAsyncEnumerable<ExtractRun> ReadAll(CancellationToken cancellationToken) =>
        _queue.Reader.ReadAllAsync(cancellationToken);
}
