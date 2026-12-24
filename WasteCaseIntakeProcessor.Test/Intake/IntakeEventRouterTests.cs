using NSubstitute;
using WasteCaseIntakeProcessor.Intake;

namespace WasteCaseIntakeProcessor.Test.Intake;

public class IntakeEventRouterTests
{
    private readonly IIntakeProcessor _declarations = Processor("compliance_declaration", "submission.created");
    private readonly IIntakeProcessor _exemptions = Processor("exemption", "exemption.registered");

    [Fact]
    public void FindProcessor_returns_the_processor_of_the_events_entity()
    {
        var router = new IntakeEventRouter([_declarations, _exemptions]);

        Assert.Same(_declarations, router.FindProcessor(Event("compliance_declaration", "submission.created")));
        Assert.Same(_exemptions, router.FindProcessor(Event("exemption", "exemption.registered")));
    }

    [Theory]
    [InlineData("other_entity", "submission.created")]
    [InlineData(null, "submission.created")]
    [InlineData("compliance_declaration", "submission.other")]
    [InlineData("compliance_declaration", "exemption.registered")]
    [InlineData("compliance_declaration", null)]
    public void FindProcessor_when_no_processor_handles_the_event_returns_null(string? entity, string? eventType)
    {
        var router = new IntakeEventRouter([_declarations, _exemptions]);

        Assert.Null(router.FindProcessor(Event(entity, eventType)));
    }

    [Fact]
    public void Constructor_when_two_processors_share_an_entity_throws()
    {
        var duplicate = Processor("compliance_declaration", "submission.created");

        Assert.Throws<ArgumentException>(() => new IntakeEventRouter([_declarations, duplicate]));
    }

    private static IIntakeProcessor Processor(string entity, string eventType)
    {
        var processor = Substitute.For<IIntakeProcessor>();
        processor.Entity.Returns(entity);
        processor.EventTypes.Returns([eventType]);
        return processor;
    }

    private static IntakeEvent Event(string? entity, string? eventType) =>
        new("01JZ8RXBMTY2K15SJB3PCFN3D6", "entity-1", entity, eventType, SchemaVersion: null, Version: 1);
}
