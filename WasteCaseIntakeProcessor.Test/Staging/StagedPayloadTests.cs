using System.Text.Json;
using MongoDB.Bson;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.Test.Staging;

public class StagedPayloadTests
{
    private const string Declaration = """
        {
          "id": "68d3f0c2a1b2c3d4e5f60718",
          "version": 3,
          "created": "2026-02-10T09:15:00+00:00",
          "status": "Cancelled",
          "organisation": { "id": "6f1c2a3b-4d5e-4f60-8a9b-0c1d2e3f4a5b", "name": "Café & Søn Ltd", "regulator": null },
          "obligationYear": 2026,
          "obligationCoveragePercentage": 87.30,
          "tonnes": 12345678901,
          "ratio": 0.1234567890123456789,
          "isRegulation43Compliant": true,
          "$type": "declaration",
          "obligations": [{ "material": "Glass" }, 1, 2.50, null],
          "audit": [{ "action": "Submitted", "timestamp": "2026-02-10T09:15:00+00:00" }, { "action": "Cancelled", "reason": "Obligations changed" }]
        }
        """;

    [Fact]
    public void ToJson_after_FromJson_gives_back_the_json_as_received()
    {
        using var received = JsonDocument.Parse(Declaration);

        var json = StagedPayload.ToJson(StagedPayload.FromJson(received.RootElement));

        Assert.Equal(JsonSerializer.Serialize(received.RootElement), json);
    }

    [Fact]
    public void FromJson_stores_numbers_with_a_fraction_as_decimals_with_their_scale()
    {
        using var received = JsonDocument.Parse(Declaration);

        var payload = StagedPayload.FromJson(received.RootElement);

        Assert.Equal(BsonType.Decimal128, payload["obligationCoveragePercentage"].BsonType);
        Assert.Equal(
            "87.30",
            payload["obligationCoveragePercentage"]
                .AsDecimal.ToString(System.Globalization.CultureInfo.InvariantCulture)
        );
        Assert.Equal(BsonType.Int32, payload["version"].BsonType);
        Assert.Equal(BsonType.Int64, payload["tonnes"].BsonType);
        Assert.Equal("$type", payload.GetElement(10).Name);
    }

    [Fact]
    public void A_staged_payload_reads_back_into_the_declaration_the_client_reads()
    {
        using var received = JsonDocument.Parse(Declaration);
        var direct = received.RootElement.Deserialize<ComplianceDeclaration>(JsonSerializerOptions.Web)!;

        var staged = JsonSerializer.Deserialize<ComplianceDeclaration>(
            StagedPayload.ToJson(StagedPayload.FromJson(received.RootElement)),
            JsonSerializerOptions.Web
        )!;

        Assert.Equal(
            direct with
            {
                Audit = null,
                Organisation = null,
            },
            staged with
            {
                Audit = null,
                Organisation = null,
            }
        );
        Assert.Equal(direct.Organisation, staged.Organisation);
        Assert.Equal(direct.Audit, staged.Audit);
        Assert.Equal(
            "87.30",
            staged.ObligationCoveragePercentage!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
        );
    }
}
