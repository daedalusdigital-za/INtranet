using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ProjectTracker.API.Models.Network
{
    /// <summary>
    /// Every device ever seen on the company network (Cortex › Network). Built up by the network scan (AI worker
    /// auto.network_scan, every 2 hours): one row per device, matched by MAC address, else NetBIOS/host name, else IP.
    /// </summary>
    [Table("NetworkDevices")]
    public class NetworkDevice
    {
        public int Id { get; set; }
        [MaxLength(17)] public string? Mac { get; set; }
        [Required, MaxLength(45)] public string Ip { get; set; } = string.Empty;
        [MaxLength(200)] public string? Hostname { get; set; }
        [MaxLength(64)] public string? NetbiosName { get; set; }
        [MaxLength(64)] public string? Workgroup { get; set; }
        [MaxLength(120)] public string? Vendor { get; set; }
        /// <summary>router | switch | access_point | pc | laptop | server | nas | printer | camera | nvr | phone (mobile) | voip_phone (desk phone) | tablet | tv | iot | other | unknown</summary>
        [Required, MaxLength(30)] public string DeviceType { get; set; } = "unknown";
        /// <summary>rule | ai | admin — admin choices are never overwritten.</summary>
        [MaxLength(10)] public string TypeSource { get; set; } = "rule";
        /// <summary>A person's name for it ("Reception printer").</summary>
        [MaxLength(120)] public string? Name { get; set; }
        [MaxLength(300)] public string? OpenPorts { get; set; }
        [MaxLength(300)] public string? HttpTitle { get; set; }
        [MaxLength(500)] public string? AiNote { get; set; }
        [MaxLength(1000)] public string? Notes { get; set; }
        /// <summary>The person this device belongs to (an intranet user), if any.</summary>
        public int? OwnerUserId { get; set; }
        /// <summary>Who it belongs to, as shown: the user's name, or free text for someone without a login ("Front desk").</summary>
        [MaxLength(120)] public string? OwnerName { get; set; }
        /// <summary>Where it is ("Reception", "Warehouse office").</summary>
        [MaxLength(120)] public string? Location { get; set; }
        /// <summary>Where it plugs in, read from the Ruijie switches: switch IP and port (null = not on a managed switch's own port).</summary>
        [MaxLength(45)] public string? SwitchIp { get; set; }
        public int? SwitchPort { get; set; }
        /// <summary>e.g. "1000M/Full Duplex" for that port.</summary>
        [MaxLength(40)] public string? PortSpeed { get; set; }
        /// <summary>PoE power drawn on that port, in watts.</summary>
        public double? PoeWatts { get; set; }
        /// <summary>How many devices share that port (more than 1 = a small switch or Wi-Fi point hangs off it).</summary>
        public int? PortShared { get; set; }
        public DateTime? SwitchSeenAt { get; set; }
        public bool IsTrusted { get; set; }
        public bool IsOnline { get; set; }
        public int? LastLatencyMs { get; set; }
        public int TimesSeen { get; set; }
        public DateTime FirstSeenAt { get; set; } = DateTime.UtcNow;
        public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
        public int? FirstScanId { get; set; }
        public int? LastScanId { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("NetworkScans")]
    public class NetworkScan
    {
        public int Id { get; set; }
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime? FinishedAt { get; set; }
        [MaxLength(200)] public string Subnets { get; set; } = string.Empty;
        public int AddressesScanned { get; set; }
        public int DevicesFound { get; set; }
        public int NewDevices { get; set; }
        public int WentOffline { get; set; }
        /// <summary>running | done | failed</summary>
        [MaxLength(20)] public string Status { get; set; } = "running";
        [MaxLength(40)] public string Trigger { get; set; } = "schedule";
        [MaxLength(80)] public string? ModelName { get; set; }
        [MaxLength(1000)] public string? Error { get; set; }
        /// <summary>Internet speed test run straight after the scan (from the server's line).</summary>
        public double? DownloadMbps { get; set; }
        public double? UploadMbps { get; set; }
        public int? InternetLatencyMs { get; set; }
        [MaxLength(45)] public string? PublicIp { get; set; }
        [MaxLength(300)] public string? SpeedTestError { get; set; }
    }

    /// <summary>One device seen in one scan (history for the coming security flow: which IP, when).</summary>
    [Table("NetworkSightings")]
    public class NetworkSighting
    {
        public long Id { get; set; }
        public int DeviceId { get; set; }
        public int ScanId { get; set; }
        [Required, MaxLength(45)] public string Ip { get; set; } = string.Empty;
        public DateTime SeenAt { get; set; } = DateTime.UtcNow;
    }
}
