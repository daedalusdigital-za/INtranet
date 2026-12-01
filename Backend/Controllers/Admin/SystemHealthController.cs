using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProjectTracker.API.Data;
using ProjectTracker.API.Services.SystemHealth;

namespace ProjectTracker.API.Controllers.Admin
{
    /// <summary>
    /// Admin settings › Health check and › Data integrity. Admins only, read-only, run on demand.
    /// </summary>
    [ApiController]
    [Route("api/system-health")]
    [Authorize(Roles = "Super Admin,Admin")]
    public class SystemHealthController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _http;

        public SystemHealthController(ApplicationDbContext db, IConfiguration config, IHttpClientFactory http)
        { _db = db; _config = config; _http = http; }

        /// <summary>APIs, containers, storage, external services and one query per module.</summary>
        [HttpGet("health")]
        public async Task<IActionResult> Health()
        {
            var items = await new SystemHealthChecks(_db, _config, _http).RunAsync();
            return Ok(new { checkedAt = DateTime.UtcNow, items });
        }

        /// <summary>Is every feed current, and do the numbers agree across modules?</summary>
        [HttpGet("integrity")]
        public async Task<IActionResult> Integrity()
        {
            var items = await new DataIntegrityChecks(_db).RunAsync();
            return Ok(new { checkedAt = DateTime.UtcNow, items });
        }
    }
}
