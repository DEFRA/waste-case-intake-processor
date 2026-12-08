using System.Net.Http;
using System.Text.Json;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Load;

/// <summary>What loading one staged case did, and whether it added the decision note.</summary>
public sealed record StagedCaseLoad(StagedCaseOutcome Outcome, bool NoteAddedNow);

public interface IStagedCaseLoader
{
    /// <summary>
    /// Sends the staged request to Case Management as it was staged, then adds the decision note if the import created
    /// the case in its state and the case doesn't have the note yet. Errors become a failed outcome, never an exception.
    /// </summary>
    Task<StagedCaseLoad> Load(ImportDefinition import, StagedCase stagedCase, CancellationToken cancellationToken);
}

public sealed class StagedCaseLoader(ICaseManagementClient caseManagement) : IStagedCaseLoader
{
    private const string CaseCreatedAction = "case-created";
    private const string NoteAddedAction = "note-added";

    public async Task<StagedCaseLoad> Load(
        ImportDefinition import,
        StagedCase stagedCase,
        CancellationToken cancellationToken
    )
    {
        CaseIntakeRequest request;
        CaseCreationResult created;
        try
        {
            request =
                JsonSerializer.Deserialize<CaseIntakeRequest>(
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
            return Done(StagedCaseStatus.StateMismatch, created, stagedCase.NoteAdded, noteAddedNow: false);

        var status = created.IdempotentReplay ? StagedCaseStatus.AlreadyExists : StagedCaseStatus.Created;
        if (stagedCase.DecisionNote is not { } note || !CreatedByImport(created, import.Source, stagedCase.State))
            return Done(status, created, noteAdded: false, noteAddedNow: false);

        // Notes can't be made idempotent: a rerun or a crash after the note was added must not add it again.
        if (stagedCase.NoteAdded || HasNote(created, note))
            return Done(status, created, noteAdded: true, noteAddedNow: false);

        try
        {
            await caseManagement.AddNoteAsync(
                created.CaseId,
                note,
                new CaseManagementActor(import.NoteAuthor.UserId, import.NoteAuthor.Name, request.Nation),
                cancellationToken
            );
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Failed, so the next load finds the case again and adds the note.
            return Failed(created.CaseId, created.StateId, noteAdded: false, exception, prefix: "note: ");
        }

        return Done(status, created, noteAdded: true, noteAddedNow: true);
    }

    // The case's first entry (the timeline is newest first) says the import created it, in the expected state.
    private static bool CreatedByImport(CaseCreationResult created, string source, string? state) =>
        created.Timeline.LastOrDefault(entry => entry.Action == CaseCreatedAction) is { } entry
        && entry.Details.GetValueOrDefault("source") == source
        && string.Equals(entry.StateId, state, StringComparison.Ordinal);

    // Case Management stores a note's text trimmed.
    private static bool HasNote(CaseCreationResult created, string note) =>
        created.Timeline.Any(entry =>
            entry.Action == NoteAddedAction
            && string.Equals(entry.Details.GetValueOrDefault("text")?.Trim(), note.Trim(), StringComparison.Ordinal)
        );

    private static StagedCaseLoad Done(
        StagedCaseStatus status,
        CaseCreationResult created,
        bool noteAdded,
        bool noteAddedNow
    ) => new(new StagedCaseOutcome(status, created.CaseId, created.StateId, noteAdded, LoadError: null), noteAddedNow);

    private static StagedCaseLoad Failed(
        string? caseId,
        string? caseState,
        bool noteAdded,
        Exception exception,
        string prefix = ""
    ) =>
        new(
            new StagedCaseOutcome(StagedCaseStatus.Failed, caseId, caseState, noteAdded, prefix + Describe(exception)),
            NoteAddedNow: false
        );

    // A reason, never a response body or message, so no personal data reaches the staging row.
    private static string Describe(Exception exception) =>
        exception switch
        {
            IntakeEventProcessingException processing => processing.Reason,
            HttpRequestException { StatusCode: { } statusCode } => $"http-{(int)statusCode}",
            _ => exception.GetType().Name,
        };
}
