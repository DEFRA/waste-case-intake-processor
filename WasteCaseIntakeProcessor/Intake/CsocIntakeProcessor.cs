using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Intake;

public sealed class CsocIntakeProcessor(
    IWasteObligationsClient wasteObligationsClient,
    ICaseManagementClient caseManagementClient,
    ILogger<CsocIntakeProcessor> logger
) : IIntakeProcessor
{
    public async Task ProcessAsync(WasteObligationsAnalyticsEvent analyticsEvent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (analyticsEvent.OrganisationId is not { } organisationId)
        {
            throw new IntakeEventProcessingException("missing-organisation-id");
        }

        var declarationId = ComplianceDeclarationAnalyticsIds.ToReadId(analyticsEvent.EntityId);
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
                    analyticsEvent.EventId,
                    analyticsEvent.EntityId,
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
                analyticsEvent.EventId,
                analyticsEvent.EntityId,
                result.CaseId,
                result.IdempotentReplay
            );
        }
    }
}
