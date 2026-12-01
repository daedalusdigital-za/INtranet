using System.Data.Common;
using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;

namespace ProjectTracker.API.Services.SystemHealth
{
    /// <summary>One line on the Health check page.</summary>
    public record HealthItem(string Group, string Name, string Status, string Detail, long? Ms = null, string? Target = null);

    /// <summary>
    /// Admin settings › Health check. Probes everything the intranet depends on, in parallel and with short
    /// timeouts: the database, each container on the compose network, the NAS stores, external services
    /// (CarTrack, TFN, Claude, the local model, mail servers, the client portal), one real query per module,
    /// and the API error rate from the audit log. Status: ok | warn | fail | info.
    /// Built per request (no DI registration needed); nothing here writes anything.
    /// </summary>
    public class SystemHealthChecks
    {
        private readonly ApplicationDbContext _db;
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _http;
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(6);

        public SystemHealthChecks(ApplicationDbContext db, IConfiguration config, IHttpClientFactory http)
        { _db = db; _config = config; _http = http; }

        public async Task<List<HealthItem>> RunAsync()
        {
            // Network probes run in parallel; database work runs one after another on the context's connection.
            var net = new List<Task<HealthItem>>
            {
                Http("Containers", "Frontend (nginx)", "http://frontend:80/"),
                Http("Containers", "Web search (SearXNG)", (_config["SearXNG:BaseUrl"] ?? "http://searxng:8080").TrimEnd('/') + "/"),
                Tcp("Containers", "Logistics connector (MCP)", "mcp-logistics", 8080),
                Tcp("Storage", "NAS (SMB)", _config["NasSettings:Host"] ?? "192.168.10.76", 445),
                Http("External", "CarTrack fleet API", _config["CarTrack:BaseUrl"] ?? "https://fleetapi-za.cartrack.com/rest/"),
                Http("External", "TFN fuel API", _config["TFN:BaseUrl"] ?? "https://api.tfn.co.za"),
                string.IsNullOrWhiteSpace(_config["Claude:ApiKey"]) && _config.GetValue("Claude:Enabled", true)
                    ? Task.FromResult(new HealthItem("External", "Claude AI (Anthropic)", "fail", "No API key configured (Claude:ApiKey is empty) — every Claude call is refused (401): Welly chat answers, Shadow Analyse", null, "https://api.anthropic.com/"))
                    : Http("External", "Claude AI (Anthropic)", "https://api.anthropic.com/", enabled: _config.GetValue("Claude:Enabled", true)),
                Http("External", "Local AI model", (_config["LocalLlm:BaseUrl"] ?? "http://host.docker.internal:8090").TrimEnd('/') + "/v1/models", enabled: _config.GetValue("LocalLlm:Enabled", false)),
                Tcp("External", "Mail server (SMTP)", _config["Email:SmtpHost"] ?? "mail.promedtechnologies.co.za", _config.GetValue("Email:SmtpPort", 465)),
                Tcp("External", "Mail server (IMAP)", _config["IntranetEmail:ImapHost"] ?? _config["Email:SmtpHost"] ?? "mail.promedtechnologies.co.za", _config.GetValue("IntranetEmail:ImapPort", 993)),
                Http("External", "Client portal (public)", _config["Portal:PublicUrl"] ?? "https://portal.rocketfreight.co.za", enabled: !string.IsNullOrWhiteSpace(_config["Portal:PublicUrl"])),
                Task.FromResult(Folder("Storage", "Documents store (NAS)", _config["DocumentsPath"] ?? "/app/documents")),
                Task.FromResult(Folder("Storage", "Archives (NAS, read-only)", _config["Archives:Path"] ?? "/app/archives")),
                Task.FromResult(Folder("Storage", "Uploads", "/app/uploads")),
            };

            var items = new List<HealthItem>();
            items.AddRange(await DatabaseAsync());
            items.AddRange(await ModulesAsync());
            items.AddRange(await ApiErrorsAsync());
            items.Add(new HealthItem("Containers", "Backend API", "ok", "Answering (this page came from it)"));
            items.Add(new HealthItem("Containers", "Cloudflare tunnel", "info", "Has no network port to test from here — check `docker ps` for projecttracker-mcp-tunnel"));
            items.Add(new HealthItem("External", "Azure attendance sync", _config.GetValue("AzureSync:Enabled", false) ? "ok" : "info",
                _config.GetValue("AzureSync:Enabled", false) ? "Enabled" : "Turned off (AzureSync:Enabled=false) — clock-ins arrive from the device push instead"));
            items.AddRange(await Task.WhenAll(net));
            return items;
        }

        // ── Database ────────────────────────────────────────────────────────────────
        private async Task<List<HealthItem>> DatabaseAsync()
        {
            var list = new List<HealthItem>();
            var sw = Stopwatch.StartNew();
            try
            {
                var ver = await Scalar("SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(64))");
                sw.Stop();
                list.Add(new HealthItem("Containers", "Database (SQL Server)", sw.ElapsedMilliseconds > 1000 ? "warn" : "ok",
                    $"Connected · SQL Server {ver}", sw.ElapsedMilliseconds));
                var mb = await Scalar("SELECT CAST(SUM(CAST(size AS bigint)) * 8 / 1024 AS int) FROM sys.database_files");
                list.Add(new HealthItem("Containers", "Database size", "info", $"{mb} MB"));
            }
            catch (Exception ex) { list.Add(new HealthItem("Containers", "Database (SQL Server)", "fail", Short(ex), sw.ElapsedMilliseconds)); }
            return list;
        }

        // ── One real query per module: proves its tables answer and how fast ─────────
        private async Task<List<HealthItem>> ModulesAsync()
        {
            var checks = new (string Module, string Sql, string What)[]
            {
                ("Logistics", "SELECT COUNT(*) FROM Loads WHERE Status IN ('Assigned','In Transit')", "active loads"),
                ("Sales", "SELECT COUNT(*) FROM ImportedInvoices", "imported invoices"),
                ("Stock", "SELECT COUNT(*) FROM WarehouseInventory", "stock lines"),
                ("Finance · payment packs", "SELECT COUNT(*) FROM PaymentBatches WHERE Status NOT IN ('Closed')", "open packs"),
                ("Finance · debtors", "SELECT COUNT(*) FROM ArAgingSnapshots", "aging uploads"),
                ("People", "SELECT COUNT(*) FROM HrEmployees WHERE Status <> 'Terminated'", "active employees"),
                ("Tenders", "SELECT COUNT(*) FROM Tenders", "tenders"),
                ("Support", "SELECT COUNT(*) FROM SupportTickets", "tickets"),
                ("Flows", "SELECT COUNT(*) FROM FlowDefinitions", "flow definitions"),
                ("Documents (Paperless)", "SELECT COUNT(*) FROM PaperlessDocuments", "documents"),
                ("Messages", "SELECT COUNT(*) FROM Messages", "messages"),
                ("Asset register", "SELECT COUNT(*) FROM AssetRegisterItems", "assets"),
            };
            var list = new List<HealthItem>();
            foreach (var c in checks)
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    var n = await Scalar(c.Sql);
                    sw.Stop();
                    list.Add(new HealthItem("Modules", c.Module, sw.ElapsedMilliseconds > 2000 ? "warn" : "ok", $"{n:N0} {c.What}", sw.ElapsedMilliseconds));
                }
                catch (Exception ex) { list.Add(new HealthItem("Modules", c.Module, "fail", Short(ex), sw.ElapsedMilliseconds)); }
            }
            return list;
        }

        // ── API errors recorded by the audit log in the last 24 hours ────────────────
        private async Task<List<HealthItem>> ApiErrorsAsync()
        {
            try
            {
                var since = DateTime.UtcNow.AddHours(-24);
                var errors = await _db.AuditLogs.AsNoTracking()
                    .Where(a => a.CreatedAt >= since && (!a.IsSuccess || a.Severity == "error" || a.Severity == "critical"))
                    .GroupBy(a => a.Category)
                    .Select(g => new { g.Key, N = g.Count() })
                    .OrderByDescending(x => x.N).Take(5).ToListAsync();
                var total = errors.Sum(e => e.N);
                var detail = total == 0 ? "No failed actions recorded in the last 24 hours"
                    : $"{total} failed action(s) in 24h · " + string.Join(", ", errors.Select(e => $"{(string.IsNullOrEmpty(e.Key) ? "other" : e.Key)} {e.N}"));
                return new() { new HealthItem("Modules", "API errors (audit log, 24h)", total == 0 ? "ok" : total > 50 ? "fail" : "warn", detail) };
            }
            catch (Exception ex) { return new() { new HealthItem("Modules", "API errors (audit log, 24h)", "warn", Short(ex)) }; }
        }

        // ── Probes ───────────────────────────────────────────────────────────────────
        /// <summary>Reachable = any HTTP answer below 500 (an auth error still proves the service is up).</summary>
        private async Task<HealthItem> Http(string group, string name, string url, bool enabled = true)
        {
            if (!enabled) return new HealthItem(group, name, "info", "Turned off in settings", null, url);
            var sw = Stopwatch.StartNew();
            try
            {
                using var res = await Ipv4Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                sw.Stop();
                var code = (int)res.StatusCode;
                var status = code >= 500 ? "fail" : sw.ElapsedMilliseconds > 3000 ? "warn" : "ok";
                return new HealthItem(group, name, status, code >= 500 ? $"Error {code}" : $"Reachable (HTTP {code})", sw.ElapsedMilliseconds, url);
            }
            catch (Exception ex) { return new HealthItem(group, name, "fail", Short(ex), sw.ElapsedMilliseconds, url); }
        }

        /// <summary>
        /// The compose network has no IPv6 route, but some hosts (api.tfn.co.za, host.docker.internal) also
        /// publish IPv6 addresses; .NET tried those first and timed out, reporting a working service as down.
        /// This client connects over IPv4 first, like curl does.
        /// </summary>
        private static readonly HttpClient Ipv4Client = new(new SocketsHttpHandler
        {
            ConnectTimeout = Timeout,
            ConnectCallback = async (ctx, ct) =>
            {
                var addrs = await System.Net.Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct);
                Exception? last = null;
                foreach (var a in addrs.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
                {
                    var s = new Socket(a.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try { await s.ConnectAsync(new System.Net.IPEndPoint(a, ctx.DnsEndPoint.Port), ct); return new NetworkStream(s, ownsSocket: true); }
                    catch (Exception ex) { last = ex; s.Dispose(); }
                }
                throw last ?? new SocketException((int)SocketError.HostNotFound);
            }
        }) { Timeout = Timeout };

        private static async Task<HealthItem> Tcp(string group, string name, string host, int port)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var client = new TcpClient();
                using var cts = new CancellationTokenSource(Timeout);
                await client.ConnectAsync(host, port, cts.Token);
                sw.Stop();
                return new HealthItem(group, name, "ok", $"Port {port} open", sw.ElapsedMilliseconds, $"{host}:{port}");
            }
            catch (Exception ex) { return new HealthItem(group, name, "fail", Short(ex), sw.ElapsedMilliseconds, $"{host}:{port}"); }
        }

        private static HealthItem Folder(string group, string name, string path)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                // Directory checks on a dead SMB mount can hang: give them the same short budget.
                var t = Task.Run(() => Directory.Exists(path) ? Directory.EnumerateFileSystemEntries(path).Take(1).Count() : -1);
                if (!t.Wait(Timeout)) return new HealthItem(group, name, "fail", "Not answering (timed out)", sw.ElapsedMilliseconds, path);
                return t.Result < 0
                    ? new HealthItem(group, name, "fail", "Folder not found", sw.ElapsedMilliseconds, path)
                    : new HealthItem(group, name, "ok", "Mounted and readable", sw.ElapsedMilliseconds, path);
            }
            catch (Exception ex) { return new HealthItem(group, name, "fail", Short(ex), sw.ElapsedMilliseconds, path); }
        }

        private async Task<object?> Scalar(string sql)
        {
            var conn = _db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
            await using DbCommand cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = 15;
            return await cmd.ExecuteScalarAsync();
        }

        private static string Short(Exception ex)
        {
            var m = (ex.InnerException ?? ex).Message;
            return m.Length > 160 ? m[..160] + "…" : m;
        }
    }
}
