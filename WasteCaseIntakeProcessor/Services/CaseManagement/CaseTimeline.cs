namespace WasteCaseIntakeProcessor.Services.CaseManagement;

public static class CaseTimeline
{
    private const string CaseCreatedAction = "case-created";
    private const string NoteAddedAction = "note-added";

    /// <summary>Whether the source created the case, already in this state.</summary>
    public static bool WasCreatedBy(this CaseResult result, string source, string? state) =>
        result.Timeline.LastOrDefault(entry => entry.Action == CaseCreatedAction) is { } entry
        && entry.Details.GetValueOrDefault("source") == source
        && string.Equals(entry.StateId, state, StringComparison.Ordinal);

    /// <summary>Whether the case has the note. Case Management stores a note's text trimmed.</summary>
    public static bool HasNote(this CaseResult result, string note) =>
        result.Timeline.Any(entry =>
            entry.Action == NoteAddedAction
            && string.Equals(entry.Details.GetValueOrDefault("text")?.Trim(), note.Trim(), StringComparison.Ordinal)
        );
}
