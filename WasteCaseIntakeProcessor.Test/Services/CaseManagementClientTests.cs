using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Test.Intake;

namespace WasteCaseIntakeProcessor.Test.Services;

public class CaseManagementClientTests
{
    private const string ClientId = CaseManagementOptions.DefaultClientId;

    private const string AuthKey = "test-intake-api-key";

    [Fact]
    public async Task CreateCaseAsync_when_replay_header_returns_replay_result()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"SUBMITTED"}""",
            new Dictionary<string, IEnumerable<string>> { [CaseManagementClient.IdempotentReplayHeader] = ["true"] }
        );
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://case-management/") };
        var sut = new CaseManagementClient(
            client,
            Options.Create(OptionsWithAuth()),
            NullLogger<CaseManagementClient>.Instance
        );

        using var payload = JsonDocument.Parse("{}");
        var request = CreateRequest(payload);

        var result = await sut.CreateCaseAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal("01JCASE", result.CaseId);
        Assert.True(result.IdempotentReplay);
        Assert.Equal(ClientId, handler.CapturedClientId);
        Assert.Equal(AuthKey, handler.CapturedAuthKey);
    }

    [Fact]
    public async Task CreateCaseAsync_when_created_without_replay_header_returns_non_replay_result()
    {
        var handler = new StubHandler(
            HttpStatusCode.Created,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"SUBMITTED"}"""
        );
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://case-management/") };
        var sut = new CaseManagementClient(
            client,
            Options.Create(OptionsWithAuth()),
            NullLogger<CaseManagementClient>.Instance
        );

        using var payload = JsonDocument.Parse("{}");
        var result = await sut.CreateCaseAsync(CreateRequest(payload), TestContext.Current.CancellationToken);

        Assert.Equal("01JCASE", result.CaseId);
        Assert.False(result.IdempotentReplay);
    }

    [Fact]
    public async Task CreateCaseAsync_when_bad_request_throws_non_retryable_and_logs_the_body()
    {
        using var logs = new ListLoggerProvider();
        var handler = new StubHandler(HttpStatusCode.BadRequest, """{"title":"Bad Request"}""");
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://case-management/") };
        var sut = new CaseManagementClient(
            client,
            Options.Create(OptionsWithAuth()),
            new Logger<CaseManagementClient>(new LoggerFactory([logs]))
        );

        using var payload = JsonDocument.Parse("{}");
        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            sut.CreateCaseAsync(CreateRequest(payload), TestContext.Current.CancellationToken)
        );

        Assert.Equal("case-management-rejected", exception.Reason);
        Assert.False(exception.Retryable);
        Assert.Equal(
            """Case Management POST /cases answered 400: {"title":"Bad Request"}""",
            Assert.Single(logs.Messages)
        );
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task CreateCaseAsync_when_unauthorised_throws_retryable(HttpStatusCode status)
    {
        var handler = new StubHandler(status, string.Empty);
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://case-management/") };
        var sut = new CaseManagementClient(
            client,
            Options.Create(OptionsWithAuth()),
            NullLogger<CaseManagementClient>.Instance
        );

        using var payload = JsonDocument.Parse("{}");
        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            sut.CreateCaseAsync(CreateRequest(payload), TestContext.Current.CancellationToken)
        );

        Assert.Equal("case-management-unauthorised", exception.Reason);
        Assert.True(exception.Retryable);
    }

    [Fact]
    public async Task CreateCaseAsync_when_base_url_not_configured_throws_retryable()
    {
        var client = new HttpClient(
            new StubHandler(HttpStatusCode.Created, """{"id":"x","caseType":"CSoC","stateId":"S"}""")
        )
        {
            BaseAddress = new Uri("http://case-management/"),
        };
        var sut = new CaseManagementClient(
            client,
            Options.Create(
                new CaseManagementOptions { BaseUrl = "set-automatically-when-deployed", ClientId = ClientId }
            ),
            NullLogger<CaseManagementClient>.Instance
        );

        using var payload = JsonDocument.Parse("{}");
        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            sut.CreateCaseAsync(CreateRequest(payload), TestContext.Current.CancellationToken)
        );

        Assert.Equal("case-management-not-configured", exception.Reason);
        Assert.True(exception.Retryable);
    }

    [Fact]
    public async Task CreateCaseAsync_when_auth_key_not_configured_omits_auth_header()
    {
        var handler = new StubHandler(
            HttpStatusCode.Created,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"SUBMITTED"}"""
        );
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://case-management/") };
        var sut = new CaseManagementClient(
            client,
            Options.Create(new CaseManagementOptions { BaseUrl = "https://case-management/", ClientId = ClientId }),
            NullLogger<CaseManagementClient>.Instance
        );

        using var payload = JsonDocument.Parse("{}");
        await sut.CreateCaseAsync(CreateRequest(payload), TestContext.Current.CancellationToken);

        Assert.Null(handler.CapturedAuthKey);
    }

    private static CaseManagementOptions OptionsWithAuth() =>
        new()
        {
            BaseUrl = "https://case-management/",
            ClientId = ClientId,
            AuthKey = AuthKey,
        };

    private static CaseIntakeRequest CreateRequest(JsonDocument payload) =>
        new(
            "CSoC",
            "source-1",
            new CompletionEventIntakeRequest("csoc.case.concluded", payload.RootElement.Clone()),
            "ENGLAND",
            Guid.NewGuid().ToString("D"),
            "DIRECT_PRODUCER",
            new Dictionary<string, CaseDisplayFieldWire>(),
            Source: CsocCaseIntakeMapper.IntakeSource
        );

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;
        private readonly IReadOnlyDictionary<string, IEnumerable<string>>? _headers;

        public string? CapturedClientId { get; private set; }

        public string? CapturedAuthKey { get; private set; }

        public StubHandler(
            HttpStatusCode status,
            string body,
            IReadOnlyDictionary<string, IEnumerable<string>>? headers = null
        )
        {
            _status = status;
            _body = body;
            _headers = headers;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            CapturedClientId = request.Headers.GetValues(CaseManagementClient.ClientIdHeader).FirstOrDefault();
            CapturedAuthKey = request.Headers.TryGetValues(CaseManagementClient.AuthKeyHeader, out var keys)
                ? keys.FirstOrDefault()
                : null;

            var response = new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json"),
            };

            if (_headers is not null)
            {
                foreach (var (key, values) in _headers)
                {
                    foreach (var value in values)
                    {
                        response.Headers.TryAddWithoutValidation(key, value);
                    }
                }
            }

            return Task.FromResult(response);
        }
    }
}
