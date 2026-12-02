using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace WasteCaseIntakeProcessor.Config;

public sealed class CaseManagementOptions : HttpStandardResilienceOptions
{
    public const string SectionName = "CaseManagement";

    private const string Placeholder = "set-automatically";

    public const string DefaultClientId = "case-intake-processor";

    public CaseManagementOptions()
    {
        TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(60);
        AttemptTimeout.Timeout = TimeSpan.FromSeconds(15);
        Retry.MaxRetryAttempts = 3;
        Retry.Delay = TimeSpan.FromSeconds(1);
        Retry.BackoffType = DelayBackoffType.Exponential;
        Retry.UseJitter = true;
        Retry.DisableForUnsafeHttpMethods();
    }

    public string BaseUrl { get; init; } = "set-automatically-when-deployed";

    public string ClientId { get; init; } = DefaultClientId;

    /// <summary>
    /// API key sent as <c>x-cdp-auth-key</c>. In CDP, bind from secret <c>AUTH_SHARED_SECRET__CASE_INTAKE</c>
    /// (same value Case Management registers for the intake client id).
    /// </summary>
    public string? AuthKey { get; set; }

    public bool HasAuthKey => Configured(AuthKey);

    /// <summary>
    /// True when <see cref="BaseUrl"/> is HTTPS (or HTTP to the local machine) and not a deploy placeholder.
    /// Plain HTTP to a non-loopback host is refused so the <c>x-cdp-auth-key</c> secret is never sent in clear.
    /// </summary>
    public bool HasCreateAccess => Configured(BaseUrl) && SecureAddress(BaseUrl);

    private static bool SecureAddress(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        if (uri.Scheme == Uri.UriSchemeHttps)
            return true;

        return uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
    }

    /// <summary>Base URL with a trailing slash for relative <c>POST cases</c> paths.</summary>
    public Uri CreateUri
    {
        get
        {
            var address = new UriBuilder(BaseUrl);
            if (!address.Path.EndsWith('/'))
                address.Path += "/";

            return address.Uri;
        }
    }

    internal static bool Configured(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.StartsWith(Placeholder, StringComparison.Ordinal);
}
