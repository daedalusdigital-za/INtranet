using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>
    /// Bank reconciliation phase 1: statement lines (BankTransactions) and the read status on each statement capture.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261209120000_BankStatementLines")]
    public partial class BankStatementLines : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('CreditorCashflowBalances','LinesStatus') IS NULL
BEGIN
    ALTER TABLE CreditorCashflowBalances ADD
        LinesStatus nvarchar(20) NULL,
        LinesNote nvarchar(500) NULL,
        LinesRead int NULL,
        LinesAdded int NULL,
        LinesAt datetime2 NULL,
        LinesFrom datetime2 NULL,
        LinesTo datetime2 NULL;
END;

IF OBJECT_ID('BankTransactions','U') IS NULL
BEGIN
    CREATE TABLE BankTransactions (
        Id int IDENTITY(1,1) PRIMARY KEY,
        BankAccountId int NOT NULL,
        CompanyCode nvarchar(10) NOT NULL,
        VaultFileId int NOT NULL,
        CaptureId int NULL,
        TxnDate datetime2 NOT NULL,
        Description nvarchar(500) NOT NULL,
        Reference nvarchar(200) NULL,
        Amount decimal(18,2) NOT NULL,
        Balance decimal(18,2) NULL,
        LineHash nvarchar(64) NOT NULL,
        MatchStatus nvarchar(20) NOT NULL CONSTRAINT DF_BankTransactions_MatchStatus DEFAULT 'Unmatched',
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_BankTransactions_CreatedAt DEFAULT SYSUTCDATETIME()
    );
    CREATE UNIQUE INDEX IX_BankTransactions_BankAccountId_LineHash ON BankTransactions(BankAccountId, LineHash);
    CREATE INDEX IX_BankTransactions_CompanyCode_TxnDate ON BankTransactions(CompanyCode, TxnDate);
    CREATE INDEX IX_BankTransactions_VaultFileId ON BankTransactions(VaultFileId);
END;
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('BankTransactions','U') IS NOT NULL DROP TABLE BankTransactions;
IF COL_LENGTH('CreditorCashflowBalances','LinesStatus') IS NOT NULL
    ALTER TABLE CreditorCashflowBalances DROP COLUMN LinesStatus, LinesNote, LinesRead, LinesAdded, LinesAt, LinesFrom, LinesTo;
");
        }
    }
}
