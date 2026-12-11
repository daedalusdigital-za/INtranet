namespace ProjectTracker.API.Services.Logistics
{
    /// <summary>
    /// The four POD regions Finance files by — KZN, GP, CPT, EC — matching the four warehouses that
    /// serve them. Provinces without their own depot roll up to the warehouse that delivers there
    /// (Limpopo/Mpumalanga/North West/Free State → GP, Northern Cape → CPT). "POD" is the legacy
    /// value written when nothing was known; <see cref="Unknown"/> is what we use now.
    /// </summary>
    public static class PodRegions
    {
        public const string KZN = "KZN", GP = "GP", CPT = "CPT", EC = "EC", Unknown = "OTHER";
        public static readonly string[] All = { KZN, GP, CPT, EC };

        /// <summary>Province, warehouse code/name, city or region token → region code, or null when unrecognised.</summary>
        public static string? FromText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var p = text.Trim().ToLowerInvariant();
            if (p is "kzn" or "wh-kzn" || p.Contains("kwazulu") || p.Contains("kwa-zulu") || p.Contains("natal") || p.Contains("durban") || p.Contains("pietermaritzburg")) return KZN;
            if (p is "gp" or "jhb" or "wh-gp" || p.Contains("gauteng") || p.Contains("johannesburg") || p.Contains("pretoria") || p.Contains("limpopo") || p.Contains("north west") || p.Contains("north-west") || p.Contains("noordwes") || p.Contains("mpumalanga") || p.Contains("free state") || p.Contains("vrystaat")) return GP;
            if (p is "cpt" or "wc" or "wh-wc" || p.Contains("western cape") || p.Contains("wes-kaap") || p.Contains("cape town") || p.Contains("kaapstad") || p.Contains("northern cape") || p.Contains("noord-kaap")) return CPT;
            if (p is "ec" or "pe" or "wh-ec" || p.Contains("eastern cape") || p.Contains("oos-kaap") || p.Contains("gqeberha") || p.Contains("port elizabeth") || p.Contains("east london") || p.Contains("mthatha")) return EC;
            return null;
        }

        /// <summary>Warehouse id (1 KZN, 2 GP, 3 CPT, 4 EC) → region code.</summary>
        public static string? FromWarehouseId(int? id) => id switch { 1 => KZN, 2 => GP, 3 => CPT, 4 => EC, _ => null };

        /// <summary>
        /// Region from a file/folder path such as "GP_GEORGE_20260310.pdf", "KZN PODS 02.03.26" or
        /// "…/CPT/…". Looks for whole tokens so "GP" inside a driver's name doesn't match.
        /// </summary>
        public static string FromPath(string path)
        {
            var tokens = System.Text.RegularExpressions.Regex.Split(path.ToUpperInvariant(), @"[^A-Z]+");
            foreach (var t in tokens)
            {
                switch (t)
                {
                    case "KZN": case "DBN": case "DURBAN": return KZN;
                    case "GP": case "JHB": case "GAUTENG": return GP;
                    case "CPT": case "WC": case "CAPETOWN": return CPT;
                    case "EC": case "PE": case "GQEBERHA": return EC;
                }
            }
            return Unknown;
        }

        /// <summary>Canonical region: known codes pass through, anything else (incl. legacy "POD") is resolved via <see cref="FromText"/> or becomes <see cref="Unknown"/>.</summary>
        public static string Normalize(string? region) =>
            string.IsNullOrWhiteSpace(region) ? Unknown : All.Contains(region.Trim().ToUpperInvariant()) ? region.Trim().ToUpperInvariant() : FromText(region) ?? Unknown;
    }
}
