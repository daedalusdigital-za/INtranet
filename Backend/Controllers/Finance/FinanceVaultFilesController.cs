using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Finance.Creditors;
using ProjectTracker.API.Services.Finance;

namespace ProjectTracker.API.Controllers.Finance;

/// <summary>
/// Vault file store (bank statements): browse the folder tree, download single files and monthly zips through
/// short-lived signed URLs, see the download log, and manage external share links. Access follows the Cashflow
/// permission matrix (download / log / share) plus company scope.
/// </summary>
[ApiController]
[Route("api/finance/vault")]
public class FinanceVaultFilesController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly VaultFileService _vault;
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;
    public FinanceVaultFilesController(ApplicationDbContext db, VaultFileService vault, Microsoft.Extensions.Caching.Memory.IMemoryCache cache) { _db = db; _vault = vault; _cache = cache; }

    private int UserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
    private string UserName => _db.Users.AsNoTracking().Where(u => u.UserId == UserId).Select(u => (u.Name + " " + u.Surname).Trim()).FirstOrDefault() ?? "";
    private string Ip => Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',')[0].Trim() ?? HttpContext.Connection.RemoteIpAddress?.ToString() ?? "";
    private static string? CompanyOf(string folderPath) { var parts = folderPath.Split('/'); return parts.Length >= 2 && parts[0] == VaultFileService.BankStatementsRoot ? parts[1] : null; }

    // ───────── browse ─────────
    public record FileDto(int Id, string FolderPath, string Name, string? MimeType, long Size, DateTime UploadedAt, string? UploadedBy, int DownloadCount, string? CompanyCode, bool Linked);

    /// <summary>Folder tree + files for the bank statements area. <c>path</c> narrows to one folder (and its children).</summary>
    [Authorize, RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
    [HttpGet("files")]
    public async Task<IActionResult> Files([FromQuery] string? path = null)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.View) return StatusCode(403, new { message = "You do not have access to bank statements." });
        var scope = await CompanyAccess.ForUserAsync(_db, User, _cache);
        var q = _db.VaultFiles.AsNoTracking().Where(f => f.Kind == "BankStatement");
        if (!string.IsNullOrWhiteSpace(path)) q = q.Where(f => f.FolderPath == path || f.FolderPath.StartsWith(path + "/"));
        var rows = (await q.OrderBy(f => f.FolderPath).ThenBy(f => f.OriginalName).ToListAsync()).Where(f => f.CompanyCode == null || scope.Allows(f.CompanyCode)).ToList();
        var linked = await _db.CreditorCashflowBalances.AsNoTracking().Where(b => b.VaultFileId != null && b.DeletedAt == null).Select(b => b.VaultFileId!.Value).Distinct().ToListAsync();
        var linkedSet = linked.ToHashSet();
        var companies = await _db.CreditorCompanies.AsNoTracking().ToDictionaryAsync(c => c.Code, c => c.Name);
        var folders = rows.GroupBy(f => f.FolderPath).Select(g => new { path = g.Key, companyCode = CompanyOf(g.Key), companyName = CompanyOf(g.Key) is { } cc && companies.TryGetValue(cc, out var n) ? n : null, count = g.Count(), size = g.Sum(x => x.SizeBytes), latest = g.Max(x => x.UploadedAt) }).ToList();
        return Ok(new
        {
            grants = new { grants.Download, grants.Log, grants.Share },
            folders,
            files = rows.Select(f => new FileDto(f.Id, f.FolderPath, f.OriginalName, f.MimeType, f.SizeBytes, f.UploadedAt, f.UploadedByName, f.DownloadCount, f.CompanyCode, linkedSet.Contains(f.Id)))
        });
    }

    // ───────── downloads (signed, 5 minutes) ─────────
    private string PublicUrl(string token) => $"{Request.Scheme}://{Request.Host}{Request.PathBase}/api/finance/vault/dl/{token}";

    [Authorize, RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
    [HttpGet("files/{id:int}/download")]
    public async Task<IActionResult> Download(int id)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Download) return StatusCode(403, new { message = "You do not have permission to download statements." });
        var f = await _db.VaultFiles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (f == null) return NotFound();
        var scope = await CompanyAccess.ForUserAsync(_db, User, _cache);
        if (f.CompanyCode != null && !scope.Allows(f.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        if (!System.IO.File.Exists(_vault.FullPath(f))) return NotFound(new { message = "File is missing on the server." });
        var token = _vault.Issue(new VaultFileService.DownloadTicket(f.Id, null, f.OriginalName, f.MimeType ?? "application/octet-stream", UserId, UserName, grants.Role, null, new List<int> { f.Id }));
        return Ok(new { url = PublicUrl(token), expiresInSeconds = 300, fileName = f.OriginalName });
    }

    /// <summary>
    /// Preview for anyone who can view the Cashflow tab (download is for accountants and admins only). PDFs and images are
    /// streamed inline with no file name; spreadsheets, CSV and OFX come back as rows/text to show in a table.
    /// </summary>
    [Authorize, RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
    [HttpGet("files/{id:int}/preview")]
    public async Task<IActionResult> Preview(int id)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.View) return StatusCode(403, new { message = "You do not have access to bank statements." });
        var f = await _db.VaultFiles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Kind == "BankStatement"); if (f == null) return NotFound();
        var scope = await CompanyAccess.ForUserAsync(_db, User, _cache);
        if (f.CompanyCode != null && !scope.Allows(f.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        var abs = _vault.FullPath(f); if (!System.IO.File.Exists(abs)) return NotFound(new { message = "File is missing on the server." });
        var ext = Path.GetExtension(f.OriginalName).ToLowerInvariant();
        Response.Headers["Cache-Control"] = "no-store";
        if (ext is ".pdf" or ".png" or ".jpg" or ".jpeg")
        {
            Response.Headers["Content-Disposition"] = "inline";
            var ct = ext == ".pdf" ? "application/pdf" : ext == ".png" ? "image/png" : "image/jpeg";
            return PhysicalFile(abs, ct);
        }
        var bytes = await System.IO.File.ReadAllBytesAsync(abs);
        string text;
        try { text = BankStatementParser.ToText(bytes, f.OriginalName); }
        catch (Exception) { return BadRequest(new { message = "This file can't be previewed." }); }
        if (ext is ".csv" or ".xls" or ".xlsx")
        {
            var sep = ext == ".csv" ? (text.Count(c => c == ';') > text.Count(c => c == ',') ? ';' : ',') : '\t';
            var rows = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).Take(3000)
                .Select(l => l.Split(sep).Select(c => c.Trim().Trim('"')).ToArray()).ToList();
            return Ok(new { kind = "table", name = f.OriginalName, rows });
        }
        return Ok(new { kind = "text", name = f.OriginalName, text });
    }

    /// <summary>Zip every file in a folder (and its sub-folders), e.g. <c>Bank statements/ACM/2026/11</c>, or a whole month across companies via <c>month=2026-11</c>.</summary>
    [Authorize, RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
    [HttpGet("folders/download-zip")]
    public async Task<IActionResult> DownloadZip([FromQuery] string? path = null, [FromQuery] string? month = null)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Download) return StatusCode(403, new { message = "You do not have permission to download statements." });
        var scope = await CompanyAccess.ForUserAsync(_db, User, _cache);
        var q = _db.VaultFiles.AsNoTracking().Where(f => f.Kind == "BankStatement");
        string name;
        if (!string.IsNullOrWhiteSpace(path)) { q = q.Where(f => f.FolderPath == path || f.FolderPath.StartsWith(path + "/")); name = path.Replace('/', '_'); }
        else if (!string.IsNullOrWhiteSpace(month) && DateTime.TryParse(month + "-01", out var m)) { var suffix = $"/{m:yyyy}/{m:MM}"; q = q.Where(f => f.FolderPath.EndsWith(suffix)); name = $"Bank-statements-{m:yyyy-MM}"; }
        else return BadRequest(new { message = "Give a folder path or a month." });
        var files = (await q.ToListAsync()).Where(f => f.CompanyCode == null || scope.Allows(f.CompanyCode)).ToList();
        if (files.Count == 0) return NotFound(new { message = "No statements in that folder." });
        var zip = await _vault.BuildZipAsync(files);
        var token = _vault.Issue(new VaultFileService.DownloadTicket(null, zip, name + ".zip", "application/zip", UserId, UserName, grants.Role, null, files.Select(f => f.Id).ToList()));
        return Ok(new { url = PublicUrl(token), expiresInSeconds = 300, fileName = name + ".zip", files = files.Count });
    }

    /// <summary>Serves a signed download. Anonymous by design: the token is the credential (single use, 5 minutes).</summary>
    [AllowAnonymous]
    [HttpGet("dl/{token}")]
    public async Task<IActionResult> Serve(string token)
    {
        var t = _vault.Redeem(token);
        if (t == null) return NotFound("This download link has expired. Go back and download again.");
        await _vault.LogAsync(t.LogFileIds, t.UserId, t.UserName, t.Role, t.ShareLinkId, Ip);
        if (t.ZipPath != null)
        {
            if (!System.IO.File.Exists(t.ZipPath)) return NotFound();
            var bytes = await System.IO.File.ReadAllBytesAsync(t.ZipPath);
            try { System.IO.File.Delete(t.ZipPath); } catch { }
            return File(bytes, "application/zip", t.DownloadName);
        }
        var f = await _db.VaultFiles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == t.FileId); if (f == null) return NotFound();
        var abs = _vault.FullPath(f); if (!System.IO.File.Exists(abs)) return NotFound();
        return PhysicalFile(abs, t.ContentType, t.DownloadName);
    }

    // ───────── download log ─────────
    [Authorize, RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
    [HttpGet("files/{id:int}/downloads")]
    public async Task<IActionResult> Downloads(int id)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Log) return StatusCode(403, new { message = "You do not have permission to see the download log." });
        var f = await _db.VaultFiles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (f == null) return NotFound();
        var rows = await _db.VaultFileDownloads.AsNoTracking().Where(d => d.VaultFileId == id).OrderByDescending(d => d.DownloadedAt).Take(500).ToListAsync();
        var linkIds = rows.Where(r => r.ShareLinkId != null).Select(r => r.ShareLinkId!.Value).Distinct().ToList();
        var links = await _db.VaultShareLinks.AsNoTracking().Where(l => linkIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Label ?? l.FolderPath);
        return Ok(new
        {
            file = new { f.Id, f.OriginalName, f.FolderPath, f.DownloadCount },
            rows = rows.Select(r => new { r.Id, r.UserId, userName = r.UserName ?? (r.ShareLinkId != null ? "External (share link)" : "—"), r.Role, r.IpAddress, r.DownloadedAt, shareLink = r.ShareLinkId != null && links.TryGetValue(r.ShareLinkId.Value, out var l) ? l : null })
        });
    }

    // ───────── share links ─────────
    public record ShareCreate(string FolderPath, int Days, string? Password, string? Label);

    [Authorize, RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
    [HttpGet("share-links")]
    public async Task<IActionResult> ShareLinks()
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Share) return Forbid();
        var rows = await _db.VaultShareLinks.AsNoTracking().OrderByDescending(l => l.CreatedAt).Take(200).ToListAsync();
        return Ok(rows.Select(l => new { l.Id, l.FolderPath, l.Label, l.CreatedAt, l.CreatedByName, l.ExpiresAt, l.RevokedAt, l.DownloadCount, hasPassword = l.PasswordHash != null, active = l.RevokedAt == null && l.ExpiresAt > DateTime.UtcNow, url = ShareUrl(l.Token) }));
    }

    private string ShareUrl(string token) => $"{Request.Scheme}://{Request.Host}{Request.PathBase}/api/finance/vault/share/{token}";

    [Authorize, RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
    [HttpPost("share-links")]
    public async Task<IActionResult> CreateShare([FromBody] ShareCreate dto)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Share) return StatusCode(403, new { message = "Only Treasury can create share links." });
        if (string.IsNullOrWhiteSpace(dto.FolderPath) || !dto.FolderPath.StartsWith(VaultFileService.BankStatementsRoot)) return BadRequest(new { message = "Pick a bank statements folder." });
        var cc = CompanyOf(dto.FolderPath);
        var scope = await CompanyAccess.ForUserAsync(_db, User, _cache);
        if (cc != null && !scope.Allows(cc)) return StatusCode(403, new { message = "You are not assigned to that company." });
        var days = Math.Clamp(dto.Days <= 0 ? 7 : dto.Days, 1, 30);
        var l = new VaultShareLink
        {
            Token = VaultFileService.NewToken(), FolderPath = dto.FolderPath.Trim('/'), Label = dto.Label?.Trim(), CreatedByUserId = UserId, CreatedByName = UserName,
            ExpiresAt = DateTime.UtcNow.AddDays(days), PasswordHash = string.IsNullOrWhiteSpace(dto.Password) ? null : BCrypt.Net.BCrypt.HashPassword(dto.Password)
        };
        _db.VaultShareLinks.Add(l); await _db.SaveChangesAsync();
        return Ok(new { l.Id, l.FolderPath, l.Label, l.ExpiresAt, hasPassword = l.PasswordHash != null, url = ShareUrl(l.Token) });
    }

    [Authorize, RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
    [HttpDelete("share-links/{id:int}")]
    public async Task<IActionResult> RevokeShare(int id)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Share) return Forbid();
        var l = await _db.VaultShareLinks.FindAsync(id); if (l == null) return NotFound();
        l.RevokedAt = DateTime.UtcNow; await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>External landing: a tiny HTML page listing the folder with a zip download (password if set).</summary>
    [AllowAnonymous]
    [HttpGet("share/{token}")]
    public async Task<IActionResult> SharePage(string token, [FromQuery] string? password = null, [FromQuery] string? get = null)
    {
        var l = await _db.VaultShareLinks.AsNoTracking().FirstOrDefaultAsync(x => x.Token == token);
        if (l == null || l.RevokedAt != null || l.ExpiresAt <= DateTime.UtcNow) return Content(Page("This link has expired or was revoked.", ""), "text/html");
        var needPw = l.PasswordHash != null;
        if (needPw && (password == null || !BCrypt.Net.BCrypt.Verify(password, l.PasswordHash)))
            return Content(Page($"Statements · {l.Label ?? l.FolderPath}", $"<form method=get><p>This link is password protected.</p><input type=password name=password placeholder=Password autofocus> <button>Open</button>{(password != null ? "<p class=err>Wrong password.</p>" : "")}</form>"), "text/html");
        var files = await _db.VaultFiles.AsNoTracking().Where(f => f.FolderPath == l.FolderPath || f.FolderPath.StartsWith(l.FolderPath + "/")).OrderBy(f => f.FolderPath).ThenBy(f => f.OriginalName).ToListAsync();
        if (get == "zip")
        {
            if (files.Count == 0) return NotFound();
            var zip = await _vault.BuildZipAsync(files);
            var t = _vault.Issue(new VaultFileService.DownloadTicket(null, zip, l.FolderPath.Replace('/', '_') + ".zip", "application/zip", null, null, "External", l.Id, files.Select(f => f.Id).ToList()));
            return Redirect(PublicUrl(t));
        }
        if (int.TryParse(get, out var fid) && files.FirstOrDefault(f => f.Id == fid) is { } one)
        {
            var t = _vault.Issue(new VaultFileService.DownloadTicket(one.Id, null, one.OriginalName, one.MimeType ?? "application/octet-stream", null, null, "External", l.Id, new List<int> { one.Id }));
            return Redirect(PublicUrl(t));
        }
        var pw = needPw ? $"&password={Uri.EscapeDataString(password!)}" : "";
        var list = string.Join("", files.Select(f => $"<li><a href=\"?get={f.Id}{pw}\">{System.Net.WebUtility.HtmlEncode(f.FolderPath.Replace(VaultFileService.BankStatementsRoot + "/", ""))}/{System.Net.WebUtility.HtmlEncode(f.OriginalName)}</a> <small>{f.SizeBytes / 1024:N0} KB</small></li>"));
        var body = $"<p>{files.Count} file(s) · link expires {l.ExpiresAt:dd MMM yyyy HH:mm} UTC</p><p><a class=btn href=\"?get=zip{pw}\">Download all as zip</a></p><ul>{list}</ul>";
        return Content(Page($"Statements · {System.Net.WebUtility.HtmlEncode(l.Label ?? l.FolderPath)}", body), "text/html");
    }

    private static string Page(string title, string body) =>
        $"<!doctype html><html><head><meta charset=utf-8><title>{title}</title><meta name=robots content=noindex><style>body{{font:15px/1.5 system-ui,sans-serif;max-width:720px;margin:40px auto;padding:0 20px;color:#1f2937}}h1{{font-size:20px}}ul{{padding-left:18px}}li{{margin:4px 0}}small{{color:#6b7280}}.btn{{display:inline-block;padding:8px 14px;background:#1d4ed8;color:#fff;border-radius:6px;text-decoration:none}}.err{{color:#b91c1c}}input{{padding:8px;border:1px solid #d1d5db;border-radius:6px}}button{{padding:8px 14px}}</style></head><body><h1>{title}</h1>{body}<p><small>Shared from the intranet Vault. Downloads are logged.</small></p></body></html>";
}
