using ProjectTracker.API.Services.CallCentre;
using Xunit;

namespace CallCentre.Tests;

public class AttributionTests
{
    private static readonly IReadOnlyList<OwnershipPeriod> Owners = new[]
    {
        new OwnershipPeriod(1, new DateTime(2026, 1, 1), new DateTime(2026, 6, 1)),
        new OwnershipPeriod(2, new DateTime(2026, 6, 1), null),
    };

    private static Dictionary<string, CodeLink> Links() => new()
    {
        [CallCentreRules.LinkKey("PMT", "08-MOY-001")] = new CodeLink(10, new DateTime(2026, 3, 1), Owners),
    };

    [Theory]
    [InlineData("PMT")] [InlineData("PROMED")] [InlineData("pmt")]
    public void CanonicalCompany_aliases(string c) => Assert.Equal("PMT", CallCentreRules.CanonicalCompany(c));
    [Fact] public void CanonicalCompany_pharmatech() => Assert.Equal("PHT", CallCentreRules.CanonicalCompany("PHARMA"));

    [Fact]
    public void Sale_after_credit_start_goes_to_owner()
    {
        var r = CallCentreRules.Attribute(new[] { new SaleRow("PMT", "08-moy-001 ", new DateTime(2026, 4, 1), 100m, CustomerKind.Private) }, Links()).Single();
        Assert.Equal(1, r.AgentUserId);
        Assert.Equal(10, r.ClientId);
    }

    [Fact]
    public void Sale_before_credit_start_is_not_credited() =>
        Assert.Empty(CallCentreRules.Attribute(new[] { new SaleRow("PMT", "08-MOY-001", new DateTime(2026, 2, 1), 100m, CustomerKind.Private) }, Links()));

    [Fact]
    public void Government_sale_is_never_credited() =>
        Assert.Empty(CallCentreRules.Attribute(new[] { new SaleRow("PMT", "08-MOY-001", new DateTime(2026, 4, 1), 100m, CustomerKind.Government) }, Links()));

    [Fact]
    public void Same_code_other_company_is_not_credited() =>
        Assert.Empty(CallCentreRules.Attribute(new[] { new SaleRow("ACM", "08-MOY-001", new DateTime(2026, 4, 1), 100m, CustomerKind.Private) }, Links()));

    [Fact]
    public void Sale_after_reassignment_goes_to_new_owner() =>
        Assert.Equal(2, CallCentreRules.Attribute(new[] { new SaleRow("PMT", "08-MOY-001", new DateTime(2026, 7, 1), 50m, CustomerKind.Private) }, Links()).Single().AgentUserId);
}
