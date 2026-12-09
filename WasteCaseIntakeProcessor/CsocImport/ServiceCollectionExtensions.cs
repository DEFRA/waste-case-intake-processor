using Microsoft.Extensions.DependencyInjection.Extensions;
using WasteCaseIntakeProcessor.Load;
using WasteCaseIntakeProcessor.Startup;

namespace WasteCaseIntakeProcessor.CsocImport;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// The CSoC import's extract run and its check, and its load run. Needs the Waste Obligations and Case Management
    /// clients.
    /// </summary>
    public static IServiceCollection AddCsocImport(this IServiceCollection services)
    {
        services.TryAddSingleton<ApplicationStartup>();
        services.AddSingleton<ExtractRuns>();
        services.AddTransient<IDeclarationExtractor, DeclarationExtractor>();
        services.AddTransient<IDeclarationCheck, DeclarationCheck>();
        services.AddHostedService<ExtractBackgroundService>();
        services.AddSingleton<LoadRuns>();
        services.AddTransient<IStagedCaseLoader, StagedCaseLoader>();
        services.AddTransient<ILoadChecker, LoadChecker>();
        services.AddHostedService<LoadBackgroundService>();

        return services;
    }
}
