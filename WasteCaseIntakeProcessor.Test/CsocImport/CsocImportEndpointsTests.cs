using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using WasteCaseIntakeProcessor.Authentication;
using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Test.Authentication;
using WasteCaseIntakeProcessor.Test.Services;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class CsocImportEndpointsTests
{
    private const string Extract = "/admin/csoc-import/extract";

    private static readonly string s_secret = AdminTestHost.NewSecret();
    private static readonly AuthenticationHeaderValue s_runner = AdminTestHost.Basic("runner", s_secret);
    private static readonly AuthenticationHeaderValue s_reader = AdminTestHost.Basic("reader", s_secret);

    [Fact]
    public async Task Extract_when_run_client_returns_accepted_with_run_id_and_reads_waste_obligations_in_the_background()
    {
        var handler = new StubHttpMessageHandler().RespondWith(
            HttpStatusCode.OK,
            """{ "complianceDeclarations": [], "total": 0, "page": 1, "pageSize": 100 }"""
        );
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
        await Eventually.True(() => handler.Requests.Count == 1, "the background run to read Waste Obligations");
        Assert.Equal(
            new Uri("https://waste-obligations.test/compliance-declarations?page=1&pageSize=100"),
            handler.Requests[0].RequestUri
        );
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
    }

    [Fact]
    public async Task Extract_when_a_run_is_active_returns_conflict()
    {
        var extractor = Substitute.For<IDeclarationExtractor>();
        extractor
            .Extract(Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                return new ExtractResult(0, 0, 0);
            });
        await using var factory = CreateFactory(services => services.AddSingleton(extractor));

        var first = await Send(factory, HttpMethod.Post, Extract, s_runner);
        var second = await Send(factory, HttpMethod.Post, Extract, s_runner);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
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
        Assert.True(factory.Services.GetRequiredService<ExtractRuns>().TryStart("check", out _));
    }

    [Fact]
    public async Task Run_when_read_client_is_not_implemented_yet()
    {
        await using var factory = CreateFactory();

        var response = await Send(factory, HttpMethod.Get, "/admin/csoc-import/runs/any-run", s_reader);

        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
    }

    [Fact]
    public async Task Run_when_run_client_is_forbidden()
    {
        await using var factory = CreateFactory();

        var response = await Send(factory, HttpMethod.Get, "/admin/csoc-import/runs/any-run", s_runner);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public void AddCsocImport_on_its_own_can_build_the_background_service()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<IWasteObligationsClient>());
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

    private static WebApplicationFactory<Program> CreateFactory(
        Action<IServiceCollection>? configureServices = null,
        bool configureWasteObligations = true
    )
    {
        var settings = new Dictionary<string, string?>();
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

    private sealed record RunStarted(string RunId);
}
