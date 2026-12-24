using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Intake;

public sealed partial class CsocIntakeProcessor(
    IWasteObligationsClient wasteObligationsClient,
    ICaseManagementClient caseManagementClient,
    CaseUpdater caseUpdater,
    ILogger<CsocIntakeProcessor> logger
) : IIntakeProcessor
{
    private const string CreatedEvent = "submission.created";
    private const string AmendedEvent = "submission.amended";
    private const string RemovedEvent = "submission.removed";

    public string Entity => "compliance_declaration";

    public IReadOnlyCollection<string> EventTypes { get; } = [CreatedEvent, AmendedEvent, RemovedEvent];

    public async Task ProcessAsync(IntakeEvent intakeEvent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // A removed event carries no organisation, and its declaration can't be read any more.
        if (intakeEvent.EventType == RemovedEvent)
        {
            await RemoveCaseAsync(intakeEvent, cancellationToken);
            return;
        }

        if (ComplianceDeclarationAnalyticsIds.OrganisationId(intakeEvent) is not { } organisationId)
        {
            throw new IntakeEventProcessingException("missing-organisation-id");
        }

        var declarationId = ComplianceDeclarationAnalyticsIds.ToReadId(intakeEvent.EntityId);
        var declaration = await wasteObligationsClient.ReadDeclarationAsync(
            organisationId,
            declarationId,
            cancellationToken
        );

        var amended = intakeEvent.EventType == AmendedEvent;
        if (declaration is null)
        {
            // The removed event that follows removes the case.
            if (amended)
            {
                LogOutcome(intakeEvent.EventId, intakeEvent.EntityId, "skipped: its declaration no longer exists");
                return;
            }

            throw new IntakeEventProcessingException("declaration-deleted");
        }

        if (!CsocCaseIntakeMapper.IsSubmitted(declaration))
        {
            if (amended)
            {
                await ApplyDecisionAsync(intakeEvent, declaration, cancellationToken);
                return;
            }

            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation(
                    "Intake event {EventId} for entity {EntityId} skipped: declaration status {Status} is not Submitted",
                    intakeEvent.EventId,
                    intakeEvent.EntityId,
                    declaration.Status
                );
            }

            return;
        }

        var intake = CsocCaseIntakeMapper.Map(declaration);
        var result = await caseManagementClient.CreateCaseAsync(intake, cancellationToken);

        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "Intake event {EventId} for entity {EntityId} created case {CaseId} (replay: {Replay})",
                intakeEvent.EventId,
                intakeEvent.EntityId,
                result.CaseId,
                result.IdempotentReplay
            );
        }
    }

    private async Task RemoveCaseAsync(IntakeEvent intakeEvent, CancellationToken cancellationToken)
    {
        var result = await caseUpdater.RemoveAsync(
            CsocCaseIntakeMapper.CaseType,
            ComplianceDeclarationAnalyticsIds.ToReadId(intakeEvent.EntityId),
            cancellationToken
        );

        LogOutcome(
            intakeEvent.EventId,
            intakeEvent.EntityId,
            result is null ? "had no case to remove" : "removed its case",
            result?.CaseId,
            result?.StateId,
            result?.IdempotentReplay
        );
    }

    private async Task ApplyDecisionAsync(
        IntakeEvent intakeEvent,
        ComplianceDeclaration declaration,
        CancellationToken cancellationToken
    )
    {
        var result = await caseUpdater.ApplyAsync(
            CsocCaseIntakeMapper.MapDecision(declaration),
            () => CsocCaseIntakeMapper.MapInCurrentState(declaration),
            CsocCaseIntakeMapper.CancellationNote(declaration),
            cancellationToken
        );

        LogOutcome(
            intakeEvent.EventId,
            intakeEvent.EntityId,
            "applied the decision",
            result.CaseId,
            result.StateId,
            result.IdempotentReplay
        );
    }

    [LoggerMessage(
        LogLevel.Information,
        "Intake event {IntakeEventId} for entity {EntityId} {Outcome} (case: {CaseId}, state: {StateId}, replay: {Replay})"
    )]
    private partial void LogOutcome(
        string intakeEventId,
        string entityId,
        string outcome,
        string? caseId = null,
        string? stateId = null,
        bool? replay = null
    );
}
