using System.Net.Http;
using System.Text.Json;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Load;

/// <summary>What loading one staged case did, and how many of its decision notes this load added.</summary>
public sealed record StagedCaseLoad(StagedCaseOutcome Outcome, int NotesAdded);

public interface IStagedCaseLoader
{
    /// <summary>
    /// Sends the staged request to Case Management as it was staged, then, if the import created the case in its state,
    /// adds the decision notes in order, skipping any the case already has. Errors become a failed outcome, never an
    /// exception.
    /// </summary>
    Task<StagedCaseLoad> Load(ImportDefinition import, StagedCase stagedCase, CancellationToken cancellationToken);
}

public sealed class StagedCaseLoader(ICaseManagementClient caseManagement) : IStagedCaseLoader
{
    public async Task<StagedCaseLoad> Load(
        ImportDefinition import,
        StagedCase stagedCase,
        CancellationToken cancellationToken
    )
    {
        CaseResult created;
        try
        {
            var request = JsonSerializer.Deserialize<CaseIntakeRequest>(
                StagedPayload.ToJson(
                    stagedCase.Request ?? throw new InvalidOperationException("The staged case has no request.")
                ),
                CaseManagementClient.JsonOptions
            ) ?? throw new JsonException("The staged request is empty.");
            created = await caseManagement.CreateCaseAsync(request, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed(stagedCase.CaseId, stagedCase.CaseState, noteAdded: stagedCase.NoteAdded, exception);
        }

        // Left as it is: the case changed in Case Management, or its declaration changed after it was loaded.
        if (!string.Equals(created.StateId, stagedCase.State, StringComparison.Ordinal))
            return Done(StagedCaseStatus.StateMismatch, created, stagedCase.NoteAdded, notesAdded: 0);

        var status = created.IdempotentReplay ? StagedCaseStatus.AlreadyExists : StagedCaseStatus.Created;
        if (stagedCase.DecisionNotes.Count == 0 || !created.WasCreatedBy(import.Source, stagedCase.State))
            return Done(status, created, noteAdded: false, notesAdded: 0);

        if (stagedCase.NoteAdded)
            return Done(status, created, noteAdded: true, notesAdded: 0);

        var notesAdded = 0;
        foreach (var note in stagedCase.DecisionNotes)
        {
            // Notes can't be made idempotent: a rerun or a crash after a note was added must not add it again.
            if (created.HasNote(note))
                continue;

            try
            {
                await caseManagement.AddNoteAsync(
                    created.CaseId,
                    note,
                    new CaseManagementActor(import.NoteAuthor.UserId, import.NoteAuthor.Name, created.Nation),
                    cancellationToken
                );
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Failed, so the next load finds the case again and adds the notes still missing.
                return Failed(created.CaseId, created.StateId, noteAdded: false, exception, notesAdded, "note: ");
            }

            notesAdded++;
        }

        return Done(status, created, noteAdded: true, notesAdded);
    }

    private static StagedCaseLoad Done(StagedCaseStatus status, CaseResult created, bool noteAdded, int notesAdded) =>
        new(new StagedCaseOutcome(status, created.CaseId, created.StateId, noteAdded, LoadError: null), notesAdded);

    private static StagedCaseLoad Failed(
        string? caseId,
        string? caseState,
        bool noteAdded,
        Exception exception,
        int notesAdded = 0,
        string prefix = ""
    ) =>
        new(
            new StagedCaseOutcome(StagedCaseStatus.Failed, caseId, caseState, noteAdded, prefix + Describe(exception)),
            notesAdded
        );

    // A reason, never a response body or message, so no personal data reaches the staging row.
    internal static string Describe(Exception exception) =>
        exception switch
        {
            IntakeEventProcessingException processing => processing.Reason,
            HttpRequestException { StatusCode: { } statusCode } => $"http-{(int)statusCode}",
            _ => exception.GetType().Name,
        };
}
