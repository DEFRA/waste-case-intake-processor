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
