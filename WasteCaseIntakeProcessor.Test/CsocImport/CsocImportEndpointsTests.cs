using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using NSubstitute;
using WasteCaseIntakeProcessor.Authentication;
using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;
using WasteCaseIntakeProcessor.Test.Authentication;
using WasteCaseIntakeProcessor.Test.Services;
using WasteCaseIntakeProcessor.Test.TestSupport;
using WasteCaseIntakeProcessor.Utils.Mongo;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class CsocImportEndpointsTests(MongoIntegrationFixture mongo) : IClassFixture<MongoIntegrationFixture>
{
    private const string Extract = "/admin/csoc-import/extract";
    private const string Runs = "/admin/csoc-import/runs/";

    private readonly string _databaseName = MongoIntegrationFixture.NewDatabaseName();

    private static readonly string s_secret = AdminTestHost.NewSecret();
    private static readonly AuthenticationHeaderValue s_runner = AdminTestHost.Basic("runner", s_secret);
    private static readonly AuthenticationHeaderValue s_reader = AdminTestHost.Basic("reader", s_secret);

    [Fact]
    public async Task Extract_when_run_client_returns_accepted_with_run_id_and_reads_waste_obligations_in_the_background()
    {
        const string empty = """{ "complianceDeclarations": [], "total": 0, "page": 1, "pageSize": 100 }""";
        var handler = new StubHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, empty)
            .RespondWith(HttpStatusCode.OK, empty);
        await using var factory = CreateFactory(services =>
            services
                .AddHttpClient<IWasteObligationsClient, WasteObligationsClient>()
                .ConfigurePrimaryHttpMessageHandler(() => handler)
        );

        var response = await Send(factory, HttpMethod.Post, Extract, s_runner);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<RunStarted>(TestContext.Current.CancellationToken);
        Assert.False(string.IsNullOrWhiteSpace(body?.RunId));
        // Relative to the request URL, so it keeps any gateway path prefix in front of /admin.
        Assert.Equal($"runs/{body.RunId}", response.Headers.Location?.OriginalString);
        Assert.Equal(
            new Uri($"https://gateway.test/waste-case-intake-processor/admin/csoc-import/runs/{body.RunId}"),
            new Uri(
                new Uri("https://gateway.test/waste-case-intake-processor/admin/csoc-import/extract"),
                response.Headers.Location!
            )
        );
        await Eventually.True(() => handler.Requests.Count >= 1, "the background run to read Waste Obligations");
        Assert.Equal(
            new Uri("https://waste-obligations.test/compliance-declarations?page=1&pageSize=100"),
            handler.Requests[0].RequestUri
        );
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
    }

    [Fact]
    public async Task Extract_writes_a_running_record_that_ends_succeeded_with_the_counts_and_stages_the_declarations()
    {
        var handler = new StubHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"));
        await using var factory = CreateFactory(services => UseWasteObligations(services, handler));

        var runId = await StartExtract(factory);

        var run = await WaitForRunToEnd(factory, runId);
        Assert.Equal("Succeeded", run.GetProperty("status").GetString());
        Assert.Equal("CSoC", run.GetProperty("caseType").GetString());
        Assert.Equal("extract", run.GetProperty("kind").GetString());
        Assert.Equal("runner", run.GetProperty("startedBy").GetString());
        var extract = run.GetProperty("extract");
        Assert.Equal(2, extract.GetProperty("totalAtStart").GetInt32());
        Assert.Equal(2, extract.GetProperty("totalAtEnd").GetInt32());
        Assert.Equal(2, extract.GetProperty("fetched").GetInt32());
        Assert.Equal(2, extract.GetProperty("inserted").GetInt32());
        Assert.Equal(JsonValueKind.Null, run.GetProperty("error").ValueKind);

        var staged = await StagedRecords();
        Assert.Equal(["aaa", "bbb"], staged.Select(record => record["sourceSystemId"].AsString).Order());
        Assert.All(staged, record => Assert.Equal(runId, record["lastSeenRunId"].AsString));
        Assert.All(staged, record => Assert.Equal("CSoC", record["caseType"].AsString));
        Assert.Equal(
            "Met",
            staged.Single(record => record["sourceSystemId"] == "aaa")["payload"]["obligationStatus"].AsString
        );
    }

    [Fact]
    public async Task Extract_run_twice_leaves_one_record_per_declaration_and_updates_the_one_that_changed()
    {
        var handler = new StubHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Accepted", secondVersion: 2))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Accepted", secondVersion: 2));
        await using var factory = CreateFactory(services => UseWasteObligations(services, handler));

        await WaitForRunToEnd(factory, await StartExtract(factory));
        var second = await WaitForRunToEnd(factory, await StartExtract(factory));

        var extract = second.GetProperty("extract");
        Assert.Equal(0, extract.GetProperty("inserted").GetInt32());
        Assert.Equal(1, extract.GetProperty("updated").GetInt32());
        Assert.Equal(1, extract.GetProperty("unchanged").GetInt32());
        var staged = await StagedRecords();
        Assert.Equal(2, staged.Count);
        Assert.Equal("Accepted", staged.Single(record => record["sourceSystemId"] == "bbb")["sourceStatus"].AsString);
    }

    [Fact]
    public async Task Extract_when_a_run_is_active_returns_conflict()
    {
        var extractor = Substitute.For<IDeclarationExtractor>();
        extractor
            .Extract(Arg.Any<string>(), Arg.Any<IProgress<ExtractCounts>?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                return new ExtractCounts();
            });
        await using var factory = CreateFactory(services => services.AddSingleton(extractor));

        var first = await Send(factory, HttpMethod.Post, Extract, s_runner);
        var second = await Send(factory, HttpMethod.Post, Extract, s_runner);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Extract_when_another_instance_is_running_a_csoc_run_returns_conflict()
    {
        var extractor = Substitute.For<IDeclarationExtractor>();
        await using var factory = CreateFactory(services => services.AddSingleton(extractor));
        // Another CIP instance on the same database.
        var otherInstance = new StagingRunStore(MongoFactory(), TimeProvider.System, NullLoggerFactory.Instance);
        Assert.NotNull(
            await otherInstance.TryStart("CSoC", StagingRunKind.Extract, "other", TestContext.Current.CancellationToken)
        );

        var response = await Send(factory, HttpMethod.Post, Extract, s_runner);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(
            "An extract run is already in progress.",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal
        );
        await extractor.DidNotReceiveWithAnyArgs().Extract(default!, default, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Extract_when_mongo_is_unreachable_returns_service_unavailable()
    {
        await using var factory = CreateFactory(mongoUri: UnreachableMongo);

        var response = await Send(factory, HttpMethod.Post, Extract, s_runner);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(
            "The staging database is unavailable.",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task Extract_when_read_client_is_forbidden()
    {
        await using var factory = CreateFactory();

        var response = await Send(factory, HttpMethod.Post, Extract, s_reader);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Extract_when_no_credentials_is_unauthorized()
    {
        await using var factory = CreateFactory();

        var response = await Send(factory, HttpMethod.Post, Extract, header: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Extract_when_waste_obligations_not_configured_returns_service_unavailable_and_starts_nothing()
    {
        var extractor = Substitute.For<IDeclarationExtractor>();
        await using var factory = CreateFactory(
            services => services.AddSingleton(extractor),
            configureWasteObligations: false
        );

        var response = await Send(factory, HttpMethod.Post, Extract, s_runner);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(
            "Waste Obligations is not configured.",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal
        );
        Assert.Equal(0, await RunRecordCount());
    }

    [Fact]
    public async Task Run_when_read_client_returns_the_run()
    {
        await using var factory = CreateFactory();
        var store = new StagingRunStore(MongoFactory(), TimeProvider.System, NullLoggerFactory.Instance);
        var run = await store.TryStart("CSoC", StagingRunKind.Extract, "runner", TestContext.Current.CancellationToken);

        var response = await Send(factory, HttpMethod.Get, Runs + run!.Id, s_reader);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)
        );
        Assert.Equal(
            ["runId", "caseType", "kind", "status", "startedBy", "startedAt", "finishedAt", "extract", "error"],
            body.RootElement.EnumerateObject().Select(property => property.Name)
        );
        Assert.Equal(run.Id, body.RootElement.GetProperty("runId").GetString());
        Assert.Equal("Running", body.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Run_when_unknown_returns_not_found()
    {
        await using var factory = CreateFactory();

        var response = await Send(factory, HttpMethod.Get, Runs + "unknown-run", s_reader);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Run_when_mongo_is_unreachable_returns_service_unavailable()
    {
        await using var factory = CreateFactory(mongoUri: UnreachableMongo);

        var response = await Send(factory, HttpMethod.Get, Runs + "any-run", s_reader);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Run_when_run_client_is_forbidden()
    {
        await using var factory = CreateFactory();

        var response = await Send(factory, HttpMethod.Get, Runs + "any-run", s_runner);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public void AddCsocImport_on_its_own_can_build_the_background_service()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<IWasteObligationsClient>());
        services.AddSingleton(Substitute.For<IMongoDbClientFactory>());
        services.AddStaging();
        services.AddCsocImport();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });

        Assert.Single(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>());
    }

    [Fact]
    public async Task Every_admin_endpoint_requires_the_run_or_the_read_role()
    {
        await using var factory = CreateFactory();
        using var http = factory.CreateClient();

        var adminEndpoints = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/admin", StringComparison.Ordinal) == true)
            .ToList();

        Assert.NotEmpty(adminEndpoints);
        Assert.All(
            adminEndpoints,
            endpoint =>
                Assert.Contains(
                    endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
                    data => data.Policy is PolicyNames.Run or PolicyNames.Read
                )
        );
    }

    private static async Task<HttpResponseMessage> Send(
        WebApplicationFactory<Program> factory,
        HttpMethod method,
        string path,
        AuthenticationHeaderValue? header
    )
    {
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = header;
        return await http.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private WebApplicationFactory<Program> CreateFactory(
        Action<IServiceCollection>? configureServices = null,
        bool configureWasteObligations = true,
        string? mongoUri = null
    )
    {
        var settings = new Dictionary<string, string?>
        {
            ["Mongo:DatabaseUri"] = mongoUri ?? mongo.ConnectionString,
            ["Mongo:DatabaseName"] = _databaseName,
            ["AdminEndpoints:Enabled"] = "true",
        };
        foreach (var entry in AdminTestHost.Client("runner", s_secret, Scopes.Run))
            settings[entry.Key] = entry.Value;
        foreach (var entry in AdminTestHost.Client("reader", s_secret, Scopes.Read))
            settings[entry.Key] = entry.Value;
        if (configureWasteObligations)
        {
            settings["WasteObligations:BaseAddress"] = "https://waste-obligations.test/";
            settings["WasteObligations:ClientId"] = "waste-case-intake-processor";
            settings["WasteObligations:ClientSecret"] = AdminTestHost.NewSecret();
        }

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AWS:ServiceURL", "http://localhost:4566");
            builder.UseSetting("AWS:Region", "eu-west-2");
            builder.UseSetting("IntakeEventConsumer:ProcessingEnabled", "false");
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
            if (configureServices is not null)
                builder.ConfigureTestServices(configureServices);
        });
    }

    private const string UnreachableMongo = "mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=500";

    private static string TwoDeclarations(string secondStatus, int secondVersion = 1) =>
        $$"""
            {
              "complianceDeclarations": [
                { "id": "aaa", "version": 1, "status": "Submitted", "obligationStatus": "Met" },
                { "id": "bbb", "version": {{secondVersion}}, "status": "{{secondStatus}}" }
              ],
              "total": 2, "page": 1, "pageSize": 100
            }
            """;

    private static void UseWasteObligations(IServiceCollection services, StubHttpMessageHandler handler) =>
        services
            .AddHttpClient<IWasteObligationsClient, WasteObligationsClient>()
            .ConfigurePrimaryHttpMessageHandler(() => handler);

    private static async Task<string> StartExtract(WebApplicationFactory<Program> factory)
    {
        var response = await Send(factory, HttpMethod.Post, Extract, s_runner);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<RunStarted>(TestContext.Current.CancellationToken);
        return body!.RunId;
    }

    private static async Task<JsonElement> WaitForRunToEnd(WebApplicationFactory<Program> factory, string runId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var response = await Send(factory, HttpMethod.Get, Runs + runId, s_reader);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var run = JsonDocument
                .Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
                .RootElement.Clone();
            if (run.GetProperty("status").GetString() != "Running")
                return run;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Run {runId} is still running.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    private TestMongoDbClientFactory MongoFactory() => new(mongo.ConnectionString, _databaseName);

    private Task<List<BsonDocument>> StagedRecords() =>
        MongoFactory()
            .GetCollection<BsonDocument>(StagingSourceRecordStore.CollectionName)
            .Find(FilterDefinition<BsonDocument>.Empty)
            .ToListAsync(TestContext.Current.CancellationToken);

    private Task<long> RunRecordCount() =>
        MongoFactory()
            .GetCollection<BsonDocument>(StagingRunStore.CollectionName)
            .CountDocumentsAsync(
                FilterDefinition<BsonDocument>.Empty,
                cancellationToken: TestContext.Current.CancellationToken
            );

    private sealed record RunStarted(string RunId);
}
