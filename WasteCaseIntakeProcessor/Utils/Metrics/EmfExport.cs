using Microsoft.Extensions.Options;

namespace WasteCaseIntakeProcessor.Utils.Metrics;

/// <summary>
/// Starts exporting the service's metrics as CloudWatch embedded metric format logs when switched on. A bad setting
/// logs an error and leaves metrics off; it never stops the service.
/// </summary>
public static class EmfExport
{
    public static IServiceCollection AddEmfExport(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<EmfOptions>().Bind(configuration);

        return services;
    }

    public static IApplicationBuilder UseEmfExport(this IApplicationBuilder app)
    {
        var services = app.ApplicationServices;
        var loggers = services.GetRequiredService<ILoggerFactory>();
        Start(
            services.GetRequiredService<IOptions<EmfOptions>>().Value,
            loggers.CreateLogger(typeof(EmfExport)),
            loggers,
            (loggerFactory, awsNamespace) => MetricsExporter.Init(loggerFactory, awsNamespace)
        );

        return app;
    }

    /// <summary>True if the export started.</summary>
    public static bool Start(
        EmfOptions options,
        ILogger logger,
        ILoggerFactory loggers,
        Action<ILoggerFactory, string> startExporter
    )
    {
        if (!options.Enabled)
            return false;

        if (!options.HasValidNamespace)
        {
            // Never the value: it may be anything.
            logger.LogError(
                "Metrics are off: AWS_EMF_ENABLED is true but AWS_EMF_NAMESPACE is missing or not a valid CloudWatch namespace"
            );
            return false;
        }

        startExporter(loggers, options.EffectiveNamespace!);
        return true;
    }
}
