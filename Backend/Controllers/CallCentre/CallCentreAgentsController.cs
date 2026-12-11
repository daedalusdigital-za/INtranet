using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.CallCentre;
using ProjectTracker.API.Services.CallCentre;

namespace ProjectTracker.API.Controllers.CallCentre
{
    /// <summary>Call Centre: who I am, the agents (companies, provinces, targets, supervisors) and module settings.</summary>
    [ApiController]
    [Route("api/call-centre")]
    [Authorize]
    [RequireModule("call_centre")]
    public class CallCentreAgentsController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly CallCentreAccess _access;

        public CallCentreAgentsController(ApplicationDbContext db, CallCentreAccess access) { _db = db; _access = access; }

        [HttpGet("me")]
        public async Task<ActionResult> Me()
        {
            var v = await _access.ForAsync(User);
            var names = await _access.UserNamesAsync(new[] { v.UserId });
            var ext = await _access.ExtensionsByUserAsync(new[] { v.UserId });
            return Ok(new
            {
                userId = v.UserId,
                name = names.GetValueOrDefault(v.UserId, ""),
                isAgent = v.Agent != null,
                isSupervisor = v.IsSupervisor,
                isAdmin = v.IsAdmin,
                companies = v.Agent == null ? CallCentreAccess.Companies.Where(c => v.Scope.Allows(c)).ToList() : CallCentreAccess.SplitList(v.Agent.Companies),
                provinces = CallCentreAccess.SplitList(v.Agent?.Provinces),
                target = v.Agent?.MonthlyTarget ?? 0,
                extensions = ext.GetValueOrDefault(v.UserId, new List<string>()),
            });
        }

        [HttpGet("agents")]
        public async Task<ActionResult> Agents()
        {
            var v = await _access.ForAsync(User);
            var ids = await _access.VisibleAgentIdsAsync(v, null);
            var agents = await _db.CallCentreAgents.AsNoTracking().Where(a => ids.Contains(a.UserId)).ToListAsync();
            var users = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.UserId))
                .Select(u => new { u.UserId, Name = (u.Name + " " + u.Surname).Trim(), u.Email, u.LinkedEmpId }).ToDictionaryAsync(u => u.UserId);
            var ext = await _access.ExtensionsByUserAsync(ids);
            return Ok(agents.Select(a => new
            {
                a.UserId,
                name = users.TryGetValue(a.UserId, out var u) ? u.Name : $"User {a.UserId}",
                email = u?.Email,
                clockLinked = !string.IsNullOrWhiteSpace(u?.LinkedEmpId),
                companies = CallCentreAccess.SplitList(a.Companies),
                provinces = CallCentreAccess.SplitList(a.Provinces),
                target = a.MonthlyTarget,
                a.IsSupervisor, a.IsActive, a.ErpRepCode,
                extensions = ext.GetValueOrDefault(a.UserId, new List<string>()),
            }).OrderBy(a => a.name));
        }

        /// <summary>Active users who could be added as agents (supervisors/admins only).</summary>
        [HttpGet("agents/candidates")]
        public async Task<ActionResult> Candidates()
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            var existing = await _db.CallCentreAgents.AsNoTracking().Where(a => a.IsActive).Select(a => a.UserId).ToListAsync();
            var users = await _db.Users.AsNoTracking().Where(u => u.IsActive && !existing.Contains(u.UserId))
                .OrderBy(u => u.Name).Select(u => new { u.UserId, name = (u.Name + " " + u.Surname).Trim(), u.Email, department = u.Department != null ? u.Department.Name : null })
                .ToListAsync();
            return Ok(users);
        }

        public class AgentIn
        {
            public List<string>? Companies { get; set; }
            public List<string>? Provinces { get; set; }
            public decimal Target { get; set; }
            public bool IsSupervisor { get; set; }
            public string? ErpRepCode { get; set; }
        }

        [HttpPut("agents/{userId:int}")]
        public async Task<ActionResult> Save(int userId, [FromBody] AgentIn body)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            if (body.IsSupervisor && !v.IsAdmin) return BadRequest(new { message = "Only an admin can make someone a supervisor." });
            if (!await _db.Users.AnyAsync(u => u.UserId == userId)) return NotFound();
            var companies = (body.Companies ?? new()).Select(c => c.Trim().ToUpperInvariant()).Where(c => CallCentreAccess.Companies.Contains(c)).Distinct().ToList();
            if (!v.IsAdmin && companies.Any(c => !v.Scope.Allows(c))) return BadRequest(new { message = "You can only assign companies you have access to." });

            var a = await _db.CallCentreAgents.FirstOrDefaultAsync(x => x.UserId == userId);
            if (a == null) { a = new CallCentreAgent { UserId = userId }; _db.CallCentreAgents.Add(a); }
            else if (!v.IsAdmin && a.IsSupervisor != body.IsSupervisor) return BadRequest(new { message = "Only an admin can change supervisors." });
            a.Companies = string.Join(",", companies);
            a.Provinces = string.Join(",", (body.Provinces ?? new()).Select(p => p.Trim()).Where(p => p.Length > 0).Distinct());
            a.MonthlyTarget = Math.Max(0, body.Target);
            if (v.IsAdmin) a.IsSupervisor = body.IsSupervisor;
            a.ErpRepCode = string.IsNullOrWhiteSpace(body.ErpRepCode) ? null : body.ErpRepCode.Trim();
            a.IsActive = true;
            a.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }

        /// <summary>Stops someone being an agent. Their clients stay (reassign them from the Clients tab).</summary>
        [HttpDelete("agents/{userId:int}")]
        public async Task<ActionResult> Remove(int userId)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsAdmin) return Forbid();
            var a = await _db.CallCentreAgents.FirstOrDefaultAsync(x => x.UserId == userId);
            if (a == null) return NotFound();
            a.IsActive = false; a.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }

        [HttpGet("settings")]
        public async Task<ActionResult> GetSettings() => Ok(await _access.SettingsAsync());

        [HttpPut("settings")]
        public async Task<ActionResult> PutSettings([FromBody] CallCentreSettingsDto body)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsAdmin) return Forbid();
            if (body.SlowWindowDays is < 7 or > 730 || body.SlowCoverMonths is < 1 or > 120)
                return BadRequest(new { message = "Window must be 7–730 days and cover 1–120 months." });
            await _access.SetSettingAsync("slowWindowDays", body.SlowWindowDays.ToString());
            await _access.SetSettingAsync("slowCoverMonths", body.SlowCoverMonths.ToString());
            if (!string.IsNullOrWhiteSpace(body.LateAfter))
            {
                if (!TimeOnly.TryParse(body.LateAfter, out var late)) return BadRequest(new { message = "Late-after time must look like 08:00." });
                await _access.SetSettingAsync("lateAfter", late.ToString("HH:mm"));
            }
            return Ok(await _access.SettingsAsync());
        }
    }
}
