using System.ComponentModel.DataAnnotations;

namespace ProjectTracker.API.Models.Finance.Creditors;

/// <summary>
/// Bank balance for one paying company as at a date. The group cashflow uses the most recent
/// balance on or before the "as at" date. Kept as history so the treasurer can see how it moved.
/// </summary>
public class CreditorCashflowBalance
{
    [Key] public int Id { get; set; }
    [Required, MaxLength(10)] public string CompanyCode { get; set; } = "";
    public DateTime AsAt { get; set; }
    public decimal Balance { get; set; }
    [MaxLength(300)] public string? Note { get; set; }
    public int UpdatedByUserId { get; set; }
    [MaxLength(150)] public string? UpdatedByName { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    // ── Capture provenance (every capture is a new row; nothing is overwritten) ──
    /// <summary>Statement | Manual</summary>
    [MaxLength(20)] public string Source { get; set; } = CashBalanceSources.Manual;
    public int? BankAccountId { get; set; }
    /// <summary>Statement or proof file in the Vault (VaultFiles). Null = captured without proof (reason required).</summary>
    public int? VaultFileId { get; set; }
    [MaxLength(300)] public string? Reason { get; set; }
    /// <summary>What the parser found (JSON) so a reviewer can compare against what was saved.</summary>
    public string? ExtractedJson { get; set; }
    [MaxLength(60)] public string? UpdatedByRole { get; set; }
    public DateTime? DeletedAt { get; set; }
    public int? DeletedByUserId { get; set; }
    [MaxLength(150)] public string? DeletedByName { get; set; }
    [MaxLength(300)] public string? DeleteReason { get; set; }

    // ── Statement lines (read in the background after a statement is saved; see BankStatementLinesService) ──
    /// <summary>null (not a statement / not asked) | Pending | Reading | Done | Mismatch | Failed</summary>
    [MaxLength(20)] public string? LinesStatus { get; set; }
    /// <summary>Result in words: counts, the opening + lines = closing check, or the error.</summary>
    [MaxLength(500)] public string? LinesNote { get; set; }
    public int? LinesRead { get; set; }
    public int? LinesAdded { get; set; }
    public DateTime? LinesAt { get; set; }
    /// <summary>First and last transaction date on the statement, so its lines can be listed even when some were stored from an earlier, overlapping statement.</summary>
    public DateTime? LinesFrom { get; set; }
    public DateTime? LinesTo { get; set; }
}

/// <summary>
/// One line from a bank statement: + money in, − money out. Lines from overlapping statements (daily and monthly)
/// are stored once per bank account, keyed by <see cref="LineHash"/>. Matching to remittances and packs comes later.
/// </summary>
public class BankTransaction
{
    [Key] public int Id { get; set; }
    public int BankAccountId { get; set; }
    [Required, MaxLength(10)] public string CompanyCode { get; set; } = "";
    /// <summary>The statement the line was first read from (and its capture).</summary>
    public int VaultFileId { get; set; }
    public int? CaptureId { get; set; }
    public DateTime TxnDate { get; set; }
    [Required, MaxLength(500)] public string Description { get; set; } = "";
    [MaxLength(200)] public string? Reference { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Running balance printed on the statement after this line, when there is one.</summary>
    public decimal? Balance { get; set; }
    /// <summary>SHA-256 of account | date | amount | description | n-th identical line on the statement.</summary>
    [Required, MaxLength(64)] public string LineHash { get; set; } = "";
    /// <summary>Unmatched | Suggested | Matched | Ignored. Only money in (deposits) is matched for now.</summary>
    [MaxLength(20)] public string MatchStatus { get; set; } = "Unmatched";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public static class CashBalanceSources
{
    public const string Statement = "Statement";
    public const string Manual = "Manual";
}

/// <summary>A bank account owned by a paying company. Statements must match one of these before a balance is saved.</summary>
public class CreditorBankAccount
{
    [Key] public int Id { get; set; }
    [Required, MaxLength(10)] public string CompanyCode { get; set; } = "";
    [Required, MaxLength(80)] public string BankName { get; set; } = "";
    /// <summary>Digits only.</summary>
    [Required, MaxLength(40)] public string AccountNumber { get; set; } = "";
    [MaxLength(40)] public string? AccountType { get; set; }
    [MaxLength(20)] public string? BranchCode { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string Masked => AccountNumber.Length > 4 ? "···" + AccountNumber[^4..] : AccountNumber;
}

/// <summary>A file in the Vault's folder tree (one copy per file; Cashflow links to it).</summary>
public class VaultFile
{
    [Key] public int Id { get; set; }
    /// <summary>"Bank statements/ACM/2026/11"</summary>
    [Required, MaxLength(300)] public string FolderPath { get; set; } = "";
    [Required, MaxLength(255)] public string OriginalName { get; set; } = "";
    /// <summary>Relative to the documents root.</summary>
    [Required, MaxLength(500)] public string StoredPath { get; set; } = "";
    [MaxLength(100)] public string? MimeType { get; set; }
    public long SizeBytes { get; set; }
    [MaxLength(64)] public string? Sha256 { get; set; }
    [MaxLength(40)] public string Kind { get; set; } = "BankStatement";
    [MaxLength(10)] public string? CompanyCode { get; set; }
    public int UploadedByUserId { get; set; }
    [MaxLength(150)] public string? UploadedByName { get; set; }
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
    public int DownloadCount { get; set; }
}

public class VaultFileDownload
{
    [Key] public int Id { get; set; }
    public int VaultFileId { get; set; }
    public int? UserId { get; set; }
    [MaxLength(150)] public string? UserName { get; set; }
    [MaxLength(60)] public string? Role { get; set; }
    public int? ShareLinkId { get; set; }
    [MaxLength(60)] public string? IpAddress { get; set; }
    public DateTime DownloadedAt { get; set; } = DateTime.UtcNow;
}

public class VaultShareLink
{
    [Key] public int Id { get; set; }
    [Required, MaxLength(64)] public string Token { get; set; } = "";
    [Required, MaxLength(300)] public string FolderPath { get; set; } = "";
    [MaxLength(200)] public string? Label { get; set; }
    public int CreatedByUserId { get; set; }
    [MaxLength(150)] public string? CreatedByName { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    [MaxLength(100)] public string? PasswordHash { get; set; }
    public DateTime? RevokedAt { get; set; }
    public int DownloadCount { get; set; }
}

/// <summary>
/// A standing outflow that does not go through a payment pack: a debit order (bank takes it)
/// or a monthly payment (salaries, SARS, rent, intercompany). One row per payee per company.
/// </summary>
public class CreditorCashflowLine
{
    [Key] public int Id { get; set; }
    [Required, MaxLength(10)] public string CompanyCode { get; set; } = "";
    /// <summary>DebitOrder | Monthly</summary>
    [Required, MaxLength(20)] public string Section { get; set; } = CreditorCashflowSections.DebitOrder;
    [Required, MaxLength(200)] public string Payee { get; set; } = "";
    /// <summary>Account / contract / reference the bank shows.</summary>
    [MaxLength(100)] public string? Reference { get; set; }
    [MaxLength(300)] public string? Description { get; set; }
    /// <summary>"Monthly on the 1st", "Weekly", … free text as in the spreadsheet.</summary>
    [MaxLength(60)] public string? Frequency { get; set; }
    /// <summary>Day of the month it normally goes off (1–31). Used to compute the next due date.</summary>
    public int? DueDay { get; set; }
    public decimal Amount { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    [MaxLength(150)] public string? UpdatedByName { get; set; }
}

public static class CreditorCashflowSections
{
    public const string DebitOrder = "DebitOrder";
    public const string Monthly = "Monthly";
    public static readonly string[] All = { DebitOrder, Monthly };
    public static string Title(string s) => s == Monthly ? "Monthly payments" : "Debit orders";
}

/// <summary>
/// A link between a bank deposit and a remittance advice. The matcher writes Suggested rows; a person confirms or rejects them,
/// or links one by hand (Confirmed straight away). One deposit has at most one Confirmed remittance.
/// </summary>
public class BankMatch
{
    [Key] public int Id { get; set; }
    public int BankTransactionId { get; set; }
    public int RemittanceEmailId { get; set; }
    /// <summary>0–100: amount, date and text agreement. 0 for links made by hand.</summary>
    public int Score { get; set; }
    [MaxLength(400)] public string? Reasons { get; set; }
    /// <summary>Suggested | Confirmed | Rejected</summary>
    [MaxLength(20)] public string Status { get; set; } = "Suggested";
    public int? DecidedByUserId { get; set; }
    [MaxLength(150)] public string? DecidedByName { get; set; }
    public DateTime? DecidedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
