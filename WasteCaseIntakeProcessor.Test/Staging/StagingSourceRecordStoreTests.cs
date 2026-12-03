using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using WasteCaseIntakeProcessor.Staging;
using WasteCaseIntakeProcessor.Test.TestSupport;

namespace WasteCaseIntakeProcessor.Test.Staging;

public class StagingSourceRecordStoreTests(MongoIntegrationFixture mongo) : IClassFixture<MongoIntegrationFixture>
{
    private const string CaseType = "CSoC";
    private const string SourceId = "65f1f6570bb08052a8a27b01";

    private readonly TestMongoDbClientFactory _factory = new(
        mongo.ConnectionString,
        MongoIntegrationFixture.NewDatabaseName()
    );

    [Fact]
    public async Task Upsert_when_record_is_new_inserts_it_with_every_field()
    {
        var store = CreateStore();

        var outcome = await store.Upsert(Record(version: 1, status: "Submitted", runId: "run-1"), Token);

        Assert.Equal(StagingUpsertOutcome.Inserted, outcome);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal(CaseType, document["caseType"].AsString);
        Assert.Equal(SourceId, document["sourceSystemId"].AsString);
        Assert.Equal(1, document["sourceVersion"].AsInt32);
        Assert.Equal("Submitted", document["sourceStatus"].AsString);
        Assert.Equal(Payload("Submitted"), document["payload"].AsBsonDocument);
        Assert.Equal("run-1", document["lastSeenRunId"].AsString);
        Assert.Equal(BsonType.ObjectId, document["_id"].BsonType);
    }

    [Fact]
    public async Task Upsert_when_same_version_and_payload_only_records_the_run()
    {
        var store = CreateStore();
        await store.Upsert(Record(version: 1, status: "Submitted", runId: "run-1"), Token);
        var before = Assert.Single(await RawDocuments());

        var outcome = await store.Upsert(Record(version: 1, status: "Submitted", runId: "run-2"), Token);

        Assert.Equal(StagingUpsertOutcome.Unchanged, outcome);
        var after = Assert.Single(await RawDocuments());
        Assert.Equal("run-2", after["lastSeenRunId"].AsString);
        before["lastSeenRunId"] = "run-2";
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Upsert_when_version_changed_replaces_the_record_in_place()
    {
        var store = CreateStore();
        await store.Upsert(Record(version: 1, status: "Submitted", runId: "run-1"), Token);
        var id = Assert.Single(await RawDocuments())["_id"];

        var outcome = await store.Upsert(Record(version: 2, status: "Accepted", runId: "run-2"), Token);

        Assert.Equal(StagingUpsertOutcome.Updated, outcome);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal(id, document["_id"]);
        Assert.Equal(2, document["sourceVersion"].AsInt32);
        Assert.Equal("Accepted", document["sourceStatus"].AsString);
        Assert.Equal(Payload("Accepted"), document["payload"].AsBsonDocument);
        Assert.Equal("run-2", document["lastSeenRunId"].AsString);
    }

    [Fact]
    public async Task Upsert_when_same_version_but_payload_changed_replaces_the_payload()
    {
        var store = CreateStore();
        await store.Upsert(Record(version: 1, status: "Submitted", runId: "run-1"), Token);
        var changed = Record(version: 1, status: "Submitted", runId: "run-2") with
        {
            Payload = Payload("Submitted").Add("businessCountry", "GB-ENG"),
        };

        var outcome = await store.Upsert(changed, Token);

        Assert.Equal(StagingUpsertOutcome.Updated, outcome);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal("GB-ENG", document["payload"]["businessCountry"].AsString);
        Assert.Equal("run-2", document["lastSeenRunId"].AsString);
    }

    [Fact]
    public async Task Upsert_when_same_version_and_payload_but_status_changed_records_the_new_status()
    {
        var store = CreateStore();
        await store.Upsert(Record(version: 1, status: "Submitted", runId: "run-1"), Token);

        var outcome = await store.Upsert(
            Record(version: 1, status: "Submitted", runId: "run-2") with
            {
                SourceStatus = "Accepted",
            },
            Token
        );

        Assert.Equal(StagingUpsertOutcome.Updated, outcome);
        Assert.Equal("Accepted", Assert.Single(await RawDocuments())["sourceStatus"].AsString);
    }

    [Theory]
    [InlineData("$type")]
    [InlineData("$id")]
    public async Task Upsert_when_payload_starts_with_a_dollar_key_still_compares_it(string firstKey)
    {
        var store = CreateStore();
        var payload = new BsonDocument { { firstKey, "declaration" }, { "id", SourceId } };
        var record = Record(version: 1, status: "Submitted", runId: "run-1") with { Payload = payload };

        var first = await store.Upsert(record, Token);
        var second = await store.Upsert(record with { RunId = "run-2" }, Token);

        Assert.Equal(StagingUpsertOutcome.Inserted, first);
        Assert.Equal(StagingUpsertOutcome.Unchanged, second);
        Assert.Equal(payload, Assert.Single(await RawDocuments())["payload"].AsBsonDocument);
    }

    [Fact]
    public async Task Upsert_when_same_source_id_under_another_case_type_keeps_both()
    {
        var store = CreateStore();
        await store.Upsert(Record(version: 1, status: "Submitted", runId: "run-1"), Token);

        var outcome = await store.Upsert(
            Record(version: 1, status: "Submitted", runId: "run-1") with
            {
                CaseType = "OtherCaseType",
            },
            Token
        );

        Assert.Equal(StagingUpsertOutcome.Inserted, outcome);
        Assert.Equal(2, (await RawDocuments()).Count);
    }

    [Fact]
    public async Task Store_creates_a_unique_index_on_case_type_and_source_id()
    {
        CreateStore();

        var indexes = await (await Collection().Indexes.ListAsync(Token)).ToListAsync(Token);

        var index = Assert.Single(indexes, i => i["key"].AsBsonDocument.Contains("sourceSystemId"));
        Assert.Equal(new BsonDocument { { "caseType", 1 }, { "sourceSystemId", 1 } }, index["key"].AsBsonDocument);
        Assert.True(index["unique"].AsBoolean);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private StagingSourceRecordStore CreateStore() => new(_factory, NullLoggerFactory.Instance);

    private IMongoCollection<BsonDocument> Collection() =>
        _factory.GetCollection<BsonDocument>(StagingSourceRecordStore.CollectionName);

    private async Task<List<BsonDocument>> RawDocuments() =>
        await Collection().Find(FilterDefinition<BsonDocument>.Empty).ToListAsync(Token);

    [Fact]
    public async Task Upsert_when_a_newer_version_is_staged_writes_nothing_and_says_so()
    {
        var store = CreateStore();
        await store.Upsert(Record(version: 2, status: "Accepted", runId: "run-2"), Token);
        var before = Assert.Single(await RawDocuments());

        var outcome = await store.Upsert(Record(version: 1, status: "Submitted", runId: "run-1"), Token);

        Assert.Equal(StagingUpsertOutcome.Older, outcome);
        Assert.Equal(before, Assert.Single(await RawDocuments()));
    }

    [Fact]
    public async Task Upsert_when_the_staged_version_is_the_same_still_replaces_a_changed_payload()
    {
        var store = CreateStore();
        await store.Upsert(Record(version: 2, status: "Accepted", runId: "run-1"), Token);

        var outcome = await store.Upsert(
            Record(version: 2, status: "Accepted", runId: "run-2") with
            {
                Payload = Payload("Accepted").Add("businessCountry", "GB-WLS"),
            },
            Token
        );

        Assert.Equal(StagingUpsertOutcome.Updated, outcome);
        Assert.Equal("GB-WLS", Assert.Single(await RawDocuments())["payload"]["businessCountry"].AsString);
    }

    [Fact]
    public async Task Upsert_when_the_payload_has_decimals_the_same_record_again_is_unchanged()
    {
        var store = CreateStore();
        var record = Record(version: 1, status: "Submitted", runId: "run-1") with
        {
            Payload = Payload("Submitted").Add("obligationCoveragePercentage", new BsonDecimal128(87.30m)),
        };
        await store.Upsert(record, Token);

        var outcome = await store.Upsert(record with { RunId = "run-2" }, Token);

        Assert.Equal(StagingUpsertOutcome.Unchanged, outcome);
        Assert.Equal(87.30m, Assert.Single(await RawDocuments())["payload"]["obligationCoveragePercentage"].AsDecimal);
    }

    [Fact]
    public async Task Upsert_when_status_is_missing_stores_it_as_null_and_compares_it()
    {
        var store = CreateStore();
        var noStatus = Record(version: 1, status: "Submitted", runId: "run-1") with { SourceStatus = null };

        var inserted = await store.Upsert(noStatus, Token);
        var unchanged = await store.Upsert(noStatus with { RunId = "run-2" }, Token);
        var updated = await store.Upsert(noStatus with { SourceStatus = "Submitted", RunId = "run-3" }, Token);

        Assert.Equal(
            [StagingUpsertOutcome.Inserted, StagingUpsertOutcome.Unchanged, StagingUpsertOutcome.Updated],
            [inserted, unchanged, updated]
        );
        var document = Assert.Single(await RawDocuments());
        Assert.Equal("Submitted", document["sourceStatus"].AsString);
    }

    [Fact]
    public async Task Upsert_when_status_is_missing_stores_null_in_the_document()
    {
        var store = CreateStore();

        await store.Upsert(Record(version: 1, status: "Submitted", runId: "run-1") with { SourceStatus = null }, Token);

        Assert.Equal(BsonNull.Value, Assert.Single(await RawDocuments())["sourceStatus"]);
    }

    private static StagedSourceRecordWrite Record(int version, string status, string runId) =>
        new(CaseType, SourceId, version, status, Payload(status), runId);

    private static BsonDocument Payload(string status) =>
        new()
        {
            { "id", SourceId },
            { "status", status },
            { "obligationYear", 2026 },
        };
}
