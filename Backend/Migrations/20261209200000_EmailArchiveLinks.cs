using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>
    /// Email archive owners: which NAS PST archive belongs to which intranet user, with Overseer's
    /// evidence and confidence, plus an append-only decision log.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261209200000_EmailArchiveLinks")]
    public partial class EmailArchiveLinks : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('EmailArchiveLinks','U') IS NULL
BEGIN
    CREATE TABLE EmailArchiveLinks (
        Id int IDENTITY(1,1) PRIMARY KEY,
        RelativePath nvarchar(450) NOT NULL,
        FileName nvarchar(260) NOT NULL DEFAULT(''),
        Company nvarchar(120) NULL,
        SizeBytes bigint NOT NULL DEFAULT(0),
        FileModifiedAt datetime2 NULL,
        DetectedOwnerName nvarchar(200) NULL,
        DetectedOwnerEmail nvarchar(200) NULL,
        UserId int NULL,
        Confidence float NOT NULL DEFAULT(0),
        Status nvarchar(20) NOT NULL DEFAULT('needs_review'),
        Reason nvarchar(500) NULL,
        EvidenceJson nvarchar(max) NULL,
        AiOpinionJson nvarchar(max) NULL,
        Error nvarchar(500) NULL,
        ScannedAt datetime2 NULL,
        ScannedBy nvarchar(80) NULL,
        ReviewedAt datetime2 NULL,
        ReviewedBy nvarchar(120) NULL,
        CreatedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        UpdatedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        CONSTRAINT FK_EmailArchiveLinks_Users FOREIGN KEY (UserId) REFERENCES Users(UserId) ON DELETE SET NULL
    );
    CREATE UNIQUE INDEX IX_EmailArchiveLinks_RelativePath ON EmailArchiveLinks(RelativePath);
    CREATE INDEX IX_EmailArchiveLinks_UserId ON EmailArchiveLinks(UserId);
    CREATE INDEX IX_EmailArchiveLinks_Status ON EmailArchiveLinks(Status);
END;

IF OBJECT_ID('EmailArchiveLinkEvents','U') IS NULL
BEGIN
    CREATE TABLE EmailArchiveLinkEvents (
        Id bigint IDENTITY(1,1) PRIMARY KEY,
        LinkId int NOT NULL,
        At datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        Actor nvarchar(120) NOT NULL DEFAULT('Overseer'),
        Action nvarchar(40) NOT NULL,
        Detail nvarchar(1000) NULL,
        FromUserId int NULL,
        ToUserId int NULL,
        Confidence float NULL,
        CONSTRAINT FK_EmailArchiveLinkEvents_Links FOREIGN KEY (LinkId) REFERENCES EmailArchiveLinks(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_EmailArchiveLinkEvents_LinkId ON EmailArchiveLinkEvents(LinkId, At);
END;
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS EmailArchiveLinkEvents; DROP TABLE IF EXISTS EmailArchiveLinks;");
        }
    }
}
