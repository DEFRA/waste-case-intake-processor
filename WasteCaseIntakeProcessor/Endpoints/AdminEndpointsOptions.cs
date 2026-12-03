namespace WasteCaseIntakeProcessor.Endpoints;

/// <summary>The admin endpoints' settings, from the <c>AdminEndpoints</c> section.</summary>
public sealed class AdminEndpointsOptions
{
    public const string SectionName = "AdminEndpoints";

    /// <summary>True to map the <c>/admin</c> routes. Off by default: until switched on, they don't exist.</summary>
    public bool Enabled { get; init; }

    public static bool IsEnabled(IConfiguration configuration) =>
        configuration.GetSection(SectionName).Get<AdminEndpointsOptions>()?.Enabled == true;
}
