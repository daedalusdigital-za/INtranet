using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>
    /// Cashflow bank-balance capture: provenance on CreditorCashflowBalances (source, bank account, vault file,
    /// reason, soft delete), company bank accounts, and the Vault file store with download log + share links.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261208120000_CashflowBankCapture")]
    public partial class CashflowBankCapture : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('CreditorCashflowBalances','Source') IS NULL
BEGIN
    ALTER TABLE CreditorCashflowBalances ADD
        Source nvarchar(20) NOT NULL CONSTRAINT DF_CCB_Source DEFAULT 'Manual',
        BankAccountId int NULL,
        VaultFileId int NULL,
        Reason nvarchar(300) NULL,
        ExtractedJson nvarchar(max) NULL,
        UpdatedByRole nvarchar(60) NULL,
        DeletedAt datetime2 NULL,
        DeletedByUserId int NULL,
        DeletedByName nvarchar(150) NULL,
        DeleteReason nvarchar(300) NULL;
END;

IF OBJECT_ID('CreditorBankAccounts','U') IS NULL
BEGIN
    CREATE TABLE CreditorBankAccounts (
        Id int IDENTITY(1,1) PRIMARY KEY,
        CompanyCode nvarchar(10) NOT NULL,
        BankName nvarchar(80) NOT NULL,
        AccountNumber nvarchar(40) NOT NULL,
        AccountType nvarchar(40) NULL,
        BranchCode nvarchar(20) NULL,
        IsActive bit NOT NULL DEFAULT 1,
        CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_CreditorBankAccounts_CompanyCode ON CreditorBankAccounts(CompanyCode);
    CREATE INDEX IX_CreditorBankAccounts_AccountNumber ON CreditorBankAccounts(AccountNumber);
END;

IF OBJECT_ID('VaultFiles','U') IS NULL
BEGIN
    CREATE TABLE VaultFiles (
        Id int IDENTITY(1,1) PRIMARY KEY,
        FolderPath nvarchar(300) NOT NULL,
        OriginalName nvarchar(255) NOT NULL,
        StoredPath nvarchar(500) NOT NULL,
        MimeType nvarchar(100) NULL,
        SizeBytes bigint NOT NULL DEFAULT 0,
        Sha256 nvarchar(64) NULL,
        Kind nvarchar(40) NOT NULL DEFAULT 'BankStatement',
        CompanyCode nvarchar(10) NULL,
        UploadedByUserId int NOT NULL DEFAULT 0,
        UploadedByName nvarchar(150) NULL,
        UploadedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        DownloadCount int NOT NULL DEFAULT 0
    );
    CREATE INDEX IX_VaultFiles_FolderPath ON VaultFiles(FolderPath);
    CREATE INDEX IX_VaultFiles_Sha256 ON VaultFiles(Sha256);
END;

IF OBJECT_ID('VaultFileDownloads','U') IS NULL
BEGIN
    CREATE TABLE VaultFileDownloads (
        Id int IDENTITY(1,1) PRIMARY KEY,
        VaultFileId int NOT NULL,
        UserId int NULL,
        UserName nvarchar(150) NULL,
        Role nvarchar(60) NULL,
        ShareLinkId int NULL,
        IpAddress nvarchar(60) NULL,
        DownloadedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_VaultFileDownloads_VaultFileId ON VaultFileDownloads(VaultFileId);
END;

IF OBJECT_ID('VaultShareLinks','U') IS NULL
BEGIN
    CREATE TABLE VaultShareLinks (
        Id int IDENTITY(1,1) PRIMARY KEY,
        Token nvarchar(64) NOT NULL,
        FolderPath nvarchar(300) NOT NULL,
        Label nvarchar(200) NULL,
        CreatedByUserId int NOT NULL DEFAULT 0,
        CreatedByName nvarchar(150) NULL,
        CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        ExpiresAt datetime2 NOT NULL,
        PasswordHash nvarchar(100) NULL,
        RevokedAt datetime2 NULL,
        DownloadCount int NOT NULL DEFAULT 0
    );
    CREATE UNIQUE INDEX UX_VaultShareLinks_Token ON VaultShareLinks(Token);
END;

-- Defaults for the staleness thresholds (editable in Admin settings › Cashflow)
IF NOT EXISTS (SELECT 1 FROM SystemSettings WHERE [Key]='Cashflow.Stale.Amber') INSERT INTO SystemSettings([Key],[Value],[Description],[UpdatedAt]) VALUES ('Cashflow.Stale.Amber','8','Cashflow: balance age in days that shows an amber pill',SYSUTCDATETIME());
IF NOT EXISTS (SELECT 1 FROM SystemSettings WHERE [Key]='Cashflow.Stale.Red') INSERT INTO SystemSettings([Key],[Value],[Description],[UpdatedAt]) VALUES ('Cashflow.Stale.Red','15','Cashflow: balance age in days that shows a red pill',SYSUTCDATETIME());
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DROP TABLE IF EXISTS VaultShareLinks; DROP TABLE IF EXISTS VaultFileDownloads; DROP TABLE IF EXISTS VaultFiles; DROP TABLE IF EXISTS CreditorBankAccounts;");
        }
    }
}
