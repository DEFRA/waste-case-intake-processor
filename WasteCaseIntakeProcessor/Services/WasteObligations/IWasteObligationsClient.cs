namespace WasteCaseIntakeProcessor.Services.WasteObligations;

public interface IWasteObligationsClient
{
    Task<ComplianceDeclarationsPage> SearchComplianceDeclarations(
        ComplianceDeclarationSearch search,
        CancellationToken cancellationToken
    );

    Task<ComplianceDeclaration?> ReadDeclarationAsync(
        Guid organisationId,
        string declarationId,
        CancellationToken cancellationToken
    );
}
