using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class DeclarationCaseTests
{
    private const string RunId = "run-7";

    [Theory]
    [InlineData("Submitted", "SUBMITTED", null)]
    [InlineData(
        "Accepted",
        "ACCEPTED",
        "Accepted by regulator@ea.test on 2026-02-10T14:30:00Z before this case was imported."
    )]
    [InlineData(
        "Cancelled",
        "CANCELLED",
        "Cancelled by regulator@ea.test on 2026-02-11T09:00:00Z before this case was imported. Reason: Submitted in error"
    )]
    public void For_a_valid_declaration_stages_a_pending_case_with_its_state_request_and_note(
        string status,
        string state,
        string? note
    )
    {
        var declaration = Declaration(status);

        var staged = Assert.Single(DeclarationCase.For(declaration, RunId));

        Assert.Equal(CsocCaseIntakeMapper.CaseType, staged.CaseType);
        Assert.Equal(declaration.Id, staged.SourceSystemId);
        Assert.Equal(declaration.Version, staged.SourceVersion);
        Assert.Equal(RunId, staged.RunId);
        Assert.Equal(StagedCaseStatus.Pending, staged.Status);
        Assert.Null(staged.InvalidReason);
        Assert.Equal(state, staged.State);
        Assert.Equal(note is null ? [] : [note], staged.DecisionNotes);
        Assert.NotNull(staged.Request);
        Assert.Equal(state, staged.Request["initialState"].AsString);
        Assert.Equal("2025-11-03T09:15:00+00:00", staged.Request["createdAt"].AsString);
        Assert.Equal(CsocCaseIntakeMapper.ImportSource, staged.Request["source"].AsString);
        Assert.Equal(state != "SUBMITTED", staged.Request.Contains("closedAt"));
    }

    [Fact]
    public void For_a_closed_declaration_stages_the_request_with_who_closed_it()
    {
        var declaration = Declaration("Accepted") with
        {
            Audit =
            [
                new DeclarationAuditEntry(
                    Action: "Accepted",
                    Timestamp: Time("2026-02-10T14:30:00Z"),
                    User: new DeclarationUser(Id: "regulator-1", Email: "regulator@ea.test", Name: "Sam Patel")
                ),
            ],
        };

        var staged = Assert.Single(DeclarationCase.For(declaration, RunId));

        Assert.Equal("regulator-1", staged.Request!["closedById"].AsString);
        Assert.Equal("Sam Patel", staged.Request["closedByName"].AsString);
        Assert.Equal("2026-02-10T14:30:00+00:00", staged.Request["closedAt"].AsString);
    }

    [Fact]
    public void For_accepted_then_cancelled_stages_one_csoc_case_in_cancelled_after_reopen_with_both_notes_in_order()
    {
        var declaration = AcceptedThenCancelled();

        var staged = Assert.Single(DeclarationCase.For(declaration, RunId));

        Assert.Equal(CsocCaseIntakeMapper.CaseType, staged.CaseType);
        Assert.Equal(StagedCaseStatus.Pending, staged.Status);
        Assert.Null(staged.InvalidReason);
        Assert.Equal(declaration.Id, staged.SourceSystemId);
        Assert.Equal(declaration.Version, staged.SourceVersion);
        Assert.Equal(RunId, staged.RunId);
        Assert.Equal("CANCELLED_AFTER_REOPEN", staged.State);
        Assert.Equal(
            [
                "Accepted by first@ea.test on 2026-02-10T14:30:00Z before this case was imported.",
                "Cancelled by second@ea.test on 2026-03-02T08:00:00Z before this case was imported. Reason: Paid twice",
            ],
            staged.DecisionNotes
        );
        Assert.Equal("CSoC", staged.Request!["caseType"].AsString);
        Assert.Equal("CANCELLED_AFTER_REOPEN", staged.Request["initialState"].AsString);
        Assert.Equal("2025-11-03T09:15:00+00:00", staged.Request["createdAt"].AsString);
        Assert.Equal("regulator-2", staged.Request["closedById"].AsString);
        Assert.Equal("Alex Jones", staged.Request["closedByName"].AsString);
        Assert.Equal("2026-03-02T08:00:00+00:00", staged.Request["closedAt"].AsString);
    }

    // Keyed by case, so the theory's data is the case alone: xUnit can show each row only if its data serialises.
    private static readonly Dictionary<
        string,
        (ComplianceDeclaration Declaration, string Reason)
    > s_invalidAcceptedThenCancelled = new(StringComparer.Ordinal)
    {
        {
            "incomplete acceptance",
            (
                AcceptedThenCancelled(
                    accepted: new DeclarationAuditEntry(Action: "Accepted", Timestamp: Time("2026-02-10T14:30:00Z"))
                ),
                "incomplete-decision-audit"
            )
        },
        {
            "missing cancellation",
            (
                AcceptedThenCancelled() with
                {
                    Audit = [Entry("Accepted", "2026-02-10T14:30:00Z", "first@ea.test")],
                },
                "missing-decision-audit"
            )
        },
        {
            "incomplete cancellation",
            (
                AcceptedThenCancelled(
                    cancelled: new DeclarationAuditEntry(
                        Action: "Cancelled",
                        User: new DeclarationUser(Email: "second@ea.test"),
                        Reason: "Paid twice"
                    )
                ),
                "incomplete-decision-audit"
            )
        },
        {
            "missing cancellation reason",
            (
                AcceptedThenCancelled(cancelled: Entry("Cancelled", "2026-03-02T08:00:00Z", "second@ea.test", " ")),
                "missing-cancellation-reason"
            )
        },
        {
            "acceptance note too long",
            (
                AcceptedThenCancelled(
                    accepted: Entry("Accepted", "2026-02-10T14:30:00Z", new string('a', 4000) + "@ea.test")
                ),
                "decision-note-too-long"
            )
        },
        {
            "cancellation note too long",
            (
                AcceptedThenCancelled(
                    cancelled: Entry("Cancelled", "2026-03-02T08:00:00Z", "second@ea.test", new string('x', 4000))
                ),
                "decision-note-too-long"
            )
        },
    };

    public static TheoryData<string> InvalidAcceptedThenCancelled => new(s_invalidAcceptedThenCancelled.Keys);

    [Theory]
    [MemberData(nameof(InvalidAcceptedThenCancelled))]
    public void For_accepted_then_cancelled_when_either_note_cant_be_built_stages_one_invalid_csoc_case(string name)
    {
        var (declaration, reason) = s_invalidAcceptedThenCancelled[name];

        var staged = Assert.Single(DeclarationCase.For(declaration, RunId));

        Assert.Equal(CsocCaseIntakeMapper.CaseType, staged.CaseType);
        Assert.Equal(StagedCaseStatus.Invalid, staged.Status);
        Assert.Equal(reason, staged.InvalidReason);
        Assert.Null(staged.State);
        Assert.Null(staged.Request);
        Assert.Empty(staged.DecisionNotes);
    }

    [Fact]
    public async Task For_stores_the_request_exactly_as_the_case_management_client_sends_it()
    {
        var declaration = Declaration("Accepted");
        var handler = new CapturingHandler();
        var client = new CaseManagementClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://case-management/") },
            Options.Create(
                new CaseManagementOptions
                {
                    BaseUrl = "https://case-management/",
                    ClientId = "case-intake-processor",
                    AuthKey = Guid.NewGuid().ToString("N"),
                }
            ),
            NullLogger<CaseManagementClient>.Instance
        );

        var staged = Assert.Single(DeclarationCase.For(declaration, RunId));
        await client.CreateCaseAsync(
            CsocCaseIntakeMapper.MapForImport(declaration),
            TestContext.Current.CancellationToken
        );

        // The same JSON, not the same bytes: the two writers escape characters such as '+' differently.
        using var sent = JsonDocument.Parse(handler.Body!);
        using var stored = JsonDocument.Parse(StagedPayload.ToJson(staged.Request!));
        Assert.True(
            JsonElement.DeepEquals(sent.RootElement, stored.RootElement),
            $"Sent {handler.Body}, stored {stored.RootElement}"
        );
        Assert.Equal(
            sent.RootElement.EnumerateObject().Select(property => property.Name),
            stored.RootElement.EnumerateObject().Select(property => property.Name)
        );
    }

    // Keyed by reason, so the theory's data is the reason alone: xUnit can show each row only if its data serialises.
    private static readonly Dictionary<string, ComplianceDeclaration> s_invalidDeclarations = new(
        StringComparer.Ordinal
    )
    {
        { "missing-status", Declaration("Accepted") with { Status = null } },
        { "unknown-status", Declaration("Accepted") with { Status = "Unsubmitted" } },
        { "missing-created", Declaration("Accepted") with { Created = null } },
        { "invalid-declaration-payload", Declaration("Accepted") with { Organisation = null } },
        {
            "unknown-regulator",
            Declaration("Accepted") with
            {
                Organisation = Organisation() with { Regulator = "Elsewhere" },
            }
        },
        {
            "unknown-registration-type",
            Declaration("Accepted") with
            {
                Organisation = Organisation() with { RegistrationType = "Other" },
            }
        },
        { "missing-decision-audit", Declaration("Accepted") with { Audit = [] } },
        {
            "incomplete-decision-audit",
            Declaration("Accepted") with
            {
                Audit = [new DeclarationAuditEntry(Action: "Accepted")],
            }
        },
        {
            "missing-cancellation-reason",
            Declaration("Cancelled") with
            {
                Audit = [Entry("Cancelled", "2026-02-11T09:00:00Z", "regulator@ea.test")],
            }
        },
        {
            "decision-note-too-long",
            Declaration("Cancelled") with
            {
                Audit = [Entry("Cancelled", "2026-02-11T09:00:00Z", "regulator@ea.test", new string('x', 4000))],
            }
        },
    };

    public static TheoryData<string> InvalidReasons => new(s_invalidDeclarations.Keys);

    [Theory]
    [MemberData(nameof(InvalidReasons))]
    public void For_a_declaration_that_cant_become_a_case_stages_it_invalid_with_the_reason(string reason)
    {
        var declaration = s_invalidDeclarations[reason];

        var staged = Assert.Single(DeclarationCase.For(declaration, RunId));

        Assert.Equal(StagedCaseStatus.Invalid, staged.Status);
        Assert.Equal(reason, staged.InvalidReason);
        Assert.Null(staged.State);
        Assert.Null(staged.Request);
        Assert.Empty(staged.DecisionNotes);
        Assert.Equal(declaration.Id, staged.SourceSystemId);
        Assert.Equal(declaration.Version, staged.SourceVersion);
        Assert.Equal(RunId, staged.RunId);
    }

    [Fact]
    public void For_a_declaration_that_cant_be_mapped_gives_the_mapping_reason_before_the_note_reason()
    {
        var declaration = Declaration("Accepted") with
        {
            Organisation = Organisation() with { Regulator = "Elsewhere" },
            Audit = [],
        };

        Assert.Equal("unknown-regulator", Assert.Single(DeclarationCase.For(declaration, RunId)).InvalidReason);
    }

    private static ComplianceDeclaration Declaration(string status) =>
        new(
            Id: "65f1f6570bb08052a8a27b05",
            Version: 4,
            Created: Time("2025-11-03T09:15:00Z"),
            Status: status,
            ObligationYear: 2026,
            ObligationCoveragePercentage: 87.30m,
            Organisation: Organisation(),
            Audit: status switch
            {
                "Accepted" =>
                [
                    Entry("Submitted", "2025-11-03T09:15:00Z", "producer@acme.test"),
                    Entry("Accepted", "2026-02-10T14:30:00Z", "regulator@ea.test"),
                ],
                "Cancelled" =>
                [
                    Entry("Submitted", "2025-11-03T09:15:00Z", "producer@acme.test"),
                    Entry("Cancelled", "2026-02-11T09:00:00Z", "regulator@ea.test", "Submitted in error"),
                ],
                _ => [Entry("Submitted", "2025-11-03T09:15:00Z", "producer@acme.test")],
            }
        );

    // Submitted, accepted by first@ea.test, then cancelled by second@ea.test (regulator-2, Alex Jones).
    private static ComplianceDeclaration AcceptedThenCancelled(
        DeclarationAuditEntry? accepted = null,
        DeclarationAuditEntry? cancelled = null
    ) =>
        Declaration("Cancelled") with
        {
            Audit =
            [
                Entry("Submitted", "2025-11-03T09:15:00Z", "producer@acme.test"),
                accepted ?? Entry("Accepted", "2026-02-10T14:30:00Z", "first@ea.test"),
                cancelled
                    ?? new DeclarationAuditEntry(
                        Action: "Cancelled",
                        Timestamp: Time("2026-03-02T08:00:00Z"),
                        User: new DeclarationUser(Id: "regulator-2", Email: "second@ea.test", Name: "Alex Jones"),
                        Reason: "Paid twice"
                    ),
            ],
        };

    private static DeclarationOrganisation Organisation() =>
        new(
            Id: Guid.Parse("5dbef606-3611-42f4-b39f-cad828badc12"),
            RegistrationType: "DirectProducer",
            Regulator: "Environment Agency",
            Name: "Acme Packaging Ltd"
        );

    private static DeclarationAuditEntry Entry(string action, string timestamp, string email, string? reason = null) =>
        new(Action: action, Timestamp: Time(timestamp), User: new DeclarationUser(Email: email), Reason: reason);

    private static DateTimeOffset Time(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    // Reads the body while the request is still open: the client disposes it once the call returns.
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent(
                    """{"id":"01JCASE","caseType":"CSoC","stateId":"ACCEPTED","nation":"ENGLAND"}""",
                    Encoding.UTF8,
                    "application/json"
                ),
            };
        }
    }
}
