namespace WasteCaseIntakeProcessor.Services.CaseManagement;

public interface ICaseManagementClient
{
    Task<CaseCreationResult> CreateCaseAsync(CaseIntakeRequest request, CancellationToken cancellationToken);
}
