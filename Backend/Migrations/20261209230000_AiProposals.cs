using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>AI workers: what Welly did or prepared for approval (Welly inbox).</summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261209230000_AiProposals")]
    public partial class AiProposals : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('AiProposals','U') IS NULL
BEGIN
    CREATE TABLE AiProposals (
        Id int IDENTITY(1,1) PRIMARY KEY,
        AutomationKey nvarchar(80) NOT NULL,
        ItemKey nvarchar(160) NOT NULL,
        Title nvarchar(300) NOT NULL,
        Summary nvarchar(1000) NULL,
        Detail nvarchar(max) NULL,
        ActionType nvarchar(60) NOT NULL DEFAULT('none'),
        ActionJson nvarchar(max) NULL,
        EvidenceJson nvarchar(max) NULL,
        Confidence float NOT NULL DEFAULT(1),
        Status nvarchar(20) NOT NULL DEFAULT('pending'),
        Module nvarchar(40) NOT NULL DEFAULT('admin'),
        Department nvarchar(80) NULL,
        AssignedUserId int NULL,
        ModelName nvarchar(80) NULL,
        Route nvarchar(300) NULL,
        CreatedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        UpdatedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        DecidedAt datetime2 NULL,
        DecidedByUserId int NULL,
        DecidedByName nvarchar(150) NULL,
        ResultMessage nvarchar(1000) NULL
    );
END
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_AiProposals_Key_Item' AND object_id = OBJECT_ID('AiProposals'))
    CREATE INDEX IX_AiProposals_Key_Item ON AiProposals (AutomationKey, ItemKey);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_AiProposals_Status_Module' AND object_id = OBJECT_ID('AiProposals'))
    CREATE INDEX IX_AiProposals_Status_Module ON AiProposals (Status, Module) INCLUDE (AssignedUserId, CreatedAt);
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF OBJECT_ID('AiProposals','U') IS NOT NULL DROP TABLE AiProposals;");
        }
    }
}
