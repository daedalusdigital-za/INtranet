using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ProjectTracker.API.Services.WhatsApp
{
    public record WaSendResult(bool Ok, string? WaMessageId, string? Error);
    public record WaTemplate(string Name, string Language, string Status, string? BodyText, int ParamCount);

    /// <summary>
    /// WhatsApp Business Platform (Meta Cloud API) for the shared call-centre number. Settings come from
    /// Admin settings › Integrations › WhatsApp (config section "WhatsApp"): PhoneNumberId, BusinessAccountId, AccessToken,
    /// VerifyToken, AppSecret, ApiVersion (default v21.0).
    /// </summary>
    public class WhatsAppClient
    {
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _http;
        private readonly ILogger<WhatsAppClient> _log;

        public WhatsAppClient(IConfiguration config, IHttpClientFactory http, ILogger<WhatsAppClient> log) { _config = config; _http = http; _log = log; }

        private string? Get(string key) => _config["WhatsApp:" + key] is { Length: > 0 } v ? v.Trim() : null;
        public string? PhoneNumberId => Get("PhoneNumberId");
        public string? BusinessAccountId => Get("BusinessAccountId");
        private string? Token => Get("AccessToken");
        public string? VerifyToken => Get("VerifyToken");
        public string? AppSecret => Get("AppSecret");
        private string Version => Get("ApiVersion") ?? "v21.0";
        private string Base => $"https://graph.facebook.com/{Version}/";

        /// <summary>Names of the settings still missing (empty = ready to send and receive).</summary>
        public List<string> Missing()
        {
            var m = new List<string>();
            if (PhoneNumberId == null) m.Add("Phone number ID");
            if (BusinessAccountId == null) m.Add("WhatsApp Business Account ID");
            if (Token == null) m.Add("Permanent access token");
            if (AppSecret == null) m.Add("App secret");
            if (VerifyToken == null) m.Add("Webhook verify token");
            return m;
        }

        public bool CanSend => PhoneNumberId != null && Token != null;

        private HttpClient Client()
        {
            var c = _http.CreateClient("whatsapp");
            c.Timeout = TimeSpan.FromSeconds(30);
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            return c;
        }

        private async Task<WaSendResult> PostMessageAsync(object payload, CancellationToken ct)
        {
            if (!CanSend) return new(false, null, "WhatsApp isn't set up yet (Admin settings › Integrations › WhatsApp).");
            try
            {
                using var res = await Client().PostAsync(Base + PhoneNumberId + "/messages",
                    new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"), ct);
                var body = await res.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (!res.IsSuccessStatusCode)
                {
                    var msg = doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var mm) ? mm.GetString() : res.ReasonPhrase;
                    return new(false, null, msg);
                }
                var id = doc.RootElement.TryGetProperty("messages", out var ms) && ms.GetArrayLength() > 0 && ms[0].TryGetProperty("id", out var i) ? i.GetString() : null;
                return new(true, id, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "WhatsApp send failed");
                return new(false, null, "Couldn't reach WhatsApp: " + ex.Message);
            }
        }

        public Task<WaSendResult> SendTextAsync(string to, string text, CancellationToken ct) =>
            PostMessageAsync(new { messaging_product = "whatsapp", recipient_type = "individual", to, type = "text", text = new { preview_url = true, body = text } }, ct);

        public Task<WaSendResult> SendTemplateAsync(string to, string name, string language, IReadOnlyList<string> bodyParams, CancellationToken ct)
        {
            object template = bodyParams.Count == 0
                ? new { name, language = new { code = language } }
                : new { name, language = new { code = language }, components = new[] { new { type = "body", parameters = bodyParams.Select(p => new { type = "text", text = p }).ToArray() } } };
            return PostMessageAsync(new { messaging_product = "whatsapp", to, type = "template", template }, ct);
        }

        public async Task MarkReadAsync(string waMessageId, CancellationToken ct)
        {
            if (!CanSend) return;
            try { await PostMessageAsync(new { messaging_product = "whatsapp", status = "read", message_id = waMessageId }, ct); } catch { /* best effort */ }
        }

        /// <summary>Approved templates of the WhatsApp Business account.</summary>
        public async Task<List<WaTemplate>> TemplatesAsync(CancellationToken ct)
        {
            if (BusinessAccountId == null || Token == null) return new();
            using var res = await Client().GetAsync(Base + BusinessAccountId + "/message_templates?fields=name,language,status,components&limit=200", ct);
            if (!res.IsSuccessStatusCode) return new();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var list = new List<WaTemplate>();
            if (!doc.RootElement.TryGetProperty("data", out var data)) return list;
            foreach (var t in data.EnumerateArray())
            {
                string? body = null;
                if (t.TryGetProperty("components", out var comps))
                    foreach (var c in comps.EnumerateArray())
                        if (c.TryGetProperty("type", out var ty) && ty.GetString() == "BODY" && c.TryGetProperty("text", out var tx)) body = tx.GetString();
                var count = body == null ? 0 : System.Text.RegularExpressions.Regex.Matches(body, @"\{\{\d+\}\}").Count;
                list.Add(new WaTemplate(t.GetProperty("name").GetString() ?? "", t.TryGetProperty("language", out var l) ? l.GetString() ?? "en" : "en",
                                        t.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "", body, count));
            }
            return list.Where(t => t.Status == "APPROVED").ToList();
        }

        /// <summary>Downloads a media item (images, documents…) the customer sent. Meta's links expire, so callers store the bytes.</summary>
        public async Task<(byte[]? Bytes, string? Mime)> DownloadMediaAsync(string mediaId, CancellationToken ct)
        {
            if (Token == null) return (null, null);
            var c = Client();
            using var meta = await c.GetAsync(Base + mediaId, ct);
            if (!meta.IsSuccessStatusCode) return (null, null);
            using var doc = JsonDocument.Parse(await meta.Content.ReadAsStringAsync(ct));
            var url = doc.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
            var mime = doc.RootElement.TryGetProperty("mime_type", out var m) ? m.GetString() : null;
            if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") return (null, null);
            using var file = await c.GetAsync(uri, ct);
            if (!file.IsSuccessStatusCode) return (null, null);
            return (await file.Content.ReadAsByteArrayAsync(ct), mime);
        }
    }
}
