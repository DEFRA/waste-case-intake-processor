using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Load;

namespace WasteCaseIntakeProcessor.CsocImport;

/// <summary>The CSoC import, as the load sees it.</summary>
public static class CsocImportDefinition
{
    public static readonly ImportDefinition Value = new(
        "CSoC",
        CsocCaseIntakeMapper.CaseType,
        CsocCaseIntakeMapper.ImportCaseTypes,
        CsocCaseIntakeMapper.ImportStatesByCaseType,
        CsocCaseIntakeMapper.ImportSource,
        new ImportNoteAuthor("csoc-import", "CSoC import")
    );
}
