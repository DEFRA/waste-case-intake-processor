using System.Net;
using System.Text.Json;
using Amazon;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using WasteCaseIntakeProcessor.Intake;

namespace WasteCaseIntakeProcessor.IntegrationTests;

/// <summary>
/// End-to-end intake against local Docker Compose (floci + WireMock + MongoDB).
/// </summary>
[Trait("Category", "Integration")]
public sealed class CsocIntakePipelineTests(IntakeHost host) : IClassFixture<IntakeHost>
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

        using var wireMock = WireMockAdminClient.Create();
        await wireMock.ResetAsync(cancellationToken);
        await wireMock.RegisterDeclarationStubAsync(organisationId, DeclarationReadId, cancellationToken);
        await wireMock.RegisterCaseCreationStubAsync(cancellationToken);

        await ProcessEventAsync("submission.created", organisationId, cancellationToken);

        var caseRequestBody = await wireMock.FindLatestPostBodyAsync("/cases", cancellationToken);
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

    [Fact]
    public async Task When_submission_amended_for_a_cancelled_declaration_intake_posts_the_change_and_empties_queue()
    {
        LocalIntegrationEnvironment.EnsureAvailableOrSkip();
        var cancellationToken = TestContext.Current.CancellationToken;
        var organisationId = Guid.NewGuid();

        using var wireMock = WireMockAdminClient.Create();
        await wireMock.ResetAsync(cancellationToken);
        await wireMock.RegisterDeclarationStubAsync(
            organisationId,
            DeclarationReadId,
            cancellationToken,
            "Cancelled",
            """
            [
              { "action": "Submitted", "timestamp": "2026-02-10T09:00:00Z" },
              {
                "action": "Cancelled",
                "timestamp": "2026-02-12T14:30:00Z",
                "user": { "id": "regulator-1", "name": "Casey Regulator" },
                "reason": "Wrong year"
              }
            ]
            """
        );
        await wireMock.RegisterSourceChangeStubAsync("CANCELLED", cancellationToken);

        await ProcessEventAsync("submission.amended", organisationId, cancellationToken);

        var changeRequestBody = await wireMock.FindLatestPostBodyAsync("/cases/source-changes", cancellationToken);
        Assert.False(string.IsNullOrWhiteSpace(changeRequestBody));

        using var document = JsonDocument.Parse(changeRequestBody);
        var root = document.RootElement;
        Assert.Equal("CSoC", root.GetProperty("caseType").GetString());
        Assert.Equal(DeclarationReadId, root.GetProperty("sourceSystemId").GetString());
        Assert.Equal("CANCELLED", root.GetProperty("submissionState").GetString());
        Assert.Equal("Wrong year", root.GetProperty("reason").GetString());
        Assert.Equal("regulator-1", root.GetProperty("changedById").GetString());
        Assert.Equal("Casey Regulator", root.GetProperty("changedByName").GetString());
        Assert.Equal(
            new DateTimeOffset(2026, 2, 12, 14, 30, 0, TimeSpan.Zero),
            root.GetProperty("changedAt").GetDateTimeOffset()
        );
        Assert.Null(await wireMock.FindLatestPostBodyAsync("/cases", cancellationToken));
    }

    private async Task ProcessEventAsync(string eventType, Guid organisationId, CancellationToken cancellationToken)
    {
        // A message left by an earlier run would reach this test's stubs.
        using var sqs = CreateSqsClient();
        await sqs.PurgeQueueAsync(QueueUrl, cancellationToken);

        using var healthClient = host.CreateClient();
        using var health = await healthClient.GetAsync("/health", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("Healthy", await health.Content.ReadAsStringAsync(cancellationToken));

        await sqs.SendMessageAsync(
            new SendMessageRequest { QueueUrl = QueueUrl, MessageBody = BuildEventBody(eventType, organisationId) },
            cancellationToken
        );

        await WaitForEmptyQueueAsync(sqs, cancellationToken);
    }

    private static AmazonSQSClient CreateSqsClient() =>
        new(
            new BasicAWSCredentials("test", "test"),
            new AmazonSQSConfig
            {
                ServiceURL = "http://localhost:4566",
                AuthenticationRegion = RegionEndpoint.EUWest2.SystemName,
            }
        );

    private static string BuildEventBody(string eventType, Guid organisationId) => $$"""
        {
          "eventId": "{{Guid.NewGuid():N}}",
          "entity": "compliance_declaration",
          "entityId": "{{DeclarationEntityId}}",
          "eventType": "{{eventType}}",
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
