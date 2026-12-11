using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>
    /// Trip sheet ↔ Sales invoice verification results (rules + Claude adjudication), written on every
    /// trip sheet save/import so a line whose description, quantity or value drifted from the invoice is
    /// flagged before the driver leaves.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261211140000_TripsheetVerifications")]
    public partial class TripsheetVerifications : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('TripsheetVerifications','U') IS NULL
BEGIN
    CREATE TABLE TripsheetVerifications (
        Id int IDENTITY(1,1) PRIMARY KEY,
        LoadId int NOT NULL,
        LoadNumber nvarchar(30) NOT NULL DEFAULT(''),
        Status nvarchar(20) NOT NULL DEFAULT('ok'),
        LinesChecked int NOT NULL DEFAULT(0),
        LinesWithoutSales int NOT NULL DEFAULT(0),
        Mismatches int NOT NULL DEFAULT(0),
        Warnings int NOT NULL DEFAULT(0),
        Summary nvarchar(500) NULL,
        FindingsJson nvarchar(max) NULL,
        ModelName nvarchar(80) NULL,
        [Trigger] nvarchar(40) NOT NULL DEFAULT('save'),
        RequestedByUserId int NULL,
        CreatedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        AcknowledgedAt datetime2 NULL,
        AcknowledgedByUserId int NULL,
        AcknowledgeNote nvarchar(500) NULL,
        CONSTRAINT FK_TripsheetVerifications_Loads_LoadId FOREIGN KEY (LoadId) REFERENCES Loads(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_TripsheetVerifications_LoadId_CreatedAt ON TripsheetVerifications(LoadId, CreatedAt DESC);
    CREATE INDEX IX_TripsheetVerifications_Status_CreatedAt ON TripsheetVerifications(Status, CreatedAt DESC);
END;
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS TripsheetVerifications;");
        }
    }
}
