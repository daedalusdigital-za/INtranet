using Microsoft.Data.SqlClient;

namespace ProjectTracker.API.Services.Integrations
{
    /// <summary>
    /// Configuration source that overlays admin-entered integration settings (SystemSettings table)
    /// on top of appsettings / environment variables. Because it is just another layer in
    /// <see cref="IConfiguration"/>, every existing <c>configuration["Claude:ApiKey"]</c>,
    /// <c>["CarTrack:Password"]</c>, <c>["TFN:Username"]</c>… read picks the admin value up with no code
    /// changes, and <see cref="DbSettingsConfigurationProvider.Reload"/> pushes edits live without a restart.
    ///
    /// Mapping: configuration key <c>Claude:ApiKey</c> ⇄ SystemSettings key <c>Claude.ApiKey</c>
    /// (same convention the original Google Maps override used). Only keys listed in
    /// <see cref="IntegrationCatalog"/> are loaded, so unrelated SystemSettings rows (payroll etc.) are ignored.
    /// </summary>
    public sealed class DbSettingsConfigurationSource : IConfigurationSource
    {
        private readonly string _connectionString;
        public DbSettingsConfigurationProvider? Provider { get; private set; }

        public DbSettingsConfigurationSource(string connectionString) => _connectionString = connectionString;

        public IConfigurationProvider Build(IConfigurationBuilder builder)
            => Provider ??= new DbSettingsConfigurationProvider(_connectionString);
    }

    public sealed class DbSettingsConfigurationProvider : ConfigurationProvider
    {
        private readonly string _connectionString;
        private readonly object _gate = new();

        /// <summary>Last successful load, for the admin page / health check.</summary>
        public DateTime? LoadedAt { get; private set; }
        public string? LastError { get; private set; }

        public DbSettingsConfigurationProvider(string connectionString) => _connectionString = connectionString;

        public override void Load() => Reload();

        /// <summary>Re-reads the table and notifies IConfiguration change-token listeners.</summary>
        public void Reload()
        {
            lock (_gate)
            {
                var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var wanted = IntegrationCatalog.AllSettingKeys();
                    using var conn = new SqlConnection(_connectionString);
                    conn.Open();
                    // Table may not exist yet on a brand-new database (migrations run after configuration is built).
                    using (var probe = new SqlCommand("SELECT CASE WHEN OBJECT_ID('dbo.SystemSettings','U') IS NULL THEN 0 ELSE 1 END", conn))
                    {
                        if ((int)probe.ExecuteScalar()! == 0) { Data = data; LoadedAt = DateTime.UtcNow; LastError = null; OnReload(); return; }
                    }
                    using var cmd = new SqlCommand("SELECT [Key], [Value] FROM dbo.SystemSettings WHERE [Value] IS NOT NULL", conn);
                    using var rd = cmd.ExecuteReader();
                    while (rd.Read())
                    {
                        var key = rd.GetString(0);
                        if (!wanted.Contains(key)) continue;
                        var raw = rd.IsDBNull(1) ? null : rd.GetString(1);
                        var plain = SecretProtector.Unprotect(raw);
                        if (string.IsNullOrEmpty(plain)) continue;
                        data[IntegrationCatalog.ToConfigKey(key)] = plain;
                    }
                    LastError = null;
                }
                catch (Exception ex)
                {
                    // Never block startup on this — fall back to appsettings/env values.
                    LastError = ex.Message;
                }
                Data = data;
                LoadedAt = DateTime.UtcNow;
                OnReload();
            }
        }

        /// <summary>True when the given configuration key is currently supplied from the database.</summary>
        public bool IsFromDb(string configKey) => Data.ContainsKey(configKey);
    }
}
