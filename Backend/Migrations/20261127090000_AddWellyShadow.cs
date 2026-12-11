using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>Welly Shadow: who is shadowed, the controls they touched (no values), and the tasks Welly grouped from them.</summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261127090000_AddWellyShadow")]
    public partial class AddWellyShadow : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('ShadowSubjects','U') IS NULL
BEGIN
    CREATE TABLE ShadowSubjects (
        UserId int NOT NULL CONSTRAINT PK_ShadowSubjects PRIMARY KEY,
        Enabled bit NOT NULL CONSTRAINT DF_ShadowSubjects_Enabled DEFAULT 1,
        Note nvarchar(300) NULL,
        AddedByUserId int NOT NULL,
        AddedByName nvarchar(150) NULL,
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_ShadowSubjects_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt datetime2 NULL,
        LastEventAt datetime2 NULL
    );
END
IF OBJECT_ID('ShadowEvents','U') IS NULL
BEGIN
    CREATE TABLE ShadowEvents (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ShadowEvents PRIMARY KEY,
        UserId int NOT NULL,
        UserName nvarchar(150) NULL,
        SessionKey nvarchar(40) NOT NULL,
        Seq int NOT NULL,
        Kind nvarchar(12) NOT NULL,
        Label nvarchar(200) NOT NULL,
        Route nvarchar(200) NULL,
        Module nvarchar(40) NULL,
        TargetJson nvarchar(300) NULL,
        At datetime2 NOT NULL CONSTRAINT DF_ShadowEvents_At DEFAULT SYSUTCDATETIME(),
        SegmentId bigint NULL
    );
    CREATE INDEX IX_ShadowEvents_User ON ShadowEvents (UserId, At);
    CREATE INDEX IX_ShadowEvents_Session ON ShadowEvents (SessionKey, Seq);
    CREATE INDEX IX_ShadowEvents_Ungrouped ON ShadowEvents (SegmentId, At);
END
IF OBJECT_ID('ShadowSegments','U') IS NULL
BEGIN
    CREATE TABLE ShadowSegments (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ShadowSegments PRIMARY KEY,
        UserId int NOT NULL,
        UserName nvarchar(150) NULL,
        SessionKey nvarchar(40) NOT NULL,
        Title nvarchar(150) NOT NULL,
        Category nvarchar(20) NOT NULL CONSTRAINT DF_ShadowSegments_Category DEFAULT 'other',
        Module nvarchar(40) NULL,
        StepsJson nvarchar(max) NOT NULL,
        StepCount int NOT NULL CONSTRAINT DF_ShadowSegments_StepCount DEFAULT 0,
        StartedAt datetime2 NOT NULL,
        EndedAt datetime2 NOT NULL,
        Status nvarchar(12) NOT NULL CONSTRAINT DF_ShadowSegments_Status DEFAULT 'new',
        RecordedTaskId int NULL,
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_ShadowSegments_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt datetime2 NULL,
        UpdatedByUserId int NULL
    );
    CREATE INDEX IX_ShadowSegments_State ON ShadowSegments (Status, Category, EndedAt);
END
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF OBJECT_ID('ShadowEvents','U') IS NOT NULL DROP TABLE ShadowEvents; IF OBJECT_ID('ShadowSegments','U') IS NOT NULL DROP TABLE ShadowSegments; IF OBJECT_ID('ShadowSubjects','U') IS NOT NULL DROP TABLE ShadowSubjects;");
        }
    }
}
