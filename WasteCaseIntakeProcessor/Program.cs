using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using MongoDB.Driver;
using MongoDB.Driver.Authentication.AWS;
using Serilog;
using WasteCaseIntakeProcessor.Authentication;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Endpoints;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;
using WasteCaseIntakeProcessor.Startup;
using WasteCaseIntakeProcessor.Utils;
using WasteCaseIntakeProcessor.Utils.Http;
using WasteCaseIntakeProcessor.Utils.Logging;
using WasteCaseIntakeProcessor.Utils.Metrics;
using WasteCaseIntakeProcessor.Utils.Mongo;

var app = BuildApp(args);
await app.RunAsync();

[ExcludeFromCodeCoverage]
static WebApplication BuildApp(string[] args)
{
    var builder = WebApplication.CreateBuilder(args);

    ConfigureHost(builder);
    ConfigureServices(builder);

    var app = builder.Build();

    app.Lifetime.ApplicationStarted.Register(app.Services.GetRequiredService<ApplicationStartup>().MarkStarted);

    ConfigureMiddleware(app);
    ConfigureEndpoints(app);

    return app;
}

[ExcludeFromCodeCoverage]
static void ConfigureHost(WebApplicationBuilder builder)
{
    builder.Host.UseSerilog(CdpLogging.Configuration);
}

[ExcludeFromCodeCoverage]
static void ConfigureServices(WebApplicationBuilder builder)
{
    var services = builder.Services;
    var configuration = builder.Configuration;

    // Trust material must be loaded before anything creates outbound connections.
    services.LoadCustomTrustStoreFromEnvironment();

    services.AddProblemDetails();
    services.AddValidation();

    services.AddHttpContextAccessor();

    ConfigureHeaderPropagation(services, configuration);
    ConfigureHttpClients(services, configuration);
    ConfigureMongo(services, configuration);

    services.AddHealthChecks();
    services.AddEmfExport(configuration);
    services.AddAdminAccess(configuration);
    services.AddCsocImport();
    services.AddIntakeEventConsumer(configuration);
}

[ExcludeFromCodeCoverage]
static void ConfigureHeaderPropagation(IServiceCollection services, IConfiguration configuration)
{
    var traceHeader = configuration.GetValue<string>("TraceHeader");

    services.AddHeaderPropagation(options =>
    {
        if (!string.IsNullOrWhiteSpace(traceHeader))
        {
            options.Headers.Add(traceHeader);
        }
    });
}

[ExcludeFromCodeCoverage]
static void ConfigureHttpClients(IServiceCollection services, IConfiguration configuration)
{
    services.AddTransient<ProxyHttpMessageHandler>();

    // Register typed HTTP clients here with AddHttpClientWithTracing or AddHttpClientWithProxy.
    services.AddWasteObligationsClient(configuration);
    services.AddCaseManagementClient(configuration);
}

[ExcludeFromCodeCoverage]
static void ConfigureMongo(IServiceCollection services, IConfiguration configuration)
{
    MongoExtensions.Register();
    MongoConventions.Register();

    services
        .AddOptions<MongoConfig>()
        .Bind(configuration.GetRequiredSection("Mongo"))
        .ValidateDataAnnotations()
        .ValidateOnStart();

    services.AddSingleton<IMongoDbClientFactory, MongoDbClientFactory>();
    services.AddStaging();
}

[ExcludeFromCodeCoverage]
static void ConfigureMiddleware(WebApplication app)
{
    app.UseEmfExport();
    app.UseSerilogRequestLogging();

    app.UseHeaderPropagation();

    app.UseAuthentication();
    app.UseAuthorization();
}

[ExcludeFromCodeCoverage]
static void ConfigureEndpoints(WebApplication app)
{
    app.MapHealthChecks("/health", new HealthCheckOptions());
    if (AdminEndpointsOptions.IsEnabled(app.Configuration))
        app.MapAdminEndpoints().MapCsocImportEndpoints();
}
