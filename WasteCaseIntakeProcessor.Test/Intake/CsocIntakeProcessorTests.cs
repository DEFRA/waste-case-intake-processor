using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Test.Intake;

public class CsocIntakeProcessorTests
{
    private const string AnalyticsEntityId = "cdec_65f1f6570bb08052a8a27b01";

    private const string DeclarationReadId = "65f1f6570bb08052a8a27b01";

    private readonly IWasteObligationsClient _wasteObligations = Substitute.For<IWasteObligationsClient>();
    private readonly ICaseManagementClient _caseManagement = Substitute.For<ICaseManagementClient>();

    private CsocIntakeProcessor CreateProcessor(ILogger<CsocIntakeProcessor>? logger = null) =>
        new(_wasteObligations, _caseManagement, logger ?? new NullLogger<CsocIntakeProcessor>());

    [Fact]
    public void Processes_compliance_declaration_events()
    {
        var processor = CreateProcessor();

        Assert.Equal("compliance_declaration", processor.Entity);
        Assert.Equal(["submission.created"], processor.EventTypes);
    }

    [Fact]
    public async Task ProcessAsync_when_organisation_id_missing_throws_non_retryable()
    {
        var processor = CreateProcessor();
        var analyticsEvent = new IntakeEvent(
            "evt-1",
            "cdec_abc",
            "compliance_declaration",
            "submission.created",
            "compliance_declaration_v1.3",
            1
        );

        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            processor.ProcessAsync(analyticsEvent, TestContext.Current.CancellationToken)
        );

        Assert.Equal("missing-organisation-id", exception.Reason);
    }

    [Fact]
    public async Task ProcessAsync_when_entity_id_invalid_throws_non_retryable()
    {
        var organisationId = Guid.NewGuid();
        var processor = CreateProcessor();
        var analyticsEvent = new IntakeEvent(
            "evt-1",
            DeclarationReadId,
            "compliance_declaration",
            "submission.created",
            "compliance_declaration_v1.3",
            1,
            After(organisationId)
        );

        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            processor.ProcessAsync(analyticsEvent, TestContext.Current.CancellationToken)
        );

        Assert.Equal("invalid-entity-id", exception.Reason);
        await _wasteObligations
            .DidNotReceive()
            .ReadDeclarationAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_when_declaration_missing_throws_non_retryable()
    {
        var organisationId = Guid.NewGuid();
        _wasteObligations
            .ReadDeclarationAsync(organisationId, DeclarationReadId, Arg.Any<CancellationToken>())
            .Returns((ComplianceDeclaration?)null);

        var processor = CreateProcessor();
        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            processor.ProcessAsync(CreateEvent(organisationId), TestContext.Current.CancellationToken)
        );

        Assert.Equal("declaration-deleted", exception.Reason);
    }

    [Fact]
    public async Task ProcessAsync_when_not_submitted_does_not_call_case_management()
    {
        var organisationId = Guid.NewGuid();
        _wasteObligations
            .ReadDeclarationAsync(organisationId, DeclarationReadId, Arg.Any<CancellationToken>())
            .Returns(
                new ComplianceDeclaration(
                    Id: DeclarationReadId,
                    Version: 1,
                    Status: "Accepted",
                    ObligationYear: 2026,
                    Organisation: new DeclarationOrganisation(
                        Id: organisationId,
                        RegistrationType: "DirectProducer",
                        Regulator: "Environment Agency",
                        Name: "Org"
                    )
                )
            );

        await CreateProcessor().ProcessAsync(CreateEvent(organisationId), TestContext.Current.CancellationToken);

        await _caseManagement
            .DidNotReceive()
            .CreateCaseAsync(Arg.Any<CaseIntakeRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_when_submitted_creates_case()
    {
        var organisationId = Guid.NewGuid();
        _wasteObligations
            .ReadDeclarationAsync(organisationId, DeclarationReadId, Arg.Any<CancellationToken>())
            .Returns(SubmittedDeclaration(organisationId));

        _caseManagement
            .CreateCaseAsync(Arg.Any<CaseIntakeRequest>(), Arg.Any<CancellationToken>())
            .Returns(new CaseCreationResult("01JCASE", false, "SUBMITTED", "ENGLAND", []));

        await CreateProcessor().ProcessAsync(CreateEvent(organisationId), TestContext.Current.CancellationToken);

        await _wasteObligations
            .Received(1)
            .ReadDeclarationAsync(organisationId, DeclarationReadId, Arg.Any<CancellationToken>());
        await _caseManagement.Received(1).CreateCaseAsync(Arg.Any<CaseIntakeRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_when_submitted_logs_idempotent_replay()
    {
        var organisationId = Guid.NewGuid();
        _wasteObligations
            .ReadDeclarationAsync(organisationId, DeclarationReadId, Arg.Any<CancellationToken>())
            .Returns(SubmittedDeclaration(organisationId));
        _caseManagement
            .CreateCaseAsync(Arg.Any<CaseIntakeRequest>(), Arg.Any<CancellationToken>())
            .Returns(new CaseCreationResult("01JCASE", true, "SUBMITTED", "ENGLAND", []));

        using var provider = new ListLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddProvider(provider);
        });
        await CreateProcessor(loggerFactory.CreateLogger<CsocIntakeProcessor>())
            .ProcessAsync(CreateEvent(organisationId), TestContext.Current.CancellationToken);

        Assert.Contains(provider.Messages, message => message.Contains("replay: True", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProcessAsync_when_unknown_regulator_throws_non_retryable()
    {
        var organisationId = Guid.NewGuid();
        _wasteObligations
            .ReadDeclarationAsync(organisationId, DeclarationReadId, Arg.Any<CancellationToken>())
            .Returns(
                new ComplianceDeclaration(
                    Id: DeclarationReadId,
                    Version: 1,
                    Status: "Submitted",
                    ObligationYear: 2026,
                    Organisation: new DeclarationOrganisation(
                        Id: organisationId,
                        RegistrationType: "DirectProducer",
                        Regulator: "Unknown Regulator",
                        Name: "Org"
                    )
                )
            );

        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            CreateProcessor().ProcessAsync(CreateEvent(organisationId), TestContext.Current.CancellationToken)
        );

        Assert.Equal("unknown-regulator", exception.Reason);
        await _caseManagement
            .DidNotReceive()
            .CreateCaseAsync(Arg.Any<CaseIntakeRequest>(), Arg.Any<CancellationToken>());
    }

    private static JsonElement After(Guid organisationId) =>
        JsonSerializer.SerializeToElement(new { organisation = new { id = organisationId } });

    private static IntakeEvent CreateEvent(Guid organisationId) =>
        new(
            "evt-1",
            AnalyticsEntityId,
            "compliance_declaration",
            "submission.created",
            "compliance_declaration_v1.3",
            1,
            After(organisationId)
        );

    private static ComplianceDeclaration SubmittedDeclaration(Guid organisationId) =>
        new(
            Id: DeclarationReadId,
            Version: 1,
            Status: "Submitted",
            ObligationYear: 2026,
            Organisation: new DeclarationOrganisation(
                Id: organisationId,
                RegistrationType: "DirectProducer",
                Regulator: "Environment Agency",
                Name: "Org"
            )
        );
}
