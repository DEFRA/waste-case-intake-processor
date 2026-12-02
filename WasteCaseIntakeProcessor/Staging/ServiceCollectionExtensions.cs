namespace WasteCaseIntakeProcessor.Staging;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// The staging store. Resolved only when used, so start-up and <c>/health</c> don't reach Mongo (the store creates
    /// its indexes when it is first created).
    /// </summary>
    public static IServiceCollection AddStaging(this IServiceCollection services) =>
        services.AddSingleton<IStagingSourceRecordStore, StagingSourceRecordStore>();
}
