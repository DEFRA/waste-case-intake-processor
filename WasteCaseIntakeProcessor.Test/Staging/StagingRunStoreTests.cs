using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using WasteCaseIntakeProcessor.Staging;
using WasteCaseIntakeProcessor.Test.TestSupport;

namespace WasteCaseIntakeProcessor.Test.Staging;

public class StagingRunStoreTests(MongoIntegrationFixture mongo) : IClassFixture<MongoIntegrationFixture>
{
    private const string CaseType = "CSoC";
    private const string StartedBy = "cip-admin";

    private static readonly DateTimeOffset s_start = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly TestMongoDbClientFactory _factory = new(
        mongo.ConnectionString,
        MongoIntegrationFixture.NewDatabaseName()
    );
    private readonly ManualTimeProvider _clock = new(s_start);

    [Fact]
    public async Task TryStart_when_no_run_is_running_creates_a_running_record_with_every_field()
    {
        var store = CreateStore();

        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        Assert.NotNull(run);
        Assert.Matches("^[0-9a-f]{32}$", run.Id);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal(run.Id, document["_id"].AsString);
        Assert.Equal(CaseType, document["caseType"].AsString);
        Assert.Equal("extract", document["kind"].AsString);
        Assert.Equal("Running", document["status"].AsString);
        Assert.Equal(StartedBy, document["startedBy"].AsString);
        Assert.Equal(s_start.UtcDateTime, document["startedAt"].ToUniversalTime());
        Assert.Equal(
            (s_start + StagingRunStore.LeaseDuration).UtcDateTime,
            document["leaseExpiresAt"].ToUniversalTime()
        );
        Assert.Equal(BsonNull.Value, document.GetValue("finishedAt", BsonNull.Value));
    }

    [Fact]
    public async Task TryStart_when_a_run_is_running_with_a_live_lease_returns_null()
    {
        var store = CreateStore();
        var first = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        _clock.Advance(StagingRunStore.LeaseDuration - TimeSpan.FromSeconds(1));

        var second = await store.TryStart(CaseType, StagingRunKind.Extract, "other-client", Token);

        Assert.Null(second);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal(first!.Id, document["_id"].AsString);
        Assert.Equal("Running", document["status"].AsString);
    }

    [Fact]
    public async Task TryStart_when_started_concurrently_lets_exactly_one_run_start()
    {
        var store = CreateStore();

        var runs = await Task.WhenAll(
            Enumerable
                .Range(0, 10)
                .Select(_ => Task.Run(() => store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token), Token))
        );

        Assert.Single(runs, run => run is not null);
        Assert.Single(await RawDocuments());
    }

    [Fact]
    public async Task TryStart_when_two_instances_start_at_once_lets_exactly_one_run_start()
    {
        // Two stores on one database stand in for two CIP instances.
        var first = CreateStore();
        var second = CreateStore();

        var runs = await Task.WhenAll(
            Task.Run(() => first.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token), Token),
            Task.Run(() => second.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token), Token)
        );

        Assert.Single(runs, run => run is not null);
    }

    [Fact]
    public async Task TryStart_when_another_case_type_is_running_starts()
    {
        var store = CreateStore();
        await store.TryStart("OtherCaseType", StagingRunKind.Extract, StartedBy, Token);

        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        Assert.NotNull(run);
        Assert.Equal(2, (await RawDocuments()).Count);
    }

    [Fact]
    public async Task TryStart_when_the_running_run_has_an_expired_lease_interrupts_it_and_starts()
    {
        var store = CreateStore();
        var abandoned = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        _clock.Advance(StagingRunStore.LeaseDuration + TimeSpan.FromSeconds(1));

        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        Assert.NotNull(run);
        var old = await store.Get(abandoned!.Id, Token);
        Assert.Equal(StagingRunStatus.Interrupted, old!.Status);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, old.FinishedAt);
        Assert.Equal(StagingRunStatus.Running, (await store.Get(run.Id, Token))!.Status);
    }

    [Fact]
    public async Task TryStart_when_the_previous_run_finished_starts()
    {
        var store = CreateStore();
        var previous = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        await store.Finish(previous!.Id, StagingRunStatus.Succeeded, Counts(), error: null, Token);

        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        Assert.NotNull(run);
    }

    [Fact]
    public async Task RenewLease_when_running_moves_the_lease_on()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        _clock.Advance(TimeSpan.FromMinutes(4));

        var renewed = await store.RenewLease(run!.Id, progress: null, Token);

        Assert.True(renewed);
        Assert.Equal(
            (_clock.GetUtcNow() + StagingRunStore.LeaseDuration).UtcDateTime,
            (await store.Get(run.Id, Token))!.LeaseExpiresAt
        );

        // The renewed lease keeps the lock past the first lease's expiry.
        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token));
    }

    [Fact]
    public async Task RenewLease_when_the_run_was_interrupted_returns_false()
    {
        var store = CreateStore();
        var abandoned = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        _clock.Advance(StagingRunStore.LeaseDuration + TimeSpan.FromSeconds(1));
        await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        Assert.False(await store.RenewLease(abandoned!.Id, Counts(), Token));
        Assert.Null((await store.Get(abandoned.Id, Token))!.Extract);
    }

    [Fact]
    public async Task RenewLease_with_progress_saves_the_counts_while_running()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        await store.RenewLease(run!.Id, Counts() with { TotalAtEnd = null }, Token);

        var stored = await store.Get(run.Id, Token);
        Assert.Equal(StagingRunStatus.Running, stored!.Status);
        Assert.Equal(Counts() with { TotalAtEnd = null }, stored.Extract);
    }

    [Fact]
    public async Task RenewLease_without_progress_keeps_the_saved_counts()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        await store.RenewLease(run!.Id, Counts(), Token);

        await store.RenewLease(run.Id, progress: null, Token);

        Assert.Equal(Counts(), (await store.Get(run.Id, Token))!.Extract);
    }

    [Fact]
    public async Task TryStart_when_it_interrupts_a_run_with_a_lapsed_lease_keeps_that_runs_last_counts()
    {
        var store = CreateStore();
        var crashed = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        await store.RenewLease(crashed!.Id, Counts(), Token);
        _clock.Advance(StagingRunStore.LeaseDuration + TimeSpan.FromSeconds(1));

        await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        var stored = await store.Get(crashed.Id, Token);
        Assert.Equal(StagingRunStatus.Interrupted, stored!.Status);
        Assert.Equal(Counts(), stored.Extract);
    }

    [Fact]
    public async Task Finish_when_succeeded_stores_the_counts_and_end_time()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        _clock.Advance(TimeSpan.FromSeconds(30));

        var finished = await store.Finish(run!.Id, StagingRunStatus.Succeeded, Counts(), error: null, Token);

        Assert.True(finished);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal("Succeeded", document["status"].AsString);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, document["finishedAt"].ToUniversalTime());
        Assert.Equal(
            new BsonDocument
            {
                { "totalAtStart", 241 },
                { "totalAtEnd", 242 },
                { "fetched", 241 },
                { "pages", 3 },
                { "inserted", 200 },
                { "updated", 30 },
                { "unchanged", 10 },
                { "pending", 0 },
                { "invalid", 0 },
                { "deletedInSource", BsonNull.Value },
                { "stoppedAtPageLimit", false },
                { "tallies", BsonNull.Value },
            },
            document["extract"].AsBsonDocument
        );
        Assert.Equal(BsonNull.Value, document.GetValue("error", BsonNull.Value));
    }

    [Fact]
    public async Task Finish_when_failed_stores_the_error_and_the_counts_so_far()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        await store.Finish(
            run!.Id,
            StagingRunStatus.Failed,
            Counts() with
            {
                TotalAtEnd = null,
            },
            new StagingRunError { Type = "HttpRequestException", StatusCode = 503 },
            Token
        );

        var stored = await store.Get(run.Id, Token);
        Assert.Equal(StagingRunStatus.Failed, stored!.Status);
        Assert.Equal("HttpRequestException", stored.Error!.Type);
        Assert.Equal(503, stored.Error.StatusCode);
        Assert.Null(stored.Extract!.TotalAtEnd);
        Assert.Equal(241, stored.Extract.Fetched);
    }

    [Fact]
    public async Task Finish_when_incomplete_stores_the_status_and_frees_the_lock()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        await store.Finish(run!.Id, StagingRunStatus.Incomplete, Counts(), error: null, Token);

        Assert.Equal("Incomplete", Assert.Single(await RawDocuments())["status"].AsString);
        Assert.NotNull(await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token));
    }

    [Fact]
    public async Task Finish_when_interrupted_stores_the_status()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        await store.Finish(run!.Id, StagingRunStatus.Interrupted, Counts(), error: null, Token);

        Assert.Equal(StagingRunStatus.Interrupted, (await store.Get(run.Id, Token))!.Status);
    }

    [Fact]
    public async Task Finish_without_counts_keeps_the_progress_saved_so_far()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        await store.RenewLease(run!.Id, Counts(), Token);

        await store.Finish(run.Id, StagingRunStatus.Interrupted, extract: null, error: null, Token);

        var stored = await store.Get(run.Id, Token);
        Assert.Equal(StagingRunStatus.Interrupted, stored!.Status);
        Assert.Equal(Counts(), stored.Extract);
    }

    [Fact]
    public async Task Finish_when_the_run_is_no_longer_running_changes_nothing()
    {
        var store = CreateStore();
        var abandoned = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        _clock.Advance(StagingRunStore.LeaseDuration + TimeSpan.FromSeconds(1));
        await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        var finished = await store.Finish(abandoned!.Id, StagingRunStatus.Succeeded, Counts(), error: null, Token);

        Assert.False(finished);
        var stored = await store.Get(abandoned.Id, Token);
        Assert.Equal(StagingRunStatus.Interrupted, stored!.Status);
        Assert.Null(stored.Extract);
    }

    [Fact]
    public async Task Finish_with_running_status_throws()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            store.Finish(run!.Id, StagingRunStatus.Running, Counts(), error: null, Token)
        );
    }

    [Fact]
    public async Task Get_returns_the_run()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        var stored = await store.Get(run!.Id, Token);

        Assert.Equal(run, stored);
    }

    [Fact]
    public async Task Get_when_the_run_is_unknown_returns_null()
    {
        Assert.Null(await CreateStore().Get("unknown", Token));
    }

    [Fact]
    public async Task Finish_stores_the_tallies_by_dimension_and_value_and_reads_them_back()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        var tallies = new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal)
        {
            ["status"] = new Dictionary<string, int>(StringComparer.Ordinal) { ["Accepted"] = 2, ["missing"] = 1 },
            ["obligationYear"] = new Dictionary<string, int>(StringComparer.Ordinal) { ["2026"] = 3 },
            ["regulator"] = new Dictionary<string, int>(StringComparer.Ordinal),
        };

        await store.Finish(
            run!.Id,
            StagingRunStatus.Succeeded,
            Counts() with
            {
                Tallies = tallies,
            },
            error: null,
            Token
        );

        var document = Assert.Single(await RawDocuments());
        Assert.Equal(
            new BsonDocument
            {
                {
                    "status",
                    new BsonDocument { { "Accepted", 2 }, { "missing", 1 } }
                },
                { "obligationYear", new BsonDocument("2026", 3) },
                { "regulator", new BsonDocument() },
            },
            document["extract"]["tallies"].AsBsonDocument
        );
        var stored = await store.Get(run.Id, Token);
        Assert.Equal(2, stored!.Extract!.Tallies!["status"]["Accepted"]);
        Assert.Equal(3, stored.Extract.Tallies["obligationYear"]["2026"]);
        Assert.Empty(stored.Extract.Tallies["regulator"]);
    }

    [Fact]
    public async Task SaveCheck_while_running_stores_the_check_and_reads_it_back()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        var saved = await store.SaveCheck(run!.Id, Check(), Token);

        Assert.True(saved);
        var document = Assert.Single(await RawDocuments());
        Assert.False(document["check"]["allMatch"].AsBoolean);
        Assert.Equal(
            new BsonDocument
            {
                { "dimension", "status" },
                { "value", "Accepted" },
                { "expected", 5 },
                { "actual", 4 },
                { "match", false },
            },
            document["check"]["rows"][0].AsBsonDocument
        );
        var stored = (await store.Get(run.Id, Token))!.Check!;
        Assert.Equal(Check().Rows, stored.Rows);
        Assert.Equal(3, stored.Staged.Cases);
        Assert.Equal(2, stored.Staged.State["ACCEPTED"]);
        Assert.Equal(["a", "b"], stored.InvalidIds["missing-created"].Ids);
        Assert.True(stored.InvalidIds["missing-created"].Truncated);
        Assert.Equal(StagingRunStatus.Running, (await store.Get(run.Id, Token))!.Status);
    }

    [Fact]
    public async Task SaveCheck_when_the_run_is_no_longer_running_saves_nothing()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        await store.Finish(run!.Id, StagingRunStatus.Succeeded, Counts(), error: null, Token);

        Assert.False(await store.SaveCheck(run.Id, Check(), Token));
        Assert.Null((await store.Get(run.Id, Token))!.Check);
    }

    [Fact]
    public async Task FinishDelete_stores_the_status_the_delete_counts_and_end_time_and_frees_the_lock()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Delete, StartedBy, Token);
        _clock.Advance(TimeSpan.FromSeconds(2));

        var finished = await store.FinishDelete(
            run!.Id,
            StagingRunStatus.Succeeded,
            new DeleteCounts { Cases = 241 },
            error: null,
            Token
        );

        Assert.True(finished);
        var document = Assert.Single(await RawDocuments());
        Assert.Equal("delete", document["kind"].AsString);
        Assert.Equal("Succeeded", document["status"].AsString);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, document["finishedAt"].ToUniversalTime());
        Assert.Equal(new BsonDocument("cases", 241), document["delete"].AsBsonDocument);
        Assert.Equal(BsonNull.Value, document.GetValue("extract", BsonNull.Value));
        Assert.Equal(BsonNull.Value, document.GetValue("error", BsonNull.Value));
        Assert.NotNull(await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token));
    }

    [Fact]
    public async Task FinishLoad_stores_the_status_the_load_counts_and_end_time_and_frees_the_lock()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Load, StartedBy, Token);
        _clock.Advance(TimeSpan.FromSeconds(2));
        var counts = new LoadCounts
        {
            ExtractRunId = "extract-1",
            Sent = 10,
            Created = 6,
            AlreadyExists = 2,
            StateMismatch = 1,
            Failed = 1,
            NotesAdded = 4,
        };

        var finished = await store.FinishLoad(run!.Id, StagingRunStatus.Succeeded, counts, error: null, Token);

        Assert.True(finished);
        var stored = await store.Get(run.Id, Token);
        Assert.Equal("load", stored!.Kind);
        Assert.Equal(StagingRunStatus.Succeeded, stored.Status);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, stored.FinishedAt);
        Assert.Equal(counts, stored.Load);
        Assert.Null(stored.Error);
        Assert.NotNull(await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token));
    }

    [Fact]
    public async Task FinishLoad_when_the_run_is_no_longer_running_changes_nothing()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Load, StartedBy, Token);
        _clock.Advance(StagingRunStore.LeaseDuration + TimeSpan.FromSeconds(1));
        await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        var finished = await store.FinishLoad(
            run!.Id,
            StagingRunStatus.Succeeded,
            new LoadCounts { ExtractRunId = "extract-1" },
            error: null,
            Token
        );

        Assert.False(finished);
        var stored = await store.Get(run.Id, Token);
        Assert.Equal(StagingRunStatus.Interrupted, stored!.Status);
        Assert.Null(stored.Load);
    }

    [Fact]
    public async Task SaveLoadCheck_stores_the_check_on_a_running_load_and_nothing_once_it_has_ended()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Load, StartedBy, Token);
        var check = new LoadCheck
        {
            AllMatch = false,
            Rows = [StagingCheckRow.Of("total", "cases", 2, 1)],
            NotLoaded = new Dictionary<string, StagedIdList>
            {
                ["CSoC"] = new()
                {
                    Count = 1,
                    Ids = ["a"],
                    Truncated = false,
                },
            },
            StateMismatches = new StateMismatchList
            {
                Count = 0,
                Cases = [],
                Truncated = false,
            },
            LoadedThenInvalid = new Dictionary<string, StagedIdList>(),
            CaseManagementTotals = new Dictionary<string, CaseManagementTotal>
            {
                ["ENGLAND"] = new() { Cases = 1 },
                ["WALES"] = new() { Error = "http-502" },
            },
        };

        var saved = await store.SaveLoadCheck(run!.Id, check, Token);
        await store.FinishLoad(run.Id, StagingRunStatus.Succeeded, new LoadCounts { ExtractRunId = "x" }, null, Token);
        var afterEnd = await store.SaveLoadCheck(run.Id, check with { AllMatch = true }, Token);

        Assert.True(saved);
        Assert.False(afterEnd);
        var stored = (await store.Get(run.Id, Token))!.LoadCheck!;
        Assert.False(stored.AllMatch);
        Assert.Equal(["a"], stored.NotLoaded["CSoC"].Ids);
        Assert.Equal(
            (1, null),
            (stored.CaseManagementTotals["ENGLAND"].Cases, stored.CaseManagementTotals["ENGLAND"].Error)
        );
        Assert.Equal("http-502", stored.CaseManagementTotals["WALES"].Error);
    }

    [Fact]
    public async Task LatestExtract_returns_the_case_types_most_recently_started_extract_whatever_its_status()
    {
        var store = CreateStore();
        var first = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        await store.Finish(first!.Id, StagingRunStatus.Succeeded, Counts(), error: null, Token);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var second = await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);
        await store.Finish(
            second!.Id,
            StagingRunStatus.Failed,
            extract: null,
            new StagingRunError { Type = "X" },
            Token
        );
        _clock.Advance(TimeSpan.FromMinutes(1));
        var load = await store.TryStart(CaseType, StagingRunKind.Load, StartedBy, Token);
        await store.FinishLoad(
            load!.Id,
            StagingRunStatus.Succeeded,
            new LoadCounts { ExtractRunId = "x" },
            null,
            Token
        );
        await store.TryStart("OtherCaseType", StagingRunKind.Extract, StartedBy, Token);

        var latest = await store.LatestExtract(CaseType, Token);

        Assert.Equal(second.Id, latest?.Id);
        Assert.Equal(StagingRunStatus.Failed, latest?.Status);
    }

    [Fact]
    public async Task LatestExtract_when_the_case_type_has_no_extract_returns_null()
    {
        var store = CreateStore();
        await store.TryStart(CaseType, StagingRunKind.Delete, StartedBy, Token);

        Assert.Null(await store.LatestExtract(CaseType, Token));
    }

    [Fact]
    public async Task FinishDelete_when_failed_stores_the_error_without_counts()
    {
        var store = CreateStore();
        var run = await store.TryStart(CaseType, StagingRunKind.Delete, StartedBy, Token);

        await store.FinishDelete(
            run!.Id,
            StagingRunStatus.Failed,
            delete: null,
            new StagingRunError { Type = "TimeoutException" },
            Token
        );

        var stored = await store.Get(run.Id, Token);
        Assert.Equal(StagingRunStatus.Failed, stored!.Status);
        Assert.Equal("TimeoutException", stored.Error!.Type);
        Assert.Null(stored.Delete);
    }

    [Fact]
    public async Task FinishDelete_when_the_run_is_no_longer_running_changes_nothing()
    {
        var store = CreateStore();
        var abandoned = await store.TryStart(CaseType, StagingRunKind.Delete, StartedBy, Token);
        _clock.Advance(StagingRunStore.LeaseDuration + TimeSpan.FromSeconds(1));
        await store.TryStart(CaseType, StagingRunKind.Extract, StartedBy, Token);

        var finished = await store.FinishDelete(
            abandoned!.Id,
            StagingRunStatus.Succeeded,
            new DeleteCounts { Cases = 1 },
            error: null,
            Token
        );

        Assert.False(finished);
        var stored = await store.Get(abandoned.Id, Token);
        Assert.Equal(StagingRunStatus.Interrupted, stored!.Status);
        Assert.Null(stored.Delete);
    }

    [Fact]
    public async Task Creating_the_store_creates_the_lock_index()
    {
        CreateStore();

        var indexes = await (
            await _factory.GetCollection<BsonDocument>(StagingRunStore.CollectionName).Indexes.ListAsync(Token)
        ).ToListAsync(Token);

        var running = Assert.Single(indexes, index => index["name"] == "caseType_running");
        Assert.True(running["unique"].AsBoolean);
        Assert.Equal(new BsonDocument("caseType", 1), running["key"].AsBsonDocument);
        Assert.Equal(new BsonDocument("status", "Running"), running["partialFilterExpression"].AsBsonDocument);
    }

    private StagingRunStore CreateStore() => new(_factory, _clock, NullLoggerFactory.Instance);

    private Task<List<BsonDocument>> RawDocuments() =>
        _factory
            .GetCollection<BsonDocument>(StagingRunStore.CollectionName)
            .Find(FilterDefinition<BsonDocument>.Empty)
            .ToListAsync(Token);

    private static ExtractCounts Counts() =>
        new()
        {
            TotalAtStart = 241,
            TotalAtEnd = 242,
            Fetched = 241,
            Pages = 3,
            Inserted = 200,
            Updated = 30,
            Unchanged = 10,
            StoppedAtPageLimit = false,
        };

    private static StagingCheck Check() =>
        new()
        {
            AllMatch = false,
            Rows = [StagingCheckRow.Of("status", "Accepted", 5, 4), StagingCheckRow.Of("staged", "cases", 3, 3)],
            Staged = new StagedRunCounts
            {
                Cases = 3,
                Status = new Dictionary<string, int> { ["Pending"] = 2, ["Invalid"] = 1 },
                State = new Dictionary<string, int> { ["ACCEPTED"] = 2 },
                InvalidReason = new Dictionary<string, int> { ["missing-created"] = 1 },
                Nation = new Dictionary<string, int> { ["ENGLAND"] = 2 },
            },
            InvalidIds = new Dictionary<string, StagedIdList>
            {
                ["missing-created"] = new()
                {
                    Count = 3,
                    Ids = ["a", "b"],
                    Truncated = true,
                },
            },
        };

    private static CancellationToken Token => TestContext.Current.CancellationToken;
}
