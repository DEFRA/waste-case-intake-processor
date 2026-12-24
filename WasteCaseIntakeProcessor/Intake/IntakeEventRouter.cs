namespace WasteCaseIntakeProcessor.Intake;

public sealed class IntakeEventRouter(IEnumerable<IIntakeProcessor> processors)
{
    private readonly Dictionary<string, IIntakeProcessor> _processors = processors.ToDictionary(
        processor => processor.Entity,
        StringComparer.Ordinal
    );

    /// <summary>The processor for the event, or null when none handles it.</summary>
    public IIntakeProcessor? FindProcessor(IntakeEvent intakeEvent) =>
        intakeEvent is { Entity: { } entity, EventType: { } eventType }
        && _processors.TryGetValue(entity, out var processor)
        && processor.EventTypes.Contains(eventType)
            ? processor
            : null;
}
