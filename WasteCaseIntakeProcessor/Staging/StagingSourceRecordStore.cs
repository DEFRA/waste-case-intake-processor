using MongoDB.Bson;
using MongoDB.Driver;
using WasteCaseIntakeProcessor.Utils.Mongo;

namespace WasteCaseIntakeProcessor.Staging;

public interface IStagingSourceRecordStore
{
    /// <summary>
    /// Stages a record read by a run: inserts it if new, replaces it in place if its source version, status or payload
    /// changed, leaves it alone if a newer version is staged, and otherwise only records the run that saw it.
    /// </summary>
    Task<StagingUpsertOutcome> Upsert(StagedSourceRecordWrite record, CancellationToken cancellationToken);
}

/// <summary>
/// The staging collection of source records, one document per case type and source id. One run writes at a time, and
/// a record is never replaced by an older version.
/// </summary>
public sealed class StagingSourceRecordStore(IMongoDbClientFactory connectionFactory, ILoggerFactory loggerFactory)
    : MongoService<StagedSourceRecord>(connectionFactory, CollectionName, loggerFactory),
        IStagingSourceRecordStore
{
    public const string CollectionName = "stagingSourceRecords";

    private static readonly FilterDefinitionBuilder<StagedSourceRecord> s_filter = Builders<StagedSourceRecord>.Filter;
    private static readonly UpdateDefinitionBuilder<StagedSourceRecord> s_update = Builders<StagedSourceRecord>.Update;

    public async Task<StagingUpsertOutcome> Upsert(StagedSourceRecordWrite record, CancellationToken cancellationToken)
    {
        var sameRecord =
            s_filter.Eq(x => x.CaseType, record.CaseType) & s_filter.Eq(x => x.SourceSystemId, record.SourceSystemId);

        var unchanged = await Collection.UpdateOneAsync(
            sameRecord
                & s_filter.Eq(x => x.SourceVersion, record.SourceVersion)
                & s_filter.Eq(x => x.SourceStatus, record.SourceStatus)
                & SamePayload(record.Payload),
            s_update.Set(x => x.LastSeenRunId, record.RunId),
            cancellationToken: cancellationToken
        );
        if (unchanged.MatchedCount == 1)
            return StagingUpsertOutcome.Unchanged;

        try
        {
            // A newer version staged: nothing matches and the insert fails on the unique index.
            var written = await Collection.UpdateOneAsync(
                sameRecord & s_filter.Lte(x => x.SourceVersion, record.SourceVersion),
                s_update
                    .Set(x => x.SourceVersion, record.SourceVersion)
                    .Set(x => x.SourceStatus, record.SourceStatus)
                    .Set(x => x.Payload, record.Payload)
                    .Set(x => x.LastSeenRunId, record.RunId),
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

    // An explicit $eq: a plain equality would render { payload: { ... } }, which Mongo reads as an operator expression
    // when the payload's first key starts with '$' (for example "$type").
    private static BsonDocumentFilterDefinition<StagedSourceRecord> SamePayload(BsonDocument payload) =>
        new(new BsonDocument("payload", new BsonDocument("$eq", payload)));

    protected override List<CreateIndexModel<StagedSourceRecord>> DefineIndexes(
        IndexKeysDefinitionBuilder<StagedSourceRecord> builder
    ) =>
        [
            new(
                builder.Ascending(x => x.CaseType).Ascending(x => x.SourceSystemId),
                new CreateIndexOptions { Unique = true, Name = "caseType_sourceSystemId" }
            ),
        ];
}
