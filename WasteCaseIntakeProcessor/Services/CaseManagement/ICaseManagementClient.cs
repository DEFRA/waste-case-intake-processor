namespace WasteCaseIntakeProcessor.Services.CaseManagement;

public interface ICaseManagementClient
{
    Task<CaseCreationResult> CreateCaseAsync(CaseIntakeRequest request, CancellationToken cancellationToken);

    Task AddNoteAsync(string caseId, string text, CaseManagementActor actor, CancellationToken cancellationToken);
}
