using System.Globalization;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Test.Intake;

public class CsocCaseIntakeMapperTests
{
    [Theory]
    [InlineData("Environment Agency", "ENGLAND")]
    [InlineData("Natural Resources Wales", "WALES")]
    [InlineData("Scottish Environment Protection Agency", "SCOTLAND")]
    [InlineData("Northern Ireland Environment Agency", "N_IRELAND")]
    public void MapNation_when_known_regulator_returns_nation(string regulator, string expected)
    {
        Assert.Equal(expected, CsocCaseIntakeMapper.MapNation(regulator));
    }

    [Fact]
    public void MapNation_when_unknown_regulator_throws()
    {
        Assert.Throws<IntakeEventProcessingException>(() => CsocCaseIntakeMapper.MapNation("Unknown Regulator"));
    }

    [Theory]
    [InlineData("EA")]
    [InlineData("NRW")]
    [InlineData("SEPA")]
    [InlineData("NIEA")]
    public void MapNation_when_regulator_alias_throws(string alias)
    {
        Assert.Throws<IntakeEventProcessingException>(() => CsocCaseIntakeMapper.MapNation(alias));
    }

    [Fact]
    public void MapNation_when_regulator_missing_throws()
    {
        Assert.Throws<IntakeEventProcessingException>(() => CsocCaseIntakeMapper.MapNation(null));
    }

    [Theory]
    [InlineData("Submitted", true)]
    [InlineData("Accepted", false)]
    public void IsSubmitted_when_status_matches_returns_expected(string status, bool expected)
    {
        var declaration = new ComplianceDeclaration(Id: "id", Version: 1, Status: status);
        Assert.Equal(expected, CsocCaseIntakeMapper.IsSubmitted(declaration));
    }

    [Fact]
    public void Map_when_organisation_missing_throws()
    {
        var declaration = new ComplianceDeclaration(Id: "id", Version: 1, Status: "Submitted");
        Assert.Throws<IntakeEventProcessingException>(() => CsocCaseIntakeMapper.Map(declaration));
    }

    [Fact]
    public void Map_when_unknown_registration_type_throws()
    {
        var declaration = new ComplianceDeclaration(
            Id: "id",
            Version: 1,
            Status: "Submitted",
            Organisation: new DeclarationOrganisation(
                Id: Guid.NewGuid(),
                RegistrationType: "Unknown",
                Regulator: "Environment Agency",
                Name: "Org"
            )
        );

        Assert.Throws<IntakeEventProcessingException>(() => CsocCaseIntakeMapper.Map(declaration));
    }

    [Fact]
    public void Map_when_created_set_without_audit_includes_date_submitted()
    {
        var submittedAt = DateTimeOffset.Parse("2026-01-02T03:04:05+00:00", CultureInfo.InvariantCulture);
        var declaration = new ComplianceDeclaration(
            Id: "id",
            Version: 1,
            Created: submittedAt,
            Status: "Submitted",
            Organisation: new DeclarationOrganisation(
                Id: Guid.NewGuid(),
                RegistrationType: "DirectProducer",
                Regulator: "Environment Agency",
                Name: "Org"
            )
        );

        var intake = CsocCaseIntakeMapper.Map(declaration);

        Assert.Equal("2026-01-02T03:04:05.0000000+00:00", intake.DisplayData["dateSubmitted"].Value);
    }

    [Fact]
    public void Map_when_submitted_direct_producer_maps_expected_fields()
    {
        var organisationId = Guid.Parse("5dbef606-3611-42f4-b39f-cad828badc12");
        var submittedAt = DateTimeOffset.Parse("2026-01-02T03:04:05+00:00", CultureInfo.InvariantCulture);
        var declaration = new ComplianceDeclaration(
            Id: "65f1f6570bb08052a8a27b01",
            Version: 1,
            Created: submittedAt,
            Status: "Submitted",
            ObligationCoveragePercentage: 87.3m,
            Organisation: new DeclarationOrganisation(
                Id: organisationId,
                RegistrationType: "DirectProducer",
                Regulator: "Environment Agency",
                Name: "Acme Packaging Ltd"
            ),
            Audit: [new DeclarationAuditEntry(Action: "Submitted", Timestamp: submittedAt)]
        );

        var intake = CsocCaseIntakeMapper.Map(declaration);

        Assert.Equal("CSoC", intake.CaseType);
        Assert.Equal(CsocCaseIntakeMapper.IntakeSource, intake.Source);
        Assert.Equal(declaration.Id, intake.SourceSystemId);
        Assert.Equal("ENGLAND", intake.Nation);
        Assert.Equal(organisationId.ToString("D"), intake.OrgId);
        Assert.Equal("DIRECT_PRODUCER", intake.ProducerType);
        Assert.Equal("csoc.case.concluded", intake.CompletionEvent.EventType);
        Assert.Equal("Acme Packaging Ltd", intake.DisplayData["organisationName"].Value);
        Assert.Equal("87.3", intake.DisplayData["percentageMet"].Value);
        Assert.Equal("2026-01-02T03:04:05.0000000+00:00", intake.DisplayData["dateSubmitted"].Value);
    }

    [Fact]
    public void Map_when_compliance_scheme_uses_scheme_operator_name()
    {
        var declaration = new ComplianceDeclaration(
            Id: "65f1f6570bb08052a8a27b02",
            Version: 1,
            Status: "Submitted",
            Organisation: new DeclarationOrganisation(
                Id: Guid.NewGuid(),
                RegistrationType: "ComplianceScheme",
                Regulator: "Natural Resources Wales",
                SchemeOperatorName: "Scheme Operator Ltd"
            )
        );

        var intake = CsocCaseIntakeMapper.Map(declaration);

        Assert.Equal("COMPLIANCE_SCHEME", intake.ProducerType);
        Assert.Equal("Scheme Operator Ltd", intake.DisplayData["organisationName"].Value);
    }
}
