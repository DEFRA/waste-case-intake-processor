using WasteCaseIntakeProcessor.Config;

namespace WasteCaseIntakeProcessor.Test.Services;

public class CaseManagementOptionsTests
{
    [Theory]
    [InlineData("set-automatically-when-deployed", false)]
    [InlineData("http://case-management/", true)]
    [InlineData("https://case-management.test/", true)]
    public void HasCreateAccess_when_base_url_returns_expected(string baseUrl, bool expectedHasAccess)
    {
        var options = new CaseManagementOptions { BaseUrl = baseUrl };

        Assert.Equal(expectedHasAccess, options.HasCreateAccess);
    }
}
