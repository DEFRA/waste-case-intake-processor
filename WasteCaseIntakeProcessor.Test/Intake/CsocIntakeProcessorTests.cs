using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Serilog;
using Serilog.Extensions.Logging;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Test.Intake;

public class CsocIntakeProcessorTests
{
    private const string AnalyticsEntityId = "cdec_65f1f6570bb08052a8a27b01";

    private const string DeclarationReadId = "65f1f6570bb08052a8a27b01";

    private const string Amended = "submission.amended";

    private const string CancellationNote = "Cancelled before this case was created. Reason: Wrong year";

    private static readonly Guid s_organisationId = Guid.Parse("5b8f3c0e-6f0a-4a3e-9a55-0c7f2b1d9e11");

    private static readonly DateTimeOffset s_decidedAt = new(2026, 2, 10, 14, 30, 0, TimeSpan.Zero);

    private readonly IWasteObligationsClient _wasteObligations = Substitute.For<IWasteObligationsClient>();
    private readonly ICaseManagementClient _caseManagement = Substitute.For<ICaseManagementClient>();

    private CsocIntakeProcessor CreateProcessor(ILogger<CsocIntakeProcessor>? logger = null) =>
        new(
            _wasteObligations,
            _caseManagement,
            new CaseUpdater(_caseManagement),
            logger ?? new NullLogger<CsocIntakeProcessor>()
        );

    [Fact]
    public void Processes_compliance_declaration_events()
    {
        var processor = CreateProcessor();

        Assert.Equal("compliance_declaration", processor.Entity);
        Assert.Equal(["submission.created", "submission.amended", "submission.removed"], processor.EventTypes);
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
            .Returns(new CaseResult("01JCASE", false, "SUBMITTED", "ENGLAND", []));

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
            .Returns(new CaseResult("01JCASE", true, "SUBMITTED", "ENGLAND", []));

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

    [Fact]
    public async Task ProcessAsync_when_amended_and_still_submitted_creates_the_case_and_sends_no_change()
    {
        DeclarationIs(SubmittedDeclaration(s_organisationId));
        CreateReturns(Case("SUBMITTED"));

        await Process(Amended);

        await _caseManagement
            .Received(1)
            .CreateCaseAsync(
                Arg.Is<CaseIntakeRequest>(request => request.InitialState == null),
                Arg.Any<CancellationToken>()
            );
        await NoSourceChange();
    }

    [Theory]
    [InlineData("Accepted", "ACCEPTED", null)]
    [InlineData("Cancelled", "CANCELLED", "Wrong year")]
    public async Task ProcessAsync_when_amended_and_decided_applies_the_decision(
        string status,
        string submissionState,
        string? reason
    )
    {
        DeclarationIs(DecidedDeclaration(status, reason));
        SourceChangeReturns(Case(submissionState, createdIn: "SUBMITTED"));

        await Process(Amended);

        await _caseManagement
            .Received(1)
            .ApplySourceChangeAsync(
                new CaseSourceChangeRequest(
                    "CSoC",
                    DeclarationReadId,
                    submissionState,
                    reason,
                    "regulator-1",
                    "Sam Patel",
                    s_decidedAt
                ),
                Arg.Any<CancellationToken>()
            );
        await NoCaseCreated();
        await NoNote();
    }

    [Theory]
    [InlineData("Accepted", "ACCEPTED")]
    [InlineData("Cancelled", "CANCELLED")]
    public async Task ProcessAsync_when_amended_and_decided_without_a_case_creates_it_in_its_current_state(
        string status,
        string state
    )
    {
        DeclarationIs(DecidedDeclaration(status, reason: null));
        SourceChangeReturns(null);
        CreateReturns(Case(state, createdIn: state));

        await Process(Amended);

        await _caseManagement
            .Received(1)
            .CreateCaseAsync(
                Arg.Is<CaseIntakeRequest>(request =>
                    request.InitialState == state
                    && request.Source == "waste-obligations"
                    && request.ClosedById == "regulator-1"
                ),
                Arg.Any<CancellationToken>()
            );
        await NoNote();
    }

    [Theory]
    [InlineData("CANCELLED")]
    [InlineData("CANCELLED_AFTER_REOPEN")]
    public async Task ProcessAsync_when_a_case_is_created_already_cancelled_adds_a_note_with_the_reason(string state)
    {
        DeclarationIs(DecidedDeclaration("Cancelled", "Wrong year"));
        SourceChangeReturns(null);
        CreateReturns(Case(state, createdIn: state));

        await Process(Amended);

        await NoteAdded();
    }

    [Fact]
    public async Task ProcessAsync_when_amended_and_the_declaration_is_gone_does_nothing()
    {
        DeclarationIs(null);

        await Process(Amended);

        await NoCaseCreated();
        await NoSourceChange();
    }

    [Fact]
    public async Task ProcessAsync_when_amended_logs_the_id_of_the_event()
    {
        DeclarationIs(null);
        var sink = new ListSink();
        await using var serilog = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        using var loggerFactory = new SerilogLoggerFactory(serilog);
        var intakeEvent = CreateEvent(s_organisationId) with { EventType = Amended };

        await CreateProcessor(loggerFactory.CreateLogger<CsocIntakeProcessor>())
            .ProcessAsync(intakeEvent, TestContext.Current.CancellationToken);

        Assert.Contains(
            $"Intake event \"{intakeEvent.EventId}\"",
            Assert.Single(sink.Messages),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(null, "missing-status")]
    [InlineData("Draft", "unknown-status")]
    public async Task ProcessAsync_when_amended_with_an_unusable_status_throws_non_retryable(
        string? status,
        string reason
    )
    {
        DeclarationIs(SubmittedDeclaration(s_organisationId) with { Status = status });

        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() => Process(Amended));

        Assert.Equal(reason, exception.Reason);
        Assert.False(exception.Retryable);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessAsync_when_removed_sends_the_removal_without_reading_the_declaration(bool hasCase)
    {
        SourceChangeReturns(hasCase ? Case("REMOVED") : null);

        await CreateProcessor()
            .ProcessAsync(
                CreateEvent(s_organisationId) with
                {
                    EventType = "submission.removed",
                    After = default,
                },
                TestContext.Current.CancellationToken
            );

        await _caseManagement
            .Received(1)
            .ApplySourceChangeAsync(
                new CaseSourceChangeRequest("CSoC", DeclarationReadId, "REMOVED"),
                Arg.Any<CancellationToken>()
            );
        await _wasteObligations
            .DidNotReceiveWithAnyArgs()
            .ReadDeclarationAsync(Guid.Empty, default!, TestContext.Current.CancellationToken);
        await NoCaseCreated();
    }

    private Task Process(string eventType) =>
        CreateProcessor()
            .ProcessAsync(
                CreateEvent(s_organisationId) with
                {
                    EventType = eventType,
                },
                TestContext.Current.CancellationToken
            );

    private void DeclarationIs(ComplianceDeclaration? declaration) =>
        _wasteObligations
            .ReadDeclarationAsync(s_organisationId, DeclarationReadId, Arg.Any<CancellationToken>())
            .Returns(declaration);

    private void SourceChangeReturns(CaseResult? result) =>
        _caseManagement
            .ApplySourceChangeAsync(Arg.Any<CaseSourceChangeRequest>(), Arg.Any<CancellationToken>())
            .Returns(result);

    private void CreateReturns(CaseResult result) =>
        _caseManagement.CreateCaseAsync(Arg.Any<CaseIntakeRequest>(), Arg.Any<CancellationToken>()).Returns(result);

    private Task NoteAdded() =>
        _caseManagement
            .Received(1)
            .AddNoteAsync(
                "01JCASE",
                CancellationNote,
                new CaseManagementActor("waste-obligations", "Waste Obligations", "ENGLAND"),
                Arg.Any<CancellationToken>()
            );

    private Task NoNote() =>
        _caseManagement
            .DidNotReceiveWithAnyArgs()
            .AddNoteAsync(default!, default!, default!, TestContext.Current.CancellationToken);

    private Task<CaseResult> NoCaseCreated() =>
        _caseManagement.DidNotReceiveWithAnyArgs().CreateCaseAsync(default!, TestContext.Current.CancellationToken);

    private Task<CaseResult?> NoSourceChange() =>
        _caseManagement
            .DidNotReceiveWithAnyArgs()
            .ApplySourceChangeAsync(default!, TestContext.Current.CancellationToken);

    private static CaseResult Case(string state, string createdIn = "SUBMITTED") =>
        new(
            "01JCASE",
            IdempotentReplay: false,
            state,
            "ENGLAND",
            [
                new CaseTimelineEntry(
                    "case-created",
                    new Dictionary<string, string?> { ["source"] = "waste-obligations" },
                    createdIn
                ),
            ]
        );

    private static ComplianceDeclaration DecidedDeclaration(string status, string? reason) =>
        SubmittedDeclaration(s_organisationId) with
        {
            Status = status,
            Created = s_decidedAt.AddDays(-3),
            Audit =
            [
                new DeclarationAuditEntry(
                    status,
                    s_decidedAt,
                    new DeclarationUser("regulator-1", "sam@example.com", "Sam Patel"),
                    reason
                ),
            ],
        };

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
