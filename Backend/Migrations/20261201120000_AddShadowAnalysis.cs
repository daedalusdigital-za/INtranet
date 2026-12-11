using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>Welly Shadow › Analyse: keep Welly's verdict on each grouped task next to its raw steps.</summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261201120000_AddShadowAnalysis")]
    public partial class AddShadowAnalysis : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('ShadowSegments', 'WellyJson') IS NULL
    ALTER TABLE ShadowSegments ADD WellyJson nvarchar(max) NULL;");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('ShadowSegments', 'WellyJson') IS NOT NULL
    ALTER TABLE ShadowSegments DROP COLUMN WellyJson;");
        }
    }
}
