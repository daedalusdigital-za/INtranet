using ProjectTracker.API.Services.CallCentre;
using Xunit;

namespace CallCentre.Tests;

public class HelperRulesTests
{
    [Fact]
    public void PhoneVariants_cover_stored_formats()
    {
        var v = CallCentreRules.PhoneVariants("27821234567");
        Assert.Contains("0821234567", v);
        Assert.Contains("27821234567", v);
        Assert.Contains("+27821234567", v);
        Assert.Contains("0027821234567", v);
    }

    [Theory]
    [InlineData("01-KWA-001", "KwaZulu-Natal")]
    [InlineData("02-LPH-045", "Limpopo")]
    [InlineData("08-BRI-001", "Gauteng")]
    [InlineData("09-ABC-001", "Mpumalanga")]
    public void ProvinceFromCode_prefix(string code, string province) => Assert.Equal(province, CallCentreRules.ProvinceFromCode(code));

    [Fact] public void ProvinceFromCode_unknown_is_null() => Assert.Null(CallCentreRules.ProvinceFromCode("ZZ-1"));

    [Fact] public void NextWorkingDay_from_thursday_is_friday_9am() =>
        Assert.Equal(new DateTime(2026, 12, 11, 9, 0, 0), CallCentreRules.NextWorkingDayAt9(new DateTime(2026, 12, 10, 15, 0, 0)));

    [Fact] public void NextWorkingDay_from_friday_is_monday_9am() =>
        Assert.Equal(new DateTime(2026, 12, 14, 9, 0, 0), CallCentreRules.NextWorkingDayAt9(new DateTime(2026, 12, 11, 15, 0, 0)));

    [Fact] public void NextWorkingDay_from_saturday_is_monday_9am() =>
        Assert.Equal(new DateTime(2026, 12, 14, 9, 0, 0), CallCentreRules.NextWorkingDayAt9(new DateTime(2026, 12, 12, 10, 0, 0)));
}

public class ProvinceNameTests
{
    [Theory]
    [InlineData("KZN", "KwaZulu-Natal")] [InlineData("kwazulu natal", "KwaZulu-Natal")] [InlineData("Gauteng", "Gauteng")] [InlineData("nw", "North West")]
    public void NormaliseProvince_known(string raw, string expected) => Assert.Equal(expected, CallCentreRules.NormaliseProvince(raw));
    [Fact] public void NormaliseProvince_unknown_is_null() => Assert.Null(CallCentreRules.NormaliseProvince("Atlantis"));
}

public class CompaniesInNameTests
{
    [Fact] public void Single_company() => Assert.Equal(new[] { "ACM" }, CallCentreRules.CompaniesInName("KZN 1 (Access Medical)"));
    [Fact] public void Two_companies() => Assert.Equal(new[] { "PMT", "SBT" }, CallCentreRules.CompaniesInName("KZN 3 (Promed + Sebenzani)"));
    [Fact] public void Kog_only_is_empty() => Assert.Empty(CallCentreRules.CompaniesInName("KZN 2 (KOG Trading)"));
    [Fact] public void Pharmatech_is_pht_not_pmt() => Assert.Equal(new[] { "PHT" }, CallCentreRules.CompaniesInName("Promed Pharmatech"));
}
