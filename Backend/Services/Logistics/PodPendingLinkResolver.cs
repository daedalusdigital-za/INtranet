using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Logistics;

namespace ProjectTracker.API.Services.Logistics
{
    /// <summary>
    /// Invoice numbers typed on a POD that were not in the imported sales data are kept as "pending" links
    /// (PodDocumentInvoiceLink with no InvoiceId). This matches them once the invoice has been imported:
    /// the link gets the invoice, the invoice is marked Delivered, and the POD picks up its tripsheet if it had none.
    /// </summary>
    public static class PodPendingLinkResolver
    {
        public sealed record Result(int Pending, int Resolved, int Pods);

        /// <summary>Same tolerant reading as the POD upload: spaces/dashes dropped, "IN" + 6 digits.</summary>
        public static string? Key(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var s = raw.Trim().ToUpperInvariant().Replace(" ", "").Replace("-", "");
            if (s.Length == 6 && s.All(char.IsDigit)) s = "IN" + s;
            return s.Length >= 3 ? s : null;
        }

        public static async Task<Result> ResolveAsync(ApplicationDbContext db, Flows.IPodHandoff? handoff, ILogger log, CancellationToken ct = default)
        {
            var pending = await db.PodDocumentInvoiceLinks
                .Where(l => l.InvoiceId == null && l.InvoiceNumber != null && l.InvoiceNumber != "")
                .ToListAsync(ct);
            if (pending.Count == 0) return new Result(0, 0, 0);

            var keys = pending.Select(l => Key(l.InvoiceNumber)).Where(k => k != null).Select(k => k!).Distinct().ToList();
            // An invoice is imported as one row per line: every row of the number gets linked, like the upload does.
            var invoices = new List<ImportedInvoice>();
            foreach (var chunk in keys.Chunk(500))
                invoices.AddRange(await db.ImportedInvoices.Where(i => chunk.Contains(i.TransactionNumber)).ToListAsync(ct));
            if (invoices.Count == 0) return new Result(pending.Count, 0, 0);

            var byNumber = invoices.GroupBy(i => i.TransactionNumber.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.ToList());
            var podIds = pending.Select(l => l.PodDocumentId).Distinct().ToList();
            var pods = await db.PodDocuments.Where(p => podIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            var existing = (await db.PodDocumentInvoiceLinks
                    .Where(l => podIds.Contains(l.PodDocumentId) && l.InvoiceId != null)
                    .Select(l => new { l.PodDocumentId, l.InvoiceId })
                    .ToListAsync(ct))
                .Select(x => (x.PodDocumentId, x.InvoiceId!.Value)).ToHashSet();

            var resolved = 0;
            var touched = new Dictionary<int, List<string>>();
            var now = DateTime.UtcNow;
            foreach (var link in pending)
            {
                var key = Key(link.InvoiceNumber);
                if (key == null || !byNumber.TryGetValue(key, out var rows) || !pods.TryGetValue(link.PodDocumentId, out var pod)) continue;

                var fresh = rows.Where(r => !existing.Contains((pod.Id, r.Id))).ToList();
                if (fresh.Count == 0)
                {
                    // Already linked to this invoice some other way: the pending placeholder is no longer needed.
                    db.PodDocumentInvoiceLinks.Remove(link);
                }
                else
                {
                    link.InvoiceId = fresh[0].Id; link.InvoiceNumber = fresh[0].TransactionNumber; link.LinkedAt = now;
                    existing.Add((pod.Id, fresh[0].Id));
                    foreach (var extra in fresh.Skip(1))
                    {
                        db.PodDocumentInvoiceLinks.Add(new PodDocumentInvoiceLink { PodDocumentId = pod.Id, InvoiceId = extra.Id, InvoiceNumber = extra.TransactionNumber, LinkedAt = now });
                        existing.Add((pod.Id, extra.Id));
                    }
                }

                foreach (var inv in rows)
                {
                    inv.Status = "Delivered";
                    inv.LastDeliveryDate = pod.DeliveryDate;
                }
                pod.InvoiceId ??= rows[0].Id;
                if (pod.LoadId == null)
                {
                    var loadId = rows.Select(r => r.LoadId).FirstOrDefault(x => x.HasValue);
                    if (loadId.HasValue) pod.LoadId = loadId;
                }
                if (!touched.TryGetValue(pod.Id, out var nums)) touched[pod.Id] = nums = new List<string>();
                nums.Add(rows[0].TransactionNumber);
                resolved++;
            }

            if (resolved == 0) return new Result(pending.Count, 0, 0);
            await db.SaveChangesAsync(ct);

            foreach (var (podId, nums) in touched)
            {
                var pod = pods[podId];
                var customer = byNumber[nums[0].ToUpperInvariant()][0].CustomerName;
                try { handoff?.PodReceived("scan", nums, customer, null, pod.PodNumber, null); } catch (Exception e) { log.LogWarning(e, "POD hand-off failed for {Pod}", pod.PodNumber); }
            }
            log.LogInformation("Matched {Resolved} pending POD invoice number(s) across {Pods} POD(s)", resolved, touched.Count);
            return new Result(pending.Count, resolved, touched.Count);
        }
    }

    /// <summary>Runs <see cref="PodPendingLinkResolver"/> every 15 minutes, so pending numbers match whichever way invoices are imported.</summary>
    public class PodPendingLinkBackgroundService : BackgroundService
    {
        private readonly IServiceProvider _sp;
        private readonly ILogger<PodPendingLinkBackgroundService> _log;
        public PodPendingLinkBackgroundService(IServiceProvider sp, ILogger<PodPendingLinkBackgroundService> log) { _sp = sp; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (OperationCanceledException) { return; }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _sp.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var handoff = scope.ServiceProvider.GetService<Flows.IPodHandoff>();
                    await PodPendingLinkResolver.ResolveAsync(db, handoff, _log, stoppingToken);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception e) { _log.LogError(e, "Matching pending POD invoice numbers failed"); }
                try { await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken); } catch (OperationCanceledException) { return; }
            }
        }
    }
}
