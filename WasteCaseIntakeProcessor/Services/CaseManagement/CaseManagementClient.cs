using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Intake;

namespace WasteCaseIntakeProcessor.Services.CaseManagement;

public sealed class CaseManagementClient(HttpClient client, IOptions<CaseManagementOptions> options)
    : ICaseManagementClient
{
    public const string IdempotentReplayHeader = "X-Idempotent-Replay";

    private static readonly JsonSerializerOptions s_jsonOptions = new()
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
            Content = JsonContent.Create(request, options: s_jsonOptions),
        };
        message.Headers.TryAddWithoutValidation("x-cdp-client-id", options.Value.ClientId);

        using var response = await client.SendAsync(message, cancellationToken);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            throw new IntakeEventProcessingException("case-management-rejected");
        }

        response.EnsureSuccessStatusCode();

        var body =
            await response.Content.ReadFromJsonAsync<CaseResponseWire>(s_jsonOptions, cancellationToken)
            ?? throw new JsonException("Case response is missing.");

        var replay =
            response.Headers.TryGetValues(IdempotentReplayHeader, out var values)
            && values.Any(static value => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));

        return new CaseCreationResult(body.Id, replay);
    }
}
