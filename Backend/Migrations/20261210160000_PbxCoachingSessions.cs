using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>Phone system: supervisors listening to / whispering on agents' calls for training, with notes.</summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261210160000_PbxCoachingSessions")]
    public partial class PbxCoachingSessions : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('PbxCoachingSessions') IS NULL
CREATE TABLE PbxCoachingSessions (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PbxCoachingSessions PRIMARY KEY,
    AgentExtension nvarchar(10) NOT NULL,
    AgentName nvarchar(200) NULL,
    Mode nvarchar(10) NOT NULL,
    SupervisorUserId int NOT NULL,
    SupervisorName nvarchar(200) NULL,
    SupervisorExtension nvarchar(10) NULL,
    OtherParty nvarchar(50) NULL,
    CallId nvarchar(100) NULL,
    StartedAt datetime2 NOT NULL,
    EndedAt datetime2 NULL,
    Notes nvarchar(max) NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PbxCoachingSessions_Agent')
CREATE INDEX IX_PbxCoachingSessions_Agent ON PbxCoachingSessions (AgentExtension, StartedAt);
");
        }

        protected override void Down(MigrationBuilder migrationBuilder) { }
    }
}
