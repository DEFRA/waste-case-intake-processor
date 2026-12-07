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
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;
using WasteCaseIntakeProcessor.Test.Authentication;
using WasteCaseIntakeProcessor.Test.Services;
using WasteCaseIntakeProcessor.Test.TestSupport;
using WasteCaseIntakeProcessor.Utils.Mongo;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class ImportEndpointsTests(MongoIntegrationFixture mongo) : IClassFixture<MongoIntegrationFixture>
{
    private const string Extract = "/admin/import/extract";
    private const string Runs = "/admin/import/runs/";
    private const string Staging = "/admin/import/staging";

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
            .RespondWith(HttpStatusCode.OK, empty)
            .RespondToFilteredSearches(uri => Totals(uri));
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
            new Uri($"https://gateway.test/waste-case-intake-processor/admin/import/runs/{body.RunId}"),
            new Uri(
                new Uri("https://gateway.test/waste-case-intake-processor/admin/import/extract"),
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
    public async Task Extract_writes_a_running_record_that_ends_succeeded_with_the_counts_and_stages_a_case_per_declaration()
    {
        var handler = new StubHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondToFilteredSearches(uri =>
                Totals(uri, ("status=Submitted", 2), ("registrationType=DirectProducer", 2))
            );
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
        Assert.Equal(2, extract.GetProperty("pending").GetInt32());
        Assert.Equal(0, extract.GetProperty("invalid").GetInt32());
        Assert.Equal(0, extract.GetProperty("deletedInSource").GetInt32());
        var tallies = extract.GetProperty("tallies");
        Assert.Equal(2, tallies.GetProperty("status").GetProperty("Submitted").GetInt32());
        Assert.Equal(2, tallies.GetProperty("regulator").GetProperty("Environment Agency").GetInt32());
        Assert.Equal(2, tallies.GetProperty("country").GetProperty("missing").GetInt32());
        var check = run.GetProperty("check");
        Assert.True(check.GetProperty("allMatch").GetBoolean());
        // total; 3 statuses, 2 types and 4 countries with an "other" row each; no years read, so only "other"; staged;
        // a row per state.
        Assert.Equal(18, check.GetProperty("rows").GetArrayLength());
        Assert.Equal(2, check.GetProperty("staged").GetProperty("state").GetProperty("SUBMITTED").GetInt32());
        Assert.Equal(2, check.GetProperty("staged").GetProperty("nation").GetProperty("ENGLAND").GetInt32());
        Assert.Empty(check.GetProperty("invalidIds").EnumerateObject());
        Assert.Equal(JsonValueKind.Null, run.GetProperty("error").ValueKind);

        var staged = await StagedCases();
        Assert.Equal(["aaa", "bbb"], staged.Select(stagedCase => stagedCase["sourceSystemId"].AsString).Order());
        Assert.All(staged, stagedCase => Assert.Equal(runId, stagedCase["lastSeenRunId"].AsString));
        Assert.All(staged, stagedCase => Assert.Equal("CSoC", stagedCase["caseType"].AsString));
        Assert.All(staged, stagedCase => Assert.Equal("Pending", stagedCase["status"].AsString));
        Assert.All(staged, stagedCase => Assert.Equal("SUBMITTED", stagedCase["request"]["initialState"].AsString));
    }

    [Fact]
    public async Task Extract_run_twice_leaves_one_case_per_declaration_and_updates_the_one_that_changed()
    {
        var handler = new StubHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Accepted", secondVersion: 2))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Accepted", secondVersion: 2))
            .RespondToFilteredSearches(uri => Totals(uri));
        await using var factory = CreateFactory(services => UseWasteObligations(services, handler));

        await WaitForRunToEnd(factory, await StartExtract(factory));
        var second = await WaitForRunToEnd(factory, await StartExtract(factory));

        var extract = second.GetProperty("extract");
        Assert.Equal(0, extract.GetProperty("inserted").GetInt32());
        Assert.Equal(1, extract.GetProperty("updated").GetInt32());
        Assert.Equal(1, extract.GetProperty("unchanged").GetInt32());
        var staged = await StagedCases();
        Assert.Equal(2, staged.Count);
        var changed = staged.Single(stagedCase => stagedCase["sourceSystemId"] == "bbb");
        Assert.Equal(
            ("Pending", "ACCEPTED", 2),
            (changed["status"].AsString, changed["state"].AsString, changed["sourceVersion"].AsInt32)
        );
        Assert.StartsWith(
            "Accepted by regulator@ea.test on ",
            changed["decisionNote"].AsString,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task Extract_when_a_declaration_is_gone_from_the_next_complete_read_marks_its_case_deleted_in_source()
    {
        var handler = new StubHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, Page(Declaration("aaa", "Submitted")))
            .RespondWith(HttpStatusCode.OK, Page(Declaration("aaa", "Submitted")))
            .RespondToFilteredSearches(uri => Totals(uri));
        await using var factory = CreateFactory(services => UseWasteObligations(services, handler));

        await WaitForRunToEnd(factory, await StartExtract(factory));
        var second = await WaitForRunToEnd(factory, await StartExtract(factory));

        Assert.Equal("Succeeded", second.GetProperty("status").GetString());
        Assert.Equal(1, second.GetProperty("extract").GetProperty("deletedInSource").GetInt32());
        var gone = (await StagedCases()).Single(stagedCase => stagedCase["sourceSystemId"] == "bbb");
        Assert.Equal(("Invalid", "deleted-in-source"), (gone["status"].AsString, gone["invalidReason"].AsString));
    }

    [Fact]
    public async Task Extract_calls_only_get_on_waste_obligations_nothing_on_case_management_and_the_run_shows_no_personal_data()
    {
        var wasteObligations = new StubHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Accepted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Accepted"))
            .RespondToFilteredSearches(uri => Totals(uri));
        var caseManagement = new StubHttpMessageHandler();
        await using var factory = CreateFactory(services =>
        {
            UseWasteObligations(services, wasteObligations);
            services
                .AddHttpClient<ICaseManagementClient, CaseManagementClient>()
                .ConfigurePrimaryHttpMessageHandler(() => caseManagement);
        });

        var runId = await StartExtract(factory);
        await WaitForRunToEnd(factory, runId);
        var response = await Send(factory, HttpMethod.Get, Runs + runId, s_reader);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.All(wasteObligations.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.Empty(caseManagement.Requests);
        Assert.DoesNotContain("Sam Producer", body, StringComparison.Ordinal);
        Assert.DoesNotContain("@", body, StringComparison.Ordinal);
        Assert.Equal(2, (await StagedCases()).Count);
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
            [
                "runId",
                "caseType",
                "kind",
                "status",
                "startedBy",
                "startedAt",
                "finishedAt",
                "extract",
                "delete",
                "check",
                "error",
            ],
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
    public async Task Delete_when_run_client_deletes_the_imports_staged_cases_of_both_case_types_and_records_the_run()
    {
        await using var factory = CreateFactory();
        await StageCases(
            ("CSoC", "aaa"),
            ("CSoC", "bbb"),
            ("CSoCCancelledAfterAcceptance", "bbb"),
            ("OtherCaseType", "ccc")
        );

        var response = await Send(factory, HttpMethod.Delete, Staging, s_runner);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)
        );
        Assert.Equal(["runId", "cases"], body.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(3, body.RootElement.GetProperty("cases").GetInt32());
        var left = Assert.Single(await StagedCases());
        Assert.Equal("OtherCaseType", left["caseType"].AsString);

        var run = await ReadRun(factory, body.RootElement.GetProperty("runId").GetString()!);
        Assert.Equal("delete", run.GetProperty("kind").GetString());
        Assert.Equal("Succeeded", run.GetProperty("status").GetString());
        Assert.Equal("CSoC", run.GetProperty("caseType").GetString());
        Assert.Equal("runner", run.GetProperty("startedBy").GetString());
        Assert.Equal(3, run.GetProperty("delete").GetProperty("cases").GetInt32());
        Assert.Equal(JsonValueKind.Null, run.GetProperty("extract").ValueKind);
        Assert.Equal(JsonValueKind.Null, run.GetProperty("error").ValueKind);
    }

    [Fact]
    public async Task Delete_then_extract_stages_every_declaration_again_from_empty()
    {
        var handler = new StubHttpMessageHandler()
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondWith(HttpStatusCode.OK, TwoDeclarations(secondStatus: "Submitted"))
            .RespondToFilteredSearches(uri => Totals(uri));
        await using var factory = CreateFactory(services => UseWasteObligations(services, handler));
        await WaitForRunToEnd(factory, await StartExtract(factory));

        var delete = await Send(factory, HttpMethod.Delete, Staging, s_runner);
        Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
        Assert.Empty(await StagedCases());
        var again = await WaitForRunToEnd(factory, await StartExtract(factory));

        Assert.Equal(2, again.GetProperty("extract").GetProperty("inserted").GetInt32());
        Assert.Equal(2, (await StagedCases()).Count);
    }

    [Fact]
    public async Task Delete_when_another_instance_is_running_a_csoc_run_returns_conflict_and_deletes_nothing()
    {
        await using var factory = CreateFactory();
        await StageCases(("CSoC", "aaa"));
        var otherInstance = new StagingRunStore(MongoFactory(), TimeProvider.System, NullLoggerFactory.Instance);
        Assert.NotNull(
            await otherInstance.TryStart("CSoC", StagingRunKind.Extract, "other", TestContext.Current.CancellationToken)
        );

        var response = await Send(factory, HttpMethod.Delete, Staging, s_runner);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(
            "A run is already in progress.",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal
        );
        Assert.Single(await StagedCases());
        Assert.Equal(1, await RunRecordCount());
    }

    [Fact]
    public async Task Delete_when_the_delete_fails_records_the_run_failed_and_returns_service_unavailable()
    {
        var cases = Substitute.For<IStagingCaseStore>();
        cases
            .DeleteCaseTypes(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns<int>(_ => throw new TimeoutException("Mongo went away"));
        await using var factory = CreateFactory(services => services.AddSingleton(cases));

        var response = await Send(factory, HttpMethod.Delete, Staging, s_runner);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var run = Assert.Single(
            await MongoFactory()
                .GetCollection<BsonDocument>(StagingRunStore.CollectionName)
                .Find(FilterDefinition<BsonDocument>.Empty)
                .ToListAsync(TestContext.Current.CancellationToken)
        );
        Assert.Equal("delete", run["kind"].AsString);
        Assert.Equal("Failed", run["status"].AsString);
        Assert.Equal("TimeoutException", run["error"]["type"].AsString);
    }

    [Fact]
    public async Task Delete_when_the_delete_fails_with_another_error_records_the_run_failed_and_answers_server_error()
    {
        var cases = Substitute.For<IStagingCaseStore>();
        cases
            .DeleteCaseTypes(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns<int>(_ => throw new InvalidOperationException("unexpected"));
        await using var factory = CreateFactory(services => services.AddSingleton(cases));

        var response = await Send(factory, HttpMethod.Delete, Staging, s_runner);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var run = Assert.Single(
            await MongoFactory()
                .GetCollection<BsonDocument>(StagingRunStore.CollectionName)
                .Find(FilterDefinition<BsonDocument>.Empty)
                .ToListAsync(TestContext.Current.CancellationToken)
        );
        Assert.Equal("Failed", run["status"].AsString);
        Assert.Equal("InvalidOperationException", run["error"]["type"].AsString);
    }

    [Fact]
    public async Task Delete_when_the_run_was_taken_over_before_it_finished_still_answers_with_the_count()
    {
        var runs = RunStoreThatStarts();
        runs.FinishDelete(
                Arg.Any<string>(),
                Arg.Any<StagingRunStatus>(),
                Arg.Any<DeleteCounts?>(),
                Arg.Any<StagingRunError?>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(false);
        var cases = Substitute.For<IStagingCaseStore>();
        cases.DeleteCaseTypes(CsocCaseIntakeMapper.ImportCaseTypes, Arg.Any<CancellationToken>()).Returns(3);
        await using var factory = CreateFactory(services => services.AddSingleton(runs).AddSingleton(cases));

        var response = await Send(factory, HttpMethod.Delete, Staging, s_runner);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)
        );
        Assert.Equal(3, body.RootElement.GetProperty("cases").GetInt32());
    }

    [Fact]
    public async Task Delete_when_recording_the_failure_also_fails_still_answers_service_unavailable()
    {
        var runs = RunStoreThatStarts();
        runs.FinishDelete(
                Arg.Any<string>(),
                Arg.Any<StagingRunStatus>(),
                Arg.Any<DeleteCounts?>(),
                Arg.Any<StagingRunError?>(),
                Arg.Any<CancellationToken>()
            )
            .Returns<bool>(_ => throw new TimeoutException("Mongo went away"));
        var cases = Substitute.For<IStagingCaseStore>();
        cases
            .DeleteCaseTypes(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns<int>(_ => throw new TimeoutException("Mongo went away"));
        await using var factory = CreateFactory(services => services.AddSingleton(runs).AddSingleton(cases));

        var response = await Send(factory, HttpMethod.Delete, Staging, s_runner);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        await runs.Received(1)
            .FinishDelete(
                "delete-run",
                StagingRunStatus.Failed,
                null,
                Arg.Any<StagingRunError?>(),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task Delete_when_mongo_is_unreachable_returns_service_unavailable()
    {
        await using var factory = CreateFactory(mongoUri: UnreachableMongo);

        var response = await Send(factory, HttpMethod.Delete, Staging, s_runner);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Delete_when_read_client_is_forbidden_and_deletes_nothing()
    {
        await using var factory = CreateFactory();
        await StageCases(("CSoC", "aaa"));

        var response = await Send(factory, HttpMethod.Delete, Staging, s_reader);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Single(await StagedCases());
    }

    [Fact]
    public async Task Delete_when_no_credentials_is_unauthorized()
    {
        await using var factory = CreateFactory();

        var response = await Send(factory, HttpMethod.Delete, Staging, header: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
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
        Page(Declaration("aaa", "Submitted"), Declaration("bbb", secondStatus, secondVersion));

    private static string Page(params string[] declarations) =>
        $$"""
            {
              "complianceDeclarations": [{{string.Join(", ", declarations)}}],
              "total": {{declarations.Length}}, "page": 1, "pageSize": 100
            }
            """;

    private static string EmptyPage(int total) =>
        $$"""{ "complianceDeclarations": [], "total": {{total}}, "page": 1, "pageSize": 1 }""";

    // A declaration that becomes a case, with personal data (a submitter name, emails) the run must not show.
    private static string Declaration(string id, string status, int version = 1) =>
        $$"""
            {
              "id": "{{id}}", "version": {{version}}, "created": "2025-11-03T09:15:00Z", "status": "{{status}}",
              "submitterName": "Sam Producer", "obligationCoveragePercentage": 87.30,
              "organisation": {
                "id": "5dbef606-3611-42f4-b39f-cad828badc12", "registrationType": "DirectProducer",
                "regulator": "Environment Agency", "name": "Acme Packaging Ltd"
              },
              "audit": [
                { "action": "Submitted", "timestamp": "2025-11-03T09:15:00Z", "user": { "email": "producer@acme.test" } },
                { "action": "Accepted", "timestamp": "2026-02-10T14:30:00Z", "user": { "email": "regulator@ea.test" } }
              ]
            }
            """;

    private static void UseWasteObligations(IServiceCollection services, StubHttpMessageHandler handler) =>
        services
            .AddHttpClient<IWasteObligationsClient, WasteObligationsClient>()
            .ConfigurePrimaryHttpMessageHandler(() => handler);

    // Waste Obligations' total for a filtered search (the check): the given filter's total, else 0.
    private static string Totals(Uri uri, params (string Filter, int Total)[] totals) =>
        EmptyPage(totals.FirstOrDefault(total => uri.Query.Contains(total.Filter, StringComparison.Ordinal)).Total);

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

    private static async Task<JsonElement> ReadRun(WebApplicationFactory<Program> factory, string runId)
    {
        var response = await Send(factory, HttpMethod.Get, Runs + runId, s_reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument
            .Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .RootElement.Clone();
    }

    private static IStagingRunStore RunStoreThatStarts()
    {
        var runs = Substitute.For<IStagingRunStore>();
        runs.TryStart("CSoC", StagingRunKind.Delete, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(
                new StagingRun
                {
                    Id = "delete-run",
                    CaseType = "CSoC",
                    Kind = StagingRunKind.Delete,
                    Status = StagingRunStatus.Running,
                    StartedBy = "runner",
                    StartedAt = DateTime.UtcNow,
                    LeaseExpiresAt = DateTime.UtcNow.AddMinutes(5),
                }
            );
        return runs;
    }

    private async Task StageCases(params (string CaseType, string SourceSystemId)[] cases)
    {
        var store = new StagingCaseStore(MongoFactory(), NullLoggerFactory.Instance);
        foreach (var (caseType, sourceSystemId) in cases)
            await store.Upsert(
                new StagedCaseWrite(
                    caseType,
                    sourceSystemId,
                    SourceVersion: 1,
                    InvalidReason: "missing-created",
                    State: null,
                    Request: null,
                    DecisionNote: null,
                    RunId: "seed"
                ),
                TestContext.Current.CancellationToken
            );
    }

    private TestMongoDbClientFactory MongoFactory() => new(mongo.ConnectionString, _databaseName);

    private Task<List<BsonDocument>> StagedCases() =>
        MongoFactory()
            .GetCollection<BsonDocument>(StagingCaseStore.CollectionName)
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
