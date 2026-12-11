using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>Phone system: transcripts of recorded calls (Whisper) and their AI summaries/tags.</summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261210200000_CallTranscripts")]
    public partial class CallTranscripts : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('CallTranscripts') IS NULL
CREATE TABLE CallTranscripts (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CallTranscripts PRIMARY KEY,
    RecordingFile nvarchar(500) NOT NULL,
    CallRecordId bigint NOT NULL,
    CallStart datetime2 NOT NULL,
    Language nvarchar(10) NULL,
    Text nvarchar(max) NULL,
    DurationSec int NOT NULL,
    TranscribedAt datetime2 NULL,
    TranscribeMs int NOT NULL,
    Summary nvarchar(1000) NULL,
    Tags nvarchar(300) NULL,
    FollowUp bit NOT NULL,
    Mood nvarchar(20) NULL,
    SummaryModel nvarchar(100) NULL,
    SummarisedAt datetime2 NULL,
    Error nvarchar(500) NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_CallTranscripts_File')
CREATE UNIQUE INDEX UX_CallTranscripts_File ON CallTranscripts (RecordingFile);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CallTranscripts_Start')
CREATE INDEX IX_CallTranscripts_Start ON CallTranscripts (CallStart);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CallRecords_RecordingFile')
CREATE INDEX IX_CallRecords_RecordingFile ON CallRecords (RecordingFile) WHERE RecordingFile IS NOT NULL;
");
        }

        protected override void Down(MigrationBuilder migrationBuilder) { }
    }
}
