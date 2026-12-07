using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Utils.Http;

namespace WasteCaseIntakeProcessor.Services.WasteObligations;

public sealed class WasteObligationsClient(
    HttpClient client,
    IOptions<WasteObligationsOptions> options,
    ILogger<WasteObligationsClient> logger
) : IWasteObligationsClient
{
    private const string ServiceName = "Waste Obligations";

    // Enforces the non-nullable members of the response model: the page, and each declaration's id and version.
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public async Task<ComplianceDeclarationsPage> SearchComplianceDeclarations(
        ComplianceDeclarationSearch search,
        CancellationToken cancellationToken
    )
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(search.Page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(search.PageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(search.PageSize, ComplianceDeclarationSearch.MaximumPageSize);

        using var request = CreateRequest(SearchPath(search));
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            await FailedResponseLog.Write(logger, ServiceName, request, response, cancellationToken);

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<ComplianceDeclarationsPage>(s_jsonOptions, cancellationToken)
            ?? throw new JsonException("Compliance declarations response is missing.");
    }

    public async Task<ComplianceDeclaration?> ReadDeclarationAsync(
        Guid organisationId,
        string declarationId,
        CancellationToken cancellationToken
    )
    {
        var path = $"organisations/{organisationId:D}/compliance-declarations/{declarationId}";
        using var request = CreateRequest(path);
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
            await FailedResponseLog.Write(logger, ServiceName, request, response, cancellationToken);

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<ComplianceDeclaration>(s_jsonOptions, cancellationToken)
            ?? throw new JsonException("Compliance declaration response is missing.");
    }

    private static string SearchPath(ComplianceDeclarationSearch search)
    {
        var query = new StringBuilder("compliance-declarations?page=")
            .Append(search.Page.ToString(CultureInfo.InvariantCulture))
            .Append("&pageSize=")
            .Append(search.PageSize.ToString(CultureInfo.InvariantCulture));

        if (search.Status is { } status)
            query.Append("&status=").Append(status.ToString());

        if (search.ObligationYear is { } obligationYear)
            query.Append("&obligationYear=").Append(obligationYear.ToString(CultureInfo.InvariantCulture));

        if (search.RegistrationType is { } registrationType)
            query.Append("&registrationType=").Append(registrationType.ToString());

        if (search.Country is { } country)
            query.Append("&country=").Append(BusinessCountryCodes.For(country));

        return query.ToString();
    }

    private HttpRequestMessage CreateRequest(string path)
    {
        var settings = options.Value;
        if (!settings.HasReadAccess)
            throw new InvalidOperationException(
                $"{WasteObligationsOptions.SectionName} needs an HTTPS (or local HTTP) BaseAddress and Basic credentials before declarations can be read."
            );

        var request = new HttpRequestMessage(HttpMethod.Get, path)
        {
            Version = client.BaseAddress?.Scheme == Uri.UriSchemeHttps ? HttpVersion.Version20 : HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.ClientId}:{settings.ClientSecret}"))
        );
        if (settings.HasXApiKey)
            request.Headers.Add("x-api-key", settings.XApiKey);

        return request;
    }
}
