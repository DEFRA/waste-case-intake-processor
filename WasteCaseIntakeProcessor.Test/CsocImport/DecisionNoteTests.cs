using System.Globalization;
using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class DecisionNoteTests
{
    private static readonly DeclarationAuditEntry s_submitted = Entry("Submitted", "2026-02-01T10:00:00Z", "a@b.test");

    [Fact]
    public void For_accepted_names_who_accepted_it_and_when()
    {
        var declaration = Declaration(
            "Accepted",
            s_submitted,
            Entry("Accepted", "2026-02-10T14:30:00Z", "regulator@ea.test")
        );

        Assert.Equal(
            "Accepted by regulator@ea.test on 2026-02-10T14:30:00Z before this case was imported.",
            DecisionNote.For(declaration)
        );
    }

    [Fact]
    public void For_cancelled_names_who_cancelled_it_when_and_why()
    {
        var declaration = Declaration(
            "Cancelled",
            s_submitted,
            Entry("Cancelled", "2026-02-11T09:00:00Z", "regulator@ea.test", "Submitted in error")
        );

        Assert.Equal(
            "Cancelled by regulator@ea.test on 2026-02-11T09:00:00Z before this case was imported. Reason: Submitted in error",
            DecisionNote.For(declaration)
        );
    }

    [Fact]
    public void For_submitted_has_no_note()
    {
        Assert.Null(DecisionNote.For(Declaration("Submitted", s_submitted)));
    }

    [Fact]
    public void For_accepted_then_cancelled_gives_the_cancellation_only()
    {
        var declaration = Declaration(
            "Cancelled",
            s_submitted,
            Entry("Accepted", "2026-02-10T14:30:00Z", "first@ea.test"),
            Entry("Cancelled", "2026-03-02T08:00:00Z", "second@ea.test", "Paid twice")
        );

        Assert.Equal(
            "Cancelled by second@ea.test on 2026-03-02T08:00:00Z before this case was imported. Reason: Paid twice",
            DecisionNote.For(declaration)
        );
    }

    [Fact]
    public void ForAcceptance_of_accepted_then_cancelled_names_who_accepted_it_and_when()
    {
        var declaration = Declaration(
            "Cancelled",
            s_submitted,
            Entry("Accepted", "2026-02-10T14:30:00Z", "first@ea.test"),
            Entry("Cancelled", "2026-03-02T08:00:00Z", "second@ea.test", "Paid twice")
        );

        Assert.Equal(
            "Accepted by first@ea.test on 2026-02-10T14:30:00Z before this case was imported.",
            DecisionNote.ForAcceptance(declaration)
        );
    }

    [Fact]
    public void For_uses_the_last_audit_entry_for_the_status()
    {
        var declaration = Declaration(
            "Accepted",
            Entry("Accepted", "2026-02-10T14:30:00Z", "earlier@ea.test"),
            Entry("Accepted", "2026-02-12T14:30:00Z", "later@ea.test")
        );

        Assert.Equal(
            "Accepted by later@ea.test on 2026-02-12T14:30:00Z before this case was imported.",
            DecisionNote.For(declaration)
        );
    }

    [Theory]
    [InlineData("2026-07-01T00:15:30+01:00", "2026-06-30T23:15:30Z")]
    [InlineData("2026-01-31T23:30:00Z", "2026-01-31T23:30:00Z")]
    [InlineData("2026-02-10T14:30:00.987Z", "2026-02-10T14:30:00Z")]
    public void For_gives_the_time_in_utc_to_the_second(string timestamp, string time)
    {
        var declaration = Declaration("Accepted", Entry("Accepted", timestamp, "regulator@ea.test"));

        Assert.Equal(
            $"Accepted by regulator@ea.test on {time} before this case was imported.",
            DecisionNote.For(declaration)
        );
    }

    [Theory]
    [InlineData("Accepted")]
    [InlineData("Cancelled")]
    public void For_without_an_audit_entry_for_the_status_has_no_note(string status)
    {
        Assert.Null(DecisionNote.For(Declaration(status, s_submitted)));
        Assert.Null(DecisionNote.For(new ComplianceDeclaration(Id: "id", Version: 1, Status: status)));
    }

    [Fact]
    public void For_when_the_audit_entry_has_no_email_or_no_timestamp_leaves_that_part_out()
    {
        Assert.Equal(
            "Accepted on 2026-02-10T14:30:00Z before this case was imported.",
            DecisionNote.For(
                Declaration(
                    "Accepted",
                    new DeclarationAuditEntry(Action: "Accepted", Timestamp: Time("2026-02-10T14:30:00Z"))
                )
            )
        );
        Assert.Equal(
            "Accepted on 2026-02-10T14:30:00Z before this case was imported.",
            DecisionNote.For(Declaration("Accepted", Entry("Accepted", "2026-02-10T14:30:00Z", " ")))
        );
        Assert.Equal(
            "Accepted by regulator@ea.test before this case was imported.",
            DecisionNote.For(
                Declaration(
                    "Accepted",
                    new DeclarationAuditEntry(Action: "Accepted", User: new DeclarationUser(Email: "regulator@ea.test"))
                )
            )
        );
        Assert.Equal(
            "Accepted before this case was imported.",
            DecisionNote.For(Declaration("Accepted", new DeclarationAuditEntry(Action: "Accepted")))
        );
        Assert.Equal(
            "Cancelled on 2026-02-11T09:00:00Z before this case was imported. Reason: Submitted in error",
            DecisionNote.For(
                Declaration(
                    "Cancelled",
                    new DeclarationAuditEntry(
                        Action: "Cancelled",
                        Timestamp: Time("2026-02-11T09:00:00Z"),
                        Reason: "Submitted in error"
                    )
                )
            )
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void For_cancelled_without_a_reason_throws_missing_cancellation_reason(string? reason)
    {
        AssertReason(
            "missing-cancellation-reason",
            Declaration("Cancelled", Entry("Cancelled", "2026-02-11T09:00:00Z", "regulator@ea.test", reason))
        );
    }

    [Fact]
    public void For_allows_a_note_of_exactly_the_case_management_limit_and_refuses_a_longer_one()
    {
        const string prefix =
            "Cancelled by regulator@ea.test on 2026-02-11T09:00:00Z before this case was imported. Reason: ";
        var longest = new string('x', DecisionNote.MaxLength - prefix.Length);

        Assert.Equal(DecisionNote.MaxLength, DecisionNote.For(Cancelled(longest))!.Length);
        AssertReason("decision-note-too-long", Cancelled(longest + "x"));
        Assert.Equal(4000, DecisionNote.MaxLength);
    }

    [Theory]
    [InlineData(null, "missing-status")]
    [InlineData("accepted", "unknown-status")]
    [InlineData("Unsubmitted", "unknown-status")]
    public void For_when_status_missing_or_unknown_throws_with_its_reason(string? status, string reason)
    {
        AssertReason(reason, Declaration(status, Entry("Accepted", "2026-02-10T14:30:00Z", "regulator@ea.test")));
    }

    private static ComplianceDeclaration Cancelled(string reason) =>
        Declaration("Cancelled", Entry("Cancelled", "2026-02-11T09:00:00Z", "regulator@ea.test", reason));

    private static void AssertReason(string reason, ComplianceDeclaration declaration)
    {
        var exception = Assert.Throws<IntakeEventProcessingException>(() => DecisionNote.For(declaration));
        Assert.Equal(reason, exception.Reason);
    }

    private static ComplianceDeclaration Declaration(string? status, params DeclarationAuditEntry[] audit) =>
        new(Id: "65f1f6570bb08052a8a27b04", Version: 3, Status: status, Audit: audit);

    private static DeclarationAuditEntry Entry(string action, string timestamp, string email, string? reason = null) =>
        new(Action: action, Timestamp: Time(timestamp), User: new DeclarationUser(Email: email), Reason: reason);

    private static DateTimeOffset Time(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
}
