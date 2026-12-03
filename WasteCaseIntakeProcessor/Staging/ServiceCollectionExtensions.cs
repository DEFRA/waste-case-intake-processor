using Microsoft.Extensions.DependencyInjection.Extensions;

namespace WasteCaseIntakeProcessor.Staging;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// The staging stores. Resolved only when used, so start-up and <c>/health</c> don't reach Mongo (each store
    /// creates its indexes when it is first created).
    /// </summary>
    public static IServiceCollection AddStaging(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IStagingSourceRecordStore, StagingSourceRecordStore>();
        services.AddSingleton<IStagingCaseStore, StagingCaseStore>();
        services.AddSingleton<IStagingRunStore, StagingRunStore>();

        return services;
    }
}
