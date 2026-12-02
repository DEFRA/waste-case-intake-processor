using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Polly;
using WasteCaseIntakeProcessor.Config;

namespace WasteCaseIntakeProcessor.Services.CaseManagement;

public static class ServiceCollectionExtensions
{
    private static readonly TimeSpan s_bodyReadMargin = TimeSpan.FromSeconds(5);

    public static IServiceCollection AddCaseManagementClient(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.AddSingleton<IPostConfigureOptions<CaseManagementOptions>, CaseManagementOptionsSetup>();

        // Not validated at startup: the service still starts where Case Management is not configured yet;
        // the client refuses to send until BaseUrl is set (see CaseManagementClient).
        services
            .AddOptions<CaseManagementOptions>()
            .Bind(configuration.GetRequiredSection(CaseManagementOptions.SectionName));

        var httpClient = services
            .AddHttpClient<ICaseManagementClient, CaseManagementClient>(
                (provider, client) =>
                {
                    var options = provider.GetRequiredService<IOptions<CaseManagementOptions>>().Value;
                    if (options.HasCreateAccess)
                        client.BaseAddress = options.CreateUri;

                    client.Timeout = options.TotalRequestTimeout.Timeout + s_bodyReadMargin;
                }
            )
            .ConfigurePrimaryHttpMessageHandler(static () =>
                new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                    UseProxy = false,
                }
            )
            .RemoveAllLoggers();

        httpClient.AddResilienceHandler(
            CaseManagementOptions.SectionName,
            static (pipeline, context) =>
            {
                var options = context.ServiceProvider.GetRequiredService<IOptions<CaseManagementOptions>>().Value;
                pipeline.ConfigureTelemetry(NullLoggerFactory.Instance);
                pipeline
                    .AddTimeout(options.TotalRequestTimeout)
                    .AddRetry(options.Retry)
                    .AddTimeout(options.AttemptTimeout);
            }
        );

        return services;
    }
}
