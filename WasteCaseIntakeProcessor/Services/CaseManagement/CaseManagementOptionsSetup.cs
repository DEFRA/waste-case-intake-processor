using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;

namespace WasteCaseIntakeProcessor.Services.CaseManagement;

public sealed class CaseManagementOptionsSetup(IConfiguration configuration) : IConfigureOptions<CaseManagementOptions>
{
    public void Configure(CaseManagementOptions options)
    {
        if (options.HasAuthKey)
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
