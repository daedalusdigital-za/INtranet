using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;
using ProjectTracker.API.Services;
using ProjectTracker.API.Services.Google;
using ProjectTracker.API.Services.Integrations;
using ProjectTracker.API.Services.TFN;

namespace ProjectTracker.API.Controllers.Admin
{
    /// <summary>
    /// Admin settings → Integrations &amp; API keys.
    ///
    /// One place to view, edit and test every external API credential (Claude, Google Maps, CarTrack,
    /// WhatsApp, TFN, SMS, SMTP…). Values live in SystemSettings (secrets encrypted) and are layered into
    /// IConfiguration by <see cref="DbSettingsConfigurationProvider"/>, so a save is live immediately.
    /// Secrets are never returned to the browser — only a masked preview.
    /// </summary>
    [Authorize(Roles = "Super Admin,Admin")]
    [ApiController]
    [Route("api/admin/integrations")]
    public class IntegrationsController : ControllerBase
    {
        /// <summary>Sentinel the UI sends back for an unchanged secret.</summary>
        private const string Unchanged = "••••••••";

        private readonly ApplicationDbContext _db;
        private readonly IConfiguration _config;
        private readonly DbSettingsConfigurationSource _source;
        private readonly IServiceProvider _services;
        private readonly IHttpClientFactory _http;
        private readonly ILogger<IntegrationsController> _logger;

        public IntegrationsController(ApplicationDbContext db, IConfiguration config, DbSettingsConfigurationSource source,
            IServiceProvider services, IHttpClientFactory http, ILogger<IntegrationsController> logger)
        {
            _db = db; _config = config; _source = source; _services = services; _http = http; _logger = logger;
        }

        private string CurrentUserName =>
            User.FindFirst(ClaimTypes.Name)?.Value ?? User.FindFirst("name")?.Value ?? User.Identity?.Name ?? "admin";

        // ── DTOs ──
        public record FieldDto(string Key, string Label, bool Secret, string Type, string? Hint, string? Placeholder, string[]? Options,
            string? Value, string? Masked, bool IsSet, string Source);
        public record ProviderDto(string Id, string Name, string Icon, string Description, string? DocsUrl, bool CanTest,
            bool Configured, DateTime? UpdatedAt, string? UpdatedBy, List<FieldDto> Fields);
        public record SaveDto(Dictionary<string, string?> Values);

        // GET api/admin/integrations
        [HttpGet]
        public async Task<ActionResult<object>> List()
        {
            var rows = await LoadRowsAsync();

            var result = IntegrationCatalog.Providers.Select(p => ToDto(p, rows)).ToList();
            return Ok(new
            {
                providers = result,
                loadedAt = _source.Provider?.LoadedAt,
                error = _source.Provider?.LastError
            });
        }

        // PUT api/admin/integrations/{id}
        [HttpPut("{id}")]
        public async Task<ActionResult<ProviderDto>> Save(string id, [FromBody] SaveDto dto)
        {
            var p = IntegrationCatalog.Find(id);
            if (p == null) return NotFound(new { message = "Unknown integration" });
            if (dto?.Values == null) return BadRequest(new { message = "Nothing to save" });

            var changed = new List<string>();
            foreach (var f in p.Fields)
            {
                if (!dto.Values.TryGetValue(f.Key, out var raw)) continue;
                var value = (raw ?? "").Trim();
                if (f.Secret && value == Unchanged) continue;               // untouched secret

                var settingKey = IntegrationCatalog.SettingKey(p, f);
                var row = await _db.SystemSettings.FirstOrDefaultAsync(s => s.Key == settingKey);

                if (value.Length == 0)
                {
                    if (row != null) { _db.SystemSettings.Remove(row); changed.Add(f.Key); }
                    continue;
                }

                // Light validation so an obviously wrong paste is caught before it breaks a module.
                if (f.MustStartWith != null && !value.StartsWith(f.MustStartWith, StringComparison.Ordinal))
                    return BadRequest(new { message = $"{f.Label} should start with '{f.MustStartWith}'." });
                if (f.MinLength > 0 && value.Length < f.MinLength)
                    return BadRequest(new { message = $"{f.Label} looks too short." });
                if (f.Type == "bool" && !bool.TryParse(value, out _))
                    return BadRequest(new { message = $"{f.Label} must be true or false." });
                if (f.Type == "number" && !int.TryParse(value, out _))
                    return BadRequest(new { message = $"{f.Label} must be a number." });
                if (f.Type == "url" && !Uri.TryCreate(value, UriKind.Absolute, out _))
                    return BadRequest(new { message = $"{f.Label} must be a full URL (https://…)." });

                var stored = f.Secret ? SecretProtector.Protect(value) : value;
                if (row == null)
                {
                    row = new SystemSetting { Key = settingKey, Description = $"{p.Name} — {f.Label} (Admin settings → Integrations)" };
                    _db.SystemSettings.Add(row);
                }
                else if (!f.Secret && row.Value == stored) continue;
                row.Value = stored; row.UpdatedAt = DateTime.UtcNow; row.UpdatedBy = CurrentUserName;
                changed.Add(f.Key);
            }

            if (changed.Count > 0)
            {
                await _db.SaveChangesAsync();
                _source.Provider?.Reload();
                AfterSave(p);
                _logger.LogInformation("Integration {Provider} updated by {User}: {Fields}", p.Id, CurrentUserName, string.Join(", ", changed));
            }

            var rows = await LoadRowsAsync();
            return Ok(ToDto(p, rows));
        }

        private async Task<Dictionary<string, SystemSetting>> LoadRowsAsync()
        {
            var keys = IntegrationCatalog.AllSettingKeys().ToList();
            return await _db.SystemSettings.AsNoTracking()
                .Where(s => keys.Contains(s.Key))
                .ToDictionaryAsync(s => s.Key, s => s, StringComparer.OrdinalIgnoreCase);
        }

        // POST api/admin/integrations/{id}/test
        [HttpPost("{id}/test")]
        public async Task<ActionResult<object>> Test(string id, CancellationToken ct)
        {
            var p = IntegrationCatalog.Find(id);
            if (p == null) return NotFound(new { message = "Unknown integration" });
            if (!p.CanTest) return Ok(new { ok = false, message = "This integration has no connectivity test." });

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var (ok, message) = await RunTestAsync(p, ct);
                return Ok(new { ok, message, ms = sw.ElapsedMilliseconds });
            }
            catch (Exception ex)
            {
                return Ok(new { ok = false, message = ex.Message, ms = sw.ElapsedMilliseconds });
            }
        }

        // ── helpers ──
        private ProviderDto ToDto(IntegrationProvider p, Dictionary<string, SystemSetting> rows)
        {
            var fields = new List<FieldDto>();
            DateTime? updatedAt = null; string? updatedBy = null; var configured = false;
            foreach (var f in p.Fields)
            {
                var cfgKey = IntegrationCatalog.ConfigKey(p, f);
                var setKey = IntegrationCatalog.SettingKey(p, f);
                var effective = _config[cfgKey];
                var isSet = !string.IsNullOrWhiteSpace(effective);
                var fromDb = rows.TryGetValue(setKey, out var row);
                var source = fromDb ? "admin" : isSet ? "config" : "none";
                if (fromDb && row!.UpdatedAt > (updatedAt ?? DateTime.MinValue)) { updatedAt = row.UpdatedAt; updatedBy = row.UpdatedBy; }
                if (isSet && (f.Secret || f.Key is "ApiKey" or "AccessToken" or "Password" or "Username" or "BaseUrl" or "SmtpHost" or "PhoneNumberId")) configured = true;
                fields.Add(new FieldDto(f.Key, f.Label, f.Secret, f.Type, f.Hint, f.Placeholder, f.Options,
                    Value: f.Secret ? null : effective,
                    Masked: f.Secret ? Mask(effective) : null,
                    IsSet: isSet, Source: source));
            }
            return new ProviderDto(p.Id, p.Name, p.Icon, p.Description, p.DocsUrl, p.CanTest, configured, updatedAt, updatedBy, fields);
        }

        private static string Mask(string? v) =>
            string.IsNullOrEmpty(v) ? "" : v.Length <= 8 ? "••••" : $"{v[..4]}••••••••{v[^4..]}";

        /// <summary>Providers that cache a value in a static need a nudge after save.</summary>
        private void AfterSave(IntegrationProvider p)
        {
            if (p.Id == "google-maps")
            {
                GoogleMapsConfig.SetConfiguredKey(_config["GoogleMaps:ApiKey"]);
                GoogleMapsConfig.SetApiKey(_source.Provider?.IsFromDb("GoogleMaps:ApiKey") == true ? _config["GoogleMaps:ApiKey"] : null);
            }
        }

        private async Task<(bool ok, string message)> RunTestAsync(IntegrationProvider p, CancellationToken ct)
        {
            switch (p.Id)
            {
                case "claude":
                {
                    if (string.IsNullOrWhiteSpace(_config["Claude:ApiKey"])) return (false, "No API key saved.");
                    var claude = _services.GetRequiredService<IClaudeAIService>();
                    var ok = await claude.IsAvailableAsync();
                    return ok ? (true, $"Connected — model {_config["Claude:Model"]} answered.") : (false, "Anthropic rejected the request. Check the key (and that the account has credit).");
                }
                case "google-maps":
                {
                    if (string.IsNullOrWhiteSpace(GoogleMapsConfig.ApiKey)) return (false, "No API key saved.");
                    var geo = _services.GetRequiredService<GeocodingService>();
                    var r = await geo.GeocodeAddressAsync("1 Sandton Drive, Sandton, Johannesburg", "ZA", null);
                    return r.Success ? (true, $"Geocoded a test address: {r.FormattedAddress}") : (false, r.Error ?? "Geocoding failed.");
                }
                case "ruijie-switches":
                {
                    var sw = _services.GetRequiredService<Services.Network.RuijieSwitchClient>();
                    if (!sw.Configured) return (false, "Save the switch password first.");
                    var hosts = sw.ConfiguredHosts.Count > 0 ? sw.ConfiguredHosts.ToList()
                        : await _db.NetworkDevices.AsNoTracking().Where(d => d.DeviceType == "switch" || (d.HttpTitle != null && d.HttpTitle.Contains("Easy-Smart"))).Select(d => d.Ip).Distinct().ToListAsync(ct);
                    if (hosts.Count == 0) return (false, "No switches known yet — type their IPs on this card.");
                    var results = new List<string>(); var okCount = 0;
                    foreach (var h in hosts)
                    {
                        var r = await sw.GetAsync(h, "", ct);
                        if (r.Ok) okCount++;
                        results.Add(r.Ok ? $"{h} ✓" : $"{h}: {r.Error}");
                    }
                    return (okCount > 0, $"Signed in to {okCount} of {hosts.Count} switches. " + string.Join("; ", results));
                }
                case "grandstream":
                {
                    var ucm = _services.GetRequiredService<Services.Pbx.UcmClient>();
                    if (!ucm.Configured) return (false, "Save the API username and password first.");
                    var r = await ucm.ExtensionsAsync(ct);
                    return r.Ok ? (true, $"Connected — {r.Value!.Count} extensions, {r.Value.Count(e => e.Status != "Offline")} online.") : (false, r.Error ?? "Could not reach the UCM.");
                }
                case "synology-recordings":
                {
                    var nas = _services.GetRequiredService<Services.Pbx.SynologyClient>();
                    if (!nas.Configured) return (false, "Save the NAS username and password first.");
                    var t = await nas.TestAsync(ct);
                    return (t.Ok, t.Message);
                }
                case "cartrack":
                {
                    var ctService = _services.GetRequiredService<ICarTrackService>();
                    var fleet = await ctService.GetFleetStatusAsync();
                    return fleet.TotalVehicles > 0 ? (true, $"Connected — {fleet.TotalVehicles} vehicles visible.") : (false, "Connected but no vehicles returned — check the username/password.");
                }
                case "tfn":
                {
                    var tok = _services.GetRequiredService<TfnTokenService>();
                    var t = await tok.GetValidTokenAsync();
                    return string.IsNullOrEmpty(t) ? (false, "TFN did not issue a token — check username, password and customer number.") : (true, "Authenticated with TFN.");
                }
                case "whatsapp":
                {
                    var token = _config["WhatsApp:AccessToken"]; var phoneId = _config["WhatsApp:PhoneNumberId"];
                    if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(phoneId)) return (false, "Phone number ID and access token are both required.");
                    var ver = string.IsNullOrWhiteSpace(_config["WhatsApp:ApiVersion"]) ? "v21.0" : _config["WhatsApp:ApiVersion"]!.Trim();
                    var client = _http.CreateClient();
                    client.Timeout = TimeSpan.FromSeconds(15);
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"https://graph.facebook.com/{ver}/{phoneId}?fields=display_phone_number,verified_name,quality_rating");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var res = await client.SendAsync(req, ct);
                    var body = await res.Content.ReadAsStringAsync(ct);
                    if (!res.IsSuccessStatusCode)
                    {
                        try { var err = JsonDocument.Parse(body).RootElement.GetProperty("error").GetProperty("message").GetString(); return (false, $"Meta: {err}"); }
                        catch { return (false, $"Meta returned {(int)res.StatusCode}."); }
                    }
                    try
                    {
                        var root = JsonDocument.Parse(body).RootElement;
                        var num = root.TryGetProperty("display_phone_number", out var n) ? n.GetString() : "?";
                        var name = root.TryGetProperty("verified_name", out var vn) ? vn.GetString() : "";
                        var q = root.TryGetProperty("quality_rating", out var qr) ? qr.GetString() : "";
                        return (true, $"Connected — {name} {num} (quality {q}).");
                    }
                    catch { return (true, "Connected to the WhatsApp Cloud API."); }
                }
                case "sms":
                    return (!string.IsNullOrWhiteSpace(_config["Sms:ApiKey"]) || !string.IsNullOrWhiteSpace(_config["Sms:Username"]))
                        ? (true, "Credentials saved. The gateway is exercised when the next OTP / notification is sent.")
                        : (false, "No API key or username saved.");
                case "local-llm":
                case "searxng":
                {
                    var baseUrl = (_config[$"{p.ConfigSection}:BaseUrl"] ?? "").TrimEnd('/');
                    if (baseUrl.Length == 0) return (false, "No server URL saved.");
                    var url = p.Id == "local-llm" ? baseUrl + "/v1/models" : baseUrl + "/";
                    var client = _http.CreateClient(); client.Timeout = TimeSpan.FromSeconds(8);
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    if (p.Id == "local-llm" && !string.IsNullOrWhiteSpace(_config["LocalLlm:ApiKey"]))
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config["LocalLlm:ApiKey"]);
                    using var res = await client.SendAsync(req, ct);
                    return res.IsSuccessStatusCode ? (true, $"Reachable ({(int)res.StatusCode}).") : (false, $"Server answered {(int)res.StatusCode}.");
                }
                case "email":
                {
                    var host = _config["Email:SmtpHost"]; var port = _config.GetValue("Email:SmtpPort", 465);
                    if (string.IsNullOrWhiteSpace(host)) return (false, "No SMTP host saved.");
                    using var tcp = new TcpClient();
                    var connect = tcp.ConnectAsync(host, port, ct).AsTask();
                    if (await Task.WhenAny(connect, Task.Delay(6000, ct)) != connect) return (false, $"Timed out connecting to {host}:{port}.");
                    await connect;
                    return (true, $"Reached {host}:{port}. (Credentials are checked when the next email is sent.)");
                }
                default:
                    return (false, "No test available.");
            }
        }
    }
}
