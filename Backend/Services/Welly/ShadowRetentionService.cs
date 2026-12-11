using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;

namespace ProjectTracker.API.Services.Welly
{
    /// <summary>
    /// Shadow housekeeping. Every hour it groups new activity into candidate tasks (so they show up in Cortex › Shadow
    /// without anyone pressing "Sort new activity"); every 6 hours it deletes raw events older than 30 days — after
    /// grouping them first, so nothing is lost. The grouped tasks and any recorded task made from one are kept.
    /// </summary>
    public class ShadowRetentionService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<ShadowRetentionService> _log;
        private static readonly TimeSpan Every = TimeSpan.FromHours(1);
        private const int CleanEveryTicks = 6;
        private const int KeepDays = 30;

        public ShadowRetentionService(IServiceScopeFactory scopes, ILogger<ShadowRetentionService> log) { _scopes = scopes; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromMinutes(5), ct);
            var tick = 0;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var made = await scope.ServiceProvider.GetRequiredService<ShadowGrouper>().GroupAsync(ct: ct);
                    if (made > 0) _log.LogInformation("Shadow: grouped new activity into {Count} candidate tasks", made);

                    if (tick++ % CleanEveryTicks == 0)
                    {
                        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                        var cutoff = DateTime.UtcNow.AddDays(-KeepDays);
                        // anything still ungrouped this old is a finished run: group it before it goes
                        if (await db.ShadowEvents.AnyAsync(e => e.SegmentId == null && e.At < cutoff, ct))
                            await scope.ServiceProvider.GetRequiredService<ShadowGrouper>().GroupAsync(includeOpen: true, ct);
                        var gone = await db.ShadowEvents.Where(e => e.At < cutoff).ExecuteDeleteAsync(ct);
                        if (gone > 0) _log.LogInformation("Shadow retention: deleted {Count} raw events older than {Days} days", gone, KeepDays);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { _log.LogError(ex, "Shadow housekeeping tick failed"); }
                await Task.Delay(Every, ct);
            }
        }
    }
}
