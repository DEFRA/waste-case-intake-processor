using Microsoft.Extensions.DependencyInjection.Extensions;
using WasteCaseIntakeProcessor.Startup;

namespace WasteCaseIntakeProcessor.CsocImport;

public static class ServiceCollectionExtensions
{
    /// <summary>The CSoC import's extract run and its check. Needs the Waste Obligations client.</summary>
    public static IServiceCollection AddCsocImport(this IServiceCollection services)
    {
        services.TryAddSingleton<ApplicationStartup>();
        services.AddSingleton<ExtractRuns>();
        services.AddTransient<IDeclarationExtractor, DeclarationExtractor>();
        services.AddTransient<IDeclarationCheck, DeclarationCheck>();
        services.AddHostedService<ExtractBackgroundService>();

        return services;
    }
}
