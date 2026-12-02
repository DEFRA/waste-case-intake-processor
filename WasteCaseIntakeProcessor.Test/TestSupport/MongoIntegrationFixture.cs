using EphemeralMongo;
using MongoDB.Driver;
using WasteCaseIntakeProcessor.Utils.Mongo;

namespace WasteCaseIntakeProcessor.Test.TestSupport;

/// <summary>
/// Starts one in-process <c>mongod</c> per test class (as in waste-regulator-case-management). Each test uses its own
/// database from <see cref="NewDatabaseName"/>, so collections and indexes don't leak between tests.
/// </summary>
public sealed class MongoIntegrationFixture : IAsyncLifetime
{
    private IMongoRunner? _runner;

    static MongoIntegrationFixture()
    {
        // The same registration the service makes before any client is created.
        MongoConventions.Register();
    }

    public string ConnectionString =>
        _runner?.ConnectionString ?? throw new InvalidOperationException("Mongo runner has not started yet.");

    public async ValueTask InitializeAsync() =>
        _runner = await MongoRunner.RunAsync(new MongoRunnerOptions(), TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync()
    {
        _runner?.Dispose();
        return ValueTask.CompletedTask;
    }

    public static string NewDatabaseName(string prefix = "test") => $"{prefix}_{Guid.NewGuid():N}";
}

/// <summary>An <see cref="IMongoDbClientFactory"/> that points at the fixture's <c>mongod</c>.</summary>
public sealed class TestMongoDbClientFactory(string connectionString, string databaseName) : IMongoDbClientFactory
{
    private readonly MongoClient _client = new(connectionString);

    public IMongoClient GetClient() => _client;

    public IMongoCollection<T> GetCollection<T>(string collection) =>
        _client.GetDatabase(databaseName).GetCollection<T>(collection);
}
