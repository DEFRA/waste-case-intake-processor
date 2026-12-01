using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;

namespace WasteCaseIntakeProcessor.Services.CaseManagement;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCaseManagementClient(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<CaseManagementOptions>()
            .Bind(configuration.GetRequiredSection(CaseManagementOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services
            .AddHttpClient<ICaseManagementClient, CaseManagementClient>(
                (provider, client) =>
                {
                    var baseUrl = provider.GetRequiredService<IOptions<CaseManagementOptions>>().Value.BaseUrl;
                    client.BaseAddress = new Uri($"{baseUrl.TrimEnd('/')}/");
                }
            )
            .ConfigurePrimaryHttpMessageHandler(static () =>
                new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                    UseProxy = false,
                }
            );

        return services;
    }
}
