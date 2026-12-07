using System.Net;
using System.Text;
using WasteCaseIntakeProcessor.Test.Intake;
using WasteCaseIntakeProcessor.Test.Services;
using WasteCaseIntakeProcessor.Utils.Http;

namespace WasteCaseIntakeProcessor.Test.Utils.Http;

public class FailedResponseLogTests
{
    [Fact]
    public async Task Write_logs_the_service_method_path_status_and_a_json_body()
    {
        using var logs = new ListLoggerProvider();
        using var response = Response(
            HttpStatusCode.InternalServerError,
            new StringContent("""{"title":"Boom"}""", Encoding.UTF8, "application/problem+json")
        );

        await FailedResponseLog.Write(
            logs.CreateLogger("test"),
            "Waste Obligations",
            response.RequestMessage!,
            response,
            CancellationToken.None
        );

        Assert.Equal(
            """Waste Obligations GET /compliance-declarations?page=1&pageSize=100 answered 500: {"title":"Boom"}""",
            Assert.Single(logs.Messages)
        );
    }

    [Fact]
    public async Task Write_logs_a_text_body()
    {
        using var logs = new ListLoggerProvider();
        using var response = Response(HttpStatusCode.BadGateway, new StringContent("upstream down"));

        await FailedResponseLog.Write(
            logs.CreateLogger("test"),
            "Case Management",
            response.RequestMessage!,
            response,
            CancellationToken.None
        );

        Assert.EndsWith("answered 502: upstream down", Assert.Single(logs.Messages), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Write_with_a_binary_body_logs_without_it()
    {
        using var logs = new ListLoggerProvider();
        var content = new ByteArrayContent([0x01, 0x02, 0x03]);
        content.Headers.ContentType = new("application/octet-stream");
        using var response = Response(HttpStatusCode.InternalServerError, content);

        await FailedResponseLog.Write(
            logs.CreateLogger("test"),
            "Waste Obligations",
            response.RequestMessage!,
            response,
            CancellationToken.None
        );

        Assert.Equal(
            "Waste Obligations GET /compliance-declarations?page=1&pageSize=100 answered 500 without a text body",
            Assert.Single(logs.Messages)
        );
    }

    [Fact]
    public async Task Write_with_an_empty_body_logs_without_it()
    {
        using var logs = new ListLoggerProvider();
        using var response = Response(HttpStatusCode.ServiceUnavailable, new StringContent(""));

        await FailedResponseLog.Write(
            logs.CreateLogger("test"),
            "Waste Obligations",
            response.RequestMessage!,
            response,
            CancellationToken.None
        );

        Assert.EndsWith("answered 503 without a text body", Assert.Single(logs.Messages), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Write_when_reading_the_body_fails_logs_without_it()
    {
        using var logs = new ListLoggerProvider();
        var content = new StreamContent(new BrokenStream());
        content.Headers.ContentType = new("application/json");
        using var response = Response(HttpStatusCode.InternalServerError, content);

        await FailedResponseLog.Write(
            logs.CreateLogger("test"),
            "Waste Obligations",
            response.RequestMessage!,
            response,
            CancellationToken.None
        );

        Assert.EndsWith("answered 500 without a text body", Assert.Single(logs.Messages), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Write_with_a_request_without_a_uri_still_logs()
    {
        using var logs = new ListLoggerProvider();
        using var request = new HttpRequestMessage();
        using var response = new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("failed"),
        };

        await FailedResponseLog.Write(
            logs.CreateLogger("test"),
            "Case Management",
            request,
            response,
            CancellationToken.None
        );

        Assert.EndsWith("answered 500: failed", Assert.Single(logs.Messages), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Write_with_a_relative_request_uri_logs_it_as_sent()
    {
        using var logs = new ListLoggerProvider();
        using var request = new HttpRequestMessage(HttpMethod.Get, "compliance-declarations?page=1&pageSize=100");
        using var response = new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("failed"),
        };

        await FailedResponseLog.Write(
            logs.CreateLogger("test"),
            "Waste Obligations",
            request,
            response,
            CancellationToken.None
        );

        Assert.Equal(
            "Waste Obligations GET compliance-declarations?page=1&pageSize=100 answered 500: failed",
            Assert.Single(logs.Messages)
        );
    }

    [Fact]
    public async Task Write_leaves_out_the_base_address()
    {
        using var logs = new ListLoggerProvider();
        using var response = Response(HttpStatusCode.InternalServerError, new StringContent("failed"));

        await FailedResponseLog.Write(
            logs.CreateLogger("test"),
            "Waste Obligations",
            response.RequestMessage!,
            response,
            CancellationToken.None
        );

        Assert.DoesNotContain("waste-obligations.test", Assert.Single(logs.Messages), StringComparison.Ordinal);
    }

    private static HttpResponseMessage Response(HttpStatusCode status, HttpContent content) =>
        new(status)
        {
            Content = content,
            RequestMessage = new HttpRequestMessage(
                HttpMethod.Get,
                "https://waste-obligations.test/compliance-declarations?page=1&pageSize=100"
            ),
        };
}
