using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>Cortex › Network: who a device belongs to and where it is.</summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261210120000_NetworkDeviceOwner")]
    public partial class NetworkDeviceOwner : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('NetworkDevices', 'OwnerUserId') IS NULL ALTER TABLE NetworkDevices ADD OwnerUserId int NULL;
IF COL_LENGTH('NetworkDevices', 'OwnerName') IS NULL ALTER TABLE NetworkDevices ADD OwnerName nvarchar(120) NULL;
IF COL_LENGTH('NetworkDevices', 'Location') IS NULL ALTER TABLE NetworkDevices ADD Location nvarchar(120) NULL;
");
        }

        protected override void Down(MigrationBuilder migrationBuilder) { }
    }
}
