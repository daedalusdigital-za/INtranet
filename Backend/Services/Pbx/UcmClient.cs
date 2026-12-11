using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ProjectTracker.API.Services.Pbx
{
    /// <summary>A UCM extension as the phone system sees it right now.</summary>
    public sealed record UcmExtension(string Extension, string? Name, string Status, string? Ip, string? AccountType);

    /// <summary>A call in progress (one bridged or ringing channel pair).</summary>
    public sealed record UcmCall(string Id, string From, string? FromName, string To, string? ToName, string State, DateTime? Since, string Direction);

    /// <summary>
    /// Grandstream UCM (UCM6300 series) HTTPS API: POST {BaseUrl}/api with {"request":{action,…}}.
    /// Login is challenge → login(token = MD5(challenge + password)) → cookie on every later request.
    /// Settings: Pbx:BaseUrl (default https://192.168.10.245:8089), Pbx:Username, Pbx:Password, Pbx:Enabled
    /// (Admin settings → Integrations → Grandstream UCM). The API user's "permitted IP" on the UCM must include this server.
    /// Never throws for a PBX problem: callers get <see cref="UcmResult{T}"/> with a plain error instead.
    /// </summary>
    public sealed class UcmClient
    {
        public const string DefaultBaseUrl = "https://192.168.10.245:8089";
        private readonly IConfiguration _config;
        private readonly ILogger<UcmClient> _log;
        private readonly HttpClient _http;
        private readonly HttpClient _httpLong; // recordings can be several MB
        private readonly SemaphoreSlim _loginLock = new(1, 1);
        private string? _cookie;
        private string? _cookieFor; // base|user the cookie belongs to

        public UcmClient(IConfiguration config, ILogger<UcmClient> log)
        {
            _config = config; _log = log;
            // The UCM ships a self-signed certificate; it is on our own LAN.
            _http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { Timeout = TimeSpan.FromSeconds(60) };
            _httpLong = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { Timeout = TimeSpan.FromMinutes(3) };
        }

        /// <summary>The UCM API only answers HTTPS, so an "http://" address is upgraded.</summary>
        public string BaseUrl
        {
            get
            {
                var b = (_config["Pbx:BaseUrl"] is { Length: > 0 } v ? v.Trim() : DefaultBaseUrl).TrimEnd('/');
                if (b.EndsWith("/api", StringComparison.OrdinalIgnoreCase)) b = b[..^4];
                if (b.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) b = "https://" + b[7..];
                else if (!b.Contains("://")) b = "https://" + b;
                return b;
            }
        }
        private string? User => _config["Pbx:Username"];
        private string? Password => _config["Pbx:Password"];
        /// <summary>Username and password saved, and not switched off.</summary>
        public bool Configured => !string.IsNullOrWhiteSpace(User) && !string.IsNullOrWhiteSpace(Password)
                                  && !string.Equals(_config["Pbx:Enabled"], "false", StringComparison.OrdinalIgnoreCase);
        public string? LastError { get; private set; }
        public DateTime? LastOkAt { get; private set; }

        public sealed record UcmResult<T>(bool Ok, T? Value, string? Error);

        // ── low level ──

        private async Task<JsonObject?> PostAsync(JsonObject request, CancellationToken ct)
        {
            var body = new JsonObject { ["request"] = request }.ToJsonString();
            using var res = await _http.PostAsync(BaseUrl + "/api", new StringContent(body, Encoding.UTF8, "application/json"), ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if ((int)res.StatusCode == 403) throw new UcmException("The UCM refused this server (403). Add this server's IP to the API user's permitted IPs on the UCM, and check the port (the API is usually on 8089).");
            if (!res.IsSuccessStatusCode) throw new UcmException($"The UCM answered HTTP {(int)res.StatusCode}.");
            try { return JsonNode.Parse(text) as JsonObject; }
            catch { throw new UcmException("The UCM did not answer with JSON — is the base URL the UCM's API port (https://…:8089)?"); }
        }

        private static int Status(JsonObject? o) => o?["status"] is JsonValue v && v.TryGetValue<int>(out var s) ? s : int.MinValue;

        private static string Explain(int status) => status switch
        {
            -6 => "The UCM session expired.",
            -37 => "Wrong UCM username or password.",
            -68 => "The UCM blocked logins from this server for a while (too many failed attempts).",
            -45 or -46 or -47 => "The UCM API user has no permission for this.",
            -15 or -16 => "The UCM did not accept the request (invalid value).",
            int.MinValue => "The UCM gave an empty answer.",
            _ => $"The UCM answered with status {status}."
        };

        private async Task<string> LoginAsync(CancellationToken ct)
        {
            var key = BaseUrl + "|" + User;
            await _loginLock.WaitAsync(ct);
            try
            {
                if (_cookie != null && _cookieFor == key) return _cookie;
                var ch = await PostAsync(new JsonObject { ["action"] = "challenge", ["user"] = User, ["version"] = "1.0" }, ct);
                var challenge = ch?["response"]?["challenge"]?.GetValue<string>();
                if (Status(ch) != 0 || string.IsNullOrEmpty(challenge)) throw new UcmException(Explain(Status(ch)));
                var token = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(challenge + Password))).ToLowerInvariant();
                var lo = await PostAsync(new JsonObject { ["action"] = "login", ["user"] = User, ["token"] = token }, ct);
                var cookie = lo?["response"]?["cookie"]?.GetValue<string>();
                if (Status(lo) != 0 || string.IsNullOrEmpty(cookie)) throw new UcmException(Explain(Status(lo)));
                _cookie = cookie; _cookieFor = key;
                return cookie;
            }
            finally { _loginLock.Release(); }
        }

        /// <summary>Run one API action (logging in first, and once more if the session expired).</summary>
        public async Task<UcmResult<JsonObject>> ActionAsync(string action, Dictionary<string, string>? args = null, CancellationToken ct = default)
        {
            if (!Configured) return new(false, null, "The Grandstream UCM is not set up (Admin settings → Integrations).");
            try
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var cookie = await LoginAsync(ct);
                    var req = new JsonObject { ["action"] = action, ["cookie"] = cookie };
                    if (args != null) foreach (var (k, v) in args) req[k] = v;
                    var res = await PostAsync(req, ct);
                    var st = Status(res);
                    if (st == -6 && attempt == 0) { _cookie = null; continue; }
                    if (st != 0) throw new UcmException(Explain(st) + (st is -45 or -46 or -47 ? $" ({action})" : ""));
                    LastError = null; LastOkAt = DateTime.UtcNow;
                    return new(true, res?["response"] as JsonObject ?? new JsonObject(), null);
                }
                throw new UcmException(Explain(-6));
            }
            catch (UcmException ex) { LastError = ex.Message; return new(false, null, ex.Message); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { LastError = "The UCM did not answer in time."; return new(false, null, LastError); }
            catch (HttpRequestException ex) { LastError = "Could not reach the UCM: " + ex.Message; return new(false, null, LastError); }
            catch (Exception ex) { _log.LogWarning(ex, "UCM {Action} failed", action); LastError = "UCM error: " + ex.Message; return new(false, null, LastError); }
        }

        // ── what the intranet needs ──

        public async Task<UcmResult<List<UcmExtension>>> ExtensionsAsync(CancellationToken ct = default)
        {
            var r = await ActionAsync("listAccount", new() { ["item_num"] = "1000", ["page"] = "1", ["sidx"] = "extension", ["sord"] = "asc",
                ["options"] = "extension,account_type,fullname,status,addr" }, ct);
            if (!r.Ok) return new(false, null, r.Error);
            var list = new List<UcmExtension>();
            foreach (var a in (r.Value!["account"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var ext = S(a, "extension"); if (string.IsNullOrEmpty(ext)) continue;
                var addr = S(a, "addr");
                var ip = string.IsNullOrWhiteSpace(addr) || addr == "-" ? null : addr.Split(':')[0];
                list.Add(new UcmExtension(ext, S(a, "fullname"), NormalStatus(S(a, "status")), ip, S(a, "account_type")));
            }
            return new(true, list, null);
        }

        public async Task<UcmResult<List<UcmCall>>> ActiveCallsAsync(CancellationToken ct = default)
        {
            var bridged = await ActionAsync("listBridgedChannels", null, ct);
            if (!bridged.Ok) return new(false, null, bridged.Error);
            var calls = new List<UcmCall>();
            foreach (var c in (bridged.Value!["channel"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var from = S(c, "callerid1") ?? ""; var to = S(c, "callerid2") ?? "";
                calls.Add(new UcmCall(S(c, "uniqueid1") ?? S(c, "channel1") ?? Guid.NewGuid().ToString("n"), from, S(c, "name1"), to, S(c, "name2"),
                    "talking", Time(S(c, "bridge_time")), Direction(from, to)));
            }
            var ringing = await ActionAsync("listUnBridgedChannels", null, ct);
            if (ringing.Ok)
                foreach (var c in (ringing.Value!["channel"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                {
                    var from = S(c, "callerid") ?? S(c, "callerid1") ?? ""; var to = S(c, "connectedline") ?? S(c, "callerid2") ?? "";
                    calls.Add(new UcmCall(S(c, "uniqueid") ?? S(c, "channel") ?? Guid.NewGuid().ToString("n"), from, S(c, "name") ?? S(c, "name1"), to, null,
                        (S(c, "state") ?? "ringing").ToLowerInvariant(), Time(S(c, "alloc_time")), Direction(from, to)));
                }
            return new(true, calls, null);
        }

        /// <summary>Call records between two times (UCM local time). Multi-leg calls come back as one row per leg.</summary>
        public async Task<UcmResult<List<JsonObject>>> CdrAsync(DateTime from, DateTime to, int max = 1000, CancellationToken ct = default)
        {
            var r = await ActionAsync("cdrapi", new()
            {
                ["format"] = "json", ["numRecords"] = max.ToString(CultureInfo.InvariantCulture), ["offset"] = "0",
                ["startTime"] = from.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                ["endTime"] = to.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            }, ct);
            if (!r.Ok) return new(false, null, r.Error);
            var rows = new List<JsonObject>();
            var root = r.Value!["cdr_root"] as JsonArray ?? new JsonArray();
            foreach (var item in root.OfType<JsonObject>())
            {
                // A call with transfers/ring groups: { main_cdr: {…}, sub_cdr_1: {…}, … }; a simple call is the row itself.
                if (item["main_cdr"] is JsonObject main)
                {
                    rows.Add(main);
                    foreach (var (k, v) in item) if (k.StartsWith("sub_cdr", StringComparison.Ordinal) && v is JsonObject sub) rows.Add(sub);
                }
                else rows.Add(item);
            }
            return new(true, rows, null);
        }

        /// <summary>
        /// Download one call recording (recapi). <paramref name="recordFile"/> is the CDR's recordfiles value
        /// (e.g. "2026-12/auto-1765371234-706-101.wav@" — several may be joined with '@'). Returns the audio bytes and type.
        /// </summary>
        public async Task<UcmResult<(byte[] Bytes, string ContentType, string FileName)>> RecordingAsync(string recordFile, CancellationToken ct = default)
        {
            // Off for good: downloading recordings through the API overloaded the UCM on 2026-12-10 (it had to be
            // power-cycled). Recordings are copied to the NAS by the UCM's own Data Sync and read from there.
            if (!AllowRecordingDownloads) return new(false, default, "Recordings are read from the NAS (the phone system's Data Sync copies them there), not downloaded from the phone system.");
            if (!Configured) return new(false, default, "The Grandstream UCM is not set up.");
            var first = recordFile.Split('@', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (string.IsNullOrEmpty(first)) return new(false, default, "This call has no recording.");
            var path = first.Replace('\\', '/');
            var name = path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
            var dir = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
            if (name.Contains("..") || dir.Contains("..")) return new(false, default, "Bad recording name.");
            // Firmware differs on what filedir means: try the CDR's folder, then the plain monitor folder.
            // Gentle on the UCM: one recording at a time, at least 3 s apart, and after 3 failures in a row
            // no recording downloads for an hour (it stopped answering under load on 2026-12-10).
            if (DateTime.UtcNow < _recPausedUntil) return new(false, default, $"Recording downloads are paused until {_recPausedUntil.AddHours(2):HH:mm} after repeated failures.");
            await _recLock.WaitAsync(ct);
            try
            {
                var wait = _recLastAt.AddSeconds(3) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                var res = await RecordingOnceAsync(dir, name, ct);
                _recLastAt = DateTime.UtcNow;
                if (res.Ok) _recFailures = 0;
                else if (++_recFailures >= 3) { _recPausedUntil = DateTime.UtcNow.AddHours(1); _recFailures = 0; _log.LogWarning("UCM recordings: 3 failures in a row ({Error}); pausing downloads for an hour", res.Error); }
                return res;
            }
            finally { _recLock.Release(); }
        }

        private const bool AllowRecordingDownloads = false;
        private readonly SemaphoreSlim _recLock = new(1, 1);
        private DateTime _recLastAt = DateTime.MinValue, _recPausedUntil = DateTime.MinValue;
        private int _recFailures;
        /// <summary>Whether recording downloads are paused after repeated failures (UTC).</summary>
        public DateTime? RecordingsPausedUntil => DateTime.UtcNow < _recPausedUntil ? _recPausedUntil : null;

        private async Task<UcmResult<(byte[] Bytes, string ContentType, string FileName)>> RecordingOnceAsync(string dir, string name, CancellationToken ct)
        {
            string? lastErr = null;
            foreach (var (fd, fileArg) in new[] { (string.IsNullOrEmpty(dir) ? "monitor" : dir, name) })
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        var cookie = await LoginAsync(ct);
                        var req = new JsonObject { ["action"] = "recapi", ["cookie"] = cookie, ["filename"] = fileArg };
                        if (fd != "") req["filedir"] = fd;
                        var body = new JsonObject { ["request"] = req }.ToJsonString();
                        using var res = await _httpLong.PostAsync(BaseUrl + "/api", new StringContent(body, Encoding.UTF8, "application/json"), ct);
                        var type = res.Content.Headers.ContentType?.MediaType ?? "";
                        var bytes = await res.Content.ReadAsByteArrayAsync(ct);
                        if (res.IsSuccessStatusCode && bytes.Length > 64 && !type.Contains("json") && !(bytes[0] == (byte)'{'))
                            return new(true, (bytes, type.StartsWith("audio") ? type : (name.EndsWith(".mp3") ? "audio/mpeg" : "audio/wav"), name), null);
                        JsonObject? o = null; try { o = JsonNode.Parse(Encoding.UTF8.GetString(bytes)) as JsonObject; } catch { }
                        var st = Status(o);
                        if (st == -6 && attempt == 0) { _cookie = null; continue; }
                        lastErr = (st is -45 or -46 or -47) ? $"The UCM refused the recording download (status {st}, recapi)." : $"{Explain(st)} [{fd}/{name}]";
                        _log.LogInformation("UCM recapi dir={Dir} file={Name}: status {Status}", fd, fileArg, st);
                        break;
                    }
                    catch (HttpRequestException ex) { return new(false, default, "Could not reach the UCM: " + ex.Message); }
                    catch (UcmException ex) { return new(false, default, ex.Message); }
                }
                if (lastErr?.Contains("permission") == true) break;
            }
            return new(false, default, lastErr ?? "The UCM did not return the recording.");
        }

        /// <summary>
        /// Click-to-call: the UCM rings <paramref name="fromExtension"/> first; when it is picked up it dials
        /// <paramref name="to"/> (another extension, or an outside number through the normal outbound route).
        /// </summary>
        public Task<UcmResult<JsonObject>> DialAsync(string fromExtension, string to, CancellationToken ct = default)
        {
            var isExt = to.Length is >= 2 and <= 5 && to.All(char.IsDigit);
            return isExt
                ? ActionAsync("dialExtension", new() { ["caller"] = fromExtension, ["callee"] = to }, ct)
                : ActionAsync("dialOutbound", new() { ["caller"] = fromExtension, ["outbound"] = to }, ct);
        }

        /// <summary>A number as the UCM dials it: digits only, +27 → 0.</summary>
        public static string? CleanNumber(string? n)
        {
            if (string.IsNullOrWhiteSpace(n)) return null;
            var t = n.Trim();
            if (t.StartsWith("+27")) t = "0" + t[3..];
            else if (t.StartsWith("27") && t.Length == 11) t = "0" + t[2..];
            var digits = new string(t.Where(c => char.IsDigit(c) || c == '*' || c == '#').ToArray());
            return digits.Length is >= 2 and <= 20 ? digits : null;
        }

        // ── helpers ──

        public static string? S(JsonObject o, string key) => o[key] switch
        {
            JsonValue v when v.TryGetValue<string>(out var s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim(),
            JsonValue v => v.ToJsonString().Trim('"'),
            _ => null
        };

        public static DateTime? Time(string? s) =>
            DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? DateTime.SpecifyKind(t, DateTimeKind.Unspecified) : null;

        /// <summary>Internal = both sides look like extensions (2–5 digits).</summary>
        private static string Direction(string from, string to)
        {
            static bool Ext(string n) => n.Length is >= 2 and <= 5 && n.All(char.IsDigit);
            return Ext(from) && Ext(to) ? "Internal" : Ext(from) ? "Outbound" : "Inbound";
        }

        private static string NormalStatus(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
        {
            "idle" => "Available",
            "inuse" or "in use" or "busy" => "On a call",
            "ringing" => "Ringing",
            "unavailable" or "" => "Offline",
            var x => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(x)
        };

        private sealed class UcmException(string message) : Exception(message);
    }
}
