using WasteCaseIntakeProcessor.Config;

namespace WasteCaseIntakeProcessor.Test.Services;

public class CaseManagementOptionsTests
{
    [Theory]
    [InlineData("set-automatically-when-deployed", false)]
    [InlineData("https://case-management.test/", true)]
    [InlineData("http://localhost:8087/", true)]
    [InlineData("http://127.0.0.1:8087/", true)]
    [InlineData("http://case-management/", false)]
    [InlineData("http://10.0.0.5/", false)]
    [InlineData("https://user:pass@case-management.test/", false)]
    public void HasCreateAccess_when_base_url_returns_expected(string baseUrl, bool expectedHasAccess)
    {
        var options = new CaseManagementOptions { BaseUrl = baseUrl };

        Assert.Equal(expectedHasAccess, options.HasCreateAccess);
    }
}
