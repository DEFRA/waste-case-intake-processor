using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Test.Services;

public class BusinessCountryCodesTests
{
    [Fact]
    public void All_are_the_codes_waste_obligations_stores_and_filters_by()
    {
        Assert.Equal(["GB-ENG", "GB-NIR", "GB-SCT", "GB-WLS"], BusinessCountryCodes.All);
    }

    [Fact]
    public void For_an_unknown_country_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BusinessCountryCodes.For((BusinessCountry)99));
    }
}
