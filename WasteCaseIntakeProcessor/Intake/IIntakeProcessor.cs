namespace WasteCaseIntakeProcessor.Intake;

/// <summary>Turns the events of one entity into Case Management calls.</summary>
public interface IIntakeProcessor
{
    /// <summary>The entity whose events it processes, as the event names it.</summary>
    string Entity { get; }

    /// <summary>The event types it processes, as its source names them.</summary>
    IReadOnlyCollection<string> EventTypes { get; }

    /// <summary>Processes one event. Throws when it can't be finished.</summary>
    Task ProcessAsync(IntakeEvent intakeEvent, CancellationToken cancellationToken);
}
