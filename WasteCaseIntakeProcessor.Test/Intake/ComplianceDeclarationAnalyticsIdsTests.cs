namespace WasteCaseIntakeProcessor.Test.Intake;

using WasteCaseIntakeProcessor.Intake;

public class ComplianceDeclarationAnalyticsIdsTests
{
    private const string BareId = "65f1f6570bb08052a8a27b01";

    [Fact]
    public void ToReadId_when_prefixed_returns_bare_object_id()
    {
        Assert.Equal(BareId, ComplianceDeclarationAnalyticsIds.ToReadId($"cdec_{BareId}"));
    }

    [Fact]
    public void ToReadId_when_not_prefixed_throws()
    {
        Assert.Throws<IntakeEventProcessingException>(() => ComplianceDeclarationAnalyticsIds.ToReadId(BareId));
    }

    [Fact]
    public void ToReadId_when_suffix_not_object_id_throws()
    {
        Assert.Throws<IntakeEventProcessingException>(() => ComplianceDeclarationAnalyticsIds.ToReadId("cdec_abc"));
    }

    [Theory]
    [InlineData("""{ "organisation": { "id": "a1b2c3d4-e5f6-7890-abcd-ef1234567890" } }""", true)]
    [InlineData("""{ "organisation": { "id": "not-a-guid" } }""", false)]
    [InlineData("""{ "organisation": { "id": 5 } }""", false)]
    [InlineData("""{ "organisation": null }""", false)]
    [InlineData("""{}""", false)]
    [InlineData("null", false)]
    public void OrganisationId_reads_it_from_the_declaration_in_the_event(string after, bool found)
    {
        var intakeEvent = IntakeEvent.Parse($$"""{ "eventId": "e1", "entityId": "cdec_x", "after": {{after}} }""");

        Assert.Equal(
            found ? Guid.Parse("a1b2c3d4-e5f6-7890-abcd-ef1234567890") : null,
            ComplianceDeclarationAnalyticsIds.OrganisationId(intakeEvent)
        );
    }

    [Fact]
    public void OrganisationId_when_the_event_has_no_after_returns_null()
    {
        var intakeEvent = IntakeEvent.Parse("""{ "eventId": "e1", "entityId": "cdec_x" }""");

        Assert.Null(ComplianceDeclarationAnalyticsIds.OrganisationId(intakeEvent));
    }
}
