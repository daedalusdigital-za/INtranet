using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>Cortex › Network: which switch port each device is plugged into (read from the Ruijie switches).</summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261210140000_NetworkDeviceSwitchPort")]
    public partial class NetworkDeviceSwitchPort : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('NetworkDevices', 'SwitchIp') IS NULL ALTER TABLE NetworkDevices ADD SwitchIp nvarchar(45) NULL;
IF COL_LENGTH('NetworkDevices', 'SwitchPort') IS NULL ALTER TABLE NetworkDevices ADD SwitchPort int NULL;
IF COL_LENGTH('NetworkDevices', 'PortSpeed') IS NULL ALTER TABLE NetworkDevices ADD PortSpeed nvarchar(40) NULL;
IF COL_LENGTH('NetworkDevices', 'PoeWatts') IS NULL ALTER TABLE NetworkDevices ADD PoeWatts float NULL;
IF COL_LENGTH('NetworkDevices', 'PortShared') IS NULL ALTER TABLE NetworkDevices ADD PortShared int NULL;
IF COL_LENGTH('NetworkDevices', 'SwitchSeenAt') IS NULL ALTER TABLE NetworkDevices ADD SwitchSeenAt datetime2 NULL;
");
        }

        protected override void Down(MigrationBuilder migrationBuilder) { }
    }
}
