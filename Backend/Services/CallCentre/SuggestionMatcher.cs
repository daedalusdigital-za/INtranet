namespace ProjectTracker.API.Services.CallCentre
{
    public record SuggestClient(int Id, string Name, string? PhoneKey, string? MobileKey, string? Email);

    /// <summary>
    /// Finds which of an agent's clients an ERP customer looks like (same phone, same email, or a name scoring ≥ 0.8).
    /// Clients are indexed once, so each customer is compared only with clients that share a phone, email or a name word.
    /// </summary>
    public class SuggestionMatcher
    {
        private readonly Dictionary<string, List<SuggestClient>> _byPhone = new();
        private readonly Dictionary<string, List<SuggestClient>> _byEmail = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<SuggestClient>> _byWord = new();

        public SuggestionMatcher(IEnumerable<SuggestClient> clients)
        {
            static void Add(Dictionary<string, List<SuggestClient>> d, string? k, SuggestClient c)
            { if (!string.IsNullOrWhiteSpace(k)) { if (!d.TryGetValue(k, out var l)) d[k] = l = new(); if (!l.Contains(c)) l.Add(c); } }
            foreach (var c in clients)
            {
                Add(_byPhone, c.PhoneKey, c); Add(_byPhone, c.MobileKey, c);
                Add(_byEmail, c.Email?.Trim(), c);
                foreach (var w in CallCentreRules.NameTokens(c.Name)) Add(_byWord, w, c);
            }
        }

        public List<(int ClientId, string Why)> Match(string? name, string? phone, string? email)
        {
            var found = new List<(int, string)>();
            var seen = new HashSet<int>();
            var key = CallCentreRules.NormalisePhone(phone);
            if (key != null && _byPhone.TryGetValue(key, out var p)) foreach (var c in p) if (seen.Add(c.Id)) found.Add((c.Id, "same phone"));
            if (!string.IsNullOrWhiteSpace(email) && _byEmail.TryGetValue(email.Trim(), out var e)) foreach (var c in e) if (seen.Add(c.Id)) found.Add((c.Id, "same email"));
            var cands = CallCentreRules.NameTokens(name ?? "").SelectMany(w => _byWord.GetValueOrDefault(w) ?? new()).Distinct();
            foreach (var c in cands)
                if (!seen.Contains(c.Id) && CallCentreRules.NameSimilarity(name ?? "", c.Name) >= 0.8) { seen.Add(c.Id); found.Add((c.Id, "similar name")); }
            return found;
        }
    }
}
