using MongoDB.Bson;
using MongoDB.Driver;
using WasteCaseIntakeProcessor.Utils.Mongo;

namespace WasteCaseIntakeProcessor.Staging;

public interface IStagingRunStore
{
    /// <summary>
    /// Starts a run for the case type, unless one is already running with a live lease (then null). A running run
    /// whose lease has lapsed is marked <see cref="StagingRunStatus.Interrupted"/> first.
    /// </summary>
    Task<StagingRun?> TryStart(string caseType, string kind, string startedBy, CancellationToken cancellationToken);

    /// <summary>
    /// Moves a running run's lease on and, if given, saves its counts so far, so a read shows progress and a run that
    /// stops mid-way keeps them. False if the run is no longer running, so it must stop.
    /// </summary>
    Task<bool> RenewLease(string runId, ExtractCounts? progress, CancellationToken cancellationToken);

    /// <summary>Saves a running run's check. False, and nothing changes, if the run is no longer running.</summary>
    Task<bool> SaveCheck(string runId, StagingCheck check, CancellationToken cancellationToken);

    /// <summary>Saves a running load run's check. False, and nothing changes, if the run is no longer running.</summary>
    Task<bool> SaveLoadCheck(string runId, LoadCheck check, CancellationToken cancellationToken);

    /// <summary>
    /// Records how a running run ended; without counts, the progress saved so far stays. False, and nothing changes, if
    /// the run is no longer running (its lease lapsed and another start interrupted it).
    /// </summary>
    Task<bool> Finish(
        string runId,
        StagingRunStatus status,
        ExtractCounts? extract,
        StagingRunError? error,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Records how a running delete run ended, with its counts if it succeeded. False, and nothing changes, if the run is
    /// no longer running.
    /// </summary>
    Task<bool> FinishDelete(
        string runId,
        StagingRunStatus status,
        DeleteCounts? delete,
        StagingRunError? error,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Records how a running load run ended, with its counts so far. False, and nothing changes, if the run is no longer
    /// running.
    /// </summary>
    Task<bool> FinishLoad(
        string runId,
        StagingRunStatus status,
        LoadCounts load,
        StagingRunError? error,
        CancellationToken cancellationToken
    );

    /// <summary>The run, or null if there is none with that id.</summary>
    Task<StagingRun?> Get(string runId, CancellationToken cancellationToken);

    /// <summary>The case type's most recently started extract run, whatever its status, or null if it has none.</summary>
    Task<StagingRun?> LatestExtract(string caseType, CancellationToken cancellationToken);
}

/// <summary>
/// The runs over the staging data. A unique index on the case type, over running runs only, is the lock: a second
/// start for the same case type fails to insert, whichever instance it comes from.
/// </summary>
public sealed class StagingRunStore(
    IMongoDbClientFactory connectionFactory,
    TimeProvider timeProvider,
    ILoggerFactory loggerFactory
) : MongoService<StagingRun>(connectionFactory, CollectionName, loggerFactory), IStagingRunStore
{
    public const string CollectionName = "stagingRuns";

    /// <summary>
    /// How long a run holds the lock without renewing it. A run renews it every <see cref="HeartbeatInterval"/> and after
    /// each page it reads.
    /// </summary>
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);

    /// <summary>How often a running run renews its lease, whatever it is doing.</summary>
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(1);

    private static readonly FilterDefinitionBuilder<StagingRun> s_filter = Builders<StagingRun>.Filter;
    private static readonly UpdateDefinitionBuilder<StagingRun> s_update = Builders<StagingRun>.Update;

    public async Task<StagingRun?> TryStart(
        string caseType,
        string kind,
        string startedBy,
        CancellationToken cancellationToken
    )
    {
        var now = Now();

        await Collection.UpdateManyAsync(
            s_filter.Eq(x => x.CaseType, caseType)
                & s_filter.Eq(x => x.Status, StagingRunStatus.Running)
                & s_filter.Lt(x => x.LeaseExpiresAt, now),
            s_update.Set(x => x.Status, StagingRunStatus.Interrupted).Set(x => x.FinishedAt, now),
            cancellationToken: cancellationToken
        );

        var run = new StagingRun
        {
            Id = Guid.NewGuid().ToString("N"),
            CaseType = caseType,
            Kind = kind,
            Status = StagingRunStatus.Running,
            StartedBy = startedBy,
            StartedAt = now,
            LeaseExpiresAt = now + LeaseDuration,
        };

        try
        {
            await Collection.InsertOneAsync(run, cancellationToken: cancellationToken);
            return run;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return null;
        }
    }

    public async Task<bool> RenewLease(string runId, ExtractCounts? progress, CancellationToken cancellationToken)
    {
        var update = s_update.Set(x => x.LeaseExpiresAt, Now() + LeaseDuration);
        if (progress is not null)
            update = update.Set(x => x.Extract, progress);

        var result = await Collection.UpdateOneAsync(Running(runId), update, cancellationToken: cancellationToken);

        return result.MatchedCount == 1;
    }

    public async Task<bool> SaveCheck(string runId, StagingCheck check, CancellationToken cancellationToken) =>
        await UpdateRunning(runId, s_update.Set(x => x.Check, check), cancellationToken);

    public async Task<bool> SaveLoadCheck(string runId, LoadCheck check, CancellationToken cancellationToken) =>
        await UpdateRunning(runId, s_update.Set(x => x.LoadCheck, check), cancellationToken);

    public async Task<bool> Finish(
        string runId,
        StagingRunStatus status,
        ExtractCounts? extract,
        StagingRunError? error,
        CancellationToken cancellationToken
    )
    {
        var update = Ended(status, error);
        // No counts: keep the progress saved so far.
        if (extract is not null)
            update = update.Set(x => x.Extract, extract);

        return await UpdateRunning(runId, update, cancellationToken);
    }

    public async Task<bool> FinishDelete(
        string runId,
        StagingRunStatus status,
        DeleteCounts? delete,
        StagingRunError? error,
        CancellationToken cancellationToken
    ) => await UpdateRunning(runId, Ended(status, error).Set(x => x.Delete, delete), cancellationToken);

    public async Task<bool> FinishLoad(
        string runId,
        StagingRunStatus status,
        LoadCounts load,
        StagingRunError? error,
        CancellationToken cancellationToken
    ) => await UpdateRunning(runId, Ended(status, error).Set(x => x.Load, load), cancellationToken);

    public async Task<StagingRun?> Get(string runId, CancellationToken cancellationToken) =>
        await Collection.Find(s_filter.Eq(x => x.Id, runId)).FirstOrDefaultAsync(cancellationToken);

    public async Task<StagingRun?> LatestExtract(string caseType, CancellationToken cancellationToken) =>
        await Collection
            .Find(s_filter.Eq(x => x.CaseType, caseType) & s_filter.Eq(x => x.Kind, StagingRunKind.Extract))
            .SortByDescending(x => x.StartedAt)
            .FirstOrDefaultAsync(cancellationToken);

    protected override List<CreateIndexModel<StagingRun>> DefineIndexes(
        IndexKeysDefinitionBuilder<StagingRun> builder
    ) =>
        [
            new(
                builder.Ascending(x => x.CaseType),
                new CreateIndexOptions<StagingRun>
                {
                    Name = "caseType_running",
                    Unique = true,
                    PartialFilterExpression = new BsonDocumentFilterDefinition<StagingRun>(
                        new BsonDocument("status", nameof(StagingRunStatus.Running))
                    ),
                }
            ),
        ];

    private UpdateDefinition<StagingRun> Ended(StagingRunStatus status, StagingRunError? error)
    {
        if (status == StagingRunStatus.Running)
            throw new ArgumentOutOfRangeException(nameof(status), status, "A run can't finish as running.");

        return s_update.Set(x => x.Status, status).Set(x => x.FinishedAt, Now()).Set(x => x.Error, error);
    }

    private async Task<bool> UpdateRunning(
        string runId,
        UpdateDefinition<StagingRun> update,
        CancellationToken cancellationToken
    )
    {
        var result = await Collection.UpdateOneAsync(Running(runId), update, cancellationToken: cancellationToken);

        return result.MatchedCount == 1;
    }

    private static FilterDefinition<StagingRun> Running(string runId) =>
        s_filter.Eq(x => x.Id, runId) & s_filter.Eq(x => x.Status, StagingRunStatus.Running);

    private DateTime Now() => timeProvider.GetUtcNow().UtcDateTime;
}
