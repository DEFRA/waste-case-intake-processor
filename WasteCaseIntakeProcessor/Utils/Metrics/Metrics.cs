using System.Diagnostics.CodeAnalysis;

namespace WasteCaseIntakeProcessor.Utils.Metrics;

/// <summary>The service's meter, the metrics it exports and their tags.</summary>
[ExcludeFromCodeCoverage(Justification = "Constants only.")]
public static class Metrics
{
    public const string MeterName = "Defra.WasteCaseIntakeProcessor";

    public const string ServiceName = "waste-case-intake-processor";

    public static class Names
    {
        /// <summary>The cases the latest complete extract staged, by case type, state and result.</summary>
        public const string StagingCases = nameof(StagingCases);
    }

    public static class Tags
    {
        public const string Service = nameof(Service);
        public const string CaseType = nameof(CaseType);
        public const string State = nameof(State);
        public const string Result = nameof(Result);
    }
}
