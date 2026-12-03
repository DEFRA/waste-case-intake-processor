namespace WasteCaseIntakeProcessor.Test.TestSupport;

/// <summary>A clock the test sets and moves.</summary>
public sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
