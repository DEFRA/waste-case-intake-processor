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
    /// True when <see cref="BaseUrl"/> is an absolute HTTP(S) URL and not a deploy placeholder.
    /// </summary>
    public bool HasCreateAccess =>
        Configured(BaseUrl)
        && Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(uri.UserInfo);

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
