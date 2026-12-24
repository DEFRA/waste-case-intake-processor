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

    private static readonly CaseSourceChangeRequest s_removal = new("CSoC", "declaration-1", "REMOVED");

    [Fact]
    public async Task CreateCaseAsync_when_replay_header_returns_replay_result()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"SUBMITTED","nation":"ENGLAND"}""",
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
            """{"id":"01JCASE","caseType":"CSoC","stateId":"SUBMITTED","nation":"ENGLAND"}"""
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
            new StubHandler(HttpStatusCode.Created, """{"id":"x","caseType":"CSoC","stateId":"S","nation":"ENGLAND"}""")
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
            """{"id":"01JCASE","caseType":"CSoC","stateId":"SUBMITTED","nation":"ENGLAND"}"""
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

    [Fact]
    public async Task CreateCaseAsync_returns_the_case_state_and_timeline()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            """
            {"id":"01JCASE","caseType":"CSoC","stateId":"ACCEPTED","nation":"WALES","timeline":[
              {"action":"note-added","details":{"text":"Accepted by a@b.c on 2026-01-02T03:04:05Z"},"stateId":"ACCEPTED"},
              {"action":"case-created","details":{"source":"csoc-import"},"stateId":"ACCEPTED"}
            ]}
            """,
            new Dictionary<string, IEnumerable<string>> { [CaseManagementClient.IdempotentReplayHeader] = ["true"] }
        );
        var sut = Client(handler);

        using var payload = JsonDocument.Parse("{}");
        var result = await sut.CreateCaseAsync(CreateRequest(payload), TestContext.Current.CancellationToken);

        Assert.Equal("ACCEPTED", result.StateId);
        Assert.Equal("WALES", result.Nation);
        Assert.Collection(
            result.Timeline,
            note =>
            {
                Assert.Equal("note-added", note.Action);
                Assert.Equal("Accepted by a@b.c on 2026-01-02T03:04:05Z", note.Details["text"]);
            },
            created =>
            {
                Assert.Equal("case-created", created.Action);
                Assert.Equal("csoc-import", created.Details["source"]);
                Assert.Equal("ACCEPTED", created.StateId);
            }
        );
    }

    [Fact]
    public async Task CreateCaseAsync_without_a_timeline_returns_an_empty_one()
    {
        var handler = new StubHandler(
            HttpStatusCode.Created,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"SUBMITTED","nation":"ENGLAND"}"""
        );
        var sut = Client(handler);

        using var payload = JsonDocument.Parse("{}");
        var result = await sut.CreateCaseAsync(CreateRequest(payload), TestContext.Current.CancellationToken);

        Assert.Empty(result.Timeline);
    }

    [Fact]
    public async Task ApplySourceChangeAsync_posts_the_change_and_returns_the_case()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"CANCELLED_AFTER_REOPEN","nation":"ENGLAND","timeline":[{"action":"state-changed","details":{},"stateId":"CANCELLED_AFTER_REOPEN"}]}"""
        );
        var sut = Client(handler);

        var result = await sut.ApplySourceChangeAsync(
            new CaseSourceChangeRequest(
                "CSoC",
                "declaration-1",
                "CANCELLED",
                "Wrong year",
                "regulator-1",
                "Sam Patel",
                new DateTimeOffset(2026, 2, 10, 14, 30, 0, TimeSpan.Zero)
            ),
            TestContext.Current.CancellationToken
        );

        Assert.NotNull(result);
        Assert.Equal("01JCASE", result.CaseId);
        Assert.Equal("CANCELLED_AFTER_REOPEN", result.StateId);
        Assert.Equal("ENGLAND", result.Nation);
        Assert.False(result.IdempotentReplay);
        Assert.Equal("state-changed", Assert.Single(result.Timeline).Action);
        Assert.Equal(HttpMethod.Post, handler.CapturedMethod);
        Assert.Equal("https://case-management/cases/source-changes", handler.CapturedUri?.ToString());
        Assert.Equal(ClientId, handler.CapturedClientId);
        Assert.Equal(AuthKey, handler.CapturedAuthKey);
        Assert.Equal(
            """{"caseType":"CSoC","sourceSystemId":"declaration-1","submissionState":"CANCELLED","reason":"Wrong year","changedById":"regulator-1","changedByName":"Sam Patel","changedAt":"2026-02-10T14:30:00+00:00"}""",
            handler.CapturedBody
        );
    }

    [Fact]
    public async Task ApplySourceChangeAsync_leaves_what_is_not_known_out_of_the_body()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"REMOVED","nation":"ENGLAND"}"""
        );

        await Client(handler).ApplySourceChangeAsync(s_removal, TestContext.Current.CancellationToken);

        Assert.Equal(
            """{"caseType":"CSoC","sourceSystemId":"declaration-1","submissionState":"REMOVED"}""",
            handler.CapturedBody
        );
    }

    [Fact]
    public async Task ApplySourceChangeAsync_when_replay_header_returns_unchanged()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"REMOVED","nation":"ENGLAND"}""",
            new Dictionary<string, IEnumerable<string>> { [CaseManagementClient.IdempotentReplayHeader] = ["true"] }
        );

        var result = await Client(handler).ApplySourceChangeAsync(s_removal, TestContext.Current.CancellationToken);

        Assert.True(result?.IdempotentReplay);
    }

    [Fact]
    public async Task ApplySourceChangeAsync_when_there_is_no_case_returns_null_and_logs_no_failure()
    {
        using var logs = new ListLoggerProvider();
        var sut = new CaseManagementClient(
            new HttpClient(new StubHandler(HttpStatusCode.NotFound, string.Empty))
            {
                BaseAddress = new Uri("https://case-management/"),
            },
            Options.Create(OptionsWithAuth()),
            new Logger<CaseManagementClient>(new LoggerFactory([logs]))
        );

        var result = await sut.ApplySourceChangeAsync(s_removal, TestContext.Current.CancellationToken);

        Assert.Null(result);
        Assert.Empty(logs.Messages);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "case-management-unauthorised", true)]
    [InlineData(HttpStatusCode.Forbidden, "case-management-unauthorised", true)]
    [InlineData(HttpStatusCode.BadRequest, "case-management-rejected", false)]
    public async Task ApplySourceChangeAsync_when_refused_throws_with_the_reason(
        HttpStatusCode status,
        string reason,
        bool retryable
    )
    {
        var sut = Client(new StubHandler(status, """{"title":"No"}"""));

        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            sut.ApplySourceChangeAsync(s_removal, TestContext.Current.CancellationToken)
        );

        Assert.Equal((reason, retryable), (exception.Reason, exception.Retryable));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ApplySourceChangeAsync_when_it_can_be_tried_again_throws_the_http_error(HttpStatusCode status)
    {
        var sut = Client(new StubHandler(status, """{"title":"Action not allowed"}"""));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            sut.ApplySourceChangeAsync(s_removal, TestContext.Current.CancellationToken)
        );

        Assert.Equal(status, exception.StatusCode);
    }

    [Fact]
    public async Task CreateCaseAsync_when_not_found_still_throws()
    {
        var sut = Client(new StubHandler(HttpStatusCode.NotFound, string.Empty));

        using var payload = JsonDocument.Parse("{}");
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            sut.CreateCaseAsync(CreateRequest(payload), TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task AddNoteAsync_posts_the_note_as_the_actor_in_their_nation()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            """{"id":"01JCASE","caseType":"CSoC","stateId":"ACCEPTED","nation":"ENGLAND"}"""
        );
        var sut = Client(handler);

        await sut.AddNoteAsync(
            "01JCASE",
            "Accepted by a@b.c on 2026-01-02T03:04:05Z",
            new CaseManagementActor("csoc-import", "CSoC import", "WALES"),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpMethod.Post, handler.CapturedMethod);
        Assert.Equal("https://case-management/cases/01JCASE/notes", handler.CapturedUri?.ToString());
        Assert.Equal(ClientId, handler.CapturedClientId);
        Assert.Equal(AuthKey, handler.CapturedAuthKey);
        Assert.Equal("csoc-import", handler.CapturedHeader(CaseManagementClient.UserIdHeader));
        Assert.Equal("WALES", handler.CapturedHeader(CaseManagementClient.UserNationHeader));
        using var body = JsonDocument.Parse(handler.CapturedBody!);
        Assert.Equal("Accepted by a@b.c on 2026-01-02T03:04:05Z", body.RootElement.GetProperty("text").GetString());
        Assert.Equal("CSoC import", body.RootElement.GetProperty("actorName").GetString());
    }

    [Fact]
    public async Task AddNoteAsync_escapes_the_case_id_in_the_path()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            """{"id":"a/b","caseType":"CSoC","stateId":"ACCEPTED","nation":"ENGLAND"}"""
        );
        var sut = Client(handler);

        await sut.AddNoteAsync(
            "a/b",
            "note",
            new CaseManagementActor("csoc-import", "CSoC import", "ENGLAND"),
            TestContext.Current.CancellationToken
        );

        Assert.Equal("/cases/a%2Fb/notes", handler.CapturedUri?.AbsolutePath);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "case-management-unauthorised")]
    [InlineData(HttpStatusCode.Forbidden, "case-management-unauthorised")]
    [InlineData(HttpStatusCode.BadRequest, "case-management-rejected")]
    public async Task AddNoteAsync_when_refused_throws_with_the_reason(HttpStatusCode status, string reason)
    {
        var sut = Client(new StubHandler(status, """{"title":"No"}"""));

        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            sut.AddNoteAsync(
                "01JCASE",
                "note",
                new CaseManagementActor("csoc-import", "CSoC import", "ENGLAND"),
                TestContext.Current.CancellationToken
            )
        );

        Assert.Equal(reason, exception.Reason);
    }

    [Fact]
    public async Task AddNoteAsync_when_not_configured_throws_without_sending()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "{}");
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://case-management/") };
        var sut = new CaseManagementClient(
            client,
            Options.Create(new CaseManagementOptions { BaseUrl = "set-automatically-when-deployed" }),
            NullLogger<CaseManagementClient>.Instance
        );

        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            sut.AddNoteAsync(
                "01JCASE",
                "note",
                new CaseManagementActor("csoc-import", "CSoC import", "ENGLAND"),
                TestContext.Current.CancellationToken
            )
        );

        Assert.Equal("case-management-not-configured", exception.Reason);
        Assert.Null(handler.CapturedMethod);
    }

    [Fact]
    public async Task CountCasesAsync_asks_for_one_case_as_the_user_in_the_nation_and_returns_the_total()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"items":[],"totalCount":42,"page":1,"pageSize":1}""");
        var sut = Client(handler);

        var total = await sut.CountCasesAsync("csoc-import", "WALES", TestContext.Current.CancellationToken);

        Assert.Equal(42, total);
        Assert.Equal(HttpMethod.Get, handler.CapturedMethod);
        Assert.Equal("https://case-management/cases?pageSize=1", handler.CapturedUri?.ToString());
        Assert.Equal(ClientId, handler.CapturedClientId);
        Assert.Equal("csoc-import", handler.CapturedHeader(CaseManagementClient.UserIdHeader));
        Assert.Equal("WALES", handler.CapturedHeader(CaseManagementClient.UserNationHeader));
    }

    [Fact]
    public async Task CountCasesAsync_when_refused_throws_with_the_reason()
    {
        var sut = Client(new StubHandler(HttpStatusCode.Forbidden, """{"title":"No"}"""));

        var exception = await Assert.ThrowsAsync<IntakeEventProcessingException>(() =>
            sut.CountCasesAsync("csoc-import", "WALES", TestContext.Current.CancellationToken)
        );

        Assert.Equal("case-management-unauthorised", exception.Reason);
    }

    private static CaseManagementClient Client(StubHandler handler) =>
        new(
            new HttpClient(handler) { BaseAddress = new Uri("https://case-management/") },
            Options.Create(OptionsWithAuth()),
            NullLogger<CaseManagementClient>.Instance
        );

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

        public HttpMethod? CapturedMethod { get; private set; }

        public Uri? CapturedUri { get; private set; }

        public string? CapturedBody { get; private set; }

        private HttpRequestMessage? _request;

        public string? CapturedHeader(string name) =>
            _request is not null && _request.Headers.TryGetValues(name, out var values)
                ? values.FirstOrDefault()
                : null;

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

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            _request = request;
            CapturedMethod = request.Method;
            CapturedUri = request.RequestUri;
            CapturedBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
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

            return response;
        }
    }
}
