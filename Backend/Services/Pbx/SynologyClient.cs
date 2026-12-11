using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace ProjectTracker.API.Services.Pbx
{
    /// <summary>
    /// Synology NAS (DSM) File Station API over HTTPS — where call recordings are filed.
    /// Settings: CallRecordings:NasUrl (default https://192.168.10.76:5001), :Username, :Password, :Folder (a shared
    /// folder, e.g. /CallRecordings), :Enabled. Use a DSM user made for this with no 2-step verification, allowed only
    /// that shared folder. Never throws for a NAS problem: callers get (ok, error).
    /// </summary>
    public sealed class SynologyClient
    {
        public const string DefaultUrl = "https://192.168.10.76:5001";
        private readonly IConfiguration _config;
        private readonly ILogger<SynologyClient> _log;
        private readonly HttpClient _http;
        private readonly SemaphoreSlim _loginLock = new(1, 1);
        private string? _sid, _sidFor;

        public SynologyClient(IConfiguration config, ILogger<SynologyClient> log)
        {
            _config = config; _log = log;
            // DSM ships a self-signed certificate; it is on our own LAN.
            _http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { Timeout = TimeSpan.FromMinutes(2) };
        }

        public string BaseUrl
        {
            get
            {
                var b = (_config["CallRecordings:NasUrl"] is { Length: > 0 } v ? v.Trim() : DefaultUrl).TrimEnd('/');
                if (!b.Contains("://")) b = "https://" + b;
                return b;
            }
        }
        private string? User => _config["CallRecordings:Username"];
        private string? Password => _config["CallRecordings:Password"];
        /// <summary>The shared folder recordings go into, always starting with "/".</summary>
        public string Folder => "/" + ((_config["CallRecordings:Folder"] is { Length: > 0 } f ? f : "CallRecordings").Trim().Trim('/'));
        public bool Configured => !string.IsNullOrWhiteSpace(User) && !string.IsNullOrWhiteSpace(Password)
                                  && !string.Equals(_config["CallRecordings:Enabled"], "false", StringComparison.OrdinalIgnoreCase);

        private static string Explain(int code) => code switch
        {
            400 => "Wrong NAS username or password.",
            401 => "That NAS account is disabled.",
            402 => "That NAS user has no permission for File Station.",
            403 or 404 or 406 => "The NAS asks for 2-step verification — use a NAS user without it for the intranet.",
            407 => "The NAS has blocked this server's IP (too many failed sign-ins). Unblock it in DSM → Security → Account.",
            105 or 119 => "The NAS session is not allowed or expired.",
            408 => "That folder does not exist on the NAS — create the shared folder first.",
            409 => "The NAS user has no permission to that folder.",
            414 => "already there",
            416 => "The NAS has no space left.",
            _ => $"The NAS answered with error {code}."
        };

        private async Task<JsonObject?> CallAsync(HttpRequestMessage req, CancellationToken ct)
        {
            using var res = await _http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"The NAS answered HTTP {(int)res.StatusCode}.");
            try { return JsonNode.Parse(text) as JsonObject; } catch { throw new InvalidOperationException("The NAS did not answer with JSON — is the address the DSM port (https://…:5001)?"); }
        }
        /// <summary>DSM 7 File Station takes JSON-encoded values (requestFormat JSON), e.g. a quoted "/CallRecordings".</summary>
        private static string Json(string v) => System.Text.Json.JsonSerializer.Serialize(v);
        private static int Code(JsonObject? o) => o?["error"]?["code"] is JsonValue v && v.TryGetValue<int>(out var c) ? c : 0;
        private static bool Ok(JsonObject? o) => o?["success"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

        private async Task<string> LoginAsync(CancellationToken ct)
        {
            var key = BaseUrl + "|" + User;
            await _loginLock.WaitAsync(ct);
            try
            {
                if (_sid != null && _sidFor == key) return _sid;
                var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["api"] = "SYNO.API.Auth", ["version"] = "6", ["method"] = "login",
                    ["account"] = User ?? "", ["passwd"] = Password ?? "", ["session"] = "FileStation", ["format"] = "sid",
                });
                var o = await CallAsync(new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/webapi/entry.cgi") { Content = form }, ct);
                var sid = o?["data"]?["sid"]?.GetValue<string>();
                if (!Ok(o) || string.IsNullOrEmpty(sid)) throw new InvalidOperationException(Explain(Code(o)));
                _sid = sid; _sidFor = key;
                return sid;
            }
            finally { _loginLock.Release(); }
        }

        private async Task<(bool Ok, JsonObject? Data, string? Error)> ApiAsync(Dictionary<string, string> args, CancellationToken ct)
        {
            if (!Configured) return (false, null, "The NAS is not set up (Settings › Integrations › Synology NAS).");
            try
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var sid = await LoginAsync(ct);
                    var form = new Dictionary<string, string>(args) { ["_sid"] = sid };
                    var o = await CallAsync(new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/webapi/entry.cgi") { Content = new FormUrlEncodedContent(form) }, ct);
                    if (Ok(o)) return (true, o?["data"] as JsonObject, null);
                    var c = Code(o);
                    if ((c == 106 || c == 107 || c == 119) && attempt == 0) { _sid = null; continue; }
                    var detail = o?["error"]?["errors"] is JsonArray errs && errs.Count > 0 && errs[0]?["code"] is JsonValue cv && cv.TryGetValue<int>(out var inner) ? inner : c;
                    return (false, null, Explain(detail));
                }
                return (false, null, "The NAS session expired.");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return (false, null, "The NAS did not answer in time."); }
            catch (HttpRequestException ex) { return (false, null, "Could not reach the NAS: " + ex.Message); }
            catch (InvalidOperationException ex) { return (false, null, ex.Message); }
        }

        /// <summary>Sign in and check the recordings folder exists (for Settings › Integrations › Test).</summary>
        public async Task<(bool Ok, string Message)> TestAsync(CancellationToken ct)
        {
            var r = await ApiAsync(new() { ["api"] = "SYNO.FileStation.List", ["version"] = "2", ["method"] = "list", ["folder_path"] = Json(Folder), ["limit"] = "1" }, ct);
            if (!r.Ok) return (false, r.Error!.Contains("does not exist") ? $"Signed in, but the shared folder {Folder} does not exist (or this user can't see it)." : r.Error!);
            var total = r.Data?["total"]?.GetValue<int>() ?? 0;
            return (true, $"Connected — {Folder} is there ({total} items at the top).");
        }

        public sealed record NasEntry(string Name, string Path, bool IsDir, long Size, long MTime);

        /// <summary>One page of a folder's contents (path relative to the share root, e.g. /CallRecordings/2026-12).</summary>
        public async Task<(bool Ok, List<NasEntry> Items, int Total, string? Error)> ListAsync(string folderPath, int offset, int limit, CancellationToken ct)
        {
            var r = await ApiAsync(new()
            {
                ["api"] = "SYNO.FileStation.List", ["version"] = "2", ["method"] = "list", ["folder_path"] = Json(folderPath),
                ["offset"] = offset.ToString(), ["limit"] = limit.ToString(), ["additional"] = "[\"size\",\"time\"]",
            }, ct);
            if (!r.Ok) return (false, new(), 0, r.Error);
            var list = new List<NasEntry>();
            foreach (var f in (r.Data?["files"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                long size = 0, mtime = 0;
                try { size = f["additional"]?["size"]?.GetValue<long>() ?? 0; } catch { }
                try { mtime = f["additional"]?["time"]?["mtime"]?.GetValue<long>() ?? 0; } catch { }
                list.Add(new NasEntry(f["name"]?.GetValue<string>() ?? "", f["path"]?.GetValue<string>() ?? "", f["isdir"]?.GetValue<bool>() ?? false, size, mtime));
            }
            var total = 0; try { total = r.Data?["total"]?.GetValue<int>() ?? list.Count; } catch { total = list.Count; }
            return (true, list, total, null);
        }

        /// <summary>Upload a file to {Folder}/{relativeDir}/{name}, creating folders. An existing file of the same name counts as done.</summary>
        public async Task<(bool Ok, string? Error)> UploadAsync(string relativeDir, string name, byte[] bytes, CancellationToken ct)
        {
            if (!Configured) return (false, "The NAS is not set up.");
            var dir = Folder + "/" + relativeDir.Trim('/');
            try
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var sid = await LoginAsync(ct);
                    using var content = new MultipartFormDataContent();
                    content.Add(new StringContent("SYNO.FileStation.Upload"), "api");
                    content.Add(new StringContent("2"), "version");
                    content.Add(new StringContent("upload"), "method");
                    content.Add(new StringContent(dir), "path");
                    content.Add(new StringContent("true"), "create_parents");
                    content.Add(new StringContent("false"), "overwrite");
                    var file = new ByteArrayContent(bytes);
                    file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    content.Add(file, "file", name);
                    var o = await CallAsync(new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/webapi/entry.cgi?api=SYNO.FileStation.Upload&version=2&method=upload&_sid=" + Uri.EscapeDataString(sid)) { Content = content }, ct);
                    if (Ok(o)) return (true, null);
                    var c = Code(o);
                    if ((c == 106 || c == 107 || c == 119) && attempt == 0) { _sid = null; continue; }
                    if (c == 414) return (true, null);
                    return (false, Explain(c));
                }
                return (false, "The NAS session expired.");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return (false, "The NAS did not answer in time."); }
            catch (HttpRequestException ex) { return (false, "Could not reach the NAS: " + ex.Message); }
            catch (InvalidOperationException ex) { return (false, ex.Message); }
        }

        /// <summary>Read a filed recording back (relative to {Folder}).</summary>
        public async Task<(bool Ok, byte[]? Bytes, string? Error)> DownloadAsync(string relativePath, CancellationToken ct)
        {
            if (!Configured) return (false, null, "The NAS is not set up.");
            try
            {
                var sid = await LoginAsync(ct);
                var path = Folder + "/" + relativePath.TrimStart('/');
                var url = BaseUrl + "/webapi/entry.cgi?api=SYNO.FileStation.Download&version=2&method=download&mode=download&path="
                          + Uri.EscapeDataString(Json(path)) + "&_sid=" + Uri.EscapeDataString(sid);
                using var res = await _http.GetAsync(url, ct);
                var bytes = await res.Content.ReadAsByteArrayAsync(ct);
                var type = res.Content.Headers.ContentType?.MediaType ?? "";
                if (!res.IsSuccessStatusCode || type.Contains("json") || bytes.Length < 64) { _sid = null; return (false, null, "The NAS copy could not be read."); }
                return (true, bytes, null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                return (false, null, "Could not reach the NAS: " + ex.Message);
            }
        }
    }
}
