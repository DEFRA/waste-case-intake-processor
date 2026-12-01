using System.ComponentModel.DataAnnotations;

namespace WasteCaseIntakeProcessor.Config;

public sealed class CaseManagementOptions
{
    public const string SectionName = "CaseManagement";

    [Required]
    public string BaseUrl { get; init; } = "set-automatically-when-deployed";

    [Required]
    public string ClientId { get; init; } = "case-intake-processor-csoc";
}
