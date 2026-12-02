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
}
