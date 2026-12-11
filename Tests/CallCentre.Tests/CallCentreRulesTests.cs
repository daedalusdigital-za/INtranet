using ProjectTracker.API.Services.CallCentre;
using Xunit;

namespace CallCentre.Tests;

public class CallCentreRulesTests
{
    [Theory]
    [InlineData("082 123 4567")]
    [InlineData("+27 82 123 4567")]
    [InlineData("0027821234567")]
    [InlineData("27821234567")]
    [InlineData("(082) 123-4567")]
    public void NormalisePhone_matches_all_SA_formats(string raw) =>
        Assert.Equal("27821234567", CallCentreRules.NormalisePhone(raw));

    [Fact] public void NormalisePhone_extension_is_null() => Assert.Null(CallCentreRules.NormalisePhone("706"));
    [Fact] public void NormalisePhone_blank_is_null() => Assert.Null(CallCentreRules.NormalisePhone("  "));

    [Fact] public void IsGovernment_by_code() => Assert.True(CallCentreRules.IsGovernment("02-DEP-004", null));
    [Fact] public void IsGovernment_by_code_lowercase() => Assert.True(CallCentreRules.IsGovernment("02-dep-004", null));
    [Fact] public void IsGovernment_by_type() => Assert.True(CallCentreRules.IsGovernment("08-ABC-1", "Government"));
    [Fact] public void IsGovernment_private() => Assert.False(CallCentreRules.IsGovernment("08-PHA-12", "Pharmacy"));

    private static readonly IReadOnlyList<OwnershipPeriod> P = new[]
    {
        new OwnershipPeriod(1, new DateTime(2026, 1, 1), new DateTime(2026, 6, 1)),
        new OwnershipPeriod(2, new DateTime(2026, 6, 1), null),
    };

    [Fact] public void CreditedAgent_before_creditFrom_is_null() =>
        Assert.Null(CallCentreRules.CreditedAgent(P, new DateTime(2026, 3, 1), new DateTime(2026, 2, 1)));
    [Fact] public void CreditedAgent_owner_on_date() =>
        Assert.Equal(1, CallCentreRules.CreditedAgent(P, new DateTime(2026, 1, 1), new DateTime(2026, 5, 31)));
    [Fact] public void CreditedAgent_after_reassign_goes_to_new_owner() =>
        Assert.Equal(2, CallCentreRules.CreditedAgent(P, new DateTime(2026, 1, 1), new DateTime(2026, 6, 2)));
    [Fact] public void CreditedAgent_no_creditFrom_is_null() =>
        Assert.Null(CallCentreRules.CreditedAgent(P, null, new DateTime(2026, 6, 2)));
    [Fact] public void CreditedAgent_same_day_as_creditFrom_counts() =>
        Assert.Equal(2, CallCentreRules.CreditedAgent(P, new DateTime(2026, 7, 1, 14, 30, 0), new DateTime(2026, 7, 1)));

    [Fact] public void ClassifySlowMover_zero_stock_not_slow() => Assert.False(CallCentreRules.ClassifySlowMover(0, 0, 0, 90, 6).IsSlow);
    [Fact] public void ClassifySlowMover_no_gov_sales_is_slow() => Assert.True(CallCentreRules.ClassifySlowMover(100, 50, 0, 90, 6).IsSlow);
    [Fact] public void ClassifySlowMover_gov_selling_fast_not_slow() => Assert.False(CallCentreRules.ClassifySlowMover(100, 300, 300, 90, 6).IsSlow);
    [Fact] public void ClassifySlowMover_long_cover_is_slow()
    {
        var r = CallCentreRules.ClassifySlowMover(1000, 30, 30, 90, 6);
        Assert.True(r.IsSlow);
        Assert.True(r.CoverMonths > 90);
    }
    [Fact] public void ClassifySlowMover_no_sales_cover_null() => Assert.Null(CallCentreRules.ClassifySlowMover(10, 0, 0, 90, 6).CoverMonths);

    [Fact] public void Median_even() => Assert.Equal(15m, CallCentreRules.Median(new[] { 10m, 20m }));
    [Fact] public void Median_odd() => Assert.Equal(20m, CallCentreRules.Median(new[] { 30m, 10m, 20m }));
    [Fact] public void Median_empty_is_null() => Assert.Null(CallCentreRules.Median(Array.Empty<decimal>()));

    [Fact] public void NameSimilarity_ignores_suffixes() =>
        Assert.True(CallCentreRules.NameSimilarity("Moyo Pharmacy (Pty) Ltd", "MOYO PHARMACY") > 0.9);
    [Fact] public void NameSimilarity_different_names_low() =>
        Assert.True(CallCentreRules.NameSimilarity("Moyo Pharmacy", "Durban Medical Supplies") < 0.5);
}
