using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>Phone system: each call's recording file (UCM and NAS copy), and a log of who played recordings.</summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261210180000_CallRecordings")]
    public partial class CallRecordings : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('CallRecords', 'RecordingFile') IS NULL ALTER TABLE CallRecords ADD RecordingFile nvarchar(500) NULL;
IF COL_LENGTH('CallRecords', 'RecordingNasPath') IS NULL ALTER TABLE CallRecords ADD RecordingNasPath nvarchar(500) NULL;
IF OBJECT_ID('PbxRecordingPlays') IS NULL
CREATE TABLE PbxRecordingPlays (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PbxRecordingPlays PRIMARY KEY,
    CallRecordId bigint NOT NULL,
    UserId int NOT NULL,
    UserName nvarchar(200) NULL,
    Kind nvarchar(10) NOT NULL,
    At datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PbxRecordingPlays_Call')
CREATE INDEX IX_PbxRecordingPlays_Call ON PbxRecordingPlays (CallRecordId, At);
");
        }

        protected override void Down(MigrationBuilder migrationBuilder) { }
    }
}
