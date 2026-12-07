using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Utils.Http;

namespace WasteCaseIntakeProcessor.Services.CaseManagement;

public sealed class CaseManagementClient(
    HttpClient client,
    IOptions<CaseManagementOptions> options,
    ILogger<CaseManagementClient> logger
) : ICaseManagementClient
{
    public const string ClientIdHeader = "x-cdp-client-id";
    public const string AuthKeyHeader = "x-cdp-auth-key";
    public const string IdempotentReplayHeader = "X-Idempotent-Replay";
    private const string ServiceName = "Case Management";

    /// <summary>How request bodies are written; the import stages its requests with the same options.</summary>
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public async Task<CaseCreationResult> CreateCaseAsync(
        CaseIntakeRequest request,
        CancellationToken cancellationToken
    )
    {
        var settings = options.Value;
        if (!settings.HasCreateAccess)
        {
            throw new IntakeEventProcessingException("case-management-not-configured", retryable: true);
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, "cases")
        {
            Content = JsonContent.Create(request, options: JsonOptions),
        };

        message.Headers.TryAddWithoutValidation(ClientIdHeader, settings.ClientId);
        if (settings.HasAuthKey)
        {
            message.Headers.TryAddWithoutValidation(AuthKeyHeader, settings.AuthKey);
        }

        using var response = await client.SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            await FailedResponseLog.Write(logger, ServiceName, message, response, cancellationToken);

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new IntakeEventProcessingException("case-management-unauthorised", retryable: true);
        }

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            throw new IntakeEventProcessingException("case-management-rejected");
        }

        response.EnsureSuccessStatusCode();

        var body =
            await response.Content.ReadFromJsonAsync<CaseResponseWire>(JsonOptions, cancellationToken)
            ?? throw new JsonException("Case response is missing.");

        var replay =
            response.Headers.TryGetValues(IdempotentReplayHeader, out var values)
            && values.Any(static value => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));

        return new CaseCreationResult(body.Id, replay);
    }
}
