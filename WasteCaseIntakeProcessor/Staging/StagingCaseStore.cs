using MongoDB.Bson;
using MongoDB.Driver;
using WasteCaseIntakeProcessor.Utils.Mongo;

namespace WasteCaseIntakeProcessor.Staging;

public interface IStagingCaseStore
{
    /// <summary>
    /// Stages a case worked out by a run: inserts it if new, replaces it in place (as pending or invalid) if its source
    /// version or anything worked out from it changed, leaves it alone if a newer version is staged, and otherwise only
    /// records the run that saw it.
    /// </summary>
    Task<StagingUpsertOutcome> Upsert(StagedCaseWrite stagedCase, CancellationToken cancellationToken);

    /// <summary>
    /// Marks the pending and invalid cases of the case types that the run didn't see as invalid, deleted in the source,
    /// and returns how many there are. Cases a later step has moved on are left alone.
    /// </summary>
    Task<int> MarkNotSeen(IReadOnlyCollection<string> caseTypes, string runId, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes every staged case of the case types, whatever its status, and returns how many there were.
    /// </summary>
    Task<int> DeleteCaseTypes(IReadOnlyCollection<string> caseTypes, CancellationToken cancellationToken);

    /// <summary>
    /// The cases of the case types a load sends: those the run saw that are pending or failed a load, in case type and
    /// source id order.
    /// </summary>
    Task<IReadOnlyList<StagedCase>> ToLoad(
        IReadOnlyCollection<string> caseTypes,
        string runId,
        CancellationToken cancellationToken
    );

    /// <summary>Records what a load did with the case.</summary>
    Task RecordOutcome(ObjectId id, StagedCaseOutcome outcome, CancellationToken cancellationToken);

    /// <summary>
    /// Counts the cases of the case types the run saw, together: all, and by status, invalid reason, and state and nation
    /// (of the cases that aren't invalid).
    /// </summary>
    Task<StagedRunCounts> CountRun(
        IReadOnlyCollection<string> caseTypes,
        string runId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// What a load left on the run's cases of these case types: staged against loaded, in total and by state and
    /// nation, and the cases behind each difference, at most <paramref name="limit"/> of each.
    /// </summary>
    Task<StagedLoadSummary> LoadSummary(
        IReadOnlyCollection<string> caseTypes,
        string runId,
        int limit,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// The invalid cases of the case types by reason: the exact count and the first source ids, in id order.
    /// </summary>
    Task<IReadOnlyDictionary<string, StagedIdList>> InvalidIds(
        IReadOnlyCollection<string> caseTypes,
        int limit,
        CancellationToken cancellationToken
    );
}

/// <summary>
/// The staging collection of expected cases, one document per case type and source id. One run writes at a time, and a
/// case is never replaced by one worked out from an older version.
/// </summary>
public sealed class StagingCaseStore(IMongoDbClientFactory connectionFactory, ILoggerFactory loggerFactory)
    : MongoService<StagedCase>(connectionFactory, CollectionName, loggerFactory),
        IStagingCaseStore
{
    public const string CollectionName = "stagingCases";

    private const string RequestElement = "request";
    private const string Match = "$match";
    private const string Group = "$group";
    private const string CaseTypeField = "caseType";
    private const string SourceSystemIdField = "sourceSystemId";
    private const string StatusField = "status";
    private const string StateField = "state";
    private const string CountField = "count";

    private static readonly FilterDefinitionBuilder<StagedCase> s_filter = Builders<StagedCase>.Filter;
    private static readonly UpdateDefinitionBuilder<StagedCase> s_update = Builders<StagedCase>.Update;

    public async Task<StagingUpsertOutcome> Upsert(StagedCaseWrite stagedCase, CancellationToken cancellationToken)
    {
        var sameCase =
            s_filter.Eq(x => x.CaseType, stagedCase.CaseType)
            & s_filter.Eq(x => x.SourceSystemId, stagedCase.SourceSystemId);

        // The status isn't compared: pending or invalid follows from the reason, and a status a later step set stays.
        var unchanged = await Collection.UpdateOneAsync(
            sameCase
                & s_filter.Eq(x => x.SourceVersion, stagedCase.SourceVersion)
                & s_filter.Eq(x => x.InvalidReason, stagedCase.InvalidReason)
                & s_filter.Eq(x => x.State, stagedCase.State)
                & s_filter.Eq(x => x.DecisionNotes, stagedCase.DecisionNotes)
                & Same(RequestElement, stagedCase.Request),
            s_update.Set(x => x.LastSeenRunId, stagedCase.RunId),
            cancellationToken: cancellationToken
        );
        if (unchanged.MatchedCount == 1)
            return StagingUpsertOutcome.Unchanged;

        try
        {
            // A newer version staged: nothing matches and the insert fails on the unique index.
            var written = await Collection.UpdateOneAsync(
                sameCase & s_filter.Lte(x => x.SourceVersion, stagedCase.SourceVersion),
                s_update
                    .Set(x => x.SourceVersion, stagedCase.SourceVersion)
                    .Set(x => x.Status, stagedCase.Status)
                    .Set(x => x.InvalidReason, stagedCase.InvalidReason)
                    .Set(x => x.State, stagedCase.State)
                    .Set(RequestElement, Bson(stagedCase.Request))
                    .Set(x => x.DecisionNotes, stagedCase.DecisionNotes)
                    .Set(x => x.LastSeenRunId, stagedCase.RunId),
                new UpdateOptions { IsUpsert = true },
                cancellationToken
            );

            return written.UpsertedId is null ? StagingUpsertOutcome.Updated : StagingUpsertOutcome.Inserted;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return StagingUpsertOutcome.Older;
        }
    }

    public async Task<int> MarkNotSeen(
        IReadOnlyCollection<string> caseTypes,
        string runId,
        CancellationToken cancellationToken
    )
    {
        var result = await Collection.UpdateManyAsync(
            s_filter.In(x => x.CaseType, caseTypes)
                & s_filter.Ne(x => x.LastSeenRunId, runId)
                & s_filter.In(x => x.Status, [StagedCaseStatus.Pending, StagedCaseStatus.Invalid]),
            s_update
                .Set(x => x.Status, StagedCaseStatus.Invalid)
                .Set(x => x.InvalidReason, StagedCase.DeletedInSourceReason)
                .Set(x => x.State, null)
                .Set(RequestElement, BsonNull.Value)
                .Set(x => x.DecisionNotes, []),
            cancellationToken: cancellationToken
        );

        return (int)result.MatchedCount;
    }

    public async Task<int> DeleteCaseTypes(IReadOnlyCollection<string> caseTypes, CancellationToken cancellationToken)
    {
        var result = await Collection.DeleteManyAsync(s_filter.In(x => x.CaseType, caseTypes), cancellationToken);

        return (int)result.DeletedCount;
    }

    public async Task<IReadOnlyList<StagedCase>> ToLoad(
        IReadOnlyCollection<string> caseTypes,
        string runId,
        CancellationToken cancellationToken
    ) =>
        await Collection
            .Find(
                s_filter.In(x => x.CaseType, caseTypes)
                    & s_filter.Eq(x => x.LastSeenRunId, runId)
                    & s_filter.In(x => x.Status, [StagedCaseStatus.Pending, StagedCaseStatus.Failed])
            )
            .SortBy(x => x.CaseType)
            .ThenBy(x => x.SourceSystemId)
            .ToListAsync(cancellationToken);

    public async Task RecordOutcome(ObjectId id, StagedCaseOutcome outcome, CancellationToken cancellationToken) =>
        await Collection.UpdateOneAsync(
            s_filter.Eq(x => x.Id, id),
            s_update
                .Set(x => x.Status, outcome.Status)
                .Set(x => x.CaseId, outcome.CaseId)
                .Set(x => x.CaseState, outcome.CaseState)
                .Set(x => x.NoteAdded, outcome.NoteAdded)
                .Set(x => x.LoadError, outcome.LoadError),
            cancellationToken: cancellationToken
        );

    public async Task<StagedRunCounts> CountRun(
        IReadOnlyCollection<string> caseTypes,
        string runId,
        CancellationToken cancellationToken
    )
    {
        // A loaded case still counts in its state and nation; only an invalid one has neither.
        var valid = new BsonDocument(
            Match,
            new BsonDocument(StatusField, new BsonDocument("$ne", nameof(StagedCaseStatus.Invalid)))
        );
        var invalid = new BsonDocument(Match, new BsonDocument(StatusField, nameof(StagedCaseStatus.Invalid)));
        BsonDocument[] stages =
        [
            new(Match, new BsonDocument { { CaseTypeField, AnyOf(caseTypes) }, { "lastSeenRunId", runId } }),
            new(
                "$facet",
                new BsonDocument
                {
                    {
                        StatusField,
                        new BsonArray { CountBy("$status") }
                    },
                    {
                        StateField,
                        new BsonArray { valid, CountBy("$state") }
                    },
                    {
                        "invalidReason",
                        new BsonArray { invalid, CountBy("$invalidReason") }
                    },
                    {
                        "nation",
                        new BsonArray { valid, CountBy($"${RequestElement}.nation") }
                    },
                    {
                        "statusByState",
                        new BsonArray
                        {
                            valid,
                            CountBy(
                                new BsonDocument
                                {
                                    { StateField, $"${StateField}" },
                                    { StatusField, $"${StatusField}" },
                                }
                            ),
                        }
                    },
                }
            ),
        ];

        var result = await (
            await Collection.AggregateAsync(
                PipelineDefinition<StagedCase, BsonDocument>.Create(stages),
                cancellationToken: cancellationToken
            )
        ).SingleAsync(cancellationToken);

        var status = Counts(result[StatusField]);
        return new StagedRunCounts
        {
            Cases = status.Values.Sum(),
            Status = status,
            State = Counts(result[StateField]),
            InvalidReason = Counts(result["invalidReason"]),
            Nation = Counts(result["nation"]),
            StatusByState = result["statusByState"]
                .AsBsonArray.Select(group => group.AsBsonDocument)
                .GroupBy(group => Key(group["_id"][StateField]), StringComparer.Ordinal)
                .ToDictionary(
                    byState => byState.Key,
                    byState =>
                        (IReadOnlyDictionary<string, int>)
                            byState.ToDictionary(
                                group => Key(group["_id"][StatusField]),
                                group => group[CountField].AsInt32,
                                StringComparer.Ordinal
                            ),
                    StringComparer.Ordinal
                ),
        };
    }

    public async Task<StagedLoadSummary> LoadSummary(
        IReadOnlyCollection<string> caseTypes,
        string runId,
        int limit,
        CancellationToken cancellationToken
    )
    {
        var valid = new BsonDocument(
            Match,
            new BsonDocument(StatusField, new BsonDocument("$ne", nameof(StagedCaseStatus.Invalid)))
        );
        var loaded = WithStatus(StagedCaseStatus.Created, StagedCaseStatus.AlreadyExists);
        var nation = $"${RequestElement}.nation";
        BsonDocument[] stages =
        [
            new(Match, new BsonDocument { { CaseTypeField, AnyOf(caseTypes) }, { "lastSeenRunId", runId } }),
            new(
                "$facet",
                new BsonDocument
                {
                    {
                        "stagedState",
                        new BsonArray { valid, CountBy($"${StateField}") }
                    },
                    {
                        "stagedNation",
                        new BsonArray { valid, CountBy(nation) }
                    },
                    {
                        "loadedState",
                        new BsonArray { loaded, CountBy($"${StateField}") }
                    },
                    {
                        "loadedNation",
                        new BsonArray { loaded, CountBy(nation) }
                    },
                    {
                        "notLoaded",
                        IdsByCaseType(WithStatus(StagedCaseStatus.Pending, StagedCaseStatus.Failed), limit)
                    },
                    {
                        "loadedThenInvalid",
                        IdsByCaseType(
                            new BsonDocument(
                                Match,
                                new BsonDocument
                                {
                                    { StatusField, nameof(StagedCaseStatus.Invalid) },
                                    { "caseId", new BsonDocument("$ne", BsonNull.Value) },
                                }
                            ),
                            limit
                        )
                    },
                    {
                        "stateMismatches",
                        new BsonArray
                        {
                            WithStatus(StagedCaseStatus.StateMismatch),
                            new BsonDocument(
                                "$sort",
                                new BsonDocument { { CaseTypeField, 1 }, { SourceSystemIdField, 1 } }
                            ),
                            new BsonDocument(
                                Group,
                                new BsonDocument
                                {
                                    { "_id", BsonNull.Value },
                                    { CountField, new BsonDocument("$sum", 1) },
                                    {
                                        "cases",
                                        new BsonDocument(
                                            "$push",
                                            new BsonDocument
                                            {
                                                { CaseTypeField, $"${CaseTypeField}" },
                                                { SourceSystemIdField, $"${SourceSystemIdField}" },
                                                { StateField, $"${StateField}" },
                                                { "caseState", "$caseState" },
                                            }
                                        )
                                    },
                                }
                            ),
                            new BsonDocument(
                                "$project",
                                new BsonDocument
                                {
                                    { CountField, 1 },
                                    { "cases", new BsonDocument("$slice", new BsonArray { "$cases", limit }) },
                                }
                            ),
                        }
                    },
                }
            ),
        ];

        var result = await (
            await Collection.AggregateAsync(
                PipelineDefinition<StagedCase, BsonDocument>.Create(stages),
                cancellationToken: cancellationToken
            )
        ).SingleAsync(cancellationToken);

        var mismatches = result["stateMismatches"].AsBsonArray.Select(group => group.AsBsonDocument).SingleOrDefault();
        var mismatchCount = mismatches?[CountField].AsInt32 ?? 0;
        return new StagedLoadSummary
        {
            Staged = LoadCounts(result["stagedState"], result["stagedNation"]),
            Loaded = LoadCounts(result["loadedState"], result["loadedNation"]),
            NotLoaded = IdLists(result["notLoaded"], limit),
            LoadedThenInvalid = IdLists(result["loadedThenInvalid"], limit),
            StateMismatches = new StateMismatchList
            {
                Count = mismatchCount,
                Cases =
                [
                    .. (mismatches?["cases"].AsBsonArray ?? [])
                        .Select(item => item.AsBsonDocument)
                        .Select(item => new StateMismatchCase
                        {
                            CaseType = item[CaseTypeField].AsString,
                            SourceSystemId = item[SourceSystemIdField].AsString,
                            State = NullableString(item.GetValue(StateField, BsonNull.Value)),
                            CaseState = NullableString(item.GetValue("caseState", BsonNull.Value)),
                        }),
                ],
                Truncated = mismatchCount > limit,
            },
        };
    }

    public async Task<IReadOnlyDictionary<string, StagedIdList>> InvalidIds(
        IReadOnlyCollection<string> caseTypes,
        int limit,
        CancellationToken cancellationToken
    )
    {
        BsonDocument[] stages =
        [
            new(
                Match,
                new BsonDocument
                {
                    { CaseTypeField, AnyOf(caseTypes) },
                    { StatusField, nameof(StagedCaseStatus.Invalid) },
                }
            ),
            new("$sort", new BsonDocument(SourceSystemIdField, 1)),
            new(
                Group,
                new BsonDocument
                {
                    { "_id", "$invalidReason" },
                    { CountField, new BsonDocument("$sum", 1) },
                    { "ids", new BsonDocument("$push", $"${SourceSystemIdField}") },
                }
            ),
            new(
                "$project",
                new BsonDocument
                {
                    { CountField, 1 },
                    { "ids", new BsonDocument("$slice", new BsonArray { "$ids", limit }) },
                }
            ),
        ];

        var groups = await (
            await Collection.AggregateAsync(
                PipelineDefinition<StagedCase, BsonDocument>.Create(stages),
                cancellationToken: cancellationToken
            )
        ).ToListAsync(cancellationToken);

        return groups.ToDictionary(
            group => Key(group["_id"]),
            group => new StagedIdList
            {
                Count = group[CountField].AsInt32,
                Ids = [.. group["ids"].AsBsonArray.Select(id => id.AsString)],
                Truncated = group[CountField].AsInt32 > limit,
            },
            StringComparer.Ordinal
        );
    }

    private static BsonDocument AnyOf(IReadOnlyCollection<string> values) => new("$in", new BsonArray(values));

    private static BsonDocument WithStatus(params StagedCaseStatus[] statuses) =>
        new(Match, new BsonDocument(StatusField, AnyOf([.. statuses.Select(status => status.ToString())])));

    // The first source ids per case type, in id order, with the exact count.
    private static BsonArray IdsByCaseType(BsonDocument match, int limit) =>
        [
            match,
            new BsonDocument("$sort", new BsonDocument(SourceSystemIdField, 1)),
            new BsonDocument(
                Group,
                new BsonDocument
                {
                    { "_id", $"${CaseTypeField}" },
                    { CountField, new BsonDocument("$sum", 1) },
                    { "ids", new BsonDocument("$push", $"${SourceSystemIdField}") },
                }
            ),
            new BsonDocument(
                "$project",
                new BsonDocument
                {
                    { CountField, 1 },
                    { "ids", new BsonDocument("$slice", new BsonArray { "$ids", limit }) },
                }
            ),
        ];

    private static Dictionary<string, StagedIdList> IdLists(BsonValue groups, int limit) =>
        groups
            .AsBsonArray.Select(group => group.AsBsonDocument)
            .ToDictionary(
                group => Key(group["_id"]),
                group => new StagedIdList
                {
                    Count = group[CountField].AsInt32,
                    Ids = [.. group["ids"].AsBsonArray.Select(id => id.AsString)],
                    Truncated = group[CountField].AsInt32 > limit,
                },
                StringComparer.Ordinal
            );

    private static StagedLoadCounts LoadCounts(BsonValue byState, BsonValue byNation)
    {
        var state = Counts(byState);
        return new StagedLoadCounts
        {
            Cases = state.Values.Sum(),
            State = state,
            Nation = Counts(byNation),
        };
    }

    private static string? NullableString(BsonValue value) => value.IsBsonNull ? null : value.AsString;

    private static BsonDocument CountBy(BsonValue key) =>
        new(Group, new BsonDocument { { "_id", key }, { CountField, new BsonDocument("$sum", 1) } });

    private static Dictionary<string, int> Counts(BsonValue groups) =>
        groups
            .AsBsonArray.Select(group => group.AsBsonDocument)
            .ToDictionary(group => Key(group["_id"]), group => group[CountField].AsInt32, StringComparer.Ordinal);

    private static string Key(BsonValue value) => value.IsBsonNull ? "missing" : value.ToString()!;

    // An explicit $eq: a plain equality would render { field: { ... } }, which Mongo reads as an operator expression
    // when the document's first key starts with '$'.
    private static BsonDocumentFilterDefinition<StagedCase> Same(string field, BsonDocument? value) =>
        new(new BsonDocument(field, new BsonDocument("$eq", Bson(value))));

    // A C# null in a BsonDocument field would be written as { _csharpnull: true }; BSON null is what's meant.
    private static BsonValue Bson(BsonDocument? value) => (BsonValue?)value ?? BsonNull.Value;

    protected override List<CreateIndexModel<StagedCase>> DefineIndexes(
        IndexKeysDefinitionBuilder<StagedCase> builder
    ) =>
        [
            new(
                builder.Ascending(x => x.CaseType).Ascending(x => x.SourceSystemId),
                new CreateIndexOptions { Unique = true, Name = "caseType_sourceSystemId" }
            ),
            new(
                builder.Ascending(x => x.CaseType).Ascending(x => x.Status).Ascending(x => x.SourceSystemId),
                new CreateIndexOptions { Name = "caseType_status_sourceSystemId" }
            ),
        ];
}
