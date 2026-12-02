using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;

namespace WasteCaseIntakeProcessor.Services.CaseManagement;

// Post-configure (not configure) so it runs after Bind: otherwise Bind would overwrite the fallback with whatever
// CaseManagement:AuthKey holds (including an empty value or the deploy placeholder).
public sealed class CaseManagementOptionsSetup(IConfiguration configuration)
    : IPostConfigureOptions<CaseManagementOptions>
{
    public void PostConfigure(string? name, CaseManagementOptions options)
    {
        if (CaseManagementOptions.Configured(options.AuthKey))
        {
            return;
        }

        var fromPlatformSecret = configuration["AUTH_SHARED_SECRET:CASE_INTAKE"];
        if (CaseManagementOptions.Configured(fromPlatformSecret))
        {
            options.AuthKey = fromPlatformSecret;
        }
    }
}
