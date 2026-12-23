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
    public const string UserIdHeader = "x-cdp-user-id";
    public const string UserNationHeader = "x-cdp-user-nation";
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
        using var message = new HttpRequestMessage(HttpMethod.Post, "cases")
        {
            Content = JsonContent.Create(request, options: JsonOptions),
        };

        using var response = await SendAsync(message, cancellationToken);

        var body = await ReadCaseAsync(response, cancellationToken);
        return new CaseCreationResult(body.Id, IsReplay(response), body.StateId, body.Nation, body.Timeline ?? []);
    }

    public async Task<CaseSourceChangeResult?> ApplySourceChangeAsync(
        CaseSourceChangeRequest request,
        CancellationToken cancellationToken
    )
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "cases/source-changes")
        {
            Content = JsonContent.Create(request, options: JsonOptions),
        };

        using var response = await SendAsync(message, cancellationToken, allowNotFound: true);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        var body = await ReadCaseAsync(response, cancellationToken);
        return new CaseSourceChangeResult(body.Id, body.StateId, IsReplay(response));
    }

    public async Task AddNoteAsync(
        string caseId,
        string text,
        CaseManagementActor actor,
        CancellationToken cancellationToken
    )
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"cases/{Uri.EscapeDataString(caseId)}/notes")
        {
            Content = JsonContent.Create(new CaseNoteRequest(text, actor.Name), options: JsonOptions),
        };
        message.Headers.TryAddWithoutValidation(UserIdHeader, actor.UserId);
        message.Headers.TryAddWithoutValidation(UserNationHeader, actor.Nation);

        using var response = await SendAsync(message, cancellationToken);
    }

    public async Task<int> CountCasesAsync(string userId, string nation, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "cases?pageSize=1");
        message.Headers.TryAddWithoutValidation(UserIdHeader, userId);
        message.Headers.TryAddWithoutValidation(UserNationHeader, nation);

        using var response = await SendAsync(message, cancellationToken);
        var body = await response.Content.ReadFromJsonAsync<CaseListWire>(JsonOptions, cancellationToken)
            ?? throw new JsonException("Case list response is missing.");
        return body.TotalCount;
    }

    private static async Task<CaseResponseWire> ReadCaseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    ) =>
        await response.Content.ReadFromJsonAsync<CaseResponseWire>(JsonOptions, cancellationToken)
        ?? throw new JsonException("Case response is missing.");

    private static bool IsReplay(HttpResponseMessage response) =>
        response.Headers.TryGetValues(IdempotentReplayHeader, out var values)
        && values.Any(static value => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));

    // Sends with the client id and key, and turns a refusal into the reason the caller records.
    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage message,
        CancellationToken cancellationToken,
        bool allowNotFound = false
    )
    {
        var settings = options.Value;
        if (!settings.HasCreateAccess)
        {
            throw new IntakeEventProcessingException("case-management-not-configured", retryable: true);
        }

        message.Headers.TryAddWithoutValidation(ClientIdHeader, settings.ClientId);
        if (settings.HasAuthKey)
        {
            message.Headers.TryAddWithoutValidation(AuthKeyHeader, settings.AuthKey);
        }

        var response = await client.SendAsync(message, cancellationToken);
        if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
        {
            return response;
        }

        try
        {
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
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}
