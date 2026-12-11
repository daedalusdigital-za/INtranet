using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Finance.Creditors;

namespace ProjectTracker.API.Services.Finance;

/// <summary>
/// The Vault file store: files are kept once on disk under <c>{DocumentsPath}/Finance/Vault/&lt;folder&gt;</c>,
/// indexed in VaultFiles. Downloads go through short-lived signed tokens (5 min, single backend) so files are
/// never publicly addressable, and every download is written to VaultFileDownloads.
/// </summary>
public sealed class VaultFileService
{
    public const string BankStatementsRoot = "Bank statements";
    private static readonly TimeSpan TokenLife = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PendingLife = TimeSpan.FromMinutes(45);

    private readonly ApplicationDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly string _root;
    private readonly ILogger<VaultFileService> _log;

    public VaultFileService(ApplicationDbContext db, IMemoryCache cache, IConfiguration cfg, ILogger<VaultFileService> log)
    {
        _db = db; _cache = cache; _log = log;
        _root = cfg.GetValue<string>("DocumentsPath") ?? Path.Combine(Directory.GetCurrentDirectory(), "uploads");
    }

    public string FullPath(VaultFile f) => Path.Combine(_root, f.StoredPath.Replace('/', Path.DirectorySeparatorChar));

    public static string BankStatementFolder(string companyCode, DateTime date) => $"{BankStatementsRoot}/{companyCode}/{date:yyyy}/{date:MM}";

    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    // ───────── pending uploads (parsed, not yet confirmed) ─────────
    public sealed record PendingUpload(byte[] Data, string FileName, string? ContentType, string Sha256, int UserId);

    public string HoldPending(byte[] data, string fileName, string? contentType, int userId)
    {
        var token = NewToken();
        _cache.Set("vault-pending:" + token, new PendingUpload(data, fileName, contentType, Sha256Hex(data), userId), PendingLife);
        return token;
    }
    public PendingUpload? TakePending(string token, int userId)
    {
        if (!_cache.TryGetValue("vault-pending:" + token, out PendingUpload? p) || p == null || p.UserId != userId) return null;
        return p;
    }
    public void ReleasePending(string token) => _cache.Remove("vault-pending:" + token);

    // ───────── filing ─────────
    /// <summary>File bytes into the Vault folder (keeps the original name; prefixes the date on a clash). Does not SaveChanges.</summary>
    public async Task<VaultFile> FileAsync(byte[] data, string originalName, string? contentType, string folderPath, string kind, string? companyCode, int userId, string? userName)
    {
        var safeName = Path.GetFileName(originalName).Trim();
        if (safeName.Length == 0) safeName = "statement.bin";
        var dirRel = Path.Combine("Finance", "Vault", folderPath.Replace('/', Path.DirectorySeparatorChar));
        var dirAbs = Path.Combine(_root, dirRel);
        Directory.CreateDirectory(dirAbs);
        var name = safeName;
        if (File.Exists(Path.Combine(dirAbs, name)) || await _db.VaultFiles.AnyAsync(v => v.FolderPath == folderPath && v.OriginalName == name))
            name = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}_{safeName}";
        var abs = Path.Combine(dirAbs, name);
        await File.WriteAllBytesAsync(abs, data);
        var vf = new VaultFile
        {
            FolderPath = folderPath, OriginalName = name, StoredPath = Path.Combine(dirRel, name).Replace('\\', '/'),
            MimeType = contentType, SizeBytes = data.LongLength, Sha256 = Sha256Hex(data), Kind = kind, CompanyCode = companyCode,
            UploadedByUserId = userId, UploadedByName = userName, UploadedAt = DateTime.UtcNow
        };
        _db.VaultFiles.Add(vf);
        return vf;
    }

    // ───────── signed downloads ─────────
    public sealed record DownloadTicket(int? FileId, string? ZipPath, string DownloadName, string ContentType, int? UserId, string? UserName, string? Role, int? ShareLinkId, List<int> LogFileIds);

    public string Issue(DownloadTicket t)
    {
        var token = NewToken();
        _cache.Set("vault-dl:" + token, t, TokenLife);
        return token;
    }
    public DownloadTicket? Redeem(string token)
    {
        if (!_cache.TryGetValue("vault-dl:" + token, out DownloadTicket? t) || t == null) return null;
        _cache.Remove("vault-dl:" + token);   // single use
        return t;
    }

    /// <summary>Build a zip of the given files in the temp folder; caller issues a ticket pointing at it.</summary>
    public async Task<string> BuildZipAsync(IEnumerable<VaultFile> files)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "vault-zip-" + Guid.NewGuid().ToString("N") + ".zip");
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                var abs = FullPath(f); if (!File.Exists(abs)) continue;
                var entry = f.FolderPath.Replace(BankStatementsRoot + "/", "") + "/" + f.OriginalName;
                while (!used.Add(entry)) entry = Path.GetFileNameWithoutExtension(entry) + "_" + Guid.NewGuid().ToString("N")[..4] + Path.GetExtension(entry);
                zip.CreateEntryFromFile(abs, entry, CompressionLevel.Fastest);
            }
        }
        await Task.CompletedTask;
        return tmp;
    }

    public async Task LogAsync(IEnumerable<int> fileIds, int? userId, string? userName, string? role, int? shareLinkId, string? ip)
    {
        var ids = fileIds.Distinct().ToList();
        if (ids.Count == 0) return;
        var now = DateTime.UtcNow;
        foreach (var id in ids)
            _db.VaultFileDownloads.Add(new VaultFileDownload { VaultFileId = id, UserId = userId, UserName = userName, Role = role, ShareLinkId = shareLinkId, IpAddress = ip, DownloadedAt = now });
        await _db.VaultFiles.Where(f => ids.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.DownloadCount, f => f.DownloadCount + 1));
        if (shareLinkId != null) await _db.VaultShareLinks.Where(l => l.Id == shareLinkId).ExecuteUpdateAsync(s => s.SetProperty(l => l.DownloadCount, l => l.DownloadCount + 1));
        await _db.SaveChangesAsync();
    }

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
}
