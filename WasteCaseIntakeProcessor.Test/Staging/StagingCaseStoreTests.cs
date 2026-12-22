using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using WasteCaseIntakeProcessor.Staging;
using WasteCaseIntakeProcessor.Test.TestSupport;

namespace WasteCaseIntakeProcessor.Test.Staging;

public class StagingCaseStoreTests(MongoIntegrationFixture mongo) : IClassFixture<MongoIntegrationFixture>
{
    private const string CaseType = "CSoC";
    private const string SecondCaseType = "SecondCaseType";
    private const string SourceId = "65f1f6570bb08052a8a27b01";

    private readonly TestMongoDbClientFactory _factory = new(
        mongo.ConnectionString,
        MongoIntegrationFixture.NewDatabaseName()
    );

    [Fact]
    public async Task Upsert_when_case_is_new_inserts_it_with_every_field()
    {
        var store = CreateStore();

        var outcome = await store.Upsert(Pending(version: 1, runId: "run-1"), Token);

        Assert.Equal(StagingUpsertOutcome.Inserted, outcome);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal(BsonType.ObjectId, document["_id"].BsonType);
        Assert.Equal(CaseType, document["caseType"].AsString);
        Assert.Equal(SourceId, document["sourceSystemId"].AsString);
        Assert.Equal(1, document["sourceVersion"].AsInt32);
        Assert.Equal("Pending", document["status"].AsString);
        Assert.Equal(BsonNull.Value, document["invalidReason"]);
        Assert.Equal("ACCEPTED", document["state"].AsString);
        Assert.Equal(Request("ACCEPTED"), document["request"].AsBsonDocument);
        Assert.Equal(
            new BsonArray { "Accepted by a@b.test on 2026-02-10T14:30:00Z before this case was imported." },
            document["decisionNotes"].AsBsonArray
        );
        Assert.Equal("run-1", document["lastSeenRunId"].AsString);
    }

    [Fact]
    public async Task Upsert_when_nothing_changed_only_records_the_run()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1"), Token);
        var before = Assert.Single(await RawDocuments());

        var outcome = await store.Upsert(Pending(version: 1, runId: "run-2"), Token);

        Assert.Equal(StagingUpsertOutcome.Unchanged, outcome);
        var after = Assert.Single(await RawDocuments());
        before["lastSeenRunId"] = "run-2";
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Upsert_when_the_source_version_changed_replaces_the_case_in_place_as_pending()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1"), Token);
        var id = Assert.Single(await RawDocuments())["_id"];

        var outcome = await store.Upsert(
            Pending(version: 2, runId: "run-2") with
            {
                State = "CANCELLED",
                Request = Request("CANCELLED"),
            },
            Token
        );

        Assert.Equal(StagingUpsertOutcome.Updated, outcome);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal(id, document["_id"]);
        Assert.Equal(2, document["sourceVersion"].AsInt32);
        Assert.Equal("CANCELLED", document["state"].AsString);
        Assert.Equal(Request("CANCELLED"), document["request"].AsBsonDocument);
        Assert.Equal("run-2", document["lastSeenRunId"].AsString);
    }

    [Fact]
    public async Task Upsert_when_the_same_version_differs_in_what_was_worked_out_replaces_it()
    {
        var store = CreateStore();
        var first = Pending(version: 1, runId: "run-1");
        await store.Upsert(first, Token);

        var changes = new[]
        {
            first with
            {
                Request = Request("ACCEPTED").Add("orgId", "another"),
            },
            first with
            {
                DecisionNotes = ["Accepted by c@d.test on 2026-02-11T09:00:00Z before this case was imported."],
            },
            first with
            {
                State = "SUBMITTED",
                Request = Request("SUBMITTED"),
                DecisionNotes = [],
            },
            Invalid(version: 1, runId: "run-1", reason: "missing-created"),
            Invalid(version: 1, runId: "run-1", reason: "unknown-regulator"),
        };

        foreach (var change in changes)
        {
            Assert.Equal(StagingUpsertOutcome.Updated, await store.Upsert(change, Token));
            Assert.Equal(StagingUpsertOutcome.Unchanged, await store.Upsert(change, Token));
        }

        Assert.Equal("unknown-regulator", Assert.Single(await RawDocuments())["invalidReason"].AsString);
    }

    [Fact]
    public async Task Upsert_stores_and_compares_the_notes_in_order()
    {
        var store = CreateStore();
        string[] notes =
        [
            "Accepted by a@b.test on 2026-02-10T14:30:00Z before this case was imported.",
            "Cancelled by c@d.test on 2026-03-02T08:00:00Z before this case was imported. Reason: Paid twice",
        ];
        var first = Pending(version: 1, runId: "run-1") with { DecisionNotes = notes };

        var inserted = await store.Upsert(first, Token);
        var same = await store.Upsert(first with { DecisionNotes = [notes[0], notes[1]] }, Token);
        var reordered = await store.Upsert(first with { DecisionNotes = [notes[1], notes[0]] }, Token);

        Assert.Equal(StagingUpsertOutcome.Inserted, inserted);
        Assert.Equal(StagingUpsertOutcome.Unchanged, same);
        Assert.Equal(StagingUpsertOutcome.Updated, reordered);
        Assert.Equal(new BsonArray { notes[1], notes[0] }, Assert.Single(await RawDocuments())["decisionNotes"]);
        Assert.Equal([notes[1], notes[0]], Assert.Single(await store.ToLoad([CaseType], "run-1", Token)).DecisionNotes);
    }

    [Fact]
    public async Task Upsert_when_a_case_becomes_invalid_clears_its_request_and_note_and_back_clears_the_reason()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1"), Token);

        var invalid = await store.Upsert(Invalid(version: 2, runId: "run-2", reason: "missing-created"), Token);
        var invalidDocument = Assert.Single(await RawDocuments());
        var pending = await store.Upsert(Pending(version: 3, runId: "run-3"), Token);
        var pendingDocument = Assert.Single(await RawDocuments());

        Assert.Equal(StagingUpsertOutcome.Updated, invalid);
        Assert.Equal("Invalid", invalidDocument["status"].AsString);
        Assert.Equal("missing-created", invalidDocument["invalidReason"].AsString);
        Assert.Equal(BsonNull.Value, invalidDocument["state"]);
        Assert.Equal(BsonNull.Value, invalidDocument["request"]);
        Assert.Equal(new BsonArray(), invalidDocument["decisionNotes"]);

        Assert.Equal(StagingUpsertOutcome.Updated, pending);
        Assert.Equal("Pending", pendingDocument["status"].AsString);
        Assert.Equal(BsonNull.Value, pendingDocument["invalidReason"]);
        Assert.Equal(Request("ACCEPTED"), pendingDocument["request"].AsBsonDocument);
    }

    [Fact]
    public async Task Upsert_when_an_invalid_case_is_read_again_unchanged_keeps_it_invalid()
    {
        var store = CreateStore();
        await store.Upsert(Invalid(version: 1, runId: "run-1", reason: "unknown-status"), Token);

        var outcome = await store.Upsert(Invalid(version: 1, runId: "run-2", reason: "unknown-status"), Token);

        Assert.Equal(StagingUpsertOutcome.Unchanged, outcome);
        Assert.Equal("Invalid", Assert.Single(await RawDocuments())["status"].AsString);
    }

    [Fact]
    public async Task Upsert_when_unchanged_leaves_a_status_set_after_staging_alone_and_a_change_makes_it_pending()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1"), Token);
        // As a later step (loading into Case Management) would record its result.
        await Collection()
            .UpdateOneAsync(
                new BsonDocument("sourceSystemId", SourceId),
                new BsonDocument("$set", new BsonDocument("status", "Created")),
                cancellationToken: Token
            );

        var unchanged = await store.Upsert(Pending(version: 1, runId: "run-2"), Token);
        var statusAfterUnchanged = Assert.Single(await RawDocuments())["status"].AsString;
        var updated = await store.Upsert(Pending(version: 2, runId: "run-3"), Token);

        Assert.Equal(StagingUpsertOutcome.Unchanged, unchanged);
        Assert.Equal("Created", statusAfterUnchanged);
        Assert.Equal(StagingUpsertOutcome.Updated, updated);
        Assert.Equal("Pending", Assert.Single(await RawDocuments())["status"].AsString);
    }

    [Fact]
    public async Task Upsert_when_a_newer_version_is_staged_writes_nothing_and_says_so()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 2, runId: "run-2"), Token);
        var before = Assert.Single(await RawDocuments());

        var outcome = await store.Upsert(Invalid(version: 1, runId: "run-1", reason: "missing-status"), Token);

        Assert.Equal(StagingUpsertOutcome.Older, outcome);
        Assert.Equal(before, Assert.Single(await RawDocuments()));
    }

    [Fact]
    public async Task Upsert_when_same_source_id_under_another_case_type_keeps_both()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1"), Token);

        var outcome = await store.Upsert(
            Pending(version: 1, runId: "run-1") with
            {
                CaseType = "OtherCaseType",
            },
            Token
        );

        Assert.Equal(StagingUpsertOutcome.Inserted, outcome);
        Assert.Equal(2, (await RawDocuments()).Count);
    }

    [Fact]
    public async Task MarkNotSeen_marks_only_the_case_types_unloaded_cases_the_run_did_not_see()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-2") with { SourceSystemId = "seen" }, Token);
        await store.Upsert(Pending(version: 1, runId: "run-1") with { SourceSystemId = "gone-pending" }, Token);
        await store.Upsert(
            Invalid(version: 1, runId: "run-1", reason: "missing-created") with
            {
                SourceSystemId = "gone-invalid",
            },
            Token
        );
        await store.Upsert(Pending(version: 1, runId: "run-1") with { SourceSystemId = "gone-loaded" }, Token);
        await store.Upsert(
            Pending(version: 1, runId: "run-1") with
            {
                SourceSystemId = "other",
                CaseType = "OtherCaseType",
            },
            Token
        );
        await Collection()
            .UpdateOneAsync(
                new BsonDocument("sourceSystemId", "gone-loaded"),
                new BsonDocument("$set", new BsonDocument("status", "Created")),
                cancellationToken: Token
            );

        var marked = await store.MarkNotSeen([CaseType], "run-2", Token);

        Assert.Equal(2, marked);
        var documents = (await RawDocuments()).ToDictionary(document => document["sourceSystemId"].AsString);
        foreach (var gone in new[] { "gone-pending", "gone-invalid" })
        {
            Assert.Equal("Invalid", documents[gone]["status"].AsString);
            Assert.Equal(StagedCase.DeletedInSourceReason, documents[gone]["invalidReason"].AsString);
            Assert.Equal(BsonNull.Value, documents[gone]["state"]);
            Assert.Equal(BsonNull.Value, documents[gone]["request"]);
            Assert.Equal(new BsonArray(), documents[gone]["decisionNotes"]);
        }
        Assert.Equal("deleted-in-source", StagedCase.DeletedInSourceReason);
        Assert.Equal("Pending", documents["seen"]["status"].AsString);
        Assert.Equal("Created", documents["gone-loaded"]["status"].AsString);
        Assert.Equal("Pending", documents["other"]["status"].AsString);
    }

    [Fact]
    public async Task MarkNotSeen_counts_a_case_already_marked_again()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1"), Token);
        await store.MarkNotSeen([CaseType], "run-2", Token);

        var marked = await store.MarkNotSeen([CaseType], "run-3", Token);

        Assert.Equal(1, marked);
    }

    [Fact]
    public async Task Upsert_when_a_case_marked_deleted_is_read_again_makes_it_pending()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1"), Token);
        await store.MarkNotSeen([CaseType], "run-2", Token);

        var outcome = await store.Upsert(Pending(version: 1, runId: "run-3"), Token);

        Assert.Equal(StagingUpsertOutcome.Updated, outcome);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal("Pending", document["status"].AsString);
        Assert.Equal(BsonNull.Value, document["invalidReason"]);
        Assert.Equal(Request("ACCEPTED"), document["request"].AsBsonDocument);
    }

    [Fact]
    public async Task DeleteCaseTypes_deletes_every_case_of_the_case_type_whatever_its_status_and_no_other()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1") with { SourceSystemId = "pending" }, Token);
        await store.Upsert(
            Invalid(version: 1, runId: "run-1", reason: "missing-created") with
            {
                SourceSystemId = "invalid",
            },
            Token
        );
        await store.Upsert(Pending(version: 1, runId: "run-1") with { SourceSystemId = "loaded" }, Token);
        await Collection()
            .UpdateOneAsync(
                new BsonDocument("sourceSystemId", "loaded"),
                new BsonDocument("$set", new BsonDocument("status", "Created")),
                cancellationToken: Token
            );
        await store.Upsert(
            Pending(version: 1, runId: "run-1") with
            {
                SourceSystemId = "other",
                CaseType = "OtherCaseType",
            },
            Token
        );

        var deleted = await store.DeleteCaseTypes([CaseType], Token);

        Assert.Equal(3, deleted);
        var left = Assert.Single(await RawDocuments());
        Assert.Equal("OtherCaseType", left["caseType"].AsString);
        Assert.Equal(0, await store.DeleteCaseTypes([CaseType], Token));
    }

    [Fact]
    public async Task CountRun_counts_only_the_case_types_cases_the_run_saw_by_status_state_reason_and_nation()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-2") with { SourceSystemId = "a" }, Token);
        await store.Upsert(
            Pending(version: 1, runId: "run-2") with
            {
                SourceSystemId = "b",
                State = "SUBMITTED",
                Request = Request("SUBMITTED", nation: "WALES"),
            },
            Token
        );
        await store.Upsert(
            Invalid(version: 1, runId: "run-2", reason: "missing-created") with
            {
                SourceSystemId = "c",
            },
            Token
        );
        await store.Upsert(Pending(version: 1, runId: "run-1") with { SourceSystemId = "not-seen" }, Token);
        await store.Upsert(
            Pending(version: 1, runId: "run-2") with
            {
                SourceSystemId = "other",
                CaseType = "OtherCaseType",
            },
            Token
        );

        var counts = await store.CountRun([CaseType], "run-2", Token);

        Assert.Equal(3, counts.Cases);
        Assert.Equal(Counts(("Invalid", 1), ("Pending", 2)), counts.Status);
        Assert.Equal(Counts(("ACCEPTED", 1), ("SUBMITTED", 1)), counts.State);
        Assert.Equal(Counts(("missing-created", 1)), counts.InvalidReason);
        Assert.Equal(Counts(("ENGLAND", 1), ("WALES", 1)), counts.Nation);
    }

    [Fact]
    public async Task CountRun_counts_loaded_cases_in_their_state_and_nation()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-2") with { SourceSystemId = "a" }, Token);
        await store.Upsert(
            Pending(version: 1, runId: "run-2") with
            {
                SourceSystemId = "b",
                Request = Request("ACCEPTED", nation: "WALES"),
            },
            Token
        );
        await Load("b", new StagedCaseOutcome(StagedCaseStatus.Created, "case-b", "ACCEPTED", true, null));

        var counts = await store.CountRun([CaseType], "run-2", Token);

        Assert.Equal(Counts(("Pending", 1), ("Created", 1)), counts.Status);
        Assert.Equal(Counts(("ACCEPTED", 2)), counts.State);
        Assert.Equal(Counts(("ENGLAND", 1), ("WALES", 1)), counts.Nation);
        var accepted = Assert.Single(counts.StatusByState);
        Assert.Equal("ACCEPTED", accepted.Key);
        Assert.Equal(Counts(("Pending", 1), ("Created", 1)), accepted.Value);
    }

    [Fact]
    public async Task ToLoad_returns_the_runs_pending_and_failed_cases_of_the_case_types_in_case_type_and_id_order()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-2") with { SourceSystemId = "c" }, Token);
        await store.Upsert(Pending(version: 1, runId: "run-2") with { SourceSystemId = "a" }, Token);
        await store.Upsert(
            Pending(version: 1, runId: "run-2") with
            {
                SourceSystemId = "a",
                CaseType = SecondCaseType,
            },
            Token
        );
        await store.Upsert(Pending(version: 1, runId: "run-2") with { SourceSystemId = "failed" }, Token);
        await Load("failed", new StagedCaseOutcome(StagedCaseStatus.Failed, null, null, false, "http-500"));
        await store.Upsert(Pending(version: 1, runId: "run-2") with { SourceSystemId = "created" }, Token);
        await Load("created", new StagedCaseOutcome(StagedCaseStatus.Created, "case-1", "ACCEPTED", true, null));
        await store.Upsert(
            Invalid(version: 1, runId: "run-2", reason: "missing-created") with
            {
                SourceSystemId = "invalid",
            },
            Token
        );
        await store.Upsert(Pending(version: 1, runId: "run-1") with { SourceSystemId = "not-seen" }, Token);
        await store.Upsert(
            Pending(version: 1, runId: "run-2") with
            {
                SourceSystemId = "other",
                CaseType = "OtherCaseType",
            },
            Token
        );

        var toLoad = await store.ToLoad([CaseType, SecondCaseType], "run-2", Token);

        Assert.Equal(
            [(CaseType, "a"), (CaseType, "c"), (CaseType, "failed"), (SecondCaseType, "a")],
            toLoad.Select(stagedCase => (stagedCase.CaseType, stagedCase.SourceSystemId))
        );
        Assert.Equal(Request("ACCEPTED"), toLoad[0].Request);
    }

    [Fact]
    public async Task LoadSummary_counts_staged_against_loaded_and_lists_the_cases_behind_each_difference()
    {
        var store = CreateStore();
        await Stage("submitted", "SUBMITTED", "WALES");
        await Stage("accepted", "ACCEPTED", "ENGLAND");
        await Load("accepted", new StagedCaseOutcome(StagedCaseStatus.Created, "case-1", "ACCEPTED", true, null));
        await Stage("cancelled", "CANCELLED", "ENGLAND");
        await Load(
            "cancelled",
            new StagedCaseOutcome(StagedCaseStatus.AlreadyExists, "case-2", "CANCELLED", true, null)
        );
        await Stage("mismatch", "ACCEPTED", "ENGLAND");
        await Load(
            "mismatch",
            new StagedCaseOutcome(StagedCaseStatus.StateMismatch, "case-3", "SUBMITTED", false, null)
        );
        await Stage("failed", "ACCEPTED", "ENGLAND");
        await Load("failed", new StagedCaseOutcome(StagedCaseStatus.Failed, null, null, false, "http-500"));
        await store.Upsert(Invalid(1, "run-2", "missing-created") with { SourceSystemId = "invalid" }, Token);
        await store.Upsert(
            Invalid(1, "run-2", "missing-created") with
            {
                SourceSystemId = "loaded-then-invalid",
            },
            Token
        );
        await Load(
            "loaded-then-invalid",
            new StagedCaseOutcome(StagedCaseStatus.Invalid, "case-4", "ACCEPTED", true, null)
        );
        await store.Upsert(Pending(version: 1, runId: "run-1") with { SourceSystemId = "other-run" }, Token);

        var summary = await store.LoadSummary([CaseType], "run-2", limit: 10, Token);

        Assert.Equal(5, summary.Staged.Cases);
        Assert.Equal(Counts(("SUBMITTED", 1), ("ACCEPTED", 3), ("CANCELLED", 1)), summary.Staged.State);
        Assert.Equal(Counts(("WALES", 1), ("ENGLAND", 4)), summary.Staged.Nation);
        Assert.Equal(2, summary.Loaded.Cases);
        Assert.Equal(Counts(("ACCEPTED", 1), ("CANCELLED", 1)), summary.Loaded.State);
        Assert.Equal(Counts(("ENGLAND", 2)), summary.Loaded.Nation);
        var notLoaded = Assert.Single(summary.NotLoaded);
        Assert.Equal(CaseType, notLoaded.Key);
        Assert.Equal(["failed", "submitted"], notLoaded.Value.Ids);
        var mismatch = Assert.Single(summary.StateMismatches.Cases);
        Assert.Equal(
            (CaseType, "mismatch", "ACCEPTED", "SUBMITTED"),
            (mismatch.CaseType, mismatch.SourceSystemId, mismatch.State, mismatch.CaseState)
        );
        Assert.Equal(1, summary.StateMismatches.Count);
        Assert.Equal(["loaded-then-invalid"], Assert.Single(summary.LoadedThenInvalid).Value.Ids);
    }

    [Fact]
    public async Task LoadSummary_caps_the_lists_and_keeps_the_exact_counts()
    {
        var store = CreateStore();
        foreach (var id in new[] { "a", "b", "c" })
            await Stage(id, "ACCEPTED", "ENGLAND");
        foreach (var id in new[] { "m1", "m2" })
        {
            await Stage(id, "ACCEPTED", "ENGLAND");
            await Load(id, new StagedCaseOutcome(StagedCaseStatus.StateMismatch, "case", "SUBMITTED", false, null));
        }

        var summary = await store.LoadSummary([CaseType], "run-2", limit: 1, Token);

        var notLoaded = summary.NotLoaded[CaseType];
        Assert.Equal((3, true), (notLoaded.Count, notLoaded.Truncated));
        Assert.Equal(["a"], notLoaded.Ids);
        Assert.Equal((2, true), (summary.StateMismatches.Count, summary.StateMismatches.Truncated));
        Assert.Equal("m1", Assert.Single(summary.StateMismatches.Cases).SourceSystemId);
    }

    [Fact]
    public async Task LoadSummary_for_a_run_with_nothing_staged_is_empty()
    {
        var summary = await CreateStore().LoadSummary([CaseType], "run-9", limit: 10, Token);

        Assert.Equal(0, summary.Staged.Cases);
        Assert.Equal(0, summary.Loaded.Cases);
        Assert.Empty(summary.NotLoaded);
        Assert.Equal(0, summary.StateMismatches.Count);
        Assert.Empty(summary.LoadedThenInvalid);
    }

    [Fact]
    public async Task RecordOutcome_writes_the_status_case_state_note_flag_and_error()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1"), Token);
        var stagedCase = Assert.Single(await store.ToLoad([CaseType], "run-1", Token));

        await store.RecordOutcome(
            stagedCase.Id,
            new StagedCaseOutcome(StagedCaseStatus.Failed, "case-1", "ACCEPTED", false, "note: http-502"),
            Token
        );

        var document = Assert.Single(await RawDocuments());
        Assert.Equal("Failed", document["status"].AsString);
        Assert.Equal("case-1", document["caseId"].AsString);
        Assert.Equal("ACCEPTED", document["caseState"].AsString);
        Assert.False(document["noteAdded"].AsBoolean);
        Assert.Equal("note: http-502", document["loadError"].AsString);
    }

    [Fact]
    public async Task Upsert_when_the_version_changes_after_a_load_keeps_the_case_and_note_flag_and_makes_it_pending()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1"), Token);
        await Load(SourceId, new StagedCaseOutcome(StagedCaseStatus.Created, "case-1", "ACCEPTED", true, null));

        var outcome = await store.Upsert(
            Pending(version: 2, runId: "run-2") with
            {
                State = "CANCELLED",
                Request = Request("CANCELLED"),
            },
            Token
        );

        Assert.Equal(StagingUpsertOutcome.Updated, outcome);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal("Pending", document["status"].AsString);
        Assert.Equal("CANCELLED", document["state"].AsString);
        Assert.Equal("case-1", document["caseId"].AsString);
        Assert.True(document["noteAdded"].AsBoolean);
        Assert.Equal(StagedCaseStatus.Pending, Assert.Single(await store.ToLoad([CaseType], "run-2", Token)).Status);
    }

    [Fact]
    public async Task Upsert_when_nothing_changed_after_a_load_keeps_the_loaded_status_and_records_the_run()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1"), Token);
        await Load(SourceId, new StagedCaseOutcome(StagedCaseStatus.Created, "case-1", "ACCEPTED", true, null));

        var outcome = await store.Upsert(Pending(version: 1, runId: "run-2"), Token);

        Assert.Equal(StagingUpsertOutcome.Unchanged, outcome);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal("Created", document["status"].AsString);
        Assert.Equal("run-2", document["lastSeenRunId"].AsString);
        Assert.Empty(await store.ToLoad([CaseType], "run-2", Token));
    }

    [Fact]
    public async Task CountRun_for_a_run_that_staged_nothing_is_empty()
    {
        var counts = await CreateStore().CountRun([CaseType], "run-9", Token);

        Assert.Equal(0, counts.Cases);
        Assert.Empty(counts.Status);
        Assert.Empty(counts.State);
        Assert.Empty(counts.InvalidReason);
        Assert.Empty(counts.Nation);
    }

    [Fact]
    public async Task InvalidIds_lists_the_case_types_invalid_cases_by_reason_in_id_order_with_exact_counts()
    {
        var store = CreateStore();
        foreach (var id in new[] { "c", "a", "b" })
            await store.Upsert(
                Invalid(version: 1, runId: "run-1", reason: "missing-created") with
                {
                    SourceSystemId = id,
                },
                Token
            );
        await store.Upsert(
            Invalid(version: 1, runId: "run-1", reason: "unknown-regulator") with
            {
                SourceSystemId = "d",
            },
            Token
        );
        await store.Upsert(Pending(version: 1, runId: "run-1") with { SourceSystemId = "pending" }, Token);
        await store.Upsert(
            Invalid(version: 1, runId: "run-1", reason: "missing-created") with
            {
                SourceSystemId = "other",
                CaseType = "OtherCaseType",
            },
            Token
        );

        var ids = await store.InvalidIds([CaseType], limit: 2, Token);

        Assert.Equal(["missing-created", "unknown-regulator"], ids.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(3, ids["missing-created"].Count);
        Assert.Equal(["a", "b"], ids["missing-created"].Ids);
        Assert.True(ids["missing-created"].Truncated);
        Assert.Equal(1, ids["unknown-regulator"].Count);
        Assert.Equal(["d"], ids["unknown-regulator"].Ids);
        Assert.False(ids["unknown-regulator"].Truncated);
    }

    [Fact]
    public async Task The_case_type_methods_cover_every_listed_case_type_and_no_other()
    {
        var store = CreateStore();
        await store.Upsert(Pending(version: 1, runId: "run-1") with { SourceSystemId = "first" }, Token);
        await store.Upsert(
            Pending(version: 1, runId: "run-1") with
            {
                SourceSystemId = "first",
                CaseType = SecondCaseType,
                State = "CANCELLED",
                Request = Request("CANCELLED"),
            },
            Token
        );
        await store.Upsert(
            Invalid(version: 1, runId: "run-1", reason: "missing-created") with
            {
                SourceSystemId = "second",
                CaseType = SecondCaseType,
            },
            Token
        );
        await store.Upsert(
            Pending(version: 1, runId: "run-1") with
            {
                SourceSystemId = "other",
                CaseType = "OtherCaseType",
            },
            Token
        );
        string[] caseTypes = [CaseType, SecondCaseType];

        var counts = await store.CountRun(caseTypes, "run-1", Token);
        var ids = await store.InvalidIds(caseTypes, limit: 10, Token);
        var marked = await store.MarkNotSeen(caseTypes, "run-2", Token);
        var deleted = await store.DeleteCaseTypes(caseTypes, Token);

        Assert.Equal(3, counts.Cases);
        Assert.Equal(Counts(("ACCEPTED", 1), ("CANCELLED", 1)), counts.State);
        Assert.Equal(["second"], ids["missing-created"].Ids);
        Assert.Equal(3, marked);
        Assert.Equal(3, deleted);
        Assert.Equal("OtherCaseType", Assert.Single(await RawDocuments())["caseType"].AsString);
    }

    [Fact]
    public async Task Store_creates_a_unique_index_on_case_type_and_source_id()
    {
        CreateStore();

        var indexes = await (await Collection().Indexes.ListAsync(Token)).ToListAsync(Token);

        var index = Assert.Single(indexes, i => i["name"] == "caseType_sourceSystemId");
        Assert.Equal(new BsonDocument { { "caseType", 1 }, { "sourceSystemId", 1 } }, index["key"].AsBsonDocument);
        Assert.True(index["unique"].AsBoolean);
    }

    [Fact]
    public async Task Store_creates_an_index_on_case_type_status_and_source_id()
    {
        CreateStore();

        var indexes = await (await Collection().Indexes.ListAsync(Token)).ToListAsync(Token);

        var index = Assert.Single(indexes, i => i["name"] == "caseType_status_sourceSystemId");
        Assert.Equal(
            new BsonDocument
            {
                { "caseType", 1 },
                { "status", 1 },
                { "sourceSystemId", 1 },
            },
            index["key"].AsBsonDocument
        );
        Assert.False(index.Contains("unique"));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private StagingCaseStore CreateStore() => new(_factory, NullLoggerFactory.Instance);

    private IMongoCollection<BsonDocument> Collection() =>
        _factory.GetCollection<BsonDocument>(StagingCaseStore.CollectionName);

    private async Task<List<BsonDocument>> RawDocuments() =>
        await Collection().Find(FilterDefinition<BsonDocument>.Empty).ToListAsync(Token);

    // A pending CSoC case seen by run-2, in the state and nation.
    private async Task Stage(string sourceSystemId, string state, string nation) =>
        await CreateStore()
            .Upsert(
                Pending(version: 1, runId: "run-2") with
                {
                    SourceSystemId = sourceSystemId,
                    State = state,
                    Request = Request(state, nation),
                },
                Token
            );

    // Records a load outcome on the CSoC case with the source id, as a load does.
    private async Task Load(string sourceSystemId, StagedCaseOutcome outcome)
    {
        var id = (
            await Collection()
                .Find(
                    Builders<BsonDocument>.Filter.Eq("caseType", CaseType)
                        & Builders<BsonDocument>.Filter.Eq("sourceSystemId", sourceSystemId)
                )
                .SingleAsync(Token)
        )["_id"].AsObjectId;
        await CreateStore().RecordOutcome(id, outcome, Token);
    }

    private static StagedCaseWrite Pending(int version, string runId) =>
        new(
            CaseType,
            SourceId,
            version,
            InvalidReason: null,
            State: "ACCEPTED",
            Request: Request("ACCEPTED"),
            DecisionNotes: ["Accepted by a@b.test on 2026-02-10T14:30:00Z before this case was imported."],
            RunId: runId
        );

    private static StagedCaseWrite Invalid(int version, string runId, string reason) =>
        new(
            CaseType,
            SourceId,
            version,
            InvalidReason: reason,
            State: null,
            Request: null,
            DecisionNotes: [],
            RunId: runId
        );

    private static Dictionary<string, int> Counts(params (string Value, int Count)[] counts) =>
        counts.ToDictionary(count => count.Value, count => count.Count, StringComparer.Ordinal);

    private static BsonDocument Request(string state, string nation = "ENGLAND") =>
        new()
        {
            { "caseType", CaseType },
            { "sourceSystemId", SourceId },
            { "nation", nation },
            { "initialState", state },
            { "createdAt", "2025-11-03T09:15:00+00:00" },
        };
}
