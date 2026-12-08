using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace WasteCaseIntakeProcessor.IntegrationTests;

internal sealed class WireMockAdminClient : IDisposable
{
    private readonly HttpClient _http;
    private static readonly Uri s_base = new("http://localhost:8087");

    private WireMockAdminClient(HttpClient http) => _http = http;

    internal static WireMockAdminClient Create() =>
        new(new HttpClient { BaseAddress = s_base, Timeout = TimeSpan.FromSeconds(30) });

    public void Dispose() => _http.Dispose();

    internal async Task ResetAsync(CancellationToken cancellationToken) =>
        await _http.PostAsync("/__admin/reset", content: null, cancellationToken);

    internal async Task RegisterDeclarationStubAsync(
        Guid organisationId,
        string declarationEntityId,
        CancellationToken cancellationToken
    )
    {
        var readPath = $"/organisations/{organisationId:D}/compliance-declarations/{declarationEntityId}";
        var json = $$"""
            {
              "request": {
                "method": "GET",
                "url": "{{readPath}}"
              },
              "response": {
                "status": 200,
                "jsonBody": {
                  "id": "65f1f6570bb08052a8a27b01",
                  "version": 1,
                  "status": "Submitted",
                  "organisation": {
                    "id": "{{organisationId:D}}",
                    "registrationType": "DirectProducer",
                    "regulator": "Environment Agency",
                    "name": "Acme Packaging Ltd"
                  }
                }
              }
            }
            """;

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("/__admin/mappings", content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    internal async Task RegisterCaseCreationStubAsync(CancellationToken cancellationToken)
    {
        const string json = """
            {
              "request": {
                "method": "POST",
                "url": "/cases",
                "headers": {
                  "x-cdp-client-id": {
                    "equalTo": "case-intake-processor"
                  },
                  "x-cdp-auth-key": {
                    "equalTo": "local-case-management-intake-key"
                  }
                }
              },
              "response": {
                "status": 201,
                "jsonBody": {
                  "id": "01JCASE",
                  "caseType": "CSoC",
                  "stateId": "SUBMITTED",
                  "nation": "ENGLAND"
                }
              }
            }
            """;

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("/__admin/mappings", content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    internal async Task<string?> FindLatestPostCasesBodyAsync(CancellationToken cancellationToken)
    {
        const string findRequest = """
            {
              "method": "POST",
              "url": "/cases"
            }
            """;

        using var content = new StringContent(findRequest, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("/__admin/requests/find", content, cancellationToken);
        response.EnsureSuccessStatusCode();

        using var document = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken);
        if (document is null || !document.RootElement.TryGetProperty("requests", out var requests))
        {
            return null;
        }

        string? latest = null;
        foreach (var request in requests.EnumerateArray())
        {
            if (request.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String)
            {
                latest = body.GetString();
            }
        }

        return latest;
    }
}
