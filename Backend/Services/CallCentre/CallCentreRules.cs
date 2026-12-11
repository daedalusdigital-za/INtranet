namespace ProjectTracker.API.Services.CallCentre
{
    /// <summary>One stretch of time an agent owned a call-centre client (To is exclusive; null = still owns it).</summary>
    public record OwnershipPeriod(int AgentUserId, DateTime From, DateTime? To);

    /// <summary>Result of the slow-mover test for one item. CoverMonths is null when nothing sold in the window.</summary>
    public record SlowMover(bool IsSlow, decimal? CoverMonths);

    /// <summary>
    /// Pure rules for the Call Centre module (no database): government vs private customers, phone-number matching,
    /// which agent a sale is credited to, slow-moving stock and fuzzy name matching. Unit-tested in Tests/CallCentre.Tests.
    /// </summary>
    public static class CallCentreRules
    {
        /// <summary>Government customer: ERP code contains "-DEP-" (provincial departments) or the customer master says Government.</summary>
        public static bool IsGovernment(string? customerCode, string? masterType) =>
            (customerCode?.Contains("-DEP-", StringComparison.OrdinalIgnoreCase) ?? false)
            || string.Equals(masterType?.Trim(), "Government", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// South African numbers in any common format → "27XXXXXXXXX". Internal extensions (2–5 digits) and blanks → null.
        /// Other international numbers keep their digits (without a leading 00).
        /// </summary>
        public static string? NormalisePhone(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var d = new string(raw.Where(char.IsDigit).ToArray());
            if (d.Length == 0 || d.Length <= 5) return null;
            if (d.StartsWith("00")) d = d[2..];
            if (d.Length == 10 && d[0] == '0') return "27" + d[1..];
            if (d.Length == 9 && d[0] != '0') return "27" + d;
            return d;
        }

        /// <summary>
        /// The agent credited with a sale on <paramref name="txDate"/>: whoever owned the client that day, and only once the
        /// ERP code's credit has started (same calendar day counts). Null when there is no credit start or no owner that day.
        /// </summary>
        public static int? CreditedAgent(IReadOnlyList<OwnershipPeriod> periods, DateTime? creditFrom, DateTime txDate)
        {
            if (creditFrom == null || txDate.Date < creditFrom.Value.Date) return null;
            var day = txDate.Date;
            foreach (var p in periods)
                if (p.From.Date <= day && (p.To == null || day < p.To.Value.Date))
                    return p.AgentUserId;
            return null;
        }

        /// <summary>
        /// Slow mover: stock on hand and either government bought none in the window, or the stock would last longer than
        /// <paramref name="coverMonthsThreshold"/> months at the window's sales rate (or nothing sold at all).
        /// </summary>
        public static SlowMover ClassifySlowMover(decimal qtyOnHand, decimal qtySoldWindow, decimal govQtySoldWindow, int windowDays, int coverMonthsThreshold)
        {
            if (qtyOnHand <= 0) return new SlowMover(false, null);
            decimal? cover = null;
            if (qtySoldWindow > 0 && windowDays > 0)
                cover = Math.Round(qtyOnHand / (qtySoldWindow / windowDays * 30.4m), 1);
            var slow = govQtySoldWindow <= 0 || cover == null || cover > coverMonthsThreshold;
            return new SlowMover(slow, cover);
        }

        public static decimal? Median(IEnumerable<decimal> values)
        {
            var v = values.OrderBy(x => x).ToList();
            if (v.Count == 0) return null;
            var mid = v.Count / 2;
            return v.Count % 2 == 1 ? v[mid] : (v[mid - 1] + v[mid]) / 2m;
        }

        private static readonly HashSet<string> NameNoise = new(StringComparer.OrdinalIgnoreCase)
        { "PTY", "LTD", "CC", "THE", "PHARMACY", "INC", "AND" };

        private static List<string> Tokens(string s, bool dropNoise) =>
            System.Text.RegularExpressions.Regex.Split(s.ToUpperInvariant(), "[^A-Z0-9]+")
             .Where(t => t.Length > 0).Where(t => !dropNoise || !NameNoise.Contains(t)).Distinct().ToList();

        /// <summary>0..1 similarity of two business names (Dice coefficient on words, ignoring Pty/Ltd/CC/The/Pharmacy).</summary>
        public static double NameSimilarity(string a, string b)
        {
            var ta = Tokens(a ?? "", true); var tb = Tokens(b ?? "", true);
            if (ta.Count == 0 || tb.Count == 0) { ta = Tokens(a ?? "", false); tb = Tokens(b ?? "", false); }
            if (ta.Count == 0 || tb.Count == 0) return 0;
            var common = ta.Intersect(tb).Count();
            return 2.0 * common / (ta.Count + tb.Count);
        }
    }
}
