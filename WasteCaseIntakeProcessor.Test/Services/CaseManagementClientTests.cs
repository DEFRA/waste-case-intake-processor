using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using WasteCaseIntakeProcessor.Config;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;

namespace WasteCaseIntakeProcessor.Test.Services;

public class CaseManagementClientTests
{
    [Fact]
    public async Task CreateCaseAsync_when_replay_header_returns_replay_result()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"SUBMITTED"}""",
            new Dictionary<string, IEnumerable<string>> { [CaseManagementClient.IdempotentReplayHeader] = ["true"] }
        );
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://case-management/") };
        var sut = new CaseManagementClient(
            client,
            Options.Create(
                new CaseManagementOptions
                {
                    BaseUrl = "http://case-management/",
                    ClientId = "case-intake-processor-csoc",
                }
            )
        );

        using var payload = JsonDocument.Parse("{}");
        var request = new CaseIntakeRequest(
            "CSoC",
            "source-1",
            new CompletionEventIntakeRequest("csoc.case.concluded", payload.RootElement.Clone()),
            "ENGLAND",
            Guid.NewGuid().ToString("D"),
            "DIRECT_PRODUCER",
            new Dictionary<string, CaseDisplayFieldWire>()
        );

        var result = await sut.CreateCaseAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal("01JCASE", result.CaseId);
        Assert.True(result.IdempotentReplay);
        Assert.Equal("case-intake-processor-csoc", handler.ClientId);
    }

    [Fact]
    public async Task CreateCaseAsync_when_created_without_replay_header_returns_non_replay_result()
    {
        var handler = new StubHandler(
            HttpStatusCode.Created,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"SUBMITTED"}"""
        );
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://case-management/") };
        var sut = new CaseManagementClient(
            client,
            Options.Create(
                new CaseManagementOptions
                {
                    BaseUrl = "http://case-management/",
                    ClientId = "case-intake-processor-csoc",
                }
            )
        );

        using var payload = JsonDocument.Parse("{}");
        var request = new CaseIntakeRequest(
            "CSoC",
            "source-1",
            new CompletionEventIntakeRequest("csoc.case.concluded", payload.RootElement.Clone()),
            "ENGLAND",
            Guid.NewGuid().ToString("D"),
            "DIRECT_PRODUCER",
            new Dictionary<string, CaseDisplayFieldWire>()
        );

        var result = await sut.CreateCaseAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal("01JCASE", result.CaseId);
        Assert.False(result.IdempotentReplay);
    }

    [Fact]
    public async Task CreateCaseAsync_when_bad_request_throws_non_retryable()
    {
        var handler = new StubHandler(HttpStatusCode.BadRequest, """{"title":"Bad Request"}""");
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://case-management/") };
        var sut = new CaseManagementClient(
            client,
            Options.Create(
                new CaseManagementOptions
                {
                    BaseUrl = "http://case-management/",
                    ClientId = "case-intake-processor-csoc",
                }
            )
        );

        using var payload = JsonDocument.Parse("{}");
        var request = new CaseIntakeRequest(
            "CSoC",
            "source-1",
            new CompletionEventIntakeRequest("csoc.case.concluded", payload.RootElement.Clone()),
            "ENGLAND",
            Guid.NewGuid().ToString("D"),
            "DIRECT_PRODUCER",
            new Dictionary<string, CaseDisplayFieldWire>()
        );

        await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            sut.CreateCaseAsync(request, TestContext.Current.CancellationToken)
        );
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;
        private readonly IReadOnlyDictionary<string, IEnumerable<string>>? _headers;

        public string? ClientId { get; private set; }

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
            ClientId = request.Headers.GetValues("x-cdp-client-id").FirstOrDefault();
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
