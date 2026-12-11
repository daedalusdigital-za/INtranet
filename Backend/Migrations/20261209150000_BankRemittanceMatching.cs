using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>
    /// Bank reconciliation phase 2: what Claude reads off each remittance (payment date, reference, payer, our company),
    /// and BankMatches linking bank deposits to remittance advices.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261209150000_BankRemittanceMatching")]
    public partial class BankRemittanceMatching : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('RemittanceEmails','ReadBy') IS NULL
BEGIN
    ALTER TABLE RemittanceEmails ADD
        ReadBy nvarchar(20) NULL,
        PaymentDate datetime2 NULL,
        PaymentReference nvarchar(100) NULL,
        PayerName nvarchar(200) NULL,
        PaidTo nvarchar(200) NULL,
        CompanyCode nvarchar(10) NULL;
END;

IF OBJECT_ID('BankMatches','U') IS NULL
BEGIN
    CREATE TABLE BankMatches (
        Id int IDENTITY(1,1) PRIMARY KEY,
        BankTransactionId int NOT NULL,
        RemittanceEmailId int NOT NULL,
        Score int NOT NULL CONSTRAINT DF_BankMatches_Score DEFAULT 0,
        Reasons nvarchar(400) NULL,
        Status nvarchar(20) NOT NULL CONSTRAINT DF_BankMatches_Status DEFAULT 'Suggested',
        DecidedByUserId int NULL,
        DecidedByName nvarchar(150) NULL,
        DecidedAt datetime2 NULL,
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_BankMatches_CreatedAt DEFAULT SYSUTCDATETIME()
    );
    CREATE UNIQUE INDEX IX_BankMatches_BankTransactionId_RemittanceEmailId ON BankMatches(BankTransactionId, RemittanceEmailId);
    CREATE INDEX IX_BankMatches_RemittanceEmailId ON BankMatches(RemittanceEmailId);
END;
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('BankMatches','U') IS NOT NULL DROP TABLE BankMatches;
IF COL_LENGTH('RemittanceEmails','ReadBy') IS NOT NULL
    ALTER TABLE RemittanceEmails DROP COLUMN ReadBy, PaymentDate, PaymentReference, PayerName, PaidTo, CompanyCode;
");
        }
    }
}
