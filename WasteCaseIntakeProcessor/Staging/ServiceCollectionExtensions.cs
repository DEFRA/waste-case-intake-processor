using Microsoft.Extensions.DependencyInjection.Extensions;

namespace WasteCaseIntakeProcessor.Staging;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// The staging stores and metrics. The stores are resolved only when used, so start-up and <c>/health</c> don't reach Mongo (each store
    /// creates its indexes when it is first created).
    /// </summary>
    public static IServiceCollection AddStaging(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IStagingCaseStore, StagingCaseStore>();
        services.AddSingleton<IStagingRunStore, StagingRunStore>();
        services.AddMetrics();
        services.TryAddSingleton<IStagingMetrics, StagingMetrics>();

        return services;
    }
}
