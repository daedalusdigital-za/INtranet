namespace ProjectTracker.API.Services.CallCentre
{
    /// <summary>One stretch of time an agent owned a call-centre client (To is exclusive; null = still owns it).</summary>
    public record OwnershipPeriod(int AgentUserId, DateTime From, DateTime? To);

    /// <summary>Result of the slow-mover test for one item. CoverMonths is null when nothing sold in the window.</summary>
    public record SlowMover(bool IsSlow, decimal? CoverMonths);

    public enum CustomerKind { Private, Government, Intercompany }

    /// <summary>One invoice line reduced to what attribution needs (Net = SalesAmount - SalesReturns).</summary>
    public record SaleRow(string? Company, string? CustomerCode, DateTime Date, decimal Net, CustomerKind Kind);

    /// <summary>An ERP code linked to a client: when credit starts and who owned the client when.</summary>
    public record CodeLink(int ClientId, DateTime? CreditFrom, IReadOnlyList<OwnershipPeriod> Periods);

    public record CreditedSale(int AgentUserId, int ClientId, SaleRow Sale);

    /// <summary>
    /// Pure rules for the Call Centre module (no database): government vs private customers, phone-number matching,
    /// which agent a sale is credited to, slow-moving stock and fuzzy name matching. Unit-tested in Tests/CallCentre.Tests.
    /// </summary>
    public static class CallCentreRules
    {
        /// <summary>Government (incl. municipal, SAPS, army, correctional), private, or one of our own group companies.</summary>
        public static CustomerKind Classify(string? customerCode, string? customerName, string? masterType)
        {
            var compact = new string((customerName ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            if (IntercompanyKeys.Any(compact.Contains)) return CustomerKind.Intercompany;
            var mt = masterType?.Trim();
            if (string.Equals(mt, "Government", StringComparison.OrdinalIgnoreCase)) return CustomerKind.Government;
            if (string.Equals(mt, "Private", StringComparison.OrdinalIgnoreCase)) return CustomerKind.Private;
            if (customerCode?.Contains("-DEP-", StringComparison.OrdinalIgnoreCase) ?? false) return CustomerKind.Government;

            var cleaned = " " + System.Text.RegularExpressions.Regex.Replace((customerName ?? "").ToUpperInvariant().Replace(".", ""), "[^A-Z0-9]+", " ").Trim() + " ";
            var words = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Any(w => PrivateWords.Contains(w))) return CustomerKind.Private;
            if (words.Any(w => GovWords.Contains(w) || w.StartsWith("HOSP") || w.StartsWith("HOPS"))
                || GovPhrases.Any(p => cleaned.Contains(p))) return CustomerKind.Government;
            return CustomerKind.Private;
        }

        public static bool IsGovernment(string? customerCode, string? customerName, string? masterType) =>
            Classify(customerCode, customerName, masterType) == CustomerKind.Government;

        private static readonly string[] IntercompanyKeys = { "ACCESSMEDICAL", "PROMED", "PHARMATECH", "SEBENZANI", "KOGTRADING", "LIAMED" };
        private static readonly HashSet<string> PrivateWords = new() { "PTY", "LTD", "CC", "PHARMACY", "PHARMACIES", "HOLDINGS", "TRADING", "INVESTMENT", "INVESTMENTS", "PROJECTS", "ENTERPRISE", "ENTERPRISES", "INC", "NPC" };
        private static readonly HashSet<string> GovWords = new()
        {
            "HEALTH", "CHC", "CLINIC", "MUNICIPALITY", "METRO", "METROPOLITAN", "SAPS", "POLICE", "CORRECTIONAL", "MILITARY", "ARMY",
            "AFB", "ASB", "SANDF", "DOD", "DEPOT", "DEPARTMENT", "DEPT", "DISTRICT", "PROVINCIAL", "NATIONAL", "FORENSIC", "EMS",
            "GOVERNMENT", "INFRASTRUCTURE", "MCWH", "LPPD", "INFANTRY"
        };
        private static readonly string[] GovPhrases = { " SUPPLY CHAIN ", " CITY OF ", " EMERGENCY SERVICES " };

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

        private static readonly (string Code, string[] Aliases)[] CompanyAliases =
        {
            ("PMT", new[] { "PMT", "PROMED", "PROMEDTECHNOLOGIES", "PROMEDTECH" }),
            ("ACM", new[] { "ACM", "ACCESS", "ACCMED", "ACCESSMEDICAL" }),
            ("PHT", new[] { "PHT", "PHC", "PHARMA", "PHARMATECH", "PHARMACARE", "PROMEDPHARMATECH" }),
            ("SBT", new[] { "SBT", "SEBENZ", "SEBENZANI", "SEBENZANITRADING" }),
            ("LIA", new[] { "LIA", "LIAMED", "LIAMEDSUPPLIES" }),
        };

        /// <summary>PMT/ACM/PHT/SBT/LIA for any alias; otherwise the input upper-cased (alphanumerics only).</summary>
        public static string CanonicalCompany(string? company)
        {
            var n = new string((company ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            foreach (var (code, aliases) in CompanyAliases)
                if (aliases.Contains(n)) return code;
            return n;
        }

        /// <summary>Call-centre companies named in a warehouse/building name ("KZN 3 (Promed + Sebenzani)" → PMT, SBT), in name order.</summary>
        public static List<string> CompaniesInName(string? name)
        {
            var n = new string((name ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            var found = new List<(int At, string Code)>();
            void Find(string token, string code) { var i = n.IndexOf(token, StringComparison.Ordinal); if (i >= 0 && found.All(f => f.Code != code)) found.Add((i, code)); }
            if (n.Contains("PHARMATECH")) { Find("PHARMATECH", "PHT"); n = n.Replace("PROMEDPHARMATECH", "PHARMATECH"); }
            else Find("PROMED", "PMT");
            Find("ACCESS", "ACM"); Find("SEBENZANI", "SBT"); Find("LIAMED", "LIA");
            return found.OrderBy(f => f.At).Select(f => f.Code).ToList();
        }

        public static string LinkKey(string? company, string? erpCode) => CanonicalCompany(company) + "|" + (erpCode ?? "").Trim().ToUpperInvariant();

        /// <summary>Credits each private sale whose (company, customer code) is linked to the agent who owned the client that day.</summary>
        public static IEnumerable<CreditedSale> Attribute(IEnumerable<SaleRow> rows, IReadOnlyDictionary<string, CodeLink> links)
        {
            foreach (var r in rows)
            {
                if (r.Kind != CustomerKind.Private) continue;
                if (!links.TryGetValue(LinkKey(r.Company, r.CustomerCode), out var link)) continue;
                var agent = CreditedAgent(link.Periods, link.CreditFrom, r.Date);
                if (agent is int a) yield return new CreditedSale(a, link.ClientId, r);
            }
        }

        /// <summary>The raw forms a normalised number ("27…") may be stored as in CallRecords, for an IN (...) query.</summary>
        public static List<string> PhoneVariants(string key)
        {
            var list = new List<string> { key, "+" + key, "00" + key };
            if (key.StartsWith("27") && key.Length == 11) list.Add("0" + key[2..]);
            return list;
        }

        public static readonly string[] Provinces =
            { "Eastern Cape", "Free State", "Gauteng", "KwaZulu-Natal", "Limpopo", "Mpumalanga", "North West", "Northern Cape", "Western Cape" };

        private static readonly Dictionary<string, string> PrefixProvince = new()
        {
            ["01"] = "KwaZulu-Natal", ["02"] = "Limpopo", ["03"] = "North West", ["04"] = "Free State", ["05"] = "Western Cape",
            ["06"] = "Eastern Cape", ["07"] = "Northern Cape", ["08"] = "Gauteng", ["09"] = "Mpumalanga",
        };

        /// <summary>Province from the ERP customer-code prefix ("02-…" = Limpopo), as CustomerProvinceMapperService does.</summary>
        public static string? ProvinceFromCode(string? code) =>
            code != null && code.Length >= 3 && code[2] == '-' && PrefixProvince.TryGetValue(code[..2], out var p) ? p : null;

        private static readonly Dictionary<string, string> ProvinceAbbrev = new()
        {
            ["KZN"] = "KwaZulu-Natal", ["GP"] = "Gauteng", ["LP"] = "Limpopo", ["NW"] = "North West", ["FS"] = "Free State",
            ["WC"] = "Western Cape", ["EC"] = "Eastern Cape", ["NC"] = "Northern Cape", ["MP"] = "Mpumalanga",
        };

        /// <summary>One of the nine province names for an abbreviation or any spelling of a name; null when not recognised.</summary>
        public static string? NormaliseProvince(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            var n = new string(p.Where(char.IsLetter).ToArray()).ToUpperInvariant();
            if (ProvinceAbbrev.TryGetValue(n, out var a)) return a;
            return Provinces.FirstOrDefault(x => new string(x.Where(char.IsLetter).ToArray()).ToUpperInvariant() == n);
        }

        /// <summary>09:00 on the next weekday after <paramref name="from"/> (public holidays not considered).</summary>
        public static DateTime NextWorkingDayAt9(DateTime from)
        {
            var d = from.Date.AddDays(1);
            while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
            return d.AddHours(9);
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

        /// <summary>The words NameSimilarity compares (noise words dropped unless that leaves nothing).</summary>
        public static List<string> NameTokens(string s) { var t = Tokens(s ?? "", true); return t.Count > 0 ? t : Tokens(s ?? "", false); }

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
