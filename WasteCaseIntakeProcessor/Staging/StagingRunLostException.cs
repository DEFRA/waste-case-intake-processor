namespace WasteCaseIntakeProcessor.Staging;

/// <summary>
/// A run is no longer running: its lease lapsed and another start marked it interrupted. The run must stop writing.
/// </summary>
public sealed class StagingRunLostException(string runId)
    : Exception($"Run {runId} is no longer running: its lease lapsed and another run has taken over.")
{
    public string RunId { get; } = runId;
}
