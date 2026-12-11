using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace ProjectTracker.API.Services.Network
{
    /// <summary>
    /// Reads Ruijie Easy-Smart switches (RG-ES2xx) through their web page — they have no SSH/API.
    /// Login: POST /index.cgi passwd=md5(password) → session cookie. Read-only: this client only ever GETs pages
    /// (and refuses any path that looks like it changes something). Settings (Admin settings → Integrations →
    /// Ruijie switches): NetworkSwitches:Password, NetworkSwitches:Hosts (optional, comma-separated), NetworkSwitches:Enabled.
    /// </summary>
    public sealed class RuijieSwitchClient
    {
        private readonly IConfiguration _config;
        private readonly ILogger<RuijieSwitchClient> _log;
        private readonly Dictionary<string, (HttpClient Http, DateTime At)> _sessions = new();
        private readonly SemaphoreSlim _lock = new(1, 1);
        private static readonly string[] Unsafe = { "set", "save", "reboot", "reset", "restore", "factory", "upgrade", "logout", "user.cgi", "del", "add", "apply", "config", "clear" };

        public RuijieSwitchClient(IConfiguration config, ILogger<RuijieSwitchClient> log) { _config = config; _log = log; }

        private string? Password => _config["NetworkSwitches:Password"];
        public bool Configured => !string.IsNullOrWhiteSpace(Password)
                                  && !string.Equals(_config["NetworkSwitches:Enabled"], "false", StringComparison.OrdinalIgnoreCase);
        /// <summary>Switch IPs typed on the Integrations card (empty = every device the scanner typed as a switch).</summary>
        public IReadOnlyList<string> ConfiguredHosts => (_config["NetworkSwitches:Hosts"] ?? "")
            .Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        public sealed record Page(bool Ok, string? Text, string? Error, int Status = 0);

        public static bool IsSafePath(string path)
        {
            var p = path.ToLowerInvariant();
            return !p.Contains("..") && !p.Contains("://") && !Unsafe.Any(w => p.Contains(w));
        }

        private async Task<HttpClient> SessionAsync(string host, bool fresh, CancellationToken ct)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!fresh && _sessions.TryGetValue(host, out var s) && DateTime.UtcNow - s.At < TimeSpan.FromMinutes(4)) return s.Http;
                if (_sessions.Remove(host, out var old)) old.Http.Dispose();
                var http = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true, AllowAutoRedirect = false })
                { BaseAddress = new Uri($"http://{host}/"), Timeout = TimeSpan.FromSeconds(45) };
                var hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(Password ?? ""))).ToLowerInvariant();
                using var res = await http.PostAsync("index.cgi", new StringContent("passwd=" + hash, Encoding.ASCII, "application/x-www-form-urlencoded"), ct);
                await res.Content.ReadAsStringAsync(ct);
                _sessions[host] = (http, DateTime.UtcNow);
                return http;
            }
            finally { _lock.Release(); }
        }

        /// <summary>Which port a MAC address was learned on (the switch's own "MAC Search" — a lookup, changes nothing).</summary>
        public async Task<Page> SearchMacAsync(string host, string mac, CancellationToken ct = default)
        {
            if (!Configured) return new(false, null, "The switch password is not saved yet.");
            mac = mac.Trim().ToUpperInvariant();
            if (!System.Text.RegularExpressions.Regex.IsMatch(mac, "^([0-9A-F]{2}:){5}[0-9A-F]{2}$")) return new(false, null, "Not a MAC address.");
            try
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var http = await SessionAsync(host, attempt > 0, ct);
                    using var req = new HttpRequestMessage(HttpMethod.Post, "mac.cgi?cmd=search")
                    { Content = new StringContent("mac=" + mac, Encoding.ASCII, "application/x-www-form-urlencoded") };
                    using var res = await http.SendAsync(req, ct);
                    var text = await res.Content.ReadAsStringAsync(ct);
                    if (IsLoginPage(text)) { if (attempt == 0) continue; return new(false, null, "The switch did not accept the password."); }
                    return new(res.IsSuccessStatusCode, text, res.IsSuccessStatusCode ? null : $"HTTP {(int)res.StatusCode}", (int)res.StatusCode);
                }
                return new(false, null, "The switch did not accept the password.");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return new(false, null, $"Switch {host} did not answer in time."); }
            catch (HttpRequestException ex) { return new(false, null, $"Could not reach switch {host}: {ex.Message}"); }
        }

        /// <summary>The login page is what comes back when the session is missing or the password is wrong.</summary>
        private static bool IsLoginPage(string text) => text.Contains("id=\"loginForm\"") || text.Contains("onLogin=function");

        /// <summary>GET one page from a switch (logs in first, once more if the session ran out).</summary>
        public async Task<Page> GetAsync(string host, string path, CancellationToken ct = default)
        {
            if (!Configured) return new(false, null, "The switch password is not saved yet (Admin settings → Integrations → Ruijie switches).");
            if (!IsSafePath(path)) return new(false, null, "That page is not read-only.");
            try
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var http = await SessionAsync(host, attempt > 0, ct);
                    var url = path.TrimStart('/') + (path.Contains('?') ? "&" : "?") + "stamp=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("Auth-Date", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
                    using var res = await http.SendAsync(req, ct);
                    var text = await res.Content.ReadAsStringAsync(ct);
                    if (IsLoginPage(text)) { if (attempt == 0) continue; return new(false, null, "The switch did not accept the password.", (int)res.StatusCode); }
                    return new(res.IsSuccessStatusCode, text, res.IsSuccessStatusCode ? null : $"HTTP {(int)res.StatusCode}", (int)res.StatusCode);
                }
                return new(false, null, "The switch did not accept the password.");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return new(false, null, $"Switch {host} did not answer in time."); }
            catch (HttpRequestException ex) { return new(false, null, $"Could not reach switch {host}: {ex.Message}"); }
            catch (Exception ex) { _log.LogWarning(ex, "Switch {Host} {Path} failed", host, path); return new(false, null, ex.Message); }
        }
    }
}
