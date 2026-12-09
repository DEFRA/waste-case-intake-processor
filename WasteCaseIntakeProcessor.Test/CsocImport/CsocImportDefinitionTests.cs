using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Load;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class CsocImportDefinitionTests
{
    [Fact]
    public void Loads_both_csoc_case_types_under_the_csoc_lock_and_adds_notes_as_the_csoc_import()
    {
        Assert.Equal(
            new ImportDefinition(
                "CSoC",
                "CSoC",
                CsocImportDefinition.Value.CaseTypes,
                CsocCaseIntakeMapper.ImportStatesByCaseType,
                "csoc-import",
                new ImportNoteAuthor("csoc-import", "CSoC import")
            ),
            CsocImportDefinition.Value
        );
        Assert.Equal(["CSoC", "CSoCCancelledAfterAcceptance"], CsocImportDefinition.Value.CaseTypes);
        Assert.Equal(
            CsocImportDefinition.Value.CaseTypes.Order(StringComparer.Ordinal),
            CsocImportDefinition.Value.StatesByCaseType.Keys.Order(StringComparer.Ordinal)
        );
    }
}
