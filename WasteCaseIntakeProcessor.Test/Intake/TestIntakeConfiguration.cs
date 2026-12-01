namespace WasteCaseIntakeProcessor.Test.Intake;

internal static class TestIntakeConfiguration
{
    internal static Dictionary<string, string?> BaseSettings() =>
        new(StringComparer.Ordinal)
        {
            ["IntakeEventConsumer:QueueUrl"] =
                "http://localhost:4566/000000000000/waste_case_intake_csoc_analytics_events_queue",
            ["IntakeEventConsumer:ProcessingEnabled"] = "false",
            ["WasteObligations:BaseAddress"] = "http://localhost:8087/",
            ["WasteObligations:ClientId"] = "wiremock-reader",
            ["WasteObligations:ClientSecret"] = "integration-test",
            ["CaseManagement:BaseUrl"] = "http://localhost:8087/",
            ["CaseManagement:ClientId"] = "case-intake-processor",
            ["CaseManagement:AuthKey"] = "local-case-management-intake-key",
        };
}
