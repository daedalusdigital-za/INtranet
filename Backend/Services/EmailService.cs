using System.Net;
using System.Net.Mail;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace ProjectTracker.API.Services
{
    public interface IEmailService
    {
        Task<bool> SendEmailAsync(string to, string subject, string body, bool isHtml = true, List<EmailAttachment>? attachments = null);
        Task<bool> SendEmailAsync(List<string> to, string subject, string body, bool isHtml = true, List<EmailAttachment>? attachments = null, List<string>? cc = null, bool urgent = false);
        Task<EmailHealthStatus> CheckEmailHealthAsync();
        /// <summary>Human-readable reason the last SendEmailAsync on this instance failed (null if it succeeded).</summary>
        string? LastError { get; }
    }

    public class EmailAttachment
    {
        public string FileName { get; set; } = string.Empty;
        public byte[] Content { get; set; } = Array.Empty<byte>();
        public string ContentType { get; set; } = "application/octet-stream";
    }

    public class EmailHealthStatus
    {
        public bool IsHealthy { get; set; }
        public string ActiveProvider { get; set; } = "None";
        public string Message { get; set; } = string.Empty;
        public DateTime CheckedAt { get; set; } = DateTime.UtcNow;
        public List<ProviderStatus> Providers { get; set; } = new();
    }

    public class ProviderStatus
    {
        public string Name { get; set; } = string.Empty;
        public bool IsAvailable { get; set; }
        public string? Error { get; set; }
        public int ResponseTimeMs { get; set; }
    }

    public class EmailSettings
    {
        public string SmtpHost { get; set; } = "smtp.office365.com";
        public int SmtpPort { get; set; } = 587;
        public string SenderEmail { get; set; } = string.Empty;
        public string SenderName { get; set; } = "ProMed Logistics";
        public string SenderPassword { get; set; } = string.Empty;
        public bool EnableSsl { get; set; } = true;
        public bool UseDefaultCredentials { get; set; } = false;
    }

    public class FallbackEmailSettings
    {
        public string SmtpHost { get; set; } = "mail.promedtechnologies.co.za";
        public int SmtpPort { get; set; } = 465;
        public string SenderEmail { get; set; } = string.Empty;
        public string SenderName { get; set; } = "ProMed Logistics";
        public string SenderPassword { get; set; } = string.Empty;
        public bool EnableSsl { get; set; } = true;
    }

    public class EmailService : IEmailService
    {
        private readonly EmailSettings _settings;
        private readonly FallbackEmailSettings _fallbackSettings;
        private readonly ILogger<EmailService> _logger;
        private readonly IConfiguration _configuration;
        
        // Cache provider health status to avoid repeated connection tests
        private static DateTime _lastHealthCheck = DateTime.MinValue;
        private static readonly TimeSpan HealthCheckInterval = TimeSpan.FromMinutes(5);

        public EmailService(IConfiguration configuration, ILogger<EmailService> logger)
        {
            _configuration = configuration;
            _settings = new EmailSettings();
            configuration.GetSection("Email").Bind(_settings);
            
            // Load fallback settings - try FallbackEmail first, then AIEmail
            _fallbackSettings = new FallbackEmailSettings();
            var fallbackSection = configuration.GetSection("FallbackEmail");
            if (fallbackSection.Exists())
            {
                fallbackSection.Bind(_fallbackSettings);
            }
            
            // If FallbackEmail not configured, try AIEmail
            if (string.IsNullOrEmpty(_fallbackSettings.SenderEmail))
            {
                configuration.GetSection("AIEmail").Bind(_fallbackSettings);
            }
            
            // If still not configured, use defaults for own mail server
            if (string.IsNullOrEmpty(_fallbackSettings.SmtpHost))
            {
                _fallbackSettings.SmtpHost = "mail.promedtechnologies.co.za";
                _fallbackSettings.SmtpPort = 465;
            }
            
            _logger = logger;
            
            _logger.LogInformation("Email service initialized. Primary: {Primary}, Fallback: {Fallback}",
                _settings.SmtpHost, _fallbackSettings.SmtpHost);
        }

        public async Task<EmailHealthStatus> CheckEmailHealthAsync()
        {
            var status = new EmailHealthStatus();

            // Global email kill switch
            if (!_configuration.GetValue<bool>("EmailEnabled", true))
            {
                _logger.LogInformation("Email module is DISABLED via config. No SMTP/IMAP connections will be made.");
                status.IsHealthy = false;
                status.ActiveProvider = "Disabled";
                status.Message = "Email module is disabled in configuration. Set EmailEnabled=true to re-enable.";
                status.Providers.Add(new ProviderStatus { Name = "All", IsAvailable = false, Error = "Disabled by config" });
                return status;
            }
            
            // Check primary provider (Office 365)
            var primaryStatus = await TestSmtpConnectionAsync(
                "Office365",
                _settings.SmtpHost,
                _settings.SmtpPort,
                _settings.SenderEmail,
                _settings.SenderPassword,
                _settings.EnableSsl);
            status.Providers.Add(primaryStatus);
            
            // Check fallback provider (own mail server)
            var fallbackStatus = await TestSmtpConnectionAsync(
                "ProMedMail",
                _fallbackSettings.SmtpHost,
                _fallbackSettings.SmtpPort,
                _fallbackSettings.SenderEmail,
                _fallbackSettings.SenderPassword,
                _fallbackSettings.EnableSsl);
            status.Providers.Add(fallbackStatus);
            
            // Determine active provider
            if (primaryStatus.IsAvailable)
            {
                status.IsHealthy = true;
                status.ActiveProvider = "Office365";
                status.Message = "Primary email provider is working";
            }
            else if (fallbackStatus.IsAvailable)
            {
                status.IsHealthy = true;
                status.ActiveProvider = "ProMedMail";
                status.Message = "Using fallback email provider (your mail server)";
            }
            else
            {
                status.IsHealthy = false;
                status.ActiveProvider = "None";
                status.Message = "All email providers are unavailable. Check network/IP restrictions.";
            }
            
            return status;
        }

        private async Task<ProviderStatus> TestSmtpConnectionAsync(string name, string host, int port, string email, string password, bool ssl)
        {
            var status = new ProviderStatus { Name = name };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            
            try
            {
                if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
                {
                    status.IsAvailable = false;
                    status.Error = "Not configured (missing email or password)";
                    return status;
                }

                using var client = new MailKit.Net.Smtp.SmtpClient();
                client.Timeout = 10000; // 10 second timeout for health check
                
                var secureOption = ssl 
                    ? (port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls)
                    : SecureSocketOptions.None;
                
                await client.ConnectAsync(host, port, secureOption);
                await client.AuthenticateAsync(email, password);
                await client.DisconnectAsync(true);
                
                status.IsAvailable = true;
                sw.Stop();
                status.ResponseTimeMs = (int)sw.ElapsedMilliseconds;
            }
            catch (Exception ex)
            {
                status.IsAvailable = false;
                status.Error = ex.Message;
                sw.Stop();
                status.ResponseTimeMs = (int)sw.ElapsedMilliseconds;
                _logger.LogWarning("SMTP provider {Provider} unavailable: {Error}", name, ex.Message);
            }
            
            return status;
        }

        public async Task<bool> SendEmailAsync(string to, string subject, string body, bool isHtml = true, List<EmailAttachment>? attachments = null)
        {
            return await SendEmailAsync(new List<string> { to }, subject, body, isHtml, attachments);
        }

        public string? LastError { get; private set; }

        public async Task<bool> SendEmailAsync(List<string> to, string subject, string body, bool isHtml = true, List<EmailAttachment>? attachments = null, List<string>? cc = null, bool urgent = false)
        {
            LastError = null;

            // Global email kill switch
            if (!_configuration.GetValue<bool>("EmailEnabled", true))
            {
                LastError = "Email sending is disabled in configuration (EmailEnabled=false).";
                _logger.LogWarning("Email DISABLED - skipping send to {Recipients}. Subject: {Subject}", string.Join(", ", to), subject);
                return false;
            }

            // Validate addresses up front. MailboxAddress.Parse throws on a bad
            // address, which previously made BOTH providers "fail" and the user
            // was told to check the email configuration.
            var invalid = new List<string>();
            foreach (var addr in (to ?? new List<string>()).Concat(cc ?? new List<string>()))
            {
                if (string.IsNullOrWhiteSpace(addr)) continue;
                if (!MailboxAddress.TryParse(addr.Trim(), out _)) invalid.Add(addr.Trim());
            }
            if (invalid.Count > 0)
            {
                LastError = $"Invalid email address: {string.Join(", ", invalid)}";
                _logger.LogWarning("Email not sent - invalid recipient address(es): {Invalid}", string.Join(", ", invalid));
                return false;
            }
            if (to == null || to.All(string.IsNullOrWhiteSpace))
            {
                LastError = "No recipients provided.";
                return false;
            }

            var totalAttachmentBytes = attachments?.Sum(a => (long)(a.Content?.Length ?? 0)) ?? 0;
            _logger.LogInformation("Sending email to {Recipients} (cc: {Cc}) subject '{Subject}' with {Count} attachment(s), {Mb:F1} MB",
                string.Join(", ", to), cc == null ? "-" : string.Join(", ", cc), subject, attachments?.Count ?? 0, totalAttachmentBytes / 1024d / 1024d);

            // Try primary provider first, then fallback
            var errors = new List<string>();
            var primarySuccess = await TrySendWithProviderAsync(
                "Office365",
                _settings.SmtpHost,
                _settings.SmtpPort,
                _settings.SenderEmail,
                _settings.SenderName,
                _settings.SenderPassword,
                _settings.EnableSsl,
                to, subject, body, isHtml, attachments, cc, errors, urgent);
                
            if (primarySuccess)
            {
                return true;
            }
            
            _logger.LogWarning("Primary email provider failed, trying fallback...");
            
            // Try fallback provider
            var fallbackSuccess = await TrySendWithProviderAsync(
                "ProMedMail",
                _fallbackSettings.SmtpHost,
                _fallbackSettings.SmtpPort,
                _fallbackSettings.SenderEmail,
                _fallbackSettings.SenderName,
                _fallbackSettings.SenderPassword,
                _fallbackSettings.EnableSsl,
                to, subject, body, isHtml, attachments, cc, errors, urgent);
                
            if (fallbackSuccess)
            {
                return true;
            }
            
            LastError = errors.Count > 0 ? string.Join(" | ", errors.Distinct()) : "All email providers failed.";
            _logger.LogError("All email providers failed. Email not sent to {Recipients}. Reasons: {Reasons}", string.Join(", ", to), LastError);
            return false;
        }

        private async Task<bool> TrySendWithProviderAsync(
            string providerName,
            string host,
            int port,
            string senderEmail,
            string senderName,
            string password,
            bool enableSsl,
            List<string> to,
            string subject,
            string body,
            bool isHtml,
            List<EmailAttachment>? attachments,
            List<string>? cc,
            List<string> errors,
            bool urgent = false)
        {
            try
            {
                if (string.IsNullOrEmpty(senderEmail))
                {
                    _logger.LogWarning("{Provider}: Not configured (no sender email)", providerName);
                    errors.Add($"{providerName}: not configured");
                    return false;
                }

                if (string.IsNullOrEmpty(password))
                {
                    _logger.LogWarning("{Provider}: Not configured (no password)", providerName);
                    errors.Add($"{providerName}: not configured");
                    return false;
                }

                var message = new MimeMessage();
                message.From.Add(new MailboxAddress(senderName, senderEmail));
                
                foreach (var recipient in to.Where(r => !string.IsNullOrWhiteSpace(r)))
                {
                    message.To.Add(MailboxAddress.Parse(recipient.Trim()));
                }

                if (cc != null)
                {
                    foreach (var ccRecipient in cc.Where(r => !string.IsNullOrWhiteSpace(r)))
                    {
                        message.Cc.Add(MailboxAddress.Parse(ccRecipient.Trim()));
                    }
                }

                if (message.To.Count == 0)
                {
                    _logger.LogWarning("No valid recipients provided");
                    return false;
                }

                message.Subject = subject;
                if (urgent)
                {
                    // Shows as "High importance" / red flag in Outlook and other clients
                    message.Priority = MessagePriority.Urgent;
                    message.Importance = MessageImportance.High;
                    message.XPriority = XMessagePriority.Highest;
                }

                var builder = new BodyBuilder();
                if (isHtml)
                    builder.HtmlBody = body;
                else
                    builder.TextBody = body;

                // Add attachments
                if (attachments != null)
                {
                    foreach (var attachment in attachments)
                    {
                        if (attachment.Content == null || attachment.Content.Length == 0) continue;
                        if (!ContentType.TryParse(attachment.ContentType, out var ct) || ct == null)
                            ct = new ContentType("application", "octet-stream");
                        builder.Attachments.Add(attachment.FileName, attachment.Content, ct);
                    }
                }

                message.Body = builder.ToMessageBody();

                using var client = new MailKit.Net.Smtp.SmtpClient();
                client.Timeout = 30000; // 30 second timeout
                
                // Determine secure connection type
                var secureOption = enableSsl 
                    ? (port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls)
                    : SecureSocketOptions.None;
                
                await client.ConnectAsync(host, port, secureOption);
                await client.AuthenticateAsync(senderEmail, password);
                await client.SendAsync(message);
                await client.DisconnectAsync(true);
                
                _logger.LogInformation("[{Provider}] Email sent successfully to {Recipients}. Subject: {Subject}", 
                    providerName, string.Join(", ", to), subject);
                
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[{Provider}] Failed to send email via {Host}:{Port}: {Error}", providerName, host, port, ex.Message);
                errors.Add($"{providerName} ({host}:{port}): {ex.Message}");
                return false;
            }
        }
    }
}
