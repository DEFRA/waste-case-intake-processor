namespace WasteCaseIntakeProcessor.Load;

/// <summary>What the load needs to know about one import.</summary>
/// <param name="Name">The import's name in logs, e.g. <c>CSoC</c>.</param>
/// <param name="LockCaseType">The case type whose run record is the import's lock and holds its extract runs.</param>
/// <param name="CaseTypes">The case types the import stages and loads.</param>
/// <param name="StatesByCaseType">The states a case of each case type can start in, for the metric.</param>
/// <param name="Source">The source the staged requests give Case Management, recorded on the case's first entry.</param>
/// <param name="NoteAuthor">Who Case Management records as adding the import's decision notes.</param>
public sealed record ImportDefinition(
    string Name,
    string LockCaseType,
    IReadOnlyCollection<string> CaseTypes,
    IReadOnlyDictionary<string, IReadOnlyCollection<string>> StatesByCaseType,
    string Source,
    ImportNoteAuthor NoteAuthor
)
{
    public IReadOnlyDictionary<string, IReadOnlyCollection<string>> StatesByCaseType { get; } =
        CaseTypes.All(StatesByCaseType.ContainsKey)
            ? StatesByCaseType
            : throw new ArgumentException("Every case type needs its states.", nameof(StatesByCaseType));
}

/// <summary>The fixed identity an import adds its notes as; the nation is each case's own.</summary>
public sealed record ImportNoteAuthor(string UserId, string Name);
