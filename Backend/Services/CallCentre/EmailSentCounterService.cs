using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.CallCentre;

namespace ProjectTracker.API.Services.CallCentre
{
    public record MailRow(uint Uid, DateTime Date, string Subject, string? FromName, string? FromEmail, List<string> To, bool IsRead, bool HasAttachments);

    /// <summary>
    /// Email for the Call Centre. Every hour it counts each active agent's sent emails (their IMAP "Sent" folder, today and
    /// yesterday) into EmailSentDailies. It also reads an agent's recent sent/inbox mail on demand. Mail credentials are the
    /// existing EmailAccounts, matched to the user by email address. Accounts that can't log in are skipped (logged once).
    /// Respects the global EmailEnabled switch and ImapSettings.
    /// </summary>
    public class EmailSentCounterService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _config;
        private readonly ILogger<EmailSentCounterService> _log;
        private readonly HashSet<string> _failedOnce = new(StringComparer.OrdinalIgnoreCase);

        public EmailSentCounterService(IServiceScopeFactory scopes, IConfiguration config, ILogger<EmailSentCounterService> log)
        { _scopes = scopes; _config = config; _log = log; }

        private bool Enabled => _config.GetValue<bool>("EmailEnabled", true);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(TimeSpan.FromMinutes(3), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await CountAllAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Call Centre sent-email count failed"); }
                await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
            }
        }

        public async Task CountAllAsync(CancellationToken ct)
        {
            if (!Enabled) return;
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var agents = await db.CallCentreAgents.AsNoTracking().Where(a => a.IsActive)
                .Join(db.Users, a => a.UserId, u => u.UserId, (a, u) => new { u.UserId, u.Email }).ToListAsync(ct);
            var today = CallCentreAccess.NowSast.Date;
            foreach (var a in agents)
            {
                var acct = await db.EmailAccounts.AsNoTracking().FirstOrDefaultAsync(e => e.IsActive && e.Email.ToLower() == a.Email.ToLower(), ct);
                if (acct == null) continue;
                Dictionary<DateTime, int> perDay;
                try { perDay = await CountSentAsync(acct.Email, acct.Password, today.AddDays(-1), ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (_failedOnce.Add(acct.Email)) _log.LogInformation("Call Centre: can't read Sent for {Email}: {Message}", acct.Email, ex.Message);
                    continue;
                }
                foreach (var day in new[] { today.AddDays(-1), today })
                {
                    var n = perDay.GetValueOrDefault(day);
                    var row = await db.EmailSentDailies.FirstOrDefaultAsync(r => r.UserId == a.UserId && r.Day == day, ct);
                    if (row == null) db.EmailSentDailies.Add(new EmailSentDaily { UserId = a.UserId, Day = day, Sent = n, CountedAt = CallCentreAccess.NowSast });
                    else { row.Sent = n; row.CountedAt = CallCentreAccess.NowSast; }
                }
                await db.SaveChangesAsync(ct);
            }
        }

        private async Task<ImapClient> ConnectAsync(string email, string password, CancellationToken ct)
        {
            var client = new ImapClient
            {
                Timeout = int.Parse(_config["ImapSettings:TimeoutSeconds"] ?? "15") * 1000,
                ServerCertificateValidationCallback = (s, c, h, e) => true,
            };
            await client.ConnectAsync(_config["ImapSettings:Host"] ?? "mail.promedtechnologies.co.za",
                                      int.Parse(_config["ImapSettings:Port"] ?? "993"), bool.Parse(_config["ImapSettings:UseSsl"] ?? "true"), ct);
            await client.AuthenticateAsync(email, password, ct);
            return client;
        }

        private static async Task<IMailFolder?> SentFolderAsync(ImapClient client, CancellationToken ct)
        {
            if ((client.Capabilities & (ImapCapabilities.SpecialUse | ImapCapabilities.XList)) != 0)
            {
                try { var f = client.GetFolder(SpecialFolder.Sent); if (f != null) return f; } catch { /* fall through */ }
            }
            var personal = client.GetFolder(client.PersonalNamespaces[0]);
            foreach (var f in await personal.GetSubfoldersAsync(true, ct))
                if (f.Name.Equals("Sent", StringComparison.OrdinalIgnoreCase) || f.Name.Equals("Sent Items", StringComparison.OrdinalIgnoreCase)
                    || f.Name.Equals("Sent Messages", StringComparison.OrdinalIgnoreCase)) return f;
            return null;
        }

        /// <summary>Sent emails per day (SAST date) since <paramref name="since"/>.</summary>
        public async Task<Dictionary<DateTime, int>> CountSentAsync(string email, string password, DateTime since, CancellationToken ct)
        {
            using var client = await ConnectAsync(email, password, ct);
            var sent = await SentFolderAsync(client, ct);
            if (sent == null) { await client.DisconnectAsync(true, ct); return new(); }
            await sent.OpenAsync(FolderAccess.ReadOnly, ct);
            var uids = await sent.SearchAsync(SearchQuery.DeliveredAfter(since.AddDays(-1)), ct);
            var result = new Dictionary<DateTime, int>();
            if (uids.Count > 0)
                foreach (var s in await sent.FetchAsync(uids, MessageSummaryItems.InternalDate | MessageSummaryItems.Envelope, ct))
                {
                    var d = (s.InternalDate ?? s.Date).ToUniversalTime().AddHours(2).Date;
                    if (d >= since.Date) result[d] = result.GetValueOrDefault(d) + 1;
                }
            await client.DisconnectAsync(true, ct);
            return result;
        }

        /// <summary>Newest messages in the Sent folder or the Inbox.</summary>
        public async Task<List<MailRow>> RecentAsync(string email, string password, bool sentFolder, int take, CancellationToken ct)
        {
            if (!Enabled) return new();
            using var client = await ConnectAsync(email, password, ct);
            var folder = sentFolder ? await SentFolderAsync(client, ct) : client.Inbox;
            if (folder == null) { await client.DisconnectAsync(true, ct); return new(); }
            await folder.OpenAsync(FolderAccess.ReadOnly, ct);
            var uids = (await folder.SearchAsync(SearchQuery.All, ct)).OrderByDescending(u => u.Id).Take(Math.Clamp(take, 1, 100)).ToList();
            var rows = new List<MailRow>();
            if (uids.Count > 0)
                foreach (var s in await folder.FetchAsync(uids, MessageSummaryItems.Envelope | MessageSummaryItems.Flags | MessageSummaryItems.BodyStructure, ct))
                {
                    var from = s.Envelope?.From?.Mailboxes?.FirstOrDefault();
                    rows.Add(new MailRow(s.UniqueId.Id, s.Date.ToUniversalTime().AddHours(2).DateTime, s.Envelope?.Subject ?? "(No subject)",
                        from?.Name, from?.Address, s.Envelope?.To?.Mailboxes?.Select(m => m.Address).ToList() ?? new(),
                        s.Flags?.HasFlag(MessageFlags.Seen) == true, s.Attachments?.Any() == true));
                }
            await client.DisconnectAsync(true, ct);
            return rows.OrderByDescending(r => r.Date).ToList();
        }
    }
}
