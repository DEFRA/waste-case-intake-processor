using System.Net;
using System.Text.Json;
using Amazon;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using WasteCaseIntakeProcessor.Intake;

namespace WasteCaseIntakeProcessor.IntegrationTests;

/// <summary>
/// End-to-end intake against local Docker Compose (floci + WireMock + MongoDB).
/// </summary>
[Trait("Category", "Integration")]
public sealed class CsocIntakePipelineTests
{
    private const string QueueUrl = "http://localhost:4566/000000000000/waste_case_intake_csoc_analytics_events_queue";

    private const string DeclarationEntityId = "cdec_65f1f6570bb08052a8a27b01";

    private const string DeclarationReadId = "65f1f6570bb08052a8a27b01";

    [Fact]
    public async Task When_submission_created_enqueued_intake_posts_completion_event_and_empties_queue()
    {
        LocalIntegrationEnvironment.EnsureAvailableOrSkip();
        var cancellationToken = TestContext.Current.CancellationToken;
        var organisationId = Guid.NewGuid();
        var eventId = Guid.NewGuid().ToString("N");

        using var wireMock = WireMockAdminClient.Create();
        await wireMock.ResetAsync(cancellationToken);
        await wireMock.RegisterDeclarationStubAsync(organisationId, DeclarationReadId, cancellationToken);
        await wireMock.RegisterCaseCreationStubAsync(cancellationToken);

        await using var factory = CreateIntakeFactory();
        using var healthClient = factory.CreateClient();
        using var health = await healthClient.GetAsync("/health", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("Healthy", await health.Content.ReadAsStringAsync(cancellationToken));

        using var sqs = CreateSqsClient();
        var analyticsBody = BuildSubmissionCreatedBody(eventId, organisationId);
        await sqs.SendMessageAsync(
            new SendMessageRequest { QueueUrl = QueueUrl, MessageBody = analyticsBody },
            cancellationToken
        );

        await WaitForEmptyQueueAsync(sqs, cancellationToken);

        var caseRequestBody = await wireMock.FindLatestPostCasesBodyAsync(cancellationToken);
        Assert.False(string.IsNullOrWhiteSpace(caseRequestBody));

        using var document = JsonDocument.Parse(caseRequestBody);
        var root = document.RootElement;
        Assert.Equal("CSoC", root.GetProperty("caseType").GetString());
        Assert.True(root.TryGetProperty("completionEvent", out var completionEvent));
        Assert.Equal(CsocCaseIntakeMapper.CompletionEventType, completionEvent.GetProperty("eventType").GetString());
        Assert.Equal(JsonValueKind.Object, completionEvent.GetProperty("payload").ValueKind);
        Assert.False(root.TryGetProperty("callbackUrl", out _));
        Assert.Equal(organisationId.ToString("D"), root.GetProperty("orgId").GetString());
        Assert.Equal(CsocCaseIntakeMapper.IntakeSource, root.GetProperty("source").GetString());
        Assert.Equal("ENGLAND", root.GetProperty("nation").GetString());
        Assert.Equal("DIRECT_PRODUCER", root.GetProperty("producerType").GetString());
        Assert.Equal(DeclarationReadId, root.GetProperty("sourceSystemId").GetString());
    }

    private static WebApplicationFactory<Program> CreateIntakeFactory() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting(WebHostDefaults.EnvironmentKey, "Development");
            builder.UseSetting("WasteObligations:ClientId", "wiremock-reader");
            builder.UseSetting("WasteObligations:ClientSecret", "integration-test");
            builder.UseSetting("CaseManagement:AuthKey", "local-case-management-intake-key");
            builder.UseSetting("Mongo:DatabaseUri", "mongodb://127.0.0.1:27017");
        });

    private static AmazonSQSClient CreateSqsClient() =>
        new(
            new BasicAWSCredentials("test", "test"),
            new AmazonSQSConfig
            {
                ServiceURL = "http://localhost:4566",
                AuthenticationRegion = RegionEndpoint.EUWest2.SystemName,
            }
        );

    private static string BuildSubmissionCreatedBody(string eventId, Guid organisationId) =>
        $$"""
            {
              "eventId": "{{eventId}}",
              "entity": "compliance_declaration",
              "entityId": "{{DeclarationEntityId}}",
              "eventType": "submission.created",
              "schemaVersion": "compliance_declaration_v1.3",
              "version": 1,
              "correlationId": "integration-pipeline",
              "after": {
                "organisation": { "id": "{{organisationId:D}}" }
              }
            }
            """;

    private static async Task WaitForEmptyQueueAsync(AmazonSQSClient sqs, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            var attributes = await sqs.GetQueueAttributesAsync(
                new GetQueueAttributesRequest
                {
                    QueueUrl = QueueUrl,
                    AttributeNames = ["ApproximateNumberOfMessages", "ApproximateNumberOfMessagesNotVisible"],
                },
                cancellationToken
            );

            if (attributes.ApproximateNumberOfMessages == 0 && attributes.ApproximateNumberOfMessagesNotVisible == 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }

        var finalAttributes = await sqs.GetQueueAttributesAsync(
            new GetQueueAttributesRequest
            {
                QueueUrl = QueueUrl,
                AttributeNames = ["ApproximateNumberOfMessages", "ApproximateNumberOfMessagesNotVisible"],
            },
            cancellationToken
        );
        Assert.Fail(
            $"Queue was not drained within 60s. Visible={finalAttributes.ApproximateNumberOfMessages}, notVisible={finalAttributes.ApproximateNumberOfMessagesNotVisible}."
        );
    }
}
