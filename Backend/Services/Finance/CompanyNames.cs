using System.Text.RegularExpressions;
using ProjectTracker.API.Models.Finance.Creditors;

namespace ProjectTracker.API.Services.Finance;

/// <summary>
/// Maps a company name as written elsewhere (Sage ageing uploads: "Promed Pharmatech"; remittances: "PROMED TECHNOLOGIES (PTY) LTD")
/// to one of our paying companies (CreditorCompanies.Code). Picks the company sharing the most name words; null when unclear.
/// </summary>
public static class CompanyNames
{
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase) { "PTY", "LTD", "THE", "AND", "CC", "INC", "LIMITED", "COMPANY", "GROUP" };

    private static HashSet<string> Words(string s) => Regex.Matches(s.ToUpperInvariant(), "[A-Z0-9]{2,}").Select(m => m.Value).Where(w => !Noise.Contains(w)).ToHashSet();

    public static string? ToCode(string? text, IReadOnlyList<CreditorCompany> companies)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var exact = companies.FirstOrDefault(c => string.Equals(c.Code, text.Trim(), StringComparison.OrdinalIgnoreCase) || string.Equals(c.Name, text.Trim(), StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact.Code;
        var words = Words(text);
        var scored = companies.Select(c => (c.Code, n: Words(c.Name).Count(words.Contains))).Where(x => x.n > 0).OrderByDescending(x => x.n).ToList();
        if (scored.Count == 0 || (scored.Count > 1 && scored[0].n == scored[1].n)) return null;
        return scored[0].Code;
    }
}
