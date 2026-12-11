using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>Cortex › Network: every device ever seen on the network, each scan, and each sighting.</summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261210090000_NetworkDevices")]
    public partial class NetworkDevices : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('NetworkDevices','U') IS NULL
BEGIN
    CREATE TABLE NetworkDevices (
        Id int IDENTITY(1,1) PRIMARY KEY,
        Mac nvarchar(17) NULL,
        Ip nvarchar(45) NOT NULL,
        Hostname nvarchar(200) NULL,
        NetbiosName nvarchar(64) NULL,
        Workgroup nvarchar(64) NULL,
        Vendor nvarchar(120) NULL,
        DeviceType nvarchar(30) NOT NULL DEFAULT('unknown'),
        TypeSource nvarchar(10) NOT NULL DEFAULT('rule'),
        Name nvarchar(120) NULL,
        OpenPorts nvarchar(300) NULL,
        HttpTitle nvarchar(300) NULL,
        AiNote nvarchar(500) NULL,
        Notes nvarchar(1000) NULL,
        IsTrusted bit NOT NULL DEFAULT(0),
        IsOnline bit NOT NULL DEFAULT(0),
        LastLatencyMs int NULL,
        TimesSeen int NOT NULL DEFAULT(0),
        FirstSeenAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        LastSeenAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        FirstScanId int NULL,
        LastScanId int NULL,
        UpdatedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME())
    );
END
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_NetworkDevices_Mac' AND object_id = OBJECT_ID('NetworkDevices'))
    CREATE INDEX IX_NetworkDevices_Mac ON NetworkDevices (Mac);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_NetworkDevices_Ip' AND object_id = OBJECT_ID('NetworkDevices'))
    CREATE INDEX IX_NetworkDevices_Ip ON NetworkDevices (Ip);
IF OBJECT_ID('NetworkScans','U') IS NULL
BEGIN
    CREATE TABLE NetworkScans (
        Id int IDENTITY(1,1) PRIMARY KEY,
        StartedAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        FinishedAt datetime2 NULL,
        Subnets nvarchar(200) NOT NULL DEFAULT(''),
        AddressesScanned int NOT NULL DEFAULT(0),
        DevicesFound int NOT NULL DEFAULT(0),
        NewDevices int NOT NULL DEFAULT(0),
        WentOffline int NOT NULL DEFAULT(0),
        Status nvarchar(20) NOT NULL DEFAULT('running'),
        [Trigger] nvarchar(40) NOT NULL DEFAULT('schedule'),
        ModelName nvarchar(80) NULL,
        Error nvarchar(1000) NULL,
        DownloadMbps float NULL,
        UploadMbps float NULL,
        InternetLatencyMs int NULL,
        PublicIp nvarchar(45) NULL,
        SpeedTestError nvarchar(300) NULL
    );
END
IF OBJECT_ID('NetworkSightings','U') IS NULL
BEGIN
    CREATE TABLE NetworkSightings (
        Id bigint IDENTITY(1,1) PRIMARY KEY,
        DeviceId int NOT NULL,
        ScanId int NOT NULL,
        Ip nvarchar(45) NOT NULL,
        SeenAt datetime2 NOT NULL DEFAULT(SYSUTCDATETIME())
    );
    CREATE INDEX IX_NetworkSightings_Device ON NetworkSightings (DeviceId, SeenAt);
END
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF OBJECT_ID('NetworkSightings','U') IS NOT NULL DROP TABLE NetworkSightings; IF OBJECT_ID('NetworkScans','U') IS NOT NULL DROP TABLE NetworkScans; IF OBJECT_ID('NetworkDevices','U') IS NOT NULL DROP TABLE NetworkDevices;");
        }
    }
}
