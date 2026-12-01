using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace WasteCaseIntakeProcessor.WasteObligations;

/// <summary>
/// Waste Obligations connection settings. Retry and timeouts can be overridden under the same section
/// (for example WasteObligations:Retry:MaxRetryAttempts).
/// </summary>
public sealed class WasteObligationsOptions : HttpStandardResilienceOptions
{
    public const string SectionName = "WasteObligations";

    private const string Placeholder = "set-automatically";

    public WasteObligationsOptions()
    {
        // Each attempt includes reading the response body. A page of 100 full declarations is larger than the
        // single reads other services make.
        TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(60);
        AttemptTimeout.Timeout = TimeSpan.FromSeconds(15);
        Retry.MaxRetryAttempts = 3;
        Retry.Delay = TimeSpan.FromSeconds(1);
        Retry.BackoffType = DelayBackoffType.Exponential;
        Retry.UseJitter = true;
        Retry.DisableForUnsafeHttpMethods();
    }

    public string BaseAddress { get; init; } = "set-automatically-when-deployed";

    /// <summary>This service's client id on the Waste Obligations access list.</summary>
    public string ClientId { get; init; } = "set-automatically-when-deployed";

    /// <summary>That client's secret.</summary>
    public string ClientSecret { get; init; } = "set-automatically-when-deployed";

    /// <summary>
    /// Optional CDP developer API key, sent as <c>x-api-key</c> when set. Only for running this service locally against
    /// Waste Obligations on a CDP environment through its ephemeral-protected gateway; leave it unset when deployed.
    /// </summary>
    public string? XApiKey { get; init; }

    /// <summary>True when an x-api-key is set (not empty and not a placeholder).</summary>
    public bool HasXApiKey => XApiKey is not null && Configured(XApiKey);

    /// <summary>
    /// Compose-only escape hatch: allow HTTP to non-loopback hosts (e.g. <c>http://wiremock:8080/</c>).
    /// Do not enable outside local Docker stacks.
    /// </summary>
    public bool AllowInsecureDockerHttp { get; init; }

    /// <summary>
    /// True when the base address is HTTPS (or HTTP to the local machine) and Basic credentials are set.
    /// </summary>
    public bool HasReadAccess =>
        SecureAddress(BaseAddress, AllowInsecureDockerHttp)
        && Configured(ClientId)
        && Configured(ClientSecret)
        && !ClientId.Contains(':');

    /// <summary>The base address with a trailing slash, so relative paths keep its last segment.</summary>
    public Uri BaseUri
    {
        get
        {
            var address = new UriBuilder(BaseAddress);
            if (!address.Path.EndsWith('/'))
                address.Path += "/";

            return address.Uri;
        }
    }

    private static bool SecureAddress(string value, bool allowInsecureDockerHttp)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        if (uri.Scheme == Uri.UriSchemeHttps)
            return true;

        if (uri.Scheme != Uri.UriSchemeHttp)
            return false;

        return uri.IsLoopback || allowInsecureDockerHttp;
    }

    private static bool Configured(string value) =>
        !string.IsNullOrWhiteSpace(value) && !value.StartsWith(Placeholder, StringComparison.Ordinal);
}
