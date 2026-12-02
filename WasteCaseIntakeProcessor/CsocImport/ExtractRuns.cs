using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;

namespace WasteCaseIntakeProcessor.CsocImport;

public sealed record ExtractRun(string RunId, string StartedBy);

/// <summary>
/// Accepts one extract run at a time on this instance and hands it to <see cref="ExtractBackgroundService"/>.
/// Kept in memory for now: a restart loses the run, and another instance doesn't know about it.
/// </summary>
public sealed class ExtractRuns
{
    private readonly Channel<ExtractRun> _queue = Channel.CreateUnbounded<ExtractRun>(
        new UnboundedChannelOptions { SingleReader = true }
    );
    private int _active;

    public bool TryStart(string startedBy, [NotNullWhen(true)] out ExtractRun? run)
    {
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
        {
            run = null;
            return false;
        }

        run = new ExtractRun(Guid.NewGuid().ToString("N"), startedBy);
        if (_queue.Writer.TryWrite(run))
            return true;

        // Can't happen with an unbounded channel that is never completed; frees the slot rather than leaving this
        // instance locked if that ever changes.
        Finished();
        run = null;
        return false;
    }

    public IAsyncEnumerable<ExtractRun> ReadAll(CancellationToken cancellationToken) =>
        _queue.Reader.ReadAllAsync(cancellationToken);

    public void Finished() => Volatile.Write(ref _active, 0);
}
