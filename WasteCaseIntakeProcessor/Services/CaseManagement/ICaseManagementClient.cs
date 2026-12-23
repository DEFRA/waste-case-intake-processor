namespace WasteCaseIntakeProcessor.Services.CaseManagement;

public interface ICaseManagementClient
{
    /// <summary>Creates the submission's case, or returns the one it already has.</summary>
    Task<CaseCreationResult> CreateCaseAsync(CaseIntakeRequest request, CancellationToken cancellationToken);

    /// <summary>Applies a submission's change to its case. Null when it has no case.</summary>
    Task<CaseSourceChangeResult?> ApplySourceChangeAsync(
        CaseSourceChangeRequest request,
        CancellationToken cancellationToken
    );

    /// <summary>Adds a note to a case as the actor.</summary>
    Task AddNoteAsync(string caseId, string text, CaseManagementActor actor, CancellationToken cancellationToken);

    /// <summary>The number of cases in the nation, read as the user.</summary>
    Task<int> CountCasesAsync(string userId, string nation, CancellationToken cancellationToken);
}
