namespace ProjectTracker.API.Services.Integrations
{
    /// <summary>One editable value on an integration (e.g. Claude → ApiKey).</summary>
    public sealed record IntegrationField(
        string Key,                 // field key within the provider, e.g. "ApiKey"
        string Label,
        bool Secret = false,        // masked in the UI, encrypted at rest
        string? Hint = null,
        string? Placeholder = null,
        string Type = "text",       // text | url | number | bool | select
        string[]? Options = null,   // for select
        string? MustStartWith = null,
        int MinLength = 0);

    /// <summary>An external service the intranet talks to.</summary>
    public sealed record IntegrationProvider(
        string Id,                  // slug, e.g. "claude"
        string ConfigSection,       // IConfiguration section, e.g. "Claude" → keys Claude:ApiKey
        string Name,
        string Icon,
        string Description,
        string? DocsUrl,
        IReadOnlyList<IntegrationField> Fields,
        bool CanTest = true);

    /// <summary>
    /// Every external API the intranet uses, with the fields an admin can edit. Adding a provider here is
    /// all that is needed for it to appear on Admin settings → Integrations and for its values to flow
    /// through <see cref="DbSettingsConfigurationProvider"/> into <c>IConfiguration</c>.
    /// </summary>
    public static class IntegrationCatalog
    {
        public static readonly IReadOnlyList<IntegrationProvider> Providers = new List<IntegrationProvider>
        {
            new("claude", "Claude", "Claude AI (Anthropic)", "smart_toy",
                "Powers Welly chat, Shadow analysis, the project checker and document reading.",
                "https://console.anthropic.com/settings/keys",
                new IntegrationField[]
                {
                    new("ApiKey", "API key", Secret: true, Placeholder: "sk-ant-…", MustStartWith: "sk-ant-", MinLength: 40),
                    new("Model", "Model", Hint: "Model id, e.g. claude-sonnet-5-5 or claude-haiku-5-5", Placeholder: "claude-sonnet-5-5"),
                    new("Enabled", "Enabled", Type: "bool", Hint: "Turn Claude off to fall back to the local model only"),
                }),

            new("google-maps", "GoogleMaps", "Google Maps Platform", "map",
                "Geocoding, address validation, Places autocomplete and Routes for tripsheets and client locations.",
                "https://console.cloud.google.com/google/maps-apis/credentials",
                new IntegrationField[]
                {
                    new("ApiKey", "API key", Secret: true, Placeholder: "AIza…", MustStartWith: "AIza", MinLength: 30),
                }),

            new("ruijie-switches", "NetworkSwitches", "Ruijie switches", "lan",
                "Lets Cortex › Network read the Ruijie Easy-Smart switches (read-only): which port each device is on, how the switches link, and port speed and power.",
                null,
                new IntegrationField[]
                {
                    new("Password", "Switch web password", Secret: true, Hint: "The password for the switches' web page. If they differ, use the one most switches share."),
                    new("Hosts", "Switch IPs", Hint: "Optional, comma-separated. Empty = every device Cortex › Network lists as a switch.", Placeholder: "192.168.10.10, 192.168.10.18"),
                    new("Enabled", "Enabled", Type: "bool", Hint: "Turn off to stop reading the switches"),
                }),

            new("grandstream", "Pbx", "Grandstream UCM phone system", "call",
                "Live extension status and calls, and call history pulled every 5 minutes. On the UCM, give the API user this server's IP as a permitted IP.",
                null,
                new IntegrationField[]
                {
                    new("BaseUrl", "API address", Type: "url", Hint: "The UCM's HTTPS API, usually port 8089", Placeholder: "https://192.168.10.245:8089"),
                    new("Username", "API username", Placeholder: "e.g. the UCM API user"),
                    new("Password", "API password", Secret: true),
                    new("Enabled", "Enabled", Type: "bool", Hint: "Turn off to stop polling the UCM"),
                }),

            new("synology-recordings", "CallRecordings", "Synology NAS — call recordings", "storage",
                "The phone system copies its call recordings to this shared folder itself (UCM Data Sync over SFTP); every 30 minutes the intranet finds new ones and links them to their calls for playback, Whisper and Debs. Use a NAS user just for the intranet (no 2-step verification), allowed only that folder.",
                null,
                new IntegrationField[]
                {
                    new("NasUrl", "NAS address", Type: "url", Hint: "DSM's HTTPS address", Placeholder: "https://192.168.10.76:5001"),
                    new("Username", "NAS username", Placeholder: "e.g. intranet-recordings"),
                    new("Password", "NAS password", Secret: true),
                    new("Folder", "Shared folder", Hint: "The shared folder recordings go into", Placeholder: "CallRecordings"),
                    new("Enabled", "Enabled", Type: "bool", Hint: "Turn off to stop filing recordings"),
                }),

            new("cartrack", "CarTrack", "CarTrack fleet API", "local_shipping",
                "Live vehicle positions, trips, driver behaviour and camera streams for Logistics.",
                "https://fleetapi-za.cartrack.com/rest/",
                new IntegrationField[]
                {
                    new("BaseUrl", "API base URL", Type: "url", Placeholder: "https://fleetapi-za.cartrack.com/rest/"),
                    new("Username", "Username", Placeholder: "ACCE00008"),
                    new("Password", "Password / API secret", Secret: true),
                }),

            new("whatsapp", "WhatsApp", "WhatsApp Business (Meta Cloud API)", "chat",
                "Sending WhatsApp messages and receiving webhooks. Create a Meta app with the WhatsApp product and paste the details from the API Setup page.",
                "https://developers.facebook.com/apps/",
                new IntegrationField[]
                {
                    new("PhoneNumberId", "Phone number ID", Hint: "From WhatsApp → API Setup"),
                    new("BusinessAccountId", "WhatsApp Business Account ID"),
                    new("AccessToken", "Permanent access token", Secret: true, Hint: "System-user token with whatsapp_business_messaging permission", Placeholder: "EAAG…"),
                    new("VerifyToken", "Webhook verify token", Secret: true, Hint: "Any phrase you choose — Meta sends it back when verifying the webhook URL"),
                    new("AppSecret", "App secret", Secret: true, Hint: "Used to validate the X-Hub-Signature on incoming webhooks"),
                    new("ApiVersion", "Graph API version", Placeholder: "v21.0"),
                }),

            new("tfn", "TFN", "TFN fuel cards", "local_gas_station",
                "Fuel transactions, vehicles, drivers and account balances synced into Logistics.",
                "https://api.tfn.co.za",
                new IntegrationField[]
                {
                    new("BaseUrl", "API base URL", Type: "url", Placeholder: "https://api.tfn.co.za"),
                    new("Username", "Username"),
                    new("Password", "Password", Secret: true),
                    new("CustomerNumber", "Customer number", Placeholder: "01/5373"),
                    new("ApiVersion", "API version", Placeholder: "2.0"),
                }),

            new("sms", "Sms", "SMS gateway", "sms",
                "One-time codes and notifications to the client portal and drivers.",
                null,
                new IntegrationField[]
                {
                    new("Provider", "Provider", Type: "select", Options: new[] { "", "BulkSMS", "Clickatell", "SMSPortal", "Twilio", "Other" }),
                    new("ApiKey", "API key / token", Secret: true),
                    new("Username", "Username / account SID"),
                    new("Password", "Password / auth token", Secret: true),
                    new("Sender", "Sender ID / from number"),
                }),

            new("local-llm", "LocalLlm", "Local AI model (llama.cpp)", "memory",
                "The on-premise model Welly uses when Claude is off or unavailable.",
                null,
                new IntegrationField[]
                {
                    new("BaseUrl", "Server URL", Type: "url", Placeholder: "http://host.docker.internal:8090"),
                    new("Model", "Model name"),
                    new("ApiKey", "API key", Secret: true, Hint: "Only if the LLM server was started with LLM_API_KEY"),
                    new("Enabled", "Enabled", Type: "bool"),
                }),

            new("searxng", "SearXNG", "Web search (SearXNG)", "travel_explore",
                "Private web search used by Welly for lookups.",
                null,
                new IntegrationField[]
                {
                    new("BaseUrl", "Server URL", Type: "url", Placeholder: "http://searxng:8080"),
                }),

            new("email", "Email", "Outgoing email (SMTP)", "outgoing_mail",
                "The mailbox the intranet sends notifications, approvals and portal mail from.",
                null,
                new IntegrationField[]
                {
                    new("SmtpHost", "SMTP host", Placeholder: "mail.example.co.za"),
                    new("SmtpPort", "SMTP port", Type: "number", Placeholder: "465"),
                    new("SenderEmail", "Sender address"),
                    new("SenderName", "Sender name"),
                    new("SenderPassword", "Mailbox password", Secret: true),
                    new("EnableSsl", "Use SSL/TLS", Type: "bool"),
                }),

            new("clocking-device", "ClockingDevice", "Biometric clocking device", "fingerprint",
                "Shared key the clock-in machines send in the X-Device-Key header. Change it here and on the devices together.",
                null,
                new IntegrationField[]
                {
                    new("ApiKey", "Device key", Secret: true, MinLength: 12),
                },
                CanTest: false),

            new("gemini", "GeminiSettings", "Google Gemini", "auto_awesome",
                "Used for province / address inference on imports.",
                "https://aistudio.google.com/app/apikey",
                new IntegrationField[]
                {
                    new("ApiKey", "API key", Secret: true, Placeholder: "AIza…", MustStartWith: "AIza", MinLength: 30),
                },
                CanTest: false),
        };

        public static IntegrationProvider? Find(string id) =>
            Providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>IConfiguration key, e.g. "Claude:ApiKey".</summary>
        public static string ConfigKey(IntegrationProvider p, IntegrationField f) => $"{p.ConfigSection}:{f.Key}";

        /// <summary>SystemSettings row key, e.g. "Claude.ApiKey".</summary>
        public static string SettingKey(IntegrationProvider p, IntegrationField f) => $"{p.ConfigSection}.{f.Key}";

        public static string ToConfigKey(string settingKey) => settingKey.Replace('.', ':');

        public static HashSet<string> AllSettingKeys()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Providers)
                foreach (var f in p.Fields)
                    set.Add(SettingKey(p, f));
            return set;
        }
    }
}
