using System.Net.Http;
using System.Net.Sockets;

namespace WasteCaseIntakeProcessor.IntegrationTests;

internal static class LocalIntegrationEnvironment
{
    private const int FlociPort = 4566;
    private const int WireMockPort = 8087;
    private const int MongoPort = 27017;
    private const int ComposeIntakePort = 8085;

    internal static string? GetSkipReason()
    {
        if (!IsPortOpen(FlociPort))
        {
            return "floci is not reachable on port 4566. Run: docker compose up -d floci and docker compose run --rm floci-init";
        }

        if (!IsPortOpen(WireMockPort))
        {
            return "WireMock is not reachable on port 8087. Run: docker compose up -d wiremock";
        }

        if (!IsPortOpen(MongoPort))
        {
            return "MongoDB is not reachable on port 27017. Run: docker compose up -d mongodb";
        }

        if (IsComposeIntakeProcessorRunning())
        {
            return "Stop the compose waste-case-intake-processor container so the test host is the only SQS consumer (docker compose stop waste-case-intake-processor).";
        }

        return null;
    }

    internal static void EnsureAvailableOrSkip()
    {
        if (GetSkipReason() is { } reason)
        {
            Assert.Skip(reason);
        }
    }

    private static bool IsComposeIntakeProcessorRunning()
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var response = client
                .GetAsync($"http://localhost:{ComposeIntakePort}/health")
                .GetAwaiter()
                .GetResult();
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }

    private static bool IsPortOpen(int port)
    {
        try
        {
            using var client = new TcpClient();
            client.Connect("127.0.0.1", port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
