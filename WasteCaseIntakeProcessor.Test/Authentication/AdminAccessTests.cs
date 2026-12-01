using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using static WasteCaseIntakeProcessor.Test.Authentication.AdminTestHost;

namespace WasteCaseIntakeProcessor.Test.Authentication;

public class AdminAccessTests
{
    private static readonly string s_secret = NewSecret();

    [Fact]
    public async Task Admin_when_no_credentials_returns_unauthorized()
    {
        await using var app = await Start(Client("reader", s_secret, "admin:read"));

        var response = await Send(app, HttpMethod.Get, ReadProbe, header: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Built at run time: credential-shaped literals in code are flagged by secret scanning.
    public static TheoryData<string> NotValidBasicHeaders =>
        new()
        {
            "Basic",
            "Basic not-base64!",
            $"Basic {Base64("reader")}", // no colon, so no secret
            $"Basic {Base64($":{NewSecret()}")}", // no client id
            $"Bearer {NewSecret()}",
        };

    [Theory]
    [MemberData(nameof(NotValidBasicHeaders))]
    public async Task Admin_when_authorization_header_is_not_valid_basic_returns_unauthorized(string header)
    {
        await using var app = await Start(Client("reader", s_secret, "admin:read"));
        using var request = new HttpRequestMessage(HttpMethod.Get, ReadProbe);
        request.Headers.TryAddWithoutValidation("Authorization", header);

        var response = await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Admin_when_two_authorization_headers_returns_unauthorized()
    {
        await using var app = await Start(Client("reader", s_secret, "admin:read"));
        using var request = new HttpRequestMessage(HttpMethod.Get, ReadProbe);
        var valid = Basic("reader", s_secret).ToString();
        request.Headers.TryAddWithoutValidation("Authorization", [valid, valid]);

        var response = await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Admin_when_client_unknown_returns_unauthorized()
    {
        await using var app = await Start(Client("reader", s_secret, "admin:read"));

        var response = await Send(app, HttpMethod.Get, ReadProbe, Basic("someone-else", s_secret));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Admin_when_secret_wrong_returns_unauthorized()
    {
        await using var app = await Start(Client("reader", s_secret, "admin:read"));

        var response = await Send(app, HttpMethod.Get, ReadProbe, Basic("reader", NewSecret()));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Admin_when_client_id_differs_in_case_returns_unauthorized()
    {
        await using var app = await Start(Client("reader", s_secret, "admin:read"));

        var response = await Send(app, HttpMethod.Get, ReadProbe, Basic("READER", s_secret));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("Type", "OAuth")]
    [InlineData("Type", "Bogus")]
    [InlineData("Type", null)]
    [InlineData("Secret", "set-automatically-when-deployed")]
    [InlineData("Secret", "   ")]
    [InlineData("Secret", null)]
    public async Task Admin_when_client_entry_is_malformed_denies_it(string field, string? value)
    {
        var settings = Client("reader", s_secret, "admin:read");
        settings[$"Acl:Clients:reader:{field}"] = value;
        await using var app = await Start(settings);

        var response = await Send(app, HttpMethod.Get, ReadProbe, Basic("reader", value ?? s_secret));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Admin_when_acl_is_empty_denies_every_call()
    {
        await using var app = await Start([]);

        var response = await Send(app, HttpMethod.Get, ReadProbe, Basic("reader", s_secret));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Admin_when_read_client_can_read_but_not_run()
    {
        await using var app = await Start(Client("reader", s_secret, "admin:read"));
        var credentials = Basic("reader", s_secret);

        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Get, ReadProbe, credentials)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(app, HttpMethod.Post, RunProbe, credentials)).StatusCode);
    }

    [Fact]
    public async Task Admin_when_run_client_can_run_but_not_read()
    {
        await using var app = await Start(Client("runner", s_secret, "admin:run"));
        var credentials = Basic("runner", s_secret);

        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Post, RunProbe, credentials)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(app, HttpMethod.Get, ReadProbe, credentials)).StatusCode);
    }

    [Fact]
    public async Task Admin_when_client_has_both_roles_can_read_and_run()
    {
        await using var app = await Start(Client("operator", s_secret, "admin:read", "admin:run"));
        var credentials = Basic("operator", s_secret);

        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Get, ReadProbe, credentials)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(app, HttpMethod.Post, RunProbe, credentials)).StatusCode);
    }

    [Fact]
    public async Task Admin_when_client_has_no_admin_scope_is_forbidden()
    {
        await using var app = await Start(Client("other", s_secret, "read", "admin"));
        var credentials = Basic("other", s_secret);

        Assert.Equal(HttpStatusCode.Forbidden, (await Send(app, HttpMethod.Get, ReadProbe, credentials)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(app, HttpMethod.Post, RunProbe, credentials)).StatusCode);
    }

    [Fact]
    public async Task Admin_when_startup_incomplete_returns_service_unavailable_to_an_authorised_client()
    {
        await using var app = await Start(Client("reader", s_secret, "admin:read"), started: false);

        var response = await Send(app, HttpMethod.Get, ReadProbe, Basic("reader", s_secret));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(
            "Application startup is incomplete.",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task Admin_when_startup_incomplete_still_rejects_a_call_without_credentials()
    {
        await using var app = await Start(Client("reader", s_secret, "admin:read"), started: false);

        var response = await Send(app, HttpMethod.Get, ReadProbe, header: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static string Base64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static async Task<HttpResponseMessage> Send(
        Microsoft.AspNetCore.Builder.WebApplication app,
        HttpMethod method,
        string path,
        AuthenticationHeaderValue? header
    )
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = header;
        return await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);
    }
}
