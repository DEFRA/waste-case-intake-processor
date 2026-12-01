using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WasteCaseIntakeProcessor.Startup;

namespace WasteCaseIntakeProcessor.Authentication;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Basic authentication against the <c>Acl</c> section and the admin policies. The section is never validated at
    /// start-up: a malformed client is refused when it calls, and the service still starts.
    /// </summary>
    public static IServiceCollection AddAdminAccess(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AclOptions>().Bind(configuration.GetSection(AclOptions.SectionName));

        // The /admin group refuses calls until start-up is complete.
        services.TryAddSingleton<ApplicationStartup>();

        services
            .AddAuthentication(BasicAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, BasicAuthenticationHandler>(
                BasicAuthenticationHandler.SchemeName,
                _ => { }
            );

        services
            .AddAuthorizationBuilder()
            .AddPolicy(PolicyNames.Admin, policy => RequireScope(policy, Scopes.Run, Scopes.Read))
            .AddPolicy(PolicyNames.Run, policy => RequireScope(policy, Scopes.Run))
            .AddPolicy(PolicyNames.Read, policy => RequireScope(policy, Scopes.Read));

        return services;
    }

    private static void RequireScope(AuthorizationPolicyBuilder policy, params string[] anyOf) =>
        policy
            .AddAuthenticationSchemes(BasicAuthenticationHandler.SchemeName)
            .RequireAuthenticatedUser()
            .RequireClaim(Claims.Scope, anyOf);
}
