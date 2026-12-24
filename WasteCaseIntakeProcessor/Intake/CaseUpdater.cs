using WasteCaseIntakeProcessor.Services.CaseManagement;

namespace WasteCaseIntakeProcessor.Intake;

/// <summary>A note for a case that was created already decided, and the source that adds it.</summary>
public sealed record LateCaseNote(string Text, string Source, string SourceName);

/// <summary>Keeps a submission's case in step with it, for any case type.</summary>
public sealed class CaseUpdater(ICaseManagementClient caseManagement)
{
    private const string RemovedState = "REMOVED";

    /// <summary>Applies the change, or creates the case when there is none.</summary>
    public async Task<CaseResult> ApplyAsync(
        CaseSourceChangeRequest change,
        Func<CaseIntakeRequest> createRequest,
        LateCaseNote? note,
        CancellationToken cancellationToken
    )
    {
        var result = await caseManagement.ApplySourceChangeAsync(change, cancellationToken)
            ?? await CreateAsync(createRequest(), cancellationToken);

        // Also checked when the change had no effect, so a retry adds a note that failed.
        if (note is not null && result.WasCreatedBy(note.Source, result.StateId) && !result.HasNote(note.Text))
        {
            await caseManagement.AddNoteAsync(
                result.CaseId,
                note.Text,
                new CaseManagementActor(note.Source, note.SourceName, result.Nation),
                cancellationToken
            );
        }

        return result;
    }

    /// <summary>Removes the submission's case. Null when it has none.</summary>
    public Task<CaseResult?> RemoveAsync(string caseType, string sourceSystemId, CancellationToken cancellationToken) =>
        caseManagement.ApplySourceChangeAsync(
            new CaseSourceChangeRequest(caseType, sourceSystemId, RemovedState),
            cancellationToken
        );

    private async Task<CaseResult> CreateAsync(CaseIntakeRequest request, CancellationToken cancellationToken)
    {
        var result = await caseManagement.CreateCaseAsync(request, cancellationToken);

        // The case was created since the change found none, so the change still has to be applied to it.
        return result.IdempotentReplay
            ? throw new IntakeEventProcessingException("case-created-concurrently", retryable: true)
            : result;
    }
}
