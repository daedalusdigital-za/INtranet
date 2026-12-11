using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.CallCentre;

namespace ProjectTracker.API.Services.CallCentre
{
    /// <summary>Who is looking at the Call Centre: their user id, whether they supervise, and their company scope.</summary>
    public record CallCentreViewer(int UserId, bool IsSupervisor, bool IsAdmin, CompanyScope Scope, CallCentreAgent? Agent);

    public static class ClientAccess
    {
        /// <summary>Admins see all; supervisors see clients of companies in their scope; agents see only their own.</summary>
        public static bool CanSee(CallCentreViewer v, int ownerUserId, string? company)
        {
            if (v.IsAdmin) return true;
            if (v.IsSupervisor) return v.Scope.Allows(company);
            return ownerUserId == v.UserId;
        }

        /// <summary>Approving a claimed ERP code: never your own request or your own client (admins excepted).</summary>
        public static bool CanApprove(int viewerId, bool isAdmin, int requestedBy, int ownerUserId) =>
            isAdmin || (requestedBy != viewerId && ownerUserId != viewerId);
    }

    public record CallCentreSettingsDto(int SlowWindowDays, int SlowCoverMonths, string? LateAfter);

    /// <summary>Resolves the viewer and the agents they may see; small shared lookups for the Call Centre controllers.</summary>
    public class CallCentreAccess
    {
        private readonly ApplicationDbContext _db;
        private readonly IMemoryCache _cache;

        public CallCentreAccess(ApplicationDbContext db, IMemoryCache cache) { _db = db; _cache = cache; }

        public static readonly string[] Companies = { "PMT", "ACM", "PHT", "SBT", "LIA" };

        public async Task<CallCentreViewer> ForAsync(ClaimsPrincipal user)
        {
            var id = user.GetUserId() ?? 0;
            var role = user.FindFirstValue(ClaimTypes.Role) ?? "";
            var isAdmin = role.Equals(AppRoles.Admin, StringComparison.OrdinalIgnoreCase) || role.Equals(AppRoles.SuperAdmin, StringComparison.OrdinalIgnoreCase);
            var agent = await _db.CallCentreAgents.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == id && a.IsActive);
            var isSup = isAdmin || role.Equals(AppRoles.Manager, StringComparison.OrdinalIgnoreCase)
                        || role.Equals(AppRoles.Director, StringComparison.OrdinalIgnoreCase) || (agent?.IsSupervisor ?? false);
            var scope = await CompanyAccess.ForUserAsync(_db, user, _cache);
            return new CallCentreViewer(id, isSup, isAdmin, scope, agent);
        }

        public static List<string> SplitList(string? csv) =>
            (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        /// <summary>
        /// Agent user ids the viewer may see. Plain agents: themselves only (a filter for someone else is ignored).
        /// Supervisors: every active agent with at least one company in scope (or no companies set), optionally one of them.
        /// </summary>
        public async Task<List<int>> VisibleAgentIdsAsync(CallCentreViewer v, int? agentFilter)
        {
            if (!v.IsSupervisor) return new List<int> { v.UserId };
            var agents = await _db.CallCentreAgents.AsNoTracking().Where(a => a.IsActive).Select(a => new { a.UserId, a.Companies }).ToListAsync();
            var ids = agents.Where(a => v.IsAdmin || SplitList(a.Companies).Count == 0 || SplitList(a.Companies).Any(c => v.Scope.Allows(c)))
                            .Select(a => a.UserId).ToList();
            if (agentFilter is int f) return ids.Contains(f) ? new List<int> { f } : new List<int>();
            return ids;
        }

        public async Task<Dictionary<int, string>> UserNamesAsync(IEnumerable<int> userIds)
        {
            var ids = userIds.Distinct().ToList();
            return await _db.Users.AsNoTracking().Where(u => ids.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => (u.Name + " " + u.Surname).Trim());
        }

        /// <summary>Phone extensions per user (active extensions only).</summary>
        public async Task<Dictionary<int, List<string>>> ExtensionsByUserAsync(IEnumerable<int> userIds)
        {
            var ids = userIds.Distinct().ToList();
            var rows = await _db.Extensions.AsNoTracking().Where(e => e.IsActive && e.UserId != null && ids.Contains(e.UserId.Value))
                .Select(e => new { UserId = e.UserId!.Value, e.ExtensionNumber }).ToListAsync();
            return rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Select(r => r.ExtensionNumber).Distinct().ToList());
        }

        public async Task<CallCentreSettingsDto> SettingsAsync()
        {
            var all = await _db.CallCentreSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value);
            int Get(string k, int d) => all.TryGetValue(k, out var v) && int.TryParse(v, out var n) && n > 0 ? n : d;
            return new CallCentreSettingsDto(Get("slowWindowDays", 90), Get("slowCoverMonths", 6),
                CallCentrePeopleService.ParseLateAfter(all.GetValueOrDefault("lateAfter")).ToString("HH:mm"));
        }

        public async Task<string?> GetSettingAsync(string key) =>
            (await _db.CallCentreSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key))?.Value;

        public async Task SetSettingAsync(string key, string? value)
        {
            var row = await _db.CallCentreSettings.FirstOrDefaultAsync(s => s.Key == key);
            if (row == null) _db.CallCentreSettings.Add(new CallCentreSetting { Key = key, Value = value });
            else row.Value = value;
            await _db.SaveChangesAsync();
        }

        /// <summary>South Africa time (the UCM and the business run on SAST, UTC+2).</summary>
        public static DateTime NowSast => DateTime.UtcNow.AddHours(2);
    }
}
