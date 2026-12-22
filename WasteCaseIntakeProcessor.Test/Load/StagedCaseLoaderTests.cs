using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using MongoDB.Bson;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Load;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Test.Load;

public class StagedCaseLoaderTests
{
    private const string Note = "Accepted by a@b.test on 2026-02-10T14:30:00Z before this case was imported.";
    private const string SecondNote =
        "Cancelled by c@d.test on 2026-03-02T08:00:00Z before this case was imported. Reason: Paid twice";

    private static readonly JsonSerializerOptions s_json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // A definition other than CSoC's, so nothing CSoC-specific is assumed.
    private static readonly ImportDefinition s_import = new(
        "Test",
        "TestCaseType",
        ["TestCaseType"],
        new Dictionary<string, IReadOnlyCollection<string>> { ["TestCaseType"] = ["ACCEPTED"] },
        "test-import",
        new ImportNoteAuthor("test-import", "Test import")
    );

    private readonly ICaseManagementClient _client = Substitute.For<ICaseManagementClient>();

    [Fact]
    public async Task Load_sends_the_staged_request_unchanged()
    {
        var staged = Staged("SUBMITTED", note: null);
        CaseIntakeRequest? sent = null;
        _client
            .CreateCaseAsync(Arg.Do<CaseIntakeRequest>(request => sent = request), Arg.Any<CancellationToken>())
            .Returns(Result("SUBMITTED", replay: false, Created("SUBMITTED")));

        await Loader().Load(s_import, staged, Token);

        Assert.NotNull(sent);
        Assert.True(
            JsonNode.DeepEquals(
                JsonNode.Parse(StagedPayload.ToJson(staged.Request!)),
                JsonSerializer.SerializeToNode(sent, s_json)
            )
        );
    }

    [Fact]
    public async Task Load_when_created_without_a_note_records_created()
    {
        CreateReturns(Result("SUBMITTED", replay: false, Created("SUBMITTED")));

        var load = await Loader().Load(s_import, Staged("SUBMITTED", note: null), Token);

        Assert.Equal(
            new StagedCaseOutcome(StagedCaseStatus.Created, "case-1", "SUBMITTED", NoteAdded: false, LoadError: null),
            load.Outcome
        );
        Assert.Equal(0, load.NotesAdded);
        await _client.DidNotReceiveWithAnyArgs().AddNoteAsync(default!, default!, default!, Token);
    }

    [Fact]
    public async Task Load_when_created_by_the_import_adds_the_note_as_the_import_in_the_case_nation()
    {
        CreateReturns(Result("ACCEPTED", replay: false, Created("ACCEPTED")) with { Nation = "WALES" });

        var load = await Loader().Load(s_import, Staged("ACCEPTED", Note, nation: "WALES"), Token);

        await _client
            .Received(1)
            .AddNoteAsync(
                "case-1",
                Note,
                new CaseManagementActor("test-import", "Test import", "WALES"),
                Arg.Any<CancellationToken>()
            );
        Assert.Equal(
            new StagedCaseOutcome(StagedCaseStatus.Created, "case-1", "ACCEPTED", NoteAdded: true, LoadError: null),
            load.Outcome
        );
        Assert.Equal(1, load.NotesAdded);
    }

    [Fact]
    public async Task Load_adds_the_note_in_the_nation_case_management_has_for_the_case()
    {
        CreateReturns(Result("ACCEPTED", replay: true, Created("ACCEPTED")) with { Nation = "SCOTLAND" });

        await Loader().Load(s_import, Staged("ACCEPTED", Note, nation: "ENGLAND"), Token);

        await _client
            .Received(1)
            .AddNoteAsync(
                "case-1",
                Note,
                new CaseManagementActor("test-import", "Test import", "SCOTLAND"),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task Load_when_case_management_already_has_it_from_the_import_without_the_note_adds_it()
    {
        CreateReturns(Result("CANCELLED", replay: true, Created("CANCELLED")));

        var load = await Loader().Load(s_import, Staged("CANCELLED", Note), Token);

        await _client
            .Received(1)
            .AddNoteAsync("case-1", Note, Arg.Any<CaseManagementActor>(), Arg.Any<CancellationToken>());
        Assert.Equal(StagedCaseStatus.AlreadyExists, load.Outcome.Status);
        Assert.True(load.Outcome.NoteAdded);
        Assert.Equal(1, load.NotesAdded);
    }

    [Fact]
    public async Task Load_when_the_note_is_already_on_the_case_adds_no_second_note()
    {
        CreateReturns(Result("ACCEPTED", replay: true, NoteEntry(Note), Created("ACCEPTED")));

        var load = await Loader().Load(s_import, Staged("ACCEPTED", Note), Token);

        await _client.DidNotReceiveWithAnyArgs().AddNoteAsync(default!, default!, default!, Token);
        Assert.Equal(StagedCaseStatus.AlreadyExists, load.Outcome.Status);
        Assert.True(load.Outcome.NoteAdded);
        Assert.Equal(0, load.NotesAdded);
    }

    [Fact]
    public async Task Load_when_the_case_has_the_note_as_case_management_trimmed_it_adds_no_second_note()
    {
        const string note = "Cancelled by a@b.test on 2026-02-10T14:30:00Z before this case was imported. Reason: x \n";
        CreateReturns(Result("CANCELLED", replay: true, NoteEntry(note.Trim()), Created("CANCELLED")));

        var load = await Loader().Load(s_import, Staged("CANCELLED", note), Token);

        await _client.DidNotReceiveWithAnyArgs().AddNoteAsync(default!, default!, default!, Token);
        Assert.True(load.Outcome.NoteAdded);
        Assert.Equal(0, load.NotesAdded);
    }

    [Fact]
    public async Task Load_when_an_earlier_load_added_the_note_adds_no_second_note()
    {
        CreateReturns(Result("ACCEPTED", replay: true, Created("ACCEPTED")));

        var load = await Loader().Load(s_import, Staged("ACCEPTED", Note) with { NoteAdded = true }, Token);

        await _client.DidNotReceiveWithAnyArgs().AddNoteAsync(default!, default!, default!, Token);
        Assert.Equal(StagedCaseStatus.AlreadyExists, load.Outcome.Status);
        Assert.True(load.Outcome.NoteAdded);
        Assert.Equal(0, load.NotesAdded);
    }

    [Fact]
    public async Task Load_when_live_intake_created_the_case_adds_no_note()
    {
        CreateReturns(Result("ACCEPTED", replay: true, Created("ACCEPTED", source: "other-source")));

        var load = await Loader().Load(s_import, Staged("ACCEPTED", Note), Token);

        await _client.DidNotReceiveWithAnyArgs().AddNoteAsync(default!, default!, default!, Token);
        Assert.Equal(
            new StagedCaseOutcome(
                StagedCaseStatus.AlreadyExists,
                "case-1",
                "ACCEPTED",
                NoteAdded: false,
                LoadError: null
            ),
            load.Outcome
        );
    }

    [Fact]
    public async Task Load_when_the_import_created_the_case_in_another_state_adds_no_note()
    {
        CreateReturns(
            Result(
                "ACCEPTED",
                replay: true,
                new CaseTimelineEntry("state-changed", Details(), "ACCEPTED"),
                Created("SUBMITTED")
            )
        );

        var load = await Loader().Load(s_import, Staged("ACCEPTED", Note), Token);

        await _client.DidNotReceiveWithAnyArgs().AddNoteAsync(default!, default!, default!, Token);
        Assert.Equal(StagedCaseStatus.AlreadyExists, load.Outcome.Status);
        Assert.False(load.Outcome.NoteAdded);
    }

    [Fact]
    public async Task Load_when_case_management_has_it_in_another_state_records_both_states_and_adds_no_note()
    {
        CreateReturns(Result("SUBMITTED", replay: true, Created("SUBMITTED")));

        var load = await Loader().Load(s_import, Staged("ACCEPTED", Note), Token);

        await _client.DidNotReceiveWithAnyArgs().AddNoteAsync(default!, default!, default!, Token);
        Assert.Equal(
            new StagedCaseOutcome(
                StagedCaseStatus.StateMismatch,
                "case-1",
                "SUBMITTED",
                NoteAdded: false,
                LoadError: null
            ),
            load.Outcome
        );
    }

    [Fact]
    public async Task Load_when_the_state_differs_keeps_the_note_flag_from_an_earlier_load()
    {
        CreateReturns(Result("ACCEPTED", replay: true, NoteEntry(Note), Created("ACCEPTED")));

        var load = await Loader()
            .Load(s_import, Staged("CANCELLED", "Cancelled by a@b.test.") with { NoteAdded = true }, Token);

        Assert.Equal(StagedCaseStatus.StateMismatch, load.Outcome.Status);
        Assert.True(load.Outcome.NoteAdded);
    }

    [Theory]
    [MemberData(nameof(CreateFailures))]
    public async Task Load_when_create_fails_records_failed_with_the_reason_and_keeps_what_an_earlier_load_found(
        string failure,
        string reason
    )
    {
        _client
            .CreateCaseAsync(Arg.Any<CaseIntakeRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(Failure(failure));

        var load = await Loader()
            .Load(
                s_import,
                Staged("ACCEPTED", Note) with
                {
                    CaseId = "case-0",
                    CaseState = "ACCEPTED",
                    NoteAdded = true,
                },
                Token
            );

        Assert.Equal(
            new StagedCaseOutcome(StagedCaseStatus.Failed, "case-0", "ACCEPTED", NoteAdded: true, LoadError: reason),
            load.Outcome
        );
    }

    public static TheoryData<string, string> CreateFailures() =>
        new()
        {
            { "rejected", "case-management-rejected" },
            { "server-error", "http-500" },
            { "timeout", "TaskCanceledException" },
        };

    private static Exception Failure(string failure) =>
        failure switch
        {
            "rejected" => new IntakeEventProcessingException("case-management-rejected"),
            "server-error" => new HttpRequestException("Server error", null, HttpStatusCode.InternalServerError),
            _ => new TaskCanceledException("Timed out"),
        };

    [Fact]
    public async Task Load_when_the_note_fails_records_failed_with_the_case_so_the_next_load_adds_it()
    {
        CreateReturns(Result("ACCEPTED", replay: false, Created("ACCEPTED")));
        _client
            .AddNoteAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<CaseManagementActor>(),
                Arg.Any<CancellationToken>()
            )
            .ThrowsAsync(new HttpRequestException("Server error", null, HttpStatusCode.BadGateway));

        var load = await Loader().Load(s_import, Staged("ACCEPTED", Note), Token);

        Assert.Equal(
            new StagedCaseOutcome(
                StagedCaseStatus.Failed,
                "case-1",
                "ACCEPTED",
                NoteAdded: false,
                LoadError: "note: http-502"
            ),
            load.Outcome
        );
        Assert.Equal(0, load.NotesAdded);
    }

    [Fact]
    public async Task Load_adds_every_note_in_order()
    {
        CreateReturns(Result("CANCELLED", replay: false, Created("CANCELLED")));

        var load = await Loader().Load(s_import, StagedWithNotes("CANCELLED", Note, SecondNote), Token);

        Received.InOrder(() =>
        {
            _client.AddNoteAsync("case-1", Note, Arg.Any<CaseManagementActor>(), Arg.Any<CancellationToken>());
            _client.AddNoteAsync("case-1", SecondNote, Arg.Any<CaseManagementActor>(), Arg.Any<CancellationToken>());
        });
        await _client.ReceivedWithAnyArgs(2).AddNoteAsync(default!, default!, default!, Token);
        Assert.Equal(
            new StagedCaseOutcome(StagedCaseStatus.Created, "case-1", "CANCELLED", NoteAdded: true, LoadError: null),
            load.Outcome
        );
        Assert.Equal(2, load.NotesAdded);
    }

    [Fact]
    public async Task Load_when_the_case_already_has_every_note_adds_none()
    {
        CreateReturns(Result("CANCELLED", replay: true, NoteEntry(SecondNote), NoteEntry(Note), Created("CANCELLED")));

        var load = await Loader().Load(s_import, StagedWithNotes("CANCELLED", Note, SecondNote), Token);

        await _client.DidNotReceiveWithAnyArgs().AddNoteAsync(default!, default!, default!, Token);
        Assert.Equal(
            new StagedCaseOutcome(
                StagedCaseStatus.AlreadyExists,
                "case-1",
                "CANCELLED",
                NoteAdded: true,
                LoadError: null
            ),
            load.Outcome
        );
        Assert.Equal(0, load.NotesAdded);
    }

    [Fact]
    public async Task Load_when_a_later_note_fails_records_failed_and_the_next_load_adds_only_the_missing_notes()
    {
        var staged = StagedWithNotes("CANCELLED", Note, SecondNote);
        CreateReturns(Result("CANCELLED", replay: false, Created("CANCELLED")));
        _client
            .AddNoteAsync("case-1", SecondNote, Arg.Any<CaseManagementActor>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Server error", null, HttpStatusCode.BadGateway));

        var first = await Loader().Load(s_import, staged, Token);

        Assert.Equal(
            new StagedCaseOutcome(
                StagedCaseStatus.Failed,
                "case-1",
                "CANCELLED",
                NoteAdded: false,
                LoadError: "note: http-502"
            ),
            first.Outcome
        );
        Assert.Equal(1, first.NotesAdded);

        _client.ClearReceivedCalls();
        _client
            .AddNoteAsync("case-1", SecondNote, Arg.Any<CaseManagementActor>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        CreateReturns(Result("CANCELLED", replay: true, NoteEntry(Note), Created("CANCELLED")));

        var next = await Loader()
            .Load(
                s_import,
                staged with
                {
                    Status = StagedCaseStatus.Failed,
                    CaseId = "case-1",
                    CaseState = "CANCELLED",
                },
                Token
            );

        await _client
            .Received(1)
            .AddNoteAsync("case-1", SecondNote, Arg.Any<CaseManagementActor>(), Arg.Any<CancellationToken>());
        await _client.ReceivedWithAnyArgs(1).AddNoteAsync(default!, default!, default!, Token);
        Assert.Equal(
            new StagedCaseOutcome(
                StagedCaseStatus.AlreadyExists,
                "case-1",
                "CANCELLED",
                NoteAdded: true,
                LoadError: null
            ),
            next.Outcome
        );
        Assert.Equal(1, next.NotesAdded);
    }

    [Fact]
    public async Task Load_when_the_staged_case_has_no_request_records_failed()
    {
        var load = await Loader().Load(s_import, Staged("ACCEPTED", Note) with { Request = null }, Token);

        Assert.Equal(StagedCaseStatus.Failed, load.Outcome.Status);
        Assert.Equal("InvalidOperationException", load.Outcome.LoadError);
        await _client.DidNotReceiveWithAnyArgs().CreateCaseAsync(default!, Token);
    }

    [Fact]
    public async Task Load_when_stopping_throws_instead_of_recording_a_failure()
    {
        using var stopping = new CancellationTokenSource();
        await stopping.CancelAsync();
        _client
            .CreateCaseAsync(Arg.Any<CaseIntakeRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException(stopping.Token));

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Loader().Load(s_import, Staged("SUBMITTED", null), stopping.Token)
        );
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private StagedCaseLoader Loader() => new(_client);

    private void CreateReturns(CaseCreationResult result) =>
        _client.CreateCaseAsync(Arg.Any<CaseIntakeRequest>(), Arg.Any<CancellationToken>()).Returns(result);

    private static CaseCreationResult Result(string state, bool replay, params CaseTimelineEntry[] timeline) =>
        new("case-1", replay, state, "ENGLAND", timeline);

    private static CaseTimelineEntry Created(string state, string source = "test-import") =>
        new("case-created", Details(("source", source)), state);

    private static CaseTimelineEntry NoteEntry(string text) => new("note-added", Details(("text", text)), null);

    private static Dictionary<string, string?> Details(params (string Key, string Value)[] details) =>
        details.ToDictionary(detail => detail.Key, detail => (string?)detail.Value, StringComparer.Ordinal);

    private static StagedCase StagedWithNotes(string state, params string[] notes) =>
        Staged(state, note: null) with
        {
            DecisionNotes = notes,
        };

    private static StagedCase Staged(string state, string? note, string nation = "ENGLAND") =>
        new()
        {
            Id = ObjectId.GenerateNewId(),
            CaseType = "TestCaseType",
            SourceSystemId = "65f1f6570bb08052a8a27b01",
            SourceVersion = 1,
            Status = StagedCaseStatus.Pending,
            State = state,
            Request = Request(state, nation),
            DecisionNotes = note is null ? [] : [note],
            LastSeenRunId = "extract-1",
        };

    private static BsonDocument Request(string state, string nation)
    {
        using var payload = JsonDocument.Parse("""{"declarationId":"65f1f6570bb08052a8a27b01"}""");
        var request = new CaseIntakeRequest(
            "TestCaseType",
            "65f1f6570bb08052a8a27b01",
            new CompletionEventIntakeRequest("csoc.case.concluded", payload.RootElement.Clone()),
            nation,
            "org-1",
            "DIRECT_PRODUCER",
            new Dictionary<string, CaseDisplayFieldWire> { ["organisationName"] = new("Sam Producer Ltd", "text") },
            Source: "test-import",
            InitialState: state,
            CreatedAt: new DateTimeOffset(2025, 11, 3, 9, 15, 0, TimeSpan.Zero)
        );
        return StagedPayload.FromJson(JsonSerializer.SerializeToElement(request, s_json));
    }
}
