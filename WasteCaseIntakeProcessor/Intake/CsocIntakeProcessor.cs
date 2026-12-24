using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Intake;

public sealed class CsocIntakeProcessor(
    IWasteObligationsClient wasteObligationsClient,
    ICaseManagementClient caseManagementClient,
    ILogger<CsocIntakeProcessor> logger
) : IIntakeProcessor
{
    private const string CreatedEvent = "submission.created";

    public string Entity => "compliance_declaration";

    public IReadOnlyCollection<string> EventTypes { get; } = [CreatedEvent];

    public async Task ProcessAsync(IntakeEvent intakeEvent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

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

        if (declaration is null)
        {
            throw new IntakeEventProcessingException("declaration-deleted");
        }

        if (!CsocCaseIntakeMapper.IsSubmitted(declaration))
        {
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
}
