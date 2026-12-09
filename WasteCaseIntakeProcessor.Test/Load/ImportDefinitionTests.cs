using WasteCaseIntakeProcessor.Load;

namespace WasteCaseIntakeProcessor.Test.Load;

public class ImportDefinitionTests
{
    [Fact]
    public void A_definition_without_the_states_of_one_of_its_case_types_is_refused()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            new ImportDefinition(
                "Test",
                "TestCaseType",
                ["TestCaseType", "SecondTestCaseType"],
                new Dictionary<string, IReadOnlyCollection<string>> { ["TestCaseType"] = ["ACCEPTED"] },
                "test-import",
                new ImportNoteAuthor("test-import", "Test import")
            )
        );

        Assert.Equal("StatesByCaseType", exception.ParamName);
    }
}
