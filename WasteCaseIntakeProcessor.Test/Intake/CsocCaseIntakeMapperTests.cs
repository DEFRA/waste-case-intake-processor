using System.Globalization;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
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
            ObligationYear: 2026,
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
            ObligationYear: 2026,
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
            ObligationYear: 2026,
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

    [Fact]
    public void Map_includes_the_obligation_year_as_a_number()
    {
        var intake = CsocCaseIntakeMapper.Map(ImportDeclaration("Submitted"));

        Assert.Equal(new CaseDisplayFieldWire("2026", "number"), intake.DisplayData["obligationYear"]);
    }

    [Fact]
    public void Map_when_obligation_year_missing_throws_an_invalid_payload()
    {
        var declaration = ImportDeclaration("Submitted") with { ObligationYear = null };

        var exception = Assert.Throws<IntakeEventProcessingException>(() => CsocCaseIntakeMapper.Map(declaration));

        Assert.Equal("invalid-declaration-payload", exception.Reason);
    }

    [Fact]
    public void Map_includes_the_organisation_reference()
    {
        var intake = CsocCaseIntakeMapper.Map(ImportDeclaration("Submitted"));

        Assert.Equal(new CaseDisplayFieldWire("100123", "string"), intake.DisplayData["organisationReference"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Map_when_organisation_reference_missing_leaves_it_out(string? referenceNumber)
    {
        var declaration = ImportDeclaration("Submitted");
        declaration = declaration with
        {
            Organisation = declaration.Organisation! with { ReferenceNumber = referenceNumber },
        };

        var intake = CsocCaseIntakeMapper.Map(declaration);

        Assert.False(intake.DisplayData.ContainsKey("organisationReference"));
    }

    [Theory]
    [InlineData("Submitted", "SUBMITTED")]
    [InlineData("Accepted", "ACCEPTED")]
    [InlineData("Cancelled", "CANCELLED")]
    public void MapForImport_starts_the_case_in_the_state_of_its_status(string status, string expected)
    {
        var intake = CsocCaseIntakeMapper.MapForImport(ImportDeclaration(status));

        Assert.Equal(expected, intake.InitialState);
    }

    [Fact]
    public void MapForImport_keeps_created_with_its_offset()
    {
        var created = DateTimeOffset.Parse("2025-11-03T09:15:00+01:00", CultureInfo.InvariantCulture);

        var intake = CsocCaseIntakeMapper.MapForImport(ImportDeclaration("Accepted", created));

        Assert.Equal(created, intake.CreatedAt);
        Assert.Equal(TimeSpan.FromHours(1), intake.CreatedAt?.Offset);
    }

    [Fact]
    public void MapForImport_maps_every_other_field_as_live_intake_does()
    {
        var declaration = ImportDeclaration("Cancelled");

        var live = CsocCaseIntakeMapper.Map(declaration);
        var import = CsocCaseIntakeMapper.MapForImport(declaration);

        Assert.Equal(live.CaseType, import.CaseType);
        Assert.Equal(CsocCaseIntakeMapper.ImportSource, import.Source);
        Assert.Equal(live.SourceSystemId, import.SourceSystemId);
        Assert.Equal(live.Nation, import.Nation);
        Assert.Equal(live.OrgId, import.OrgId);
        Assert.Equal(live.ProducerType, import.ProducerType);
        Assert.Equal(live.DisplayData, import.DisplayData);
        Assert.Equal(live.CompletionEvent.EventType, import.CompletionEvent.EventType);
        Assert.Equal(live.CompletionEvent.Payload.GetRawText(), import.CompletionEvent.Payload.GetRawText());
    }

    [Theory]
    [InlineData("Cancelled", new[] { "Submitted", "Accepted", "Cancelled" }, true)]
    [InlineData("Cancelled", new[] { "Submitted", "Cancelled" }, false)]
    [InlineData("Accepted", new[] { "Submitted", "Accepted" }, false)]
    [InlineData("Submitted", new[] { "Submitted" }, false)]
    public void IsCancelledAfterAcceptance_when_cancelled_with_an_acceptance_in_its_audit(
        string status,
        string[] actions,
        bool expected
    )
    {
        var declaration = ImportDeclaration(status) with
        {
            Audit = [.. actions.Select(action => new DeclarationAuditEntry(Action: action))],
        };

        Assert.Equal(expected, CsocCaseIntakeMapper.IsCancelledAfterAcceptance(declaration));
    }

    [Fact]
    public void MapForImport_starts_a_declaration_accepted_then_cancelled_as_a_csoc_case_in_cancelled_after_reopen()
    {
        var declaration = ImportDeclaration("Cancelled") with
        {
            Audit =
            [
                AuditEntry("Submitted", "2025-11-03T09:15:00Z", "producer-1", "Pat Producer"),
                AuditEntry("Accepted", "2026-02-10T14:30:00Z", "regulator-1", "Sam Patel"),
                AuditEntry("Cancelled", "2026-03-02T08:00:00Z", "regulator-2", "Alex Jones"),
            ],
        };

        var import = CsocCaseIntakeMapper.MapForImport(declaration);

        var live = CsocCaseIntakeMapper.Map(declaration);
        Assert.Equal(("CSoC", "CANCELLED_AFTER_REOPEN"), (import.CaseType, import.InitialState));
        Assert.Equal(CsocCaseIntakeMapper.CancelledAfterReopenState, import.InitialState);
        Assert.Equal(live.SourceSystemId, import.SourceSystemId);
        Assert.Equal(declaration.Created, import.CreatedAt);
        Assert.Equal(CsocCaseIntakeMapper.ImportSource, import.Source);
        Assert.Equal(live.Nation, import.Nation);
        Assert.Equal(live.OrgId, import.OrgId);
        Assert.Equal(live.ProducerType, import.ProducerType);
        Assert.Equal(live.DisplayData, import.DisplayData);
    }

    [Theory]
    [InlineData("Accepted")]
    [InlineData("Cancelled")]
    public void MapForImport_records_who_closed_the_case_from_the_last_audit_entry_for_its_status(string status)
    {
        var declaration = ImportDeclaration(status) with
        {
            Audit =
            [
                AuditEntry("Submitted", "2025-11-03T09:15:00Z", "producer-1", "Pat Producer"),
                AuditEntry(status, "2026-01-05T10:00:00Z", "regulator-1", "Robin Earlier"),
                AuditEntry(status, "2026-02-10T14:30:00Z", "regulator-2", "Sam Patel"),
            ],
        };

        var intake = CsocCaseIntakeMapper.MapForImport(declaration);

        Assert.Equal("regulator-2", intake.ClosedById);
        Assert.Equal("Sam Patel", intake.ClosedByName);
        Assert.Equal(Time("2026-02-10T14:30:00Z"), intake.ClosedAt);
    }

    [Fact]
    public void MapForImport_leaves_the_closure_details_out_for_a_submitted_case()
    {
        var declaration = ImportDeclaration("Submitted") with
        {
            Audit = [AuditEntry("Submitted", "2025-11-03T09:15:00Z", "producer-1", "Pat Producer")],
        };

        var intake = CsocCaseIntakeMapper.MapForImport(declaration);

        Assert.Null(intake.ClosedById);
        Assert.Null(intake.ClosedByName);
        Assert.Null(intake.ClosedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void MapForImport_leaves_out_a_missing_user_id_or_name(string? missing)
    {
        var declaration = ImportDeclaration("Accepted") with
        {
            Audit = [AuditEntry("Accepted", "2026-02-10T14:30:00Z", missing, missing)],
        };

        var intake = CsocCaseIntakeMapper.MapForImport(declaration);

        Assert.Null(intake.ClosedById);
        Assert.Null(intake.ClosedByName);
        Assert.Equal(Time("2026-02-10T14:30:00Z"), intake.ClosedAt);
    }

    [Fact]
    public void MapForImport_closes_a_declaration_accepted_then_cancelled_with_its_last_cancellation()
    {
        var declaration = ImportDeclaration("Cancelled") with
        {
            Audit =
            [
                AuditEntry("Submitted", "2025-11-03T09:15:00Z", "producer-1", "Pat Producer"),
                AuditEntry("Cancelled", "2026-01-05T10:00:00Z", "regulator-1", "Robin Earlier"),
                AuditEntry("Accepted", "2026-02-10T14:30:00Z", "regulator-2", "Sam Patel"),
                AuditEntry("Cancelled", "2026-03-02T08:00:00Z", "regulator-3", "Alex Jones"),
            ],
        };

        var import = CsocCaseIntakeMapper.MapForImport(declaration);

        Assert.Equal(
            ("regulator-3", "Alex Jones", Time("2026-03-02T08:00:00Z")),
            (import.ClosedById, import.ClosedByName, import.ClosedAt)
        );
    }

    [Theory]
    [InlineData("Accepted", new[] { "Submitted", "Accepted" }, "ACCEPTED")]
    [InlineData("Cancelled", new[] { "Submitted", "Cancelled" }, "CANCELLED")]
    [InlineData("Cancelled", new[] { "Submitted", "Accepted", "Cancelled" }, "CANCELLED_AFTER_REOPEN")]
    public void MapInCurrentState_maps_as_the_import_does_with_live_intakes_source(
        string status,
        string[] actions,
        string expectedState
    )
    {
        var declaration = ImportDeclaration(status) with
        {
            Audit =
            [
                .. actions.Select(action => AuditEntry(action, "2026-02-10T14:30:00Z", "regulator-1", "Sam Patel")),
            ],
        };

        var intake = CsocCaseIntakeMapper.MapInCurrentState(declaration);

        var import = CsocCaseIntakeMapper.MapForImport(declaration);
        Assert.Equal((expectedState, "waste-obligations"), (intake.InitialState, intake.Source));
        Assert.Equal(import.CreatedAt, intake.CreatedAt);
        Assert.Equal(
            ("regulator-1", "Sam Patel", Time("2026-02-10T14:30:00Z")),
            (intake.ClosedById, intake.ClosedByName, intake.ClosedAt)
        );
        Assert.Equal(import.SourceSystemId, intake.SourceSystemId);
        Assert.Equal(import.DisplayData, intake.DisplayData);
    }

    [Theory]
    [InlineData("Accepted", null, "ACCEPTED")]
    [InlineData("Cancelled", "Wrong year", "CANCELLED")]
    public void MapDecision_sends_the_state_with_who_when_and_why_from_the_last_audit_entry_for_the_status(
        string status,
        string? reason,
        string expectedState
    )
    {
        var declaration = ImportDeclaration(status) with
        {
            Audit =
            [
                AuditEntry("Submitted", "2025-11-03T09:15:00Z", "producer-1", "Pat Producer"),
                AuditEntry(status, "2026-01-05T10:00:00Z", "regulator-1", "Robin Earlier") with
                {
                    Reason = "Earlier reason",
                },
                AuditEntry(status, "2026-02-10T14:30:00Z", "regulator-2", "Sam Patel") with
                {
                    Reason = reason,
                },
            ],
        };

        var change = CsocCaseIntakeMapper.MapDecision(declaration);

        Assert.Equal(
            new CaseSourceChangeRequest(
                "CSoC",
                declaration.Id,
                expectedState,
                reason,
                "regulator-2",
                "Sam Patel",
                Time("2026-02-10T14:30:00Z")
            ),
            change
        );
    }

    [Fact]
    public void MapDecision_sends_cancelled_for_a_declaration_accepted_first()
    {
        var declaration = ImportDeclaration("Cancelled") with
        {
            Audit =
            [
                AuditEntry("Accepted", "2026-02-10T14:30:00Z", "regulator-1", "Sam Patel"),
                AuditEntry("Cancelled", "2026-03-02T08:00:00Z", "regulator-2", "Alex Jones"),
            ],
        };

        Assert.Equal("CANCELLED", CsocCaseIntakeMapper.MapDecision(declaration).SubmissionState);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void MapDecision_leaves_out_a_missing_user_id_name_or_reason(string? missing)
    {
        var declaration = ImportDeclaration("Cancelled") with
        {
            Audit = [AuditEntry("Cancelled", "2026-02-10T14:30:00Z", missing, missing) with { Reason = missing }],
        };

        Assert.Equal(
            new CaseSourceChangeRequest("CSoC", declaration.Id, "CANCELLED", ChangedAt: Time("2026-02-10T14:30:00Z")),
            CsocCaseIntakeMapper.MapDecision(declaration)
        );
    }

    [Fact]
    public void MapDecision_without_an_audit_sends_only_the_state()
    {
        var declaration = ImportDeclaration("Accepted") with { Audit = null };

        Assert.Equal(
            new CaseSourceChangeRequest("CSoC", declaration.Id, "ACCEPTED"),
            CsocCaseIntakeMapper.MapDecision(declaration)
        );
    }

    [Theory]
    [InlineData(null, "missing-status")]
    [InlineData("Unsubmitted", "unknown-status")]
    public void MapDecision_when_the_status_cannot_be_mapped_throws_with_the_reason(string? status, string reason)
    {
        var declaration = ImportDeclaration("Accepted") with { Status = status };

        var exception = Assert.Throws<IntakeEventProcessingException>(() =>
            CsocCaseIntakeMapper.MapDecision(declaration)
        );

        Assert.Equal(reason, exception.Reason);
    }

    [Fact]
    public void MapRemoval_sends_removed_and_nothing_else()
    {
        Assert.Equal(
            new CaseSourceChangeRequest("CSoC", "declaration-1", "REMOVED"),
            CsocCaseIntakeMapper.MapRemoval("declaration-1")
        );
    }

    [Fact]
    public void ImportCaseTypes_are_csoc_only()
    {
        Assert.Equal(["CSoC"], CsocCaseIntakeMapper.ImportCaseTypes);
    }

    [Fact]
    public void ImportStatesByCaseType_gives_csoc_the_state_of_each_status_and_cancelled_after_reopen()
    {
        var states = Assert.Single(CsocCaseIntakeMapper.ImportStatesByCaseType);

        Assert.Equal("CSoC", states.Key);
        Assert.Equal(
            ["ACCEPTED", "CANCELLED", "CANCELLED_AFTER_REOPEN", "SUBMITTED"],
            states.Value.Order(StringComparer.Ordinal)
        );
    }

    [Theory]
    [InlineData("Submitted", "SUBMITTED")]
    [InlineData("Accepted", "ACCEPTED")]
    [InlineData("Cancelled", "CANCELLED")]
    [InlineData("Unsubmitted", null)]
    public void ImportState_gives_the_state_of_each_status(string status, string? expected)
    {
        Assert.Equal(expected, CsocCaseIntakeMapper.ImportState(status));
    }

    [Fact]
    public void Map_for_live_intake_sets_no_bulk_load_fields()
    {
        var declaration = ImportDeclaration("Accepted") with
        {
            Audit = [AuditEntry("Accepted", "2026-02-10T14:30:00Z", "regulator-1", "Sam Patel")],
        };

        var intake = CsocCaseIntakeMapper.Map(declaration);

        Assert.Null(intake.InitialState);
        Assert.Null(intake.CreatedAt);
        Assert.Null(intake.ClosedById);
        Assert.Null(intake.ClosedByName);
        Assert.Null(intake.ClosedAt);
        Assert.Equal(CsocCaseIntakeMapper.IntakeSource, intake.Source);
    }

    [Theory]
    [InlineData(null, "missing-status")]
    [InlineData("", "unknown-status")]
    [InlineData("submitted", "unknown-status")]
    [InlineData("Unsubmitted", "unknown-status")]
    public void MapForImport_when_status_missing_or_unknown_throws_with_its_reason(string? status, string reason)
    {
        var exception = Assert.Throws<IntakeEventProcessingException>(() =>
            CsocCaseIntakeMapper.MapForImport(ImportDeclaration(status))
        );

        Assert.Equal(reason, exception.Reason);
    }

    [Fact]
    public void MapForImport_when_created_missing_throws_with_its_reason()
    {
        var declaration = ImportDeclaration("Accepted") with { Created = null };

        var exception = Assert.Throws<IntakeEventProcessingException>(() =>
            CsocCaseIntakeMapper.MapForImport(declaration)
        );

        Assert.Equal("missing-created", exception.Reason);
    }

    private static ComplianceDeclaration ImportDeclaration(string? status, DateTimeOffset? created = null) =>
        new(
            Id: "65f1f6570bb08052a8a27b03",
            Version: 2,
            Created: created ?? DateTimeOffset.Parse("2025-11-03T09:15:00+00:00", CultureInfo.InvariantCulture),
            Status: status,
            ObligationYear: 2026,
            ObligationCoveragePercentage: 87.3m,
            Organisation: new DeclarationOrganisation(
                Id: Guid.Parse("5dbef606-3611-42f4-b39f-cad828badc12"),
                RegistrationType: "DirectProducer",
                Regulator: "Environment Agency",
                Name: "Acme Packaging Ltd",
                ReferenceNumber: "100123"
            )
        );

    private static DeclarationAuditEntry AuditEntry(string action, string timestamp, string? userId, string? name) =>
        new(Action: action, Timestamp: Time(timestamp), User: new DeclarationUser(Id: userId, Name: name));

    private static DateTimeOffset Time(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
}
