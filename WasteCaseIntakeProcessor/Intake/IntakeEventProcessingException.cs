namespace WasteCaseIntakeProcessor.Intake;

public sealed class IntakeEventProcessingException(string reason, bool retryable = false) : Exception(reason)
{
    public string Reason { get; } = reason;

    /// <summary>
    /// True for systemic failures (e.g. Case Management not configured, 401/403) that should be left on the queue
    /// for retry rather than acknowledged. False for bad-message failures that will never succeed on redelivery.
    /// </summary>
    public bool Retryable { get; } = retryable;
}
