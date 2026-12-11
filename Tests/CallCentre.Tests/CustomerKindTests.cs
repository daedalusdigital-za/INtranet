using ProjectTracker.API.Services.CallCentre;
using Xunit;

namespace CallCentre.Tests;

public class CustomerKindTests
{
    [Theory]
    [InlineData("02-DEP-004", "DEPARTMENT OF HEALTH LIMPOPO")]
    [InlineData("01-KWA-001", "KWA MASHU CHC")]
    [InlineData("02-LPH-045", "LP HEALTH W. F. KNOBEL")]
    [InlineData("01-SAP-099", "SAPS MARIANNHILL")]
    [InlineData("08-DCS-004", "CORRECTIONAL SERVICES JOHANNESBURG")]
    [InlineData("08-XXX-001", "CITY OF TSHWANE METRO MUNICIPALITY")]
    [InlineData("08-XXX-002", "KLERKSDORP/TSHEPONG HOPSITAL")]
    [InlineData("08-XXX-003", "GAMALAKHE C.H.C")]
    [InlineData("08-XXX-004", "CENTRAL SUPPLY CHAIN MANAGEMENT PMB")]
    [InlineData("08-XXX-005", "AFB MAKHADO")]
    [InlineData("02-LPP-001", "LPPD WAREHOUSE")]
    public void Government_customers(string code, string name) =>
        Assert.Equal(CustomerKind.Government, CallCentreRules.Classify(code, name, null));

    [Theory]
    [InlineData("08-BRI-001", "BRIGHT MM HOLDINGS")]
    [InlineData("08-XXX-010", "GRANTEC TRADING (PTY) LTD")]
    [InlineData("08-XXX-011", "MOYO PHARMACY")]
    [InlineData("08-XXX-012", "KOTES INVESTMENT CC")]
    [InlineData("08-XXX-013", "VIVID HORIZON")]
    public void Private_customers(string code, string name) =>
        Assert.Equal(CustomerKind.Private, CallCentreRules.Classify(code, name, null));

    [Theory]
    [InlineData("ACCESS MEDICAL (PTY) LTD")]
    [InlineData("PROMED PHARMATECH")]
    [InlineData("PROMED TECHNOLOGIES PTY LTD")]
    [InlineData("SEBENZANI TRADING 622 CC")]
    [InlineData("KOG TRADING ENTERPRISE (PTY) LTD")]
    [InlineData("LIAMED SUPPLIES PTY LTD")]
    public void Group_companies_are_intercompany(string name) =>
        Assert.Equal(CustomerKind.Intercompany, CallCentreRules.Classify("08-XXX-020", name, null));

    [Fact] public void Master_type_government_wins() =>
        Assert.Equal(CustomerKind.Government, CallCentreRules.Classify("08-XXX-030", "MOYO PHARMACY", "Government"));

    [Fact] public void Master_type_private_overrides_name() =>
        Assert.Equal(CustomerKind.Private, CallCentreRules.Classify("08-XXX-031", "SUNNINGHILL HOSPITAL", "Private"));
}
