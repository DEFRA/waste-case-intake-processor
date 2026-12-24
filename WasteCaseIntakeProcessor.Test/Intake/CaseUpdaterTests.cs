using System.Text.Json;
using NSubstitute;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;

namespace WasteCaseIntakeProcessor.Test.Intake;

public class CaseUpdaterTests
{
    private static readonly CaseSourceChangeRequest s_refusal = new("Exemption", "exemption-1", "REFUSED", "Too large");

    private static readonly LateCaseNote s_note = new("Refused: Too large", "exemptions", "Exemptions Service");

    private static readonly CaseIntakeRequest s_createRequest = new(
        "Exemption",
        "exemption-1",
        new CompletionEventIntakeRequest("exemption.case.concluded", JsonSerializer.SerializeToElement(new { })),
        CaseManagementNations.Wales,
        "org-1",
        "SITE",
        new Dictionary<string, CaseDisplayFieldWire>(),
        Source: "exemptions",
        InitialState: "REFUSED"
    );

    private readonly ICaseManagementClient _caseManagement = Substitute.For<ICaseManagementClient>();

    [Fact]
    public async Task ApplyAsync_when_there_is_a_case_returns_it_and_creates_nothing()
    {
        var changed = Case("REFUSED", createdIn: "SUBMITTED");
        SourceChangeReturns(changed);

        var result = await Apply(s_note);

        Assert.Same(changed, result);
        await _caseManagement.Received(1).ApplySourceChangeAsync(s_refusal, Arg.Any<CancellationToken>());
        await _caseManagement
            .DidNotReceiveWithAnyArgs()
            .CreateCaseAsync(default!, TestContext.Current.CancellationToken);
        await NoNote();
    }

    [Fact]
    public async Task ApplyAsync_when_there_is_no_case_creates_it_and_adds_the_note()
    {
        SourceChangeReturns(null);
        CreateReturns(Case("REFUSED", createdIn: "REFUSED"));

        await Apply(s_note);

        await _caseManagement.Received(1).CreateCaseAsync(s_createRequest, Arg.Any<CancellationToken>());
        await NoteAdded();
    }

    [Fact]
    public async Task ApplyAsync_without_a_note_adds_none_to_a_new_case()
    {
        SourceChangeReturns(null);
        CreateReturns(Case("REFUSED", createdIn: "REFUSED"));

        await Apply(note: null);

        await NoNote();
    }

    [Fact]
    public async Task ApplyAsync_when_the_note_failed_before_adds_it_on_the_retry()
    {
        SourceChangeReturns(Case("REFUSED", createdIn: "REFUSED", replay: true));

        await Apply(s_note);

        await NoteAdded();
    }

    [Fact]
    public async Task ApplyAsync_when_the_case_has_the_note_does_not_add_it_again()
    {
        SourceChangeReturns(Case("REFUSED", createdIn: "REFUSED", replay: true, note: s_note.Text));

        await Apply(s_note);

        await NoNote();
    }

    [Theory]
    [InlineData("SUBMITTED", "exemptions")]
    [InlineData("REFUSED", "exemptions-import")]
    public async Task ApplyAsync_when_the_source_did_not_create_the_case_decided_adds_no_note(
        string createdIn,
        string source
    )
    {
        SourceChangeReturns(Case("REFUSED", createdIn, replay: true, source: source));

        await Apply(s_note);

        await NoNote();
    }

    [Fact]
    public async Task ApplyAsync_when_the_case_appears_after_the_change_found_none_retries()
    {
        SourceChangeReturns(null);
        CreateReturns(Case("SUBMITTED", createdIn: "SUBMITTED", replay: true));

        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() => Apply(s_note));

        Assert.Equal("case-created-concurrently", exception.Reason);
        Assert.True(exception.Retryable);
        await NoNote();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveAsync_sends_the_removal_and_returns_the_case_if_any(bool hasCase)
    {
        var removed = hasCase ? Case("REMOVED", createdIn: "SUBMITTED") : null;
        SourceChangeReturns(removed);

        var result = await new CaseUpdater(_caseManagement).RemoveAsync(
            "Exemption",
            "exemption-1",
            TestContext.Current.CancellationToken
        );

        Assert.Same(removed, result);
        await _caseManagement
            .Received(1)
            .ApplySourceChangeAsync(
                new CaseSourceChangeRequest("Exemption", "exemption-1", "REMOVED"),
                Arg.Any<CancellationToken>()
            );
    }

    private Task<CaseResult> Apply(LateCaseNote? note) =>
        new CaseUpdater(_caseManagement).ApplyAsync(
            s_refusal,
            () => s_createRequest,
            note,
            TestContext.Current.CancellationToken
        );

    private void SourceChangeReturns(CaseResult? result) =>
        _caseManagement
            .ApplySourceChangeAsync(Arg.Any<CaseSourceChangeRequest>(), Arg.Any<CancellationToken>())
            .Returns(result);

    private void CreateReturns(CaseResult result) =>
        _caseManagement.CreateCaseAsync(Arg.Any<CaseIntakeRequest>(), Arg.Any<CancellationToken>()).Returns(result);

    private Task NoteAdded() =>
        _caseManagement
            .Received(1)
            .AddNoteAsync(
                "01JCASE",
                s_note.Text,
                new CaseManagementActor("exemptions", "Exemptions Service", "WALES"),
                Arg.Any<CancellationToken>()
            );

    private Task NoNote() =>
        _caseManagement
            .DidNotReceiveWithAnyArgs()
            .AddNoteAsync(default!, default!, default!, TestContext.Current.CancellationToken);

    private static CaseResult Case(
        string state,
        string createdIn,
        bool replay = false,
        string source = "exemptions",
        string? note = null
    )
    {
        var created = new CaseTimelineEntry(
            "case-created",
            new Dictionary<string, string?> { ["source"] = source },
            createdIn
        );
        CaseTimelineEntry[] timeline = note is null
            ? [created]
            : [new("note-added", new Dictionary<string, string?> { ["text"] = note }, state), created];

        return new CaseResult("01JCASE", replay, state, "WALES", timeline);
    }
}
