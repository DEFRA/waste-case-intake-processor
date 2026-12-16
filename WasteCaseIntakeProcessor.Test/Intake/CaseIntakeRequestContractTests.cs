using System.Text.Json;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Test.Intake;

public class CaseIntakeRequestContractTests
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    [Fact]
    public void Mapped_request_satisfies_case_management_submit_shape()
    {
        var declaration = new ComplianceDeclaration(
            Id: "65f1f6570bb08052a8a27b01",
            Version: 1,
            Status: "Submitted",
            ObligationYear: 2026,
            Organisation: new DeclarationOrganisation(
                Id: Guid.NewGuid(),
                RegistrationType: "DirectProducer",
                Regulator: "Environment Agency",
                Name: "Acme Packaging Ltd"
            )
        );

        var intake = CsocCaseIntakeMapper.Map(declaration);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(intake, s_jsonOptions));
        var root = json.RootElement;

        Assert.Equal("CSoC", root.GetProperty("caseType").GetString());
        Assert.Equal(CsocCaseIntakeMapper.IntakeSource, root.GetProperty("source").GetString());
        Assert.True(root.TryGetProperty("completionEvent", out var completion));
        Assert.Equal("csoc.case.concluded", completion.GetProperty("eventType").GetString());
        Assert.Equal(JsonValueKind.Object, completion.GetProperty("payload").ValueKind);
        Assert.False(root.TryGetProperty("callbackUrl", out _));
        Assert.True(root.TryGetProperty("displayData", out var displayData));
        Assert.Equal(JsonValueKind.Object, displayData.GetProperty("organisationName").ValueKind);

        Assert.False(root.TryGetProperty("initialState", out _));
        Assert.False(root.TryGetProperty("createdAt", out _));
        Assert.False(root.TryGetProperty("closedById", out _));
        Assert.False(root.TryGetProperty("closedByName", out _));
        Assert.False(root.TryGetProperty("closedAt", out _));
        AssertRequiredFields(root);
    }

    [Fact]
    public void Import_request_adds_the_bulk_load_fields_under_case_management_names()
    {
        var declaration = new ComplianceDeclaration(
            Id: "65f1f6570bb08052a8a27b01",
            Version: 3,
            Created: new DateTimeOffset(2025, 11, 3, 9, 15, 0, TimeSpan.FromHours(1)),
            Status: "Accepted",
            ObligationYear: 2026,
            Organisation: new DeclarationOrganisation(
                Id: Guid.NewGuid(),
                RegistrationType: "DirectProducer",
                Regulator: "Environment Agency",
                Name: "Acme Packaging Ltd"
            ),
            Audit:
            [
                new DeclarationAuditEntry(
                    Action: "Accepted",
                    Timestamp: new DateTimeOffset(2026, 2, 10, 14, 30, 0, TimeSpan.Zero),
                    User: new DeclarationUser(Id: "regulator-1", Name: "Sam Patel")
                ),
            ]
        );

        var intake = CsocCaseIntakeMapper.MapForImport(declaration);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(intake, s_jsonOptions));
        var root = json.RootElement;

        Assert.Equal("ACCEPTED", root.GetProperty("initialState").GetString());
        Assert.Equal("2025-11-03T09:15:00+01:00", root.GetProperty("createdAt").GetString());
        Assert.Equal("regulator-1", root.GetProperty("closedById").GetString());
        Assert.Equal("Sam Patel", root.GetProperty("closedByName").GetString());
        Assert.Equal("2026-02-10T14:30:00+00:00", root.GetProperty("closedAt").GetString());
        Assert.Equal(CsocCaseIntakeMapper.ImportSource, root.GetProperty("source").GetString());
        Assert.Equal("csoc.case.concluded", root.GetProperty("completionEvent").GetProperty("eventType").GetString());
        AssertRequiredFields(root);
    }

    private static void AssertRequiredFields(JsonElement root)
    {
        var requiredFieldsPath = Path.Combine(AppContext.BaseDirectory, "case-submit-required-fields.json");
        var requiredFields = JsonSerializer.Deserialize<string[]>(File.ReadAllText(requiredFieldsPath));

        Assert.NotNull(requiredFields);
        foreach (var field in requiredFields)
        {
            Assert.True(
                root.TryGetProperty(field, out _),
                $"Serialized intake request is missing required field '{field}'"
            );
        }
    }
}
