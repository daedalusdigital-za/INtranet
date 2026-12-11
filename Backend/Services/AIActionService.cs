using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Hubs;
using ProjectTracker.API.Models;
using ProjectTracker.API.Models.Logistics;
using ProjectTracker.API.Services.Google;

namespace ProjectTracker.API.Services
{
    /// <summary>
    /// Represents the logged-in user's context for AI personalization
    /// </summary>
    public class ChatUserContext
    {
        public int UserId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Surname { get; set; } = string.Empty;
        public string FullName => $"{Name} {Surname}".Trim();
        public string Email { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;
        public int? DepartmentId { get; set; }
    }

    /// <summary>
    /// Result of executing an AI-requested action
    /// </summary>
    public class AIActionResult
    {
        public bool Success { get; set; }
        public string ActionType { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public int? EntityId { get; set; }
    }

    public interface IAIActionService
    {
        Task<List<AIActionResult>> ProcessActionsAsync(string aiResponse, ChatUserContext user);
        string StripActionTags(string aiResponse);
    }

    /// <summary>
    /// Detects and executes structured action tags embedded in AI responses.
    /// Actions are safe — they use existing database models and validation.
    /// 
    /// Supported action tags:
    ///   [ACTION:CREATE_TICKET] { "title": "...", "description": "...", "priority": "...", "category": "..." } [/ACTION]
    ///   [ACTION:CREATE_MEETING] { "title": "...", "date": "...", "startTime": "...", "location": "..." } [/ACTION]
    ///   [ACTION:SEND_EMAIL] { "to": "...", "subject": "...", "body": "..." } [/ACTION]
    ///   [ACTION:ASSIGN_TODO] { "title": "...", "assignedTo": "...", "dueDate": "...", "description": "...", "priority": "Normal", "category": "" } [/ACTION]
    ///   [ACTION:TRIPSHEET_GET_WAREHOUSES] {} [/ACTION]
    ///   [ACTION:TRIPSHEET_GET_INVOICES] { "warehouseId": 1, "customerFilter": "" } [/ACTION]
    ///   [ACTION:TRIPSHEET_GET_DRIVERS] {} [/ACTION]
    ///   [ACTION:TRIPSHEET_GET_VEHICLES] {} [/ACTION]
    ///   [ACTION:TRIPSHEET_PREVIEW] { "invoiceIds": [1,2,3] } [/ACTION]
    ///   [ACTION:TRIPSHEET_CREATE] { "invoiceIds": [1,2,3], "warehouseId": 1, "driverId": 1, "vehicleId": 1, "scheduledDate": "2025-01-20", "notes": "" } [/ACTION]
    ///   [ACTION:TRACK_VEHICLE] { "registration": "ABC 123 GP" } [/ACTION]
    ///   [ACTION:FLEET_STATUS] {} [/ACTION]
    ///   [ACTION:UPDATE_CUSTOMER] { "customer": "ABC001", "name": "...", "contactPerson": "...", "email": "...", "phone": "...", "address": "...", "city": "...", "province": "...", "postalCode": "..." } [/ACTION]
    ///   [ACTION:LOOKUP_ADDRESS] { "address": "123 Main St, Johannesburg" } [/ACTION]
    ///   [ACTION:EDIT_EMPLOYEE] { "employee": "John Smith", "name": "...", "surname": "...", "email": "...", "role": "...", "title": "...", "department": "..." } [/ACTION]
    ///   [ACTION:RESET_PASSWORD] { "employee": "John Smith", "newPassword": "TempPass123!" } [/ACTION]
    ///   [ACTION:SYSTEM_OVERVIEW] {} [/ACTION]
    ///   [ACTION:CREATE_ANNOUNCEMENT] { "title": "...", "content": "...", "priority": "Normal", "category": "General" } [/ACTION]
    ///   [ACTION:BACKUP_DATABASE] { "notes": "Weekly manual backup" } [/ACTION]
    ///   [ACTION:SEARCH_WEB] { "query": "current weather in Johannesburg" } [/ACTION]
    ///   [ACTION:ENQUEUE_AI_JOB] { "title": "...", "prompt": "...", "when": "overnight|now", "department": "Logistics" } [/ACTION]
    ///   [ACTION:AI_JOBS_STATUS] {} [/ACTION]
    /// </summary>
    public class AIActionService : IAIActionService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<AIActionService> _logger;

        // Regex to find action blocks in AI output — supports nested JSON with arrays
        private static readonly Regex ActionPattern = new(
            @"\[ACTION:(\w+)\]\s*(\{(?:[^{}]|\{(?:[^{}]|\{[^{}]*\})*\})*\})\s*\[/ACTION\]",
            RegexOptions.Compiled | RegexOptions.Singleline);

        // Gemma 4 sometimes falls back to its native tool-call syntax:
        //   <|tool_call>call:SEARCH_WEB {query: "...", numResults: 5}<tool_call|>
        // Keys may be unquoted. We normalise this into our [ACTION] format.
        private static readonly Regex NativeToolCallPattern = new(
            @"<\|tool_call>\s*call:\s*(\w+)\s*(\{(?:[^{}]|\{(?:[^{}]|\{[^{}]*\})*\})*\})\s*(?:<tool_call\|>|\[/ACTION\])?",
            RegexOptions.Compiled | RegexOptions.Singleline);

        private static readonly Regex BareJsonKeyPattern = new(
            @"(?<=[{,]\s*)([A-Za-z_]\w*)\s*:",
            RegexOptions.Compiled);

        /// <summary>
        /// Convert any native Gemma tool calls in <paramref name="text"/> into [ACTION:X] {json} [/ACTION] tags.
        /// </summary>
        public static string NormalizeActionSyntax(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains("<|tool_call>")) return text;
            return NativeToolCallPattern.Replace(text, m =>
            {
                var name = m.Groups[1].Value.ToUpperInvariant();
                var json = BareJsonKeyPattern.Replace(m.Groups[2].Value, "\"$1\":");
                return $"[ACTION:{name}] {json} [/ACTION]";
            });
        }

        public AIActionService(
            IServiceScopeFactory scopeFactory,
            ILogger<AIActionService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        /// <summary>
        /// Scan AI response for action tags and execute them
        /// </summary>
        public async Task<List<AIActionResult>> ProcessActionsAsync(string aiResponse, ChatUserContext user)
        {
            var results = new List<AIActionResult>();

            if (string.IsNullOrEmpty(aiResponse)) return results;

            aiResponse = NormalizeActionSyntax(aiResponse);
            var matches = ActionPattern.Matches(aiResponse);
            foreach (Match match in matches)
            {
                var actionType = match.Groups[1].Value.ToUpperInvariant();
                var jsonPayload = match.Groups[2].Value;

                _logger.LogInformation("AI Action detected: {ActionType} by user {User}", actionType, user.FullName);

                // SECURITY: the model's output is untrusted (prompt injection via documents,
                // emails, KB content). Account-changing actions must be gated on the real
                // caller's role, exactly like the equivalent REST endpoints.
                if (AdminOnlyActions.Contains(actionType) && !IsAdminRole(user.Role))
                {
                    _logger.LogWarning("AI Action {ActionType} blocked for non-admin user {UserId}", actionType, user.UserId);
                    results.Add(new AIActionResult
                    {
                        Success = false,
                        ActionType = actionType,
                        Message = "⛔ Only administrators can change user accounts or reset passwords."
                    });
                    continue;
                }

                try
                {
                    var result = actionType switch
                    {
                        "CREATE_TICKET" => await CreateTicketAsync(jsonPayload, user),
                        "CREATE_MEETING" => await CreateMeetingAsync(jsonPayload, user),
                        "SEND_EMAIL" => await SendEmailAsync(jsonPayload, user),
                        "ASSIGN_TODO" => await AssignTodoAsync(jsonPayload, user),
                        "TRIPSHEET_GET_WAREHOUSES" => await TripSheetGetWarehousesAsync(),
                        "TRIPSHEET_GET_INVOICES" => await TripSheetGetInvoicesAsync(jsonPayload),
                        "TRIPSHEET_GET_DRIVERS" => await TripSheetGetDriversAsync(),
                        "TRIPSHEET_GET_VEHICLES" => await TripSheetGetVehiclesAsync(),
                        "TRIPSHEET_PREVIEW" => await TripSheetPreviewAsync(jsonPayload),
                        "TRIPSHEET_CREATE" => await TripSheetCreateAsync(jsonPayload, user),
                        "TRACK_VEHICLE" => await TrackVehicleAsync(jsonPayload),
                        "FLEET_STATUS" => await FleetStatusAsync(),
                        "UPDATE_CUSTOMER" => await UpdateCustomerAsync(jsonPayload, user),
                        "LOOKUP_ADDRESS" => await LookupAddressAsync(jsonPayload),
                        "EDIT_EMPLOYEE" => await EditEmployeeAsync(jsonPayload, user),
                        "RESET_PASSWORD" => await ResetPasswordAsync(jsonPayload, user),
                        "SYSTEM_OVERVIEW" => await SystemOverviewAsync(),
                        "CREATE_ANNOUNCEMENT" => await CreateAnnouncementAsync(jsonPayload, user),
                        "BACKUP_DATABASE" => await BackupDatabaseAsync(jsonPayload, user),
                        "SEARCH_WEB" => await SearchWebAsync(jsonPayload),
                        "CONTROLLER_NIGHT_WATCH" => await ControllerNightWatchAsync(),
                        "CONTROLLER_MOVEMENT_HISTORY" => await ControllerMovementHistoryAsync(jsonPayload),
                        "CONTROLLER_GEOFENCES" => await ControllerGeofencesAsync(),
                        "ENQUEUE_AI_JOB" => await EnqueueAiJobAsync(jsonPayload, user),
                        "AI_JOBS_STATUS" => await AiJobsStatusAsync(user),
                        _ => new AIActionResult
                        {
                            Success = false,
                            ActionType = actionType,
                            Message = $"Unknown action type: {actionType}"
                        }
                    };

                    results.Add(result);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to execute action {ActionType}", actionType);
                    results.Add(new AIActionResult
                    {
                        Success = false,
                        ActionType = actionType,
                        Message = $"Action failed: {ex.Message}"
                    });
                }
            }

            return results;
        }

        private static readonly HashSet<string> AdminOnlyActions = new(StringComparer.OrdinalIgnoreCase)
        {
            "EDIT_EMPLOYEE", "RESET_PASSWORD"
        };

        private static bool IsAdminRole(string? role) =>
            string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(role, "Super Admin", StringComparison.OrdinalIgnoreCase);

        // True when targetRole is Super Admin but the caller is not one.
        private static bool IsSuperAdminTargetDenied(string? targetRole, string? callerRole) =>
            string.Equals(targetRole?.Trim(), "Super Admin", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(callerRole, "Super Admin", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Remove action tags from the response so the user sees clean text
        /// </summary>
        public string StripActionTags(string aiResponse)
        {
            if (string.IsNullOrEmpty(aiResponse)) return aiResponse;
            return ActionPattern.Replace(NormalizeActionSyntax(aiResponse), "").Trim();
        }

        #region Action Implementations

        private async Task<AIActionResult> CreateTicketAsync(string json, ChatUserContext user)
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var payload = JsonSerializer.Deserialize<JsonElement>(json);

            var title = payload.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
            var description = payload.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
            var priority = payload.TryGetProperty("priority", out var p) ? p.GetString() ?? "Medium" : "Medium";
            var category = payload.TryGetProperty("category", out var c) ? c.GetString() ?? "General" : "General";

            // Validate priority
            var validPriorities = new[] { "Low", "Medium", "High", "Critical" };
            if (!validPriorities.Contains(priority, StringComparer.OrdinalIgnoreCase))
                priority = "Medium";

            // Validate category
            var validCategories = new[] { "General", "IT Support", "Software", "Hardware", "Network", "Account", "Access", "Other" };
            if (!validCategories.Contains(category, StringComparer.OrdinalIgnoreCase))
                category = "General";

            if (string.IsNullOrWhiteSpace(title))
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "CREATE_TICKET",
                    Message = "Ticket title is required."
                };
            }

            var ticket = new SupportTicket
            {
                Title = title,
                Description = $"{description}\n\n[Created via Welly AI on behalf of {user.FullName}]",
                Priority = priority,
                Category = category,
                SubmittedBy = user.FullName,
                SubmittedByEmail = user.Email,
                SubmittedByUserId = user.UserId,
                Status = "Open",
                SubmittedDate = DateTime.UtcNow,
                LastUpdated = DateTime.UtcNow
            };

            context.SupportTickets.Add(ticket);
            await context.SaveChangesAsync();

            _logger.LogInformation("AI Action: Created ticket #{TicketId} '{Title}' for {User}",
                ticket.TicketId, ticket.Title, user.FullName);

            return new AIActionResult
            {
                Success = true,
                ActionType = "CREATE_TICKET",
                Message = $"✅ Support ticket **#{ticket.TicketId}** created: \"{ticket.Title}\" (Priority: {ticket.Priority})",
                EntityId = ticket.TicketId
            };
        }

        private async Task<AIActionResult> CreateMeetingAsync(string json, ChatUserContext user)
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var payload = JsonSerializer.Deserialize<JsonElement>(json);

            var title = payload.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
            var description = payload.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
            var dateStr = payload.TryGetProperty("date", out var dt) ? dt.GetString() ?? "" : "";
            var startTimeStr = payload.TryGetProperty("startTime", out var st) ? st.GetString() ?? "" : "";
            var endTimeStr = payload.TryGetProperty("endTime", out var et) ? et.GetString() ?? "" : "";
            var location = payload.TryGetProperty("location", out var loc) ? loc.GetString() ?? "Online" : "Online";

            if (string.IsNullOrWhiteSpace(title))
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "CREATE_MEETING",
                    Message = "Meeting title is required."
                };
            }

            // Parse date — accept multiple formats
            if (!DateTime.TryParse(dateStr, out var meetingDate))
            {
                // Try relative dates
                var lower = dateStr.ToLowerInvariant();
                if (lower.Contains("today"))
                    meetingDate = DateTime.Today;
                else if (lower.Contains("tomorrow"))
                    meetingDate = DateTime.Today.AddDays(1);
                else if (lower.Contains("monday"))
                    meetingDate = GetNextWeekday(DayOfWeek.Monday);
                else if (lower.Contains("tuesday"))
                    meetingDate = GetNextWeekday(DayOfWeek.Tuesday);
                else if (lower.Contains("wednesday"))
                    meetingDate = GetNextWeekday(DayOfWeek.Wednesday);
                else if (lower.Contains("thursday"))
                    meetingDate = GetNextWeekday(DayOfWeek.Thursday);
                else if (lower.Contains("friday"))
                    meetingDate = GetNextWeekday(DayOfWeek.Friday);
                else
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "CREATE_MEETING",
                        Message = $"Could not parse meeting date: \"{dateStr}\""
                    };
                }
            }

            // Parse start time
            if (!TimeSpan.TryParse(startTimeStr, out var startTime))
            {
                // Try common formats like "2pm", "14:00", "2:30 PM"
                if (DateTime.TryParse(startTimeStr, out var parsedTime))
                    startTime = parsedTime.TimeOfDay;
                else
                    startTime = new TimeSpan(9, 0, 0); // Default 9am
            }

            // Parse end time
            TimeSpan? endTime = null;
            if (!string.IsNullOrEmpty(endTimeStr) && TimeSpan.TryParse(endTimeStr, out var et2))
                endTime = et2;
            else if (!string.IsNullOrEmpty(endTimeStr) && DateTime.TryParse(endTimeStr, out var parsedEnd))
                endTime = parsedEnd.TimeOfDay;
            else
                endTime = startTime.Add(TimeSpan.FromHours(1)); // Default 1 hour

            var meeting = new Meeting
            {
                Title = title,
                Description = $"{description}\n\n[Scheduled via Welly AI on behalf of {user.FullName}]".Trim(),
                MeetingDate = meetingDate.Date,
                StartTime = startTime,
                EndTime = endTime,
                Location = location,
                OrganizerId = user.UserId,
                Status = "Confirmed",
                CreatedAt = DateTime.UtcNow
            };

            context.Meetings.Add(meeting);
            await context.SaveChangesAsync();

            _logger.LogInformation("AI Action: Created meeting #{MeetingId} '{Title}' for {User} on {Date}",
                meeting.Id, meeting.Title, user.FullName, meetingDate.ToString("yyyy-MM-dd"));

            return new AIActionResult
            {
                Success = true,
                ActionType = "CREATE_MEETING",
                Message = $"✅ Meeting **\"{meeting.Title}\"** scheduled for {meetingDate:dddd, d MMMM yyyy} at {startTime:hh\\:mm} in {location}.",
                EntityId = meeting.Id
            };
        }

        private async Task<AIActionResult> SendEmailAsync(string json, ChatUserContext user)
        {
            var payload = JsonSerializer.Deserialize<JsonElement>(json);

            var to = payload.TryGetProperty("to", out var t) ? t.GetString() ?? "" : "";
            var subject = payload.TryGetProperty("subject", out var s) ? s.GetString() ?? "" : "";
            var body = payload.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";

            if (string.IsNullOrWhiteSpace(to))
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "SEND_EMAIL",
                    Message = "Recipient email address is required."
                };
            }

            if (string.IsNullOrWhiteSpace(subject))
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "SEND_EMAIL",
                    Message = "Email subject is required."
                };
            }

            // Basic email validation
            if (!to.Contains('@') || !to.Contains('.'))
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "SEND_EMAIL",
                    Message = $"Invalid email address: \"{to}\""
                };
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

                // Global email kill switch
                if (!configuration.GetValue<bool>("EmailEnabled", true))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "SEND_EMAIL",
                        Message = "⚠️ Email module is currently disabled. The email was not sent."
                    };
                }

                // Load AI-specific email settings (separate from logistics email)
                var smtpHost = configuration["AIEmail:SmtpHost"] ?? "mail.promedtechnologies.co.za";
                var smtpPort = int.TryParse(configuration["AIEmail:SmtpPort"], out var port) ? port : 465;
                var senderEmail = configuration["AIEmail:SenderEmail"] ?? "ai@promedtechnologies.co.za";

                // SECURITY: the model's output is untrusted — a prompt injected through a
                // document, email or KB article could ask it to mail data out. Only a single
                // recipient on an internal domain (or the requesting user) is allowed.
                // Extra domains: AIEmail:AllowedRecipientDomains (comma-separated).
                if (!IsAllowedAiRecipient(to, user.Email, senderEmail, configuration["AIEmail:AllowedRecipientDomains"]))
                {
                    _logger.LogWarning("AI Action: SEND_EMAIL to '{To}' blocked for {User} (external recipient)", to, user.FullName);
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "SEND_EMAIL",
                        Message = $"⛔ Welly can only send email to a single internal address. \"{to}\" is not allowed — please send external emails yourself."
                    };
                }
                var senderName = configuration["AIEmail:SenderName"] ?? "Welly - ProMed AI Assistant";
                var senderPassword = configuration["AIEmail:SenderPassword"] ?? "";
                var enableSsl = bool.TryParse(configuration["AIEmail:EnableSsl"], out var ssl) ? ssl : true;

                // Build HTML email body with professional formatting
                var htmlBody = $@"
<div style=""font-family: 'Segoe UI', Arial, sans-serif; max-width: 600px; margin: 0 auto;"">
    <div style=""background: linear-gradient(135deg, #667eea 0%, #764ba2 100%); padding: 20px 30px; border-radius: 8px 8px 0 0;"">
        <h2 style=""color: white; margin: 0; font-size: 18px;"">📧 Message from ProMed Technologies</h2>
    </div>
    <div style=""padding: 25px 30px; background: #ffffff; border: 1px solid #e5e7eb; border-top: none;"">
        {System.Net.WebUtility.HtmlEncode(body).Replace("\n", "<br/>")}
    </div>
    <div style=""padding: 15px 30px; background: #f9fafb; border: 1px solid #e5e7eb; border-top: none; border-radius: 0 0 8px 8px; font-size: 12px; color: #6b7280;"">
        <p style=""margin: 0;"">Sent via <strong>Welly AI Assistant</strong> on behalf of <strong>{user.FullName}</strong> ({user.Email})</p>
        <p style=""margin: 4px 0 0 0;"">ProMed Technologies • <a href=""mailto:{user.Email}"" style=""color: #667eea;"">{user.Email}</a></p>
    </div>
</div>";

                using var message = new System.Net.Mail.MailMessage();
                message.From = new System.Net.Mail.MailAddress(senderEmail, senderName);
                message.To.Add(to.Trim());
                message.Subject = subject;
                message.Body = htmlBody;
                message.IsBodyHtml = true;

                // Add Reply-To as the requesting user so replies go back to them
                message.ReplyToList.Add(new System.Net.Mail.MailAddress(user.Email, user.FullName));

                using var client = new System.Net.Mail.SmtpClient(smtpHost, smtpPort);
                client.EnableSsl = enableSsl;
                client.UseDefaultCredentials = false;
                client.Credentials = new System.Net.NetworkCredential(senderEmail, senderPassword);

                await client.SendMailAsync(message);

                _logger.LogInformation("AI Action: Sent email to '{To}' subject '{Subject}' on behalf of {User}",
                    to, subject, user.FullName);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "SEND_EMAIL",
                    Message = $"✅ Email sent to **{to}** with subject \"{subject}\"."
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AI Action: Failed to send email to '{To}' for {User}", to, user.FullName);
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "SEND_EMAIL",
                    Message = $"Failed to send email: {ex.Message}"
                };
            }
        }

        // One address only, on the AI sender's domain, the requesting user's domain, a
        // configured extra domain, or the requesting user's own address.
        private static bool IsAllowedAiRecipient(string to, string userEmail, string senderEmail, string? extraDomains)
        {
            var trimmed = to.Trim();
            if (trimmed.IndexOfAny(new[] { ',', ';' }) >= 0) return false;

            System.Net.Mail.MailAddress address;
            try { address = new System.Net.Mail.MailAddress(trimmed); }
            catch (FormatException) { return false; }

            if (string.Equals(address.Address, userEmail, StringComparison.OrdinalIgnoreCase)) return true;

            static string DomainOf(string email) => email.Contains('@') ? email[(email.LastIndexOf('@') + 1)..] : string.Empty;

            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { DomainOf(senderEmail), DomainOf(userEmail) };
            foreach (var d in (extraDomains ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                allowed.Add(d.TrimStart('@'));
            allowed.Remove(string.Empty);

            return allowed.Contains(address.Host);
        }

        private static DateTime GetNextWeekday(DayOfWeek day)
        {
            var today = DateTime.Today;
            var daysUntil = ((int)day - (int)today.DayOfWeek + 7) % 7;
            if (daysUntil == 0) daysUntil = 7; // Next week if today
            return today.AddDays(daysUntil);
        }

        private async Task<AIActionResult> AssignTodoAsync(string json, ChatUserContext user)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                var payload = JsonSerializer.Deserialize<JsonElement>(json);

                var title = payload.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                var description = payload.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                var assignedTo = payload.TryGetProperty("assignedTo", out var a) ? a.GetString() ?? "" : "";
                var dueDateStr = payload.TryGetProperty("dueDate", out var dd) ? dd.GetString() ?? "" : "";
                var priority = payload.TryGetProperty("priority", out var p) ? p.GetString() ?? "Normal" : "Normal";
                var category = payload.TryGetProperty("category", out var c) ? c.GetString() : null;

                if (string.IsNullOrWhiteSpace(title))
                {
                    return new AIActionResult { Success = false, ActionType = "ASSIGN_TODO", Message = "Task title is required." };
                }

                if (string.IsNullOrWhiteSpace(assignedTo))
                {
                    return new AIActionResult { Success = false, ActionType = "ASSIGN_TODO", Message = "Please specify who to assign this task to (name or email)." };
                }

                // Validate priority
                var validPriorities = new[] { "Low", "Normal", "High", "Urgent" };
                if (!validPriorities.Contains(priority, StringComparer.OrdinalIgnoreCase))
                    priority = "Normal";

                // Resolve assignedTo — search by name or email
                var lowerSearch = assignedTo.ToLower();
                var assignee = await context.Users
                    .Where(u => u.IsActive)
                    .Where(u => u.Email.ToLower() == lowerSearch
                        || (u.Name + " " + u.Surname).ToLower().Contains(lowerSearch)
                        || u.Name.ToLower() == lowerSearch
                        || u.Surname.ToLower() == lowerSearch)
                    .FirstOrDefaultAsync();

                if (assignee == null)
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "ASSIGN_TODO",
                        Message = $"Could not find an active employee matching \"{assignedTo}\". Please check the name or email and try again."
                    };
                }

                // Parse due date
                DateTime dueDate;
                if (!DateTime.TryParse(dueDateStr, out dueDate))
                {
                    var lower = dueDateStr.ToLowerInvariant();
                    if (lower.Contains("today"))
                        dueDate = DateTime.Today;
                    else if (lower.Contains("tomorrow"))
                        dueDate = DateTime.Today.AddDays(1);
                    else if (lower.Contains("monday"))
                        dueDate = GetNextWeekday(DayOfWeek.Monday);
                    else if (lower.Contains("tuesday"))
                        dueDate = GetNextWeekday(DayOfWeek.Tuesday);
                    else if (lower.Contains("wednesday"))
                        dueDate = GetNextWeekday(DayOfWeek.Wednesday);
                    else if (lower.Contains("thursday"))
                        dueDate = GetNextWeekday(DayOfWeek.Thursday);
                    else if (lower.Contains("friday"))
                        dueDate = GetNextWeekday(DayOfWeek.Friday);
                    else
                        dueDate = DateTime.Today.AddDays(1); // Default to tomorrow
                }

                // Create the TodoTask
                var task = new TodoTask
                {
                    Title = title,
                    Description = !string.IsNullOrWhiteSpace(description)
                        ? $"{description}\n\n[Assigned via Welly AI by {user.FullName}]"
                        : $"[Assigned via Welly AI by {user.FullName}]",
                    DueDate = dueDate.Date,
                    CreatedByUserId = user.UserId,
                    AssignedToUserId = assignee.UserId,
                    Priority = priority,
                    Category = category,
                    Status = assignee.UserId == user.UserId ? "Accepted" : "Pending",
                    CreatedAt = DateTime.UtcNow
                };

                context.TodoTasks.Add(task);
                await context.SaveChangesAsync();

                // Create notification if assigned to someone else
                if (assignee.UserId != user.UserId)
                {
                    var notification = new TodoNotification
                    {
                        TodoTaskId = task.Id,
                        UserId = assignee.UserId,
                        NotificationType = "TaskAssigned",
                        Message = $"{user.FullName} assigned you a task: {task.Title}",
                        CreatedAt = DateTime.UtcNow
                    };

                    context.TodoNotifications.Add(notification);
                    await context.SaveChangesAsync();

                    // Send real-time notification via SignalR
                    try
                    {
                        var hubContext = scope.ServiceProvider.GetService<IHubContext<ChatHub>>();
                        if (hubContext != null)
                        {
                            await hubContext.Clients.Group($"user_{assignee.UserId}")
                                .SendAsync("TodoNotification", new
                                {
                                    notification.Id,
                                    notification.TodoTaskId,
                                    TaskTitle = task.Title,
                                    notification.NotificationType,
                                    notification.Message,
                                    AssignedByUserName = user.FullName,
                                    notification.CreatedAt
                                });
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to send SignalR todo notification for task {TaskId}", task.Id);
                    }
                }

                var assigneeName = $"{assignee.Name} {assignee.Surname}".Trim();
                var selfAssigned = assignee.UserId == user.UserId;

                _logger.LogInformation("AI Action: Created todo #{TaskId} '{Title}' assigned to {Assignee} by {Creator}",
                    task.Id, task.Title, assigneeName, user.FullName);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "ASSIGN_TODO",
                    Message = selfAssigned
                        ? $"✅ Todo **\"{task.Title}\"** created for yourself, due {dueDate:dddd, d MMMM yyyy} (Priority: {priority})"
                        : $"✅ Todo **\"{task.Title}\"** assigned to **{assigneeName}**, due {dueDate:dddd, d MMMM yyyy} (Priority: {priority}). They'll receive a notification.",
                    EntityId = task.Id
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to assign todo via AI");
                return new AIActionResult { Success = false, ActionType = "ASSIGN_TODO", Message = $"Failed to create todo: {ex.Message}" };
            }
        }

        #endregion

        #region TripSheet Workflow Actions

        private async Task<AIActionResult> TripSheetGetWarehousesAsync()
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var workflow = scope.ServiceProvider.GetRequiredService<ITripSheetWorkflowService>();
                var data = await workflow.GetWarehousesAsync();

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "TRIPSHEET_GET_WAREHOUSES",
                    Message = data
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get warehouses for TripSheet workflow");
                return new AIActionResult { Success = false, ActionType = "TRIPSHEET_GET_WAREHOUSES", Message = $"Failed to load warehouses: {ex.Message}" };
            }
        }

        private async Task<AIActionResult> TripSheetGetInvoicesAsync(string json)
        {
            try
            {
                var payload = JsonSerializer.Deserialize<JsonElement>(json);
                int? warehouseId = payload.TryGetProperty("warehouseId", out var wh) && wh.ValueKind == JsonValueKind.Number ? wh.GetInt32() : null;
                string? customerFilter = payload.TryGetProperty("customerFilter", out var cf) ? cf.GetString() : null;
                int limit = payload.TryGetProperty("limit", out var lm) && lm.ValueKind == JsonValueKind.Number ? lm.GetInt32() : 50;

                using var scope = _scopeFactory.CreateScope();
                var workflow = scope.ServiceProvider.GetRequiredService<ITripSheetWorkflowService>();
                var data = await workflow.GetPendingInvoicesAsync(warehouseId, customerFilter, limit);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "TRIPSHEET_GET_INVOICES",
                    Message = data
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get pending invoices for TripSheet workflow");
                return new AIActionResult { Success = false, ActionType = "TRIPSHEET_GET_INVOICES", Message = $"Failed to load invoices: {ex.Message}" };
            }
        }

        private async Task<AIActionResult> TripSheetGetDriversAsync()
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var workflow = scope.ServiceProvider.GetRequiredService<ITripSheetWorkflowService>();
                var data = await workflow.GetAvailableDriversAsync();

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "TRIPSHEET_GET_DRIVERS",
                    Message = data
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get drivers for TripSheet workflow");
                return new AIActionResult { Success = false, ActionType = "TRIPSHEET_GET_DRIVERS", Message = $"Failed to load drivers: {ex.Message}" };
            }
        }

        private async Task<AIActionResult> TripSheetGetVehiclesAsync()
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var workflow = scope.ServiceProvider.GetRequiredService<ITripSheetWorkflowService>();
                var data = await workflow.GetAvailableVehiclesAsync();

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "TRIPSHEET_GET_VEHICLES",
                    Message = data
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get vehicles for TripSheet workflow");
                return new AIActionResult { Success = false, ActionType = "TRIPSHEET_GET_VEHICLES", Message = $"Failed to load vehicles: {ex.Message}" };
            }
        }

        private async Task<AIActionResult> TripSheetPreviewAsync(string json)
        {
            try
            {
                var payload = JsonSerializer.Deserialize<JsonElement>(json);
                var invoiceIds = new List<int>();
                if (payload.TryGetProperty("invoiceIds", out var idsEl) && idsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var id in idsEl.EnumerateArray())
                    {
                        if (id.ValueKind == JsonValueKind.Number)
                            invoiceIds.Add(id.GetInt32());
                    }
                }

                if (!invoiceIds.Any())
                    return new AIActionResult { Success = false, ActionType = "TRIPSHEET_PREVIEW", Message = "No invoice IDs provided for preview." };

                using var scope = _scopeFactory.CreateScope();
                var workflow = scope.ServiceProvider.GetRequiredService<ITripSheetWorkflowService>();
                var data = await workflow.GetInvoiceSummaryAsync(invoiceIds);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "TRIPSHEET_PREVIEW",
                    Message = data
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate TripSheet preview");
                return new AIActionResult { Success = false, ActionType = "TRIPSHEET_PREVIEW", Message = $"Failed to generate preview: {ex.Message}" };
            }
        }

        private async Task<AIActionResult> TripSheetCreateAsync(string json, ChatUserContext user)
        {
            try
            {
                var payload = JsonSerializer.Deserialize<JsonElement>(json);

                var invoiceIds = new List<int>();
                if (payload.TryGetProperty("invoiceIds", out var idsEl) && idsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var id in idsEl.EnumerateArray())
                    {
                        if (id.ValueKind == JsonValueKind.Number)
                            invoiceIds.Add(id.GetInt32());
                    }
                }

                if (!invoiceIds.Any())
                    return new AIActionResult { Success = false, ActionType = "TRIPSHEET_CREATE", Message = "No invoice IDs provided. Cannot create TripSheet without invoices." };

                int? warehouseId = payload.TryGetProperty("warehouseId", out var wh) && wh.ValueKind == JsonValueKind.Number ? wh.GetInt32() : null;
                int? driverId = payload.TryGetProperty("driverId", out var dr) && dr.ValueKind == JsonValueKind.Number ? dr.GetInt32() : null;
                int? vehicleId = payload.TryGetProperty("vehicleId", out var vh) && vh.ValueKind == JsonValueKind.Number ? vh.GetInt32() : null;
                DateTime? scheduledDate = payload.TryGetProperty("scheduledDate", out var sd) && sd.ValueKind == JsonValueKind.String
                    ? DateTime.TryParse(sd.GetString(), out var dt) ? dt : null : null;
                string? notes = payload.TryGetProperty("notes", out var n) ? n.GetString() : null;

                using var scope = _scopeFactory.CreateScope();
                var workflow = scope.ServiceProvider.GetRequiredService<ITripSheetWorkflowService>();
                var result = await workflow.CreateTripSheetAsync(invoiceIds, warehouseId, driverId, vehicleId, scheduledDate, notes, user);

                return new AIActionResult
                {
                    Success = result.Success,
                    ActionType = "TRIPSHEET_CREATE",
                    Message = result.Message,
                    EntityId = result.TripSheetId
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create TripSheet via AI workflow");
                return new AIActionResult { Success = false, ActionType = "TRIPSHEET_CREATE", Message = $"Failed to create TripSheet: {ex.Message}" };
            }
        }

        #endregion

        #region Vehicle Tracking Actions

        private async Task<AIActionResult> TrackVehicleAsync(string json)
        {
            try
            {
                var payload = JsonSerializer.Deserialize<JsonElement>(json);
                var registration = payload.TryGetProperty("registration", out var r) ? r.GetString() ?? "" : "";

                if (string.IsNullOrWhiteSpace(registration))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "TRACK_VEHICLE",
                        Message = "Vehicle registration number is required. Please provide the registration plate (e.g. ABC 123 GP)."
                    };
                }

                using var scope = _scopeFactory.CreateScope();
                var cartrackService = scope.ServiceProvider.GetRequiredService<ICarTrackService>();

                // Get all vehicle locations from CarTrack
                var allVehicles = await cartrackService.GetAllVehicleLocationsAsync();

                if (!allVehicles.Any())
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "TRACK_VEHICLE",
                        Message = "Unable to reach the CarTrack tracking system at this time. Please try again in a moment."
                    };
                }

                // Normalize search: remove spaces, dashes, dots for flexible matching
                var searchNorm = registration.Replace(" ", "").Replace("-", "").Replace(".", "").ToUpperInvariant();

                // Try exact match on registration first, then fuzzy
                var vehicle = allVehicles.FirstOrDefault(v =>
                    v.RegistrationNumber != null &&
                    v.RegistrationNumber.Replace(" ", "").Replace("-", "").Replace(".", "").ToUpperInvariant() == searchNorm);

                // If no exact match, try contains match
                if (vehicle == null)
                {
                    vehicle = allVehicles.FirstOrDefault(v =>
                        v.RegistrationNumber != null &&
                        v.RegistrationNumber.Replace(" ", "").Replace("-", "").Replace(".", "").ToUpperInvariant().Contains(searchNorm));
                }

                // Also try matching on vehicle name
                if (vehicle == null)
                {
                    vehicle = allVehicles.FirstOrDefault(v =>
                        v.VehicleName != null &&
                        v.VehicleName.Replace(" ", "").Replace("-", "").Replace(".", "").ToUpperInvariant().Contains(searchNorm));
                }

                if (vehicle == null)
                {
                    // Provide helpful list of available registrations
                    var availableRegs = allVehicles
                        .Where(v => !string.IsNullOrEmpty(v.RegistrationNumber))
                        .Select(v => v.RegistrationNumber)
                        .Take(15)
                        .ToList();

                    var regList = availableRegs.Any()
                        ? $" Available vehicles: {string.Join(", ", availableRegs)}"
                        : "";

                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "TRACK_VEHICLE",
                        Message = $"Vehicle with registration \"{registration}\" was not found in the CarTrack system.{regList}"
                    };
                }

                // Build a rich response
                var statusEmoji = vehicle.Status?.ToLower() switch
                {
                    "moving" => "🟢",
                    "idling" => "🟡",
                    "stopped" => "🔴",
                    "offline" => "⚫",
                    _ => "⚪"
                };

                var statusLabel = vehicle.Status?.ToLower() switch
                {
                    "moving" => "Moving",
                    "idling" => "Idling (engine on, stationary)",
                    "stopped" => "Stationary (engine off)",
                    "offline" => "Offline (no signal)",
                    _ => vehicle.Status ?? "Unknown"
                };

                var lines = new List<string>
                {
                    $"**🚛 Vehicle: {vehicle.RegistrationNumber ?? vehicle.VehicleName}**",
                    $"",
                    $"| Detail | Info |",
                    $"|--------|------|",
                    $"| **Status** | {statusEmoji} {statusLabel} |"
                };

                if (vehicle.Location != null)
                {
                    lines.Add($"| **Location** | {vehicle.Location.Address} |");
                    lines.Add($"| **Coordinates** | {vehicle.Location.Latitude:F6}, {vehicle.Location.Longitude:F6} |");
                }

                lines.Add($"| **Speed** | {vehicle.Speed:F0} km/h |");

                if (!string.IsNullOrEmpty(vehicle.CurrentDriverName))
                {
                    lines.Add($"| **Driver** | {vehicle.CurrentDriverName} |");
                }

                if (vehicle.LastUpdate.HasValue)
                {
                    var ago = DateTime.UtcNow - vehicle.LastUpdate.Value;
                    var agoText = ago.TotalMinutes < 1 ? "just now" :
                                  ago.TotalMinutes < 60 ? $"{ago.TotalMinutes:F0} min ago" :
                                  ago.TotalHours < 24 ? $"{ago.TotalHours:F0} hours ago" :
                                  $"{ago.TotalDays:F0} days ago";
                    lines.Add($"| **Last Update** | {vehicle.LastUpdate.Value:yyyy-MM-dd HH:mm} ({agoText}) |");
                }

                // Also persist the location update to our local DB
                try
                {
                    var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var regNorm = vehicle.RegistrationNumber?.Replace(" ", "").Replace("-", "").ToUpperInvariant();
                    var dbVehicle = await context.Vehicles
                        .FirstOrDefaultAsync(v => v.RegistrationNumber.Replace(" ", "").Replace("-", "").ToUpper() == regNorm);
                    if (dbVehicle != null && vehicle.Location != null)
                    {
                        dbVehicle.LastKnownLatitude = (decimal)vehicle.Location.Latitude;
                        dbVehicle.LastKnownLongitude = (decimal)vehicle.Location.Longitude;
                        dbVehicle.LastKnownAddress = vehicle.Location.Address;
                        dbVehicle.LastLocationUpdate = vehicle.LastUpdate ?? DateTime.UtcNow;
                        dbVehicle.LastKnownStatus = vehicle.Status;
                        await context.SaveChangesAsync();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to persist vehicle location update for {Reg}", vehicle.RegistrationNumber);
                }

                _logger.LogInformation("AI Action: Tracked vehicle {Reg} — Status: {Status}, Location: {Address}",
                    vehicle.RegistrationNumber, vehicle.Status, vehicle.Location?.Address);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "TRACK_VEHICLE",
                    Message = string.Join("\n", lines)
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to track vehicle via AI");
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "TRACK_VEHICLE",
                    Message = $"Failed to track vehicle: {ex.Message}"
                };
            }
        }

        private async Task<AIActionResult> FleetStatusAsync()
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var cartrackService = scope.ServiceProvider.GetRequiredService<ICarTrackService>();

                var status = await cartrackService.GetFleetStatusAsync();

                if (status.TotalVehicles == 0)
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "FLEET_STATUS",
                        Message = "Unable to reach the CarTrack tracking system or no vehicles are registered. Please try again in a moment."
                    };
                }

                var lines = new List<string>
                {
                    $"**📊 Fleet Status Overview** (as of {DateTime.Now:HH:mm})",
                    $"",
                    $"| Status | Count |",
                    $"|--------|-------|",
                    $"| 🟢 Moving | {status.VehiclesMoving} |",
                    $"| 🟡 Idling | {status.VehiclesIdling} |",
                    $"| 🔴 Stopped | {status.VehiclesStopped} |",
                    $"| ⚫ Offline | {status.VehiclesOffline} |",
                    $"| **Total** | **{status.TotalVehicles}** |"
                };

                // Add a summary of moving vehicles if any
                if (status.Vehicles != null && status.Vehicles.Any())
                {
                    var moving = status.Vehicles.Where(v => v.Status == "moving").ToList();
                    if (moving.Any())
                    {
                        lines.Add($"");
                        lines.Add($"**🟢 Moving Vehicles:**");
                        foreach (var v in moving.Take(10))
                        {
                            var driver = !string.IsNullOrEmpty(v.CurrentDriverName) ? $" ({v.CurrentDriverName})" : "";
                            var address = v.Location?.Address ?? "Unknown";
                            lines.Add($"- **{v.RegistrationNumber}**{driver} — {v.Speed:F0} km/h near {address}");
                        }
                        if (moving.Count > 10)
                            lines.Add($"- ...and {moving.Count - 10} more");
                    }

                    var stopped = status.Vehicles.Where(v => v.Status == "stopped").ToList();
                    if (stopped.Any())
                    {
                        lines.Add($"");
                        lines.Add($"**🔴 Stationary Vehicles:**");
                        foreach (var v in stopped.Take(10))
                        {
                            var driver = !string.IsNullOrEmpty(v.CurrentDriverName) ? $" ({v.CurrentDriverName})" : "";
                            var address = v.Location?.Address ?? "Unknown";
                            lines.Add($"- **{v.RegistrationNumber}**{driver} — at {address}");
                        }
                        if (stopped.Count > 10)
                            lines.Add($"- ...and {stopped.Count - 10} more");
                    }
                }

                _logger.LogInformation("AI Action: Fleet status — {Total} vehicles, {Moving} moving, {Stopped} stopped",
                    status.TotalVehicles, status.VehiclesMoving, status.VehiclesStopped);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "FLEET_STATUS",
                    Message = string.Join("\n", lines)
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get fleet status via AI");
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "FLEET_STATUS",
                    Message = $"Failed to get fleet status: {ex.Message}"
                };
            }
        }

        // ── Controller (night watch / curfew monitoring) ──────────────────────────────────
        private const int CurfewStartHour = 18;
        private const int CurfewEndHour = 5;

        private static bool IsWithinCurfew(int hour) =>
            CurfewStartHour > CurfewEndHour ? (hour >= CurfewStartHour || hour < CurfewEndHour)
                                            : (hour >= CurfewStartHour && hour < CurfewEndHour);

        private static double HaversineMeters(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 6371000;
            double dLat = (lat2 - lat1) * Math.PI / 180, dLon = (lon2 - lon1) * Math.PI / 180;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                       Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return R * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        }

        private async Task<AIActionResult> ControllerNightWatchAsync()
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var cartrack = scope.ServiceProvider.GetRequiredService<ICarTrackService>();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                var nowSast = DateTime.UtcNow.AddHours(2);
                var inCurfew = IsWithinCurfew(nowSast.Hour);
                var fleet = await cartrack.GetFleetStatusAsync();
                var zones = await db.Geofences.Where(g => g.IsActive && (g.Type == "Parking" || g.Type == "Depot")).ToListAsync();

                int moving = 0, parked = 0, idling = 0, offline = 0, alerts = 0, breaches = 0;
                var alertLines = new List<string>();
                var breachLines = new List<string>();

                foreach (var v in fleet.Vehicles)
                {
                    var reg = v.RegistrationNumber ?? v.VehicleName ?? v.VehicleId;
                    var lat = v.Location?.Latitude ?? 0; var lng = v.Location?.Longitude ?? 0;
                    var isMoving = v.Status == "moving" || v.Speed > 3;

                    bool outside = false; string? nearest = null; double nearestDist = double.MaxValue;
                    if (zones.Count > 0 && lat != 0 && lng != 0)
                    {
                        outside = true;
                        foreach (var z in zones)
                        {
                            var d = HaversineMeters(lat, lng, (double)z.Latitude, (double)z.Longitude);
                            if (d < nearestDist) { nearestDist = d; nearest = z.Name; }
                            if (d <= z.RadiusMeters) { outside = false; break; }
                        }
                    }

                    if (v.Status == "offline") offline++;
                    else if (isMoving)
                    {
                        moving++;
                        if (inCurfew)
                        {
                            alerts++;
                            alertLines.Add($"- **{reg}**{(string.IsNullOrEmpty(v.CurrentDriverName) ? "" : $" ({v.CurrentDriverName})")} — {v.Speed:F0} km/h near {v.Location?.Address ?? "unknown"}");
                        }
                    }
                    else if (v.Status == "idling") idling++;
                    else parked++;

                    if (inCurfew && outside)
                    {
                        breaches++;
                        breachLines.Add($"- **{reg}** — {Math.Round(nearestDist / 1000, 1)} km from {nearest ?? "nearest zone"} ({v.Location?.Address ?? "unknown"})");
                    }
                }

                var lines = new List<string>
                {
                    $"**🌙 Controller Night Watch** (as of {nowSast:HH:mm} SAST) — curfew {CurfewStartHour:00}:00–{CurfewEndHour:00}:00, currently **{(inCurfew ? "IN CURFEW" : "outside curfew")}**",
                    "",
                    "| Metric | Count |",
                    "|---|---|",
                    $"| Total vehicles | {fleet.TotalVehicles} |",
                    $"| 🟢 Moving | {moving} |",
                    $"| 🟡 Idling | {idling} |",
                    $"| 🅿️ Parked | {parked} |",
                    $"| ⚫ Offline | {offline} |",
                    $"| 🚨 Curfew movement alerts | {alerts} |",
                    $"| 📍 Geofence breaches | {breaches} |",
                    $"| Parking/depot zones configured | {zones.Count} |"
                };
                if (alertLines.Count > 0) { lines.Add(""); lines.Add("**🚨 Moving during curfew:**"); lines.AddRange(alertLines.Take(15)); }
                if (breachLines.Count > 0) { lines.Add(""); lines.Add("**📍 Outside parking geofence:**"); lines.AddRange(breachLines.Take(15)); }
                if (!inCurfew) lines.Add("\n_Alerts and breaches are only raised during curfew hours._");

                return new AIActionResult { Success = true, ActionType = "CONTROLLER_NIGHT_WATCH", Message = string.Join("\n", lines) };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed CONTROLLER_NIGHT_WATCH");
                return new AIActionResult { Success = false, ActionType = "CONTROLLER_NIGHT_WATCH", Message = $"Failed to load night watch: {ex.Message}" };
            }
        }

        private async Task<AIActionResult> ControllerMovementHistoryAsync(string json)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var cartrack = scope.ServiceProvider.GetRequiredService<ICarTrackService>();

                DateTime day = DateTime.UtcNow.AddHours(2).Date;
                string? registration = null; bool curfewOnly = true;
                if (!string.IsNullOrWhiteSpace(json))
                {
                    var p = JsonSerializer.Deserialize<JsonElement>(json);
                    if (p.TryGetProperty("date", out var d) && d.ValueKind == JsonValueKind.String)
                    {
                        var s = d.GetString()!.Trim().ToLowerInvariant();
                        if (s == "yesterday") day = day.AddDays(-1);
                        else if (s != "today" && DateTime.TryParse(s, out var parsed)) day = parsed.Date;
                    }
                    if (p.TryGetProperty("registration", out var r) && r.ValueKind == JsonValueKind.String) registration = r.GetString();
                    if (p.TryGetProperty("curfewOnly", out var c) && (c.ValueKind == JsonValueKind.True || c.ValueKind == JsonValueKind.False)) curfewOnly = c.GetBoolean();
                }

                var from = curfewOnly ? day.AddHours(CurfewStartHour) : day;
                var to = curfewOnly ? day.AddDays(1).AddHours(CurfewEndHour) : day.AddDays(1).AddSeconds(-1);

                var trips = await cartrack.GetAllTripsAsync(from, to);
                if (!string.IsNullOrWhiteSpace(registration))
                {
                    var needle = registration.Replace(" ", "");
                    trips = trips.Where(t => (t.Registration ?? "").Replace(" ", "").Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
                }

                var byVehicle = trips.GroupBy(t => t.Registration ?? "?")
                    .Select(g => new
                    {
                        Reg = g.Key,
                        Trips = g.Count(),
                        Km = Math.Round(g.Sum(x => x.TripDistance) / 1000.0, 1),
                        MaxSpeed = Math.Round(g.Max(x => x.MaxSpeed)),
                        Harsh = g.Sum(x => x.HarshBrakingEvents + x.HarshCorneringEvents + x.HarshAccelerationEvents),
                        First = g.Min(x => x.StartTimestamp),
                        Last = g.Max(x => x.EndTimestamp)
                    })
                    .OrderByDescending(x => x.Km).ToList();

                var lines = new List<string>
                {
                    $"**🗂️ Movement History — {day:ddd dd MMM yyyy}** ({(curfewOnly ? $"curfew window {CurfewStartHour:00}:00–{CurfewEndHour:00}:00 next day" : "full day")}{(registration != null ? $", vehicle {registration}" : "")})",
                    $"Trips: **{trips.Count}** · Vehicles that moved: **{byVehicle.Count}** · Total: **{Math.Round(trips.Sum(t => t.TripDistance) / 1000.0, 1)} km**"
                };
                if (byVehicle.Count > 0)
                {
                    lines.Add("");
                    lines.Add("| Vehicle | Trips | Km | Max km/h | Harsh events | First move | Last move |");
                    lines.Add("|---|---|---|---|---|---|---|");
                    foreach (var v in byVehicle.Take(25))
                        lines.Add($"| {v.Reg} | {v.Trips} | {v.Km} | {v.MaxSpeed} | {v.Harsh} | {v.First} | {v.Last} |");
                    if (byVehicle.Count > 25) lines.Add($"_…and {byVehicle.Count - 25} more vehicles_");

                    if (!string.IsNullOrWhiteSpace(registration))
                    {
                        lines.Add("");
                        lines.Add("**Trips:**");
                        foreach (var t in trips.OrderBy(t => t.StartTimestamp).Take(20))
                            lines.Add($"- {t.StartTimestamp} → {t.EndTimestamp}: {t.StartLocation} → {t.EndLocation} ({Math.Round(t.TripDistance / 1000.0, 1)} km, max {Math.Round(t.MaxSpeed)} km/h)");
                    }
                }
                else lines.Add("\nNo movement recorded in this window.");

                return new AIActionResult { Success = true, ActionType = "CONTROLLER_MOVEMENT_HISTORY", Message = string.Join("\n", lines) };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed CONTROLLER_MOVEMENT_HISTORY");
                return new AIActionResult { Success = false, ActionType = "CONTROLLER_MOVEMENT_HISTORY", Message = $"Failed to load movement history: {ex.Message}" };
            }
        }

        private async Task<AIActionResult> ControllerGeofencesAsync()
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var zones = await db.Geofences.OrderBy(g => g.Type).ThenBy(g => g.Name).ToListAsync();

                if (zones.Count == 0)
                    return new AIActionResult { Success = true, ActionType = "CONTROLLER_GEOFENCES", Message = "No geofence zones are configured yet." };

                var lines = new List<string>
                {
                    $"**📍 Geofence Zones** ({zones.Count(z => z.IsActive)} active of {zones.Count})",
                    "",
                    "| Zone | Type | Region | Radius | Location | Active |",
                    "|---|---|---|---|---|---|"
                };
                foreach (var z in zones)
                    lines.Add($"| {z.Name} | {z.Type} | {z.Region ?? "-"} | {z.RadiusMeters} m | {z.Latitude:F5}, {z.Longitude:F5} | {(z.IsActive ? "✅" : "❌")} |");

                return new AIActionResult { Success = true, ActionType = "CONTROLLER_GEOFENCES", Message = string.Join("\n", lines) };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed CONTROLLER_GEOFENCES");
                return new AIActionResult { Success = false, ActionType = "CONTROLLER_GEOFENCES", Message = $"Failed to load geofences: {ex.Message}" };
            }
        }

        #endregion

        #region Customer Management Actions

        private async Task<AIActionResult> UpdateCustomerAsync(string json, ChatUserContext user)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                var customerSearch = root.TryGetProperty("customer", out var cs) ? cs.GetString() ?? "" : "";

                if (string.IsNullOrWhiteSpace(customerSearch))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "UPDATE_CUSTOMER",
                        Message = "Customer name or code is required. Please specify which customer to update."
                    };
                }

                using var scope = _scopeFactory.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                // Search by code first, then by name (fuzzy)
                var customer = await context.LogisticsCustomers
                    .FirstOrDefaultAsync(c => c.CustomerCode == customerSearch);

                if (customer == null)
                {
                    // Try exact name match
                    customer = await context.LogisticsCustomers
                        .FirstOrDefaultAsync(c => c.Name.ToLower() == customerSearch.ToLower());
                }

                if (customer == null)
                {
                    // Fuzzy name search — contains match
                    var searchLower = customerSearch.ToLower();
                    customer = await context.LogisticsCustomers
                        .Where(c => c.Name.ToLower().Contains(searchLower) ||
                                    (c.ShortName != null && c.ShortName.ToLower().Contains(searchLower)))
                        .FirstOrDefaultAsync();
                }

                if (customer == null)
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "UPDATE_CUSTOMER",
                        Message = $"Could not find a customer matching \"{customerSearch}\". Please check the name or customer code and try again."
                    };
                }

                // Track what was changed
                var changes = new List<string>();

                // Update fields only if provided
                if (root.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString()))
                {
                    var oldVal = customer.Name;
                    customer.Name = nameEl.GetString()!;
                    changes.Add($"Name: {oldVal} → {customer.Name}");
                }

                if (root.TryGetProperty("shortName", out var shortNameEl) && !string.IsNullOrWhiteSpace(shortNameEl.GetString()))
                {
                    customer.ShortName = shortNameEl.GetString()!;
                    changes.Add($"Short Name → {customer.ShortName}");
                }

                if (root.TryGetProperty("contactPerson", out var contactEl) && !string.IsNullOrWhiteSpace(contactEl.GetString()))
                {
                    customer.ContactPerson = contactEl.GetString()!;
                    changes.Add($"Contact Person → {customer.ContactPerson}");
                }

                if (root.TryGetProperty("email", out var emailEl) && !string.IsNullOrWhiteSpace(emailEl.GetString()))
                {
                    customer.Email = emailEl.GetString()!;
                    changes.Add($"Email → {customer.Email}");
                }

                if (root.TryGetProperty("phone", out var phoneEl) && !string.IsNullOrWhiteSpace(phoneEl.GetString()))
                {
                    customer.PhoneNumber = phoneEl.GetString()!;
                    changes.Add($"Phone → {customer.PhoneNumber}");
                }

                if (root.TryGetProperty("mobile", out var mobileEl) && !string.IsNullOrWhiteSpace(mobileEl.GetString()))
                {
                    customer.MobileNumber = mobileEl.GetString()!;
                    changes.Add($"Mobile → {customer.MobileNumber}");
                }

                if (root.TryGetProperty("fax", out var faxEl) && !string.IsNullOrWhiteSpace(faxEl.GetString()))
                {
                    customer.Fax = faxEl.GetString()!;
                    changes.Add($"Fax → {customer.Fax}");
                }

                if (root.TryGetProperty("vatNumber", out var vatEl) && !string.IsNullOrWhiteSpace(vatEl.GetString()))
                {
                    customer.VatNumber = vatEl.GetString()!;
                    changes.Add($"VAT Number → {customer.VatNumber}");
                }

                // Address fields
                bool addressChanged = false;
                string? newAddress = null;

                if (root.TryGetProperty("address", out var addrEl) && !string.IsNullOrWhiteSpace(addrEl.GetString()))
                {
                    newAddress = addrEl.GetString()!;
                    customer.PhysicalAddress = newAddress;
                    customer.Address = newAddress;
                    addressChanged = true;
                    changes.Add($"Address → {newAddress}");
                }

                if (root.TryGetProperty("city", out var cityEl) && !string.IsNullOrWhiteSpace(cityEl.GetString()))
                {
                    customer.City = cityEl.GetString()!;
                    addressChanged = true;
                    changes.Add($"City → {customer.City}");
                }

                if (root.TryGetProperty("province", out var provEl) && !string.IsNullOrWhiteSpace(provEl.GetString()))
                {
                    customer.Province = provEl.GetString()!;
                    changes.Add($"Province → {customer.Province}");
                }

                if (root.TryGetProperty("postalCode", out var pcEl) && !string.IsNullOrWhiteSpace(pcEl.GetString()))
                {
                    customer.PostalCode = pcEl.GetString()!;
                    changes.Add($"Postal Code → {customer.PostalCode}");
                }

                if (root.TryGetProperty("country", out var countryEl) && !string.IsNullOrWhiteSpace(countryEl.GetString()))
                {
                    customer.Country = countryEl.GetString()!;
                    changes.Add($"Country → {customer.Country}");
                }

                // Delivery address fields
                if (root.TryGetProperty("deliveryAddress", out var delAddrEl) && !string.IsNullOrWhiteSpace(delAddrEl.GetString()))
                {
                    customer.DeliveryAddress = delAddrEl.GetString()!;
                    changes.Add($"Delivery Address → {customer.DeliveryAddress}");
                }

                if (root.TryGetProperty("deliveryCity", out var delCityEl) && !string.IsNullOrWhiteSpace(delCityEl.GetString()))
                {
                    customer.DeliveryCity = delCityEl.GetString()!;
                    changes.Add($"Delivery City → {customer.DeliveryCity}");
                }

                if (root.TryGetProperty("deliveryProvince", out var delProvEl) && !string.IsNullOrWhiteSpace(delProvEl.GetString()))
                {
                    customer.DeliveryProvince = delProvEl.GetString()!;
                    changes.Add($"Delivery Province → {customer.DeliveryProvince}");
                }

                if (root.TryGetProperty("deliveryPostalCode", out var delPcEl) && !string.IsNullOrWhiteSpace(delPcEl.GetString()))
                {
                    customer.DeliveryPostalCode = delPcEl.GetString()!;
                    changes.Add($"Delivery Postal Code → {customer.DeliveryPostalCode}");
                }

                // Payment / credit
                if (root.TryGetProperty("paymentTerms", out var ptEl) && !string.IsNullOrWhiteSpace(ptEl.GetString()))
                {
                    customer.PaymentTerms = ptEl.GetString()!;
                    changes.Add($"Payment Terms → {customer.PaymentTerms}");
                }

                if (root.TryGetProperty("creditLimit", out var clEl))
                {
                    if (clEl.TryGetDecimal(out var creditLimit))
                    {
                        customer.CreditLimit = creditLimit;
                        changes.Add($"Credit Limit → R{creditLimit:N2}");
                    }
                }

                if (changes.Count == 0)
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "UPDATE_CUSTOMER",
                        Message = $"No changes specified for **{customer.Name}** ({customer.CustomerCode}). Please tell me what you'd like to update."
                    };
                }

                // Auto-geocode if address was changed
                if (addressChanged)
                {
                    try
                    {
                        var geocodingService = scope.ServiceProvider.GetRequiredService<GeocodingService>();
                        var fullAddress = $"{customer.PhysicalAddress ?? customer.Address}, {customer.City}, {customer.Province}, {customer.PostalCode}".Trim(' ', ',');
                        var geoResult = await geocodingService.GeocodeAddressAsync(fullAddress);

                        if (geoResult.Success)
                        {
                            customer.Latitude = geoResult.Latitude;
                            customer.Longitude = geoResult.Longitude;
                            customer.GooglePlaceId = geoResult.PlaceId;
                            customer.AddressVerified = true;
                            customer.AddressVerifiedAt = DateTime.UtcNow;

                            // Fill in missing city/province from geocoding
                            if (string.IsNullOrEmpty(customer.City) && !string.IsNullOrEmpty(geoResult.City))
                                customer.City = geoResult.City;
                            if (string.IsNullOrEmpty(customer.Province) && !string.IsNullOrEmpty(geoResult.Province))
                                customer.Province = geoResult.Province;
                            if (string.IsNullOrEmpty(customer.PostalCode) && !string.IsNullOrEmpty(geoResult.PostalCode))
                                customer.PostalCode = geoResult.PostalCode;

                            changes.Add($"📍 GPS → {geoResult.Latitude:F6}, {geoResult.Longitude:F6} (verified via Google)");
                        }
                        else
                        {
                            customer.AddressVerified = false;
                            changes.Add($"⚠️ Address could not be verified: {geoResult.Error}");
                        }
                    }
                    catch (Exception geoEx)
                    {
                        _logger.LogWarning(geoEx, "Geocoding failed for customer {Id} address update", customer.Id);
                        changes.Add("⚠️ Address geocoding failed — GPS coordinates not updated");
                    }
                }

                customer.UpdatedAt = DateTime.UtcNow;
                await context.SaveChangesAsync();

                var changeList = string.Join("\n", changes.Select(c => $"- {c}"));
                _logger.LogInformation("AI Action: Updated customer {Code} ({Name}) by {User} — {Count} changes",
                    customer.CustomerCode, customer.Name, user.FullName, changes.Count);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "UPDATE_CUSTOMER",
                    EntityId = customer.Id,
                    Message = $"✅ Updated **{customer.Name}** ({customer.CustomerCode}):\n{changeList}"
                };
            }
            catch (JsonException)
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "UPDATE_CUSTOMER",
                    Message = "Invalid data format. Please try again with the correct customer details."
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update customer via AI");
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "UPDATE_CUSTOMER",
                    Message = $"Failed to update customer: {ex.Message}"
                };
            }
        }

        private async Task<AIActionResult> LookupAddressAsync(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                var address = root.TryGetProperty("address", out var addrEl) ? addrEl.GetString() ?? "" : "";

                if (string.IsNullOrWhiteSpace(address))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "LOOKUP_ADDRESS",
                        Message = "Please provide an address to look up."
                    };
                }

                using var scope = _scopeFactory.CreateScope();
                var geocodingService = scope.ServiceProvider.GetRequiredService<GeocodingService>();
                var result = await geocodingService.GeocodeAddressAsync(address);

                if (!result.Success)
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "LOOKUP_ADDRESS",
                        Message = $"Could not find that address: {result.Error}"
                    };
                }

                var lines = new List<string>
                {
                    $"**📍 Address Lookup Result**",
                    $"",
                    $"| Field | Value |",
                    $"|-------|-------|",
                    $"| Formatted Address | {result.FormattedAddress} |",
                    $"| Street | {result.StreetNumber} {result.Route} |",
                    $"| Suburb | {result.Suburb ?? "—"} |",
                    $"| City | {result.City ?? "—"} |",
                    $"| Province | {result.Province ?? "—"} |",
                    $"| Postal Code | {result.PostalCode ?? "—"} |",
                    $"| Country | {result.Country ?? "—"} |",
                    $"| GPS | {result.Latitude:F6}, {result.Longitude:F6} |",
                    $"| Google Place ID | {result.PlaceId} |"
                };

                _logger.LogInformation("AI Action: Address lookup for '{Address}' → {FormattedAddress}",
                    address, result.FormattedAddress);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "LOOKUP_ADDRESS",
                    Message = string.Join("\n", lines)
                };
            }
            catch (JsonException)
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "LOOKUP_ADDRESS",
                    Message = "Invalid data format for address lookup."
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to lookup address via AI");
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "LOOKUP_ADDRESS",
                    Message = $"Failed to look up address: {ex.Message}"
                };
            }
        }

        #endregion

        #region Admin / Employee Management Actions

        private async Task<AIActionResult> EditEmployeeAsync(string json, ChatUserContext user)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                var employeeSearch = root.TryGetProperty("employee", out var es) ? es.GetString() ?? "" : "";

                if (string.IsNullOrWhiteSpace(employeeSearch))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "EDIT_EMPLOYEE",
                        Message = "Please specify the employee's name or email to edit."
                    };
                }

                using var scope = _scopeFactory.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                // Search by email first, then by name (fuzzy)
                var searchLower = employeeSearch.ToLower().Trim();
                var userEntity = await context.Users
                    .Include(u => u.Department)
                    .FirstOrDefaultAsync(u => u.Email.ToLower() == searchLower);

                if (userEntity == null)
                {
                    // Exact full name match
                    userEntity = await context.Users
                        .Include(u => u.Department)
                        .FirstOrDefaultAsync(u => (u.Name + " " + u.Surname).ToLower() == searchLower);
                }

                if (userEntity == null)
                {
                    // Fuzzy — contains on name or surname
                    userEntity = await context.Users
                        .Include(u => u.Department)
                        .Where(u => u.Name.ToLower().Contains(searchLower) ||
                                    u.Surname.ToLower().Contains(searchLower) ||
                                    (u.Name + " " + u.Surname).ToLower().Contains(searchLower))
                        .FirstOrDefaultAsync();
                }

                if (userEntity == null)
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "EDIT_EMPLOYEE",
                        Message = $"Could not find an employee matching \"{employeeSearch}\". Please check the name or email."
                    };
                }

                if (IsSuperAdminTargetDenied(userEntity.Role, user.Role))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "EDIT_EMPLOYEE",
                        Message = "⛔ Only a Super Admin can modify a Super Admin account."
                    };
                }

                var changes = new List<string>();

                if (root.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString()))
                {
                    var oldVal = userEntity.Name;
                    userEntity.Name = nameEl.GetString()!;
                    changes.Add($"First Name: {oldVal} → {userEntity.Name}");
                }

                if (root.TryGetProperty("surname", out var surnameEl) && !string.IsNullOrWhiteSpace(surnameEl.GetString()))
                {
                    var oldVal = userEntity.Surname;
                    userEntity.Surname = surnameEl.GetString()!;
                    changes.Add($"Surname: {oldVal} → {userEntity.Surname}");
                }

                if (root.TryGetProperty("email", out var emailEl) && !string.IsNullOrWhiteSpace(emailEl.GetString()))
                {
                    var newEmail = emailEl.GetString()!;
                    // Check for duplicates
                    if (await context.Users.AnyAsync(u => u.Email.ToLower() == newEmail.ToLower() && u.UserId != userEntity.UserId))
                    {
                        return new AIActionResult
                        {
                            Success = false,
                            ActionType = "EDIT_EMPLOYEE",
                            Message = $"The email \"{newEmail}\" is already in use by another user."
                        };
                    }
                    var oldVal = userEntity.Email;
                    userEntity.Email = newEmail;
                    changes.Add($"Email: {oldVal} → {newEmail}");
                }

                if (root.TryGetProperty("role", out var roleEl) && !string.IsNullOrWhiteSpace(roleEl.GetString()))
                {
                    var newRole = roleEl.GetString()!;
                    // Normalize common role values
                    var roleMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "admin", "Admin" }, { "administrator", "Admin" },
                        { "manager", "Manager" }, { "mgr", "Manager" },
                        { "employee", "Employee" }, { "staff", "Employee" }, { "user", "Employee" }
                    };
                    if (roleMap.TryGetValue(newRole, out var mapped)) newRole = mapped;

                    if (IsSuperAdminTargetDenied(newRole, user.Role))
                    {
                        return new AIActionResult
                        {
                            Success = false,
                            ActionType = "EDIT_EMPLOYEE",
                            Message = "⛔ Only a Super Admin can grant the Super Admin role."
                        };
                    }

                    var oldVal = userEntity.Role;
                    userEntity.Role = newRole;
                    changes.Add($"Role: {oldVal} → {newRole}");
                }

                if (root.TryGetProperty("title", out var titleEl) && !string.IsNullOrWhiteSpace(titleEl.GetString()))
                {
                    var oldVal = userEntity.Title ?? "—";
                    userEntity.Title = titleEl.GetString()!;
                    changes.Add($"Job Title: {oldVal} → {userEntity.Title}");
                }

                if (root.TryGetProperty("department", out var deptEl) && !string.IsNullOrWhiteSpace(deptEl.GetString()))
                {
                    var deptName = deptEl.GetString()!;
                    var department = await context.Departments
                        .FirstOrDefaultAsync(d => d.Name.ToLower() == deptName.ToLower());

                    if (department == null)
                    {
                        // Fuzzy search
                        department = await context.Departments
                            .FirstOrDefaultAsync(d => d.Name.ToLower().Contains(deptName.ToLower()));
                    }

                    if (department != null)
                    {
                        var oldDept = userEntity.Department?.Name ?? "None";
                        userEntity.DepartmentId = department.DepartmentId;
                        changes.Add($"Department: {oldDept} → {department.Name}");
                    }
                    else
                    {
                        changes.Add($"⚠️ Department \"{deptName}\" not found — skipped");
                    }
                }

                if (root.TryGetProperty("isActive", out var activeEl))
                {
                    bool? isActive = null;
                    if (activeEl.ValueKind == JsonValueKind.True) isActive = true;
                    else if (activeEl.ValueKind == JsonValueKind.False) isActive = false;
                    else if (activeEl.ValueKind == JsonValueKind.String)
                    {
                        var val = activeEl.GetString()?.ToLower();
                        if (val == "true" || val == "yes" || val == "active") isActive = true;
                        else if (val == "false" || val == "no" || val == "inactive") isActive = false;
                    }

                    if (isActive.HasValue)
                    {
                        var oldVal = userEntity.IsActive ? "Active" : "Inactive";
                        userEntity.IsActive = isActive.Value;
                        changes.Add($"Status: {oldVal} → {(isActive.Value ? "Active" : "Inactive")}");
                    }
                }

                if (root.TryGetProperty("birthday", out var bdayEl) && !string.IsNullOrWhiteSpace(bdayEl.GetString()))
                {
                    if (DateTime.TryParse(bdayEl.GetString(), out var birthday))
                    {
                        userEntity.Birthday = birthday;
                        changes.Add($"Birthday → {birthday:dd MMM yyyy}");
                    }
                }

                if (changes.Count == 0)
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "EDIT_EMPLOYEE",
                        Message = $"No changes specified for **{userEntity.FullName}** ({userEntity.Email}). Please tell me what you'd like to update."
                    };
                }

                userEntity.UpdatedAt = DateTime.UtcNow;
                await context.SaveChangesAsync();

                var changeList = string.Join("\n", changes.Select(c => $"- {c}"));
                _logger.LogInformation("AI Action: Edited employee {UserId} ({Name}) by {Admin} — {Count} changes",
                    userEntity.UserId, userEntity.FullName, user.FullName, changes.Count);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "EDIT_EMPLOYEE",
                    EntityId = userEntity.UserId,
                    Message = $"✅ Updated **{userEntity.FullName}** ({userEntity.Email}):\n{changeList}"
                };
            }
            catch (JsonException)
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "EDIT_EMPLOYEE",
                    Message = "Invalid data format. Please try again."
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to edit employee via AI");
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "EDIT_EMPLOYEE",
                    Message = $"Failed to edit employee: {ex.Message}"
                };
            }
        }

        private async Task<AIActionResult> ResetPasswordAsync(string json, ChatUserContext user)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                var employeeSearch = root.TryGetProperty("employee", out var es) ? es.GetString() ?? "" : "";
                var newPassword = root.TryGetProperty("newPassword", out var pw) ? pw.GetString() ?? "" : "";

                if (string.IsNullOrWhiteSpace(employeeSearch))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "RESET_PASSWORD",
                        Message = "Please specify the employee's name or email."
                    };
                }

                // Generate a secure temp password if none provided
                if (string.IsNullOrWhiteSpace(newPassword))
                {
                    newPassword = GenerateTempPassword();
                }

                using var scope = _scopeFactory.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                var searchLower = employeeSearch.ToLower().Trim();
                var userEntity = await context.Users
                    .FirstOrDefaultAsync(u => u.Email.ToLower() == searchLower);

                if (userEntity == null)
                {
                    userEntity = await context.Users
                        .FirstOrDefaultAsync(u => (u.Name + " " + u.Surname).ToLower() == searchLower);
                }

                if (userEntity == null)
                {
                    userEntity = await context.Users
                        .Where(u => u.Name.ToLower().Contains(searchLower) ||
                                    u.Surname.ToLower().Contains(searchLower) ||
                                    (u.Name + " " + u.Surname).ToLower().Contains(searchLower))
                        .FirstOrDefaultAsync();
                }

                if (userEntity == null)
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "RESET_PASSWORD",
                        Message = $"Could not find an employee matching \"{employeeSearch}\"."
                    };
                }

                if (IsSuperAdminTargetDenied(userEntity.Role, user.Role))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "RESET_PASSWORD",
                        Message = "⛔ Only a Super Admin can reset a Super Admin's password."
                    };
                }

                userEntity.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
                userEntity.UpdatedAt = DateTime.UtcNow;
                await context.SaveChangesAsync();

                _logger.LogInformation("AI Action: Password reset for user {UserId} ({Email}) by {Admin}",
                    userEntity.UserId, userEntity.Email, user.FullName);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "RESET_PASSWORD",
                    EntityId = userEntity.UserId,
                    Message = $"🔑 Password reset for **{userEntity.FullName}** ({userEntity.Email}).\n\nNew temporary password: `{newPassword}`\n\n⚠️ Please share this securely and ask them to change it on first login."
                };
            }
            catch (JsonException)
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "RESET_PASSWORD",
                    Message = "Invalid data format for password reset."
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to reset password via AI");
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "RESET_PASSWORD",
                    Message = $"Failed to reset password: {ex.Message}"
                };
            }
        }

        private static string GenerateTempPassword()
        {
            const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
            const string lower = "abcdefghjkmnpqrstuvwxyz";
            const string digits = "23456789";
            const string special = "!@#$%";

            var rng = new Random();
            var chars = new char[12];
            chars[0] = upper[rng.Next(upper.Length)];
            chars[1] = lower[rng.Next(lower.Length)];
            chars[2] = digits[rng.Next(digits.Length)];
            chars[3] = special[rng.Next(special.Length)];

            var all = upper + lower + digits + special;
            for (int i = 4; i < 12; i++)
                chars[i] = all[rng.Next(all.Length)];

            // Shuffle
            for (int i = chars.Length - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (chars[i], chars[j]) = (chars[j], chars[i]);
            }

            return new string(chars);
        }

        private async Task<AIActionResult> SystemOverviewAsync()
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                // Gather all counts in parallel
                var usersTotal = await context.Users.CountAsync();
                var usersActive = await context.Users.CountAsync(u => u.IsActive);
                var departments = await context.Departments.CountAsync();
                var customers = await context.LogisticsCustomers.CountAsync();

                var ticketsTotal = await context.SupportTickets.CountAsync();
                var ticketsOpen = await context.SupportTickets.CountAsync(t => t.Status == "Open");
                var ticketsInProgress = await context.SupportTickets.CountAsync(t => t.Status == "InProgress");
                var ticketsResolved = await context.SupportTickets.CountAsync(t => t.Status == "Resolved");

                var loadsTotal = await context.Loads.CountAsync();
                var loadsActive = await context.Loads.CountAsync(l => l.Status == "InTransit" || l.Status == "Assigned");
                var loadsPending = await context.Loads.CountAsync(l => l.Status == "Available");

                var meetings = await context.Meetings.CountAsync(m => m.MeetingDate >= DateTime.Today);
                var announcements = await context.Announcements.CountAsync(a => a.IsActive);

                var todosTotal = await context.TodoTasks.CountAsync();
                var todosPending = await context.TodoTasks.CountAsync(t => t.Status == "Pending" || t.Status == "InProgress");

                var vehicles = await context.Vehicles.CountAsync();
                var drivers = await context.Drivers.CountAsync();
                var warehouses = await context.Warehouses.CountAsync();

                var lines = new List<string>
                {
                    $"**📊 System Overview** (as of {DateTime.Now:dd MMM yyyy, HH:mm})",
                    $"",
                    $"### 👥 People",
                    $"| Metric | Count |",
                    $"|--------|-------|",
                    $"| Total Users | {usersTotal} |",
                    $"| Active Users | {usersActive} |",
                    $"| Inactive Users | {usersTotal - usersActive} |",
                    $"| Departments | {departments} |",
                    $"",
                    $"### 🏢 Customers",
                    $"| Metric | Count |",
                    $"|--------|-------|",
                    $"| Total Customers | {customers} |",
                    $"",
                    $"### 🎫 Support Tickets",
                    $"| Status | Count |",
                    $"|--------|-------|",
                    $"| Open | {ticketsOpen} |",
                    $"| In Progress | {ticketsInProgress} |",
                    $"| Resolved | {ticketsResolved} |",
                    $"| Total | {ticketsTotal} |",
                    $"",
                    $"### 🚛 Logistics",
                    $"| Metric | Count |",
                    $"|--------|-------|",
                    $"| Active Loads | {loadsActive} |",
                    $"| Pending Loads | {loadsPending} |",
                    $"| Total Loads | {loadsTotal} |",
                    $"| Vehicles | {vehicles} |",
                    $"| Drivers | {drivers} |",
                    $"| Warehouses | {warehouses} |",
                    $"",
                    $"### 📋 Tasks & Activities",
                    $"| Metric | Count |",
                    $"|--------|-------|",
                    $"| Pending Todos | {todosPending} |",
                    $"| Total Todos | {todosTotal} |",
                    $"| Upcoming Meetings | {meetings} |",
                    $"| Active Announcements | {announcements} |"
                };

                _logger.LogInformation("AI Action: System overview requested — {Users} users, {Customers} customers, {Tickets} tickets",
                    usersTotal, customers, ticketsTotal);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "SYSTEM_OVERVIEW",
                    Message = string.Join("\n", lines)
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate system overview");
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "SYSTEM_OVERVIEW",
                    Message = $"Failed to generate system overview: {ex.Message}"
                };
            }
        }

        #endregion

        #region Announcement Actions

        private async Task<AIActionResult> CreateAnnouncementAsync(string json, ChatUserContext user)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                var title = root.TryGetProperty("title", out var titleEl) ? titleEl.GetString() ?? "" : "";
                var content = root.TryGetProperty("content", out var contentEl) ? contentEl.GetString() ?? "" : "";
                var priority = root.TryGetProperty("priority", out var prioEl) ? prioEl.GetString() ?? "Normal" : "Normal";
                var category = root.TryGetProperty("category", out var catEl) ? catEl.GetString() : null;

                if (string.IsNullOrWhiteSpace(title))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "CREATE_ANNOUNCEMENT",
                        Message = "A title is required for the announcement."
                    };
                }

                if (string.IsNullOrWhiteSpace(content))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "CREATE_ANNOUNCEMENT",
                        Message = "Content is required for the announcement."
                    };
                }

                // Normalize priority
                var validPriorities = new[] { "Low", "Normal", "High", "Urgent" };
                if (!validPriorities.Contains(priority, StringComparer.OrdinalIgnoreCase))
                    priority = "Normal";
                priority = validPriorities.First(p => p.Equals(priority, StringComparison.OrdinalIgnoreCase));

                // Parse optional expiry
                DateTime? expiresAt = null;
                if (root.TryGetProperty("expiresAt", out var expEl) && !string.IsNullOrWhiteSpace(expEl.GetString()))
                {
                    if (DateTime.TryParse(expEl.GetString(), out var parsed))
                        expiresAt = parsed;
                }
                if (root.TryGetProperty("expiresInDays", out var expDaysEl))
                {
                    if (expDaysEl.TryGetInt32(out var days) && days > 0)
                        expiresAt = DateTime.UtcNow.AddDays(days);
                }

                using var scope = _scopeFactory.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                var announcement = new Announcement
                {
                    Title = title,
                    Content = content,
                    Priority = priority,
                    Category = category,
                    CreatedByUserId = user.UserId,
                    ExpiresAt = expiresAt,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow
                };

                context.Announcements.Add(announcement);
                await context.SaveChangesAsync();

                // Send real-time notification via SignalR
                try
                {
                    var hubContext = scope.ServiceProvider.GetService<IHubContext<ChatHub>>();
                    if (hubContext != null)
                    {
                        await hubContext.Clients.All.SendAsync("AnnouncementCreated", new
                        {
                            announcementId = announcement.AnnouncementId,
                            title = announcement.Title,
                            priority = announcement.Priority,
                            createdBy = user.FullName
                        });
                    }
                }
                catch (Exception hubEx)
                {
                    _logger.LogWarning(hubEx, "Failed to send announcement SignalR notification");
                }

                var priorityIcon = priority switch
                {
                    "Urgent" => "🔴",
                    "High" => "🟠",
                    "Normal" => "🟢",
                    "Low" => "⚪",
                    _ => "🟢"
                };

                var expiryText = expiresAt.HasValue ? $"\n- Expires: {expiresAt.Value:dd MMM yyyy}" : "";
                var categoryText = !string.IsNullOrEmpty(category) ? $"\n- Category: {category}" : "";

                _logger.LogInformation("AI Action: Announcement created '{Title}' by {User} (Priority: {Priority})",
                    title, user.FullName, priority);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "CREATE_ANNOUNCEMENT",
                    EntityId = announcement.AnnouncementId,
                    Message = $"{priorityIcon} Announcement published!\n\n**{title}**\n\n{content}\n\n- Priority: {priority}\n- Posted by: {user.FullName}{categoryText}{expiryText}"
                };
            }
            catch (JsonException)
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "CREATE_ANNOUNCEMENT",
                    Message = "Invalid data format for announcement."
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create announcement via AI");
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "CREATE_ANNOUNCEMENT",
                    Message = $"Failed to create announcement: {ex.Message}"
                };
            }
        }

        #endregion

        #region Database Backup Actions

        private async Task<AIActionResult> BackupDatabaseAsync(string json, ChatUserContext user)
        {
            try
            {
                // Only Admins and Managers can trigger backups
                if (!user.Role.Contains("Admin", StringComparison.OrdinalIgnoreCase) &&
                    !user.Role.Equals("Manager", StringComparison.OrdinalIgnoreCase))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "BACKUP_DATABASE",
                        Message = "⛔ Only administrators and managers can trigger database backups."
                    };
                }

                // Parse optional notes
                var notes = "";
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    notes = root.TryGetProperty("notes", out var n) ? n.GetString() ?? "" : "";
                }
                catch { /* empty payload is fine */ }

                using var scope = _scopeFactory.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var backupFileName = $"ProjectTrackerDB_{timestamp}.bak";
                var containerBackupPath = $"/var/opt/mssql/backup/{backupFileName}";

                _logger.LogInformation("AI Action: Database backup requested by {User} (Role: {Role})",
                    user.FullName, user.Role);

                // Ensure the backup directory exists inside the SQL container
                await context.Database.ExecuteSqlRawAsync(
                    "EXEC xp_create_subdir N'/var/opt/mssql/backup'");

                // Execute the BACKUP DATABASE command via raw SQL
                var backupSql = $@"
                    BACKUP DATABASE [ProjectTrackerDB]
                    TO DISK = N'{containerBackupPath}'
                    WITH FORMAT, INIT,
                    NAME = N'ProjectTrackerDB-Full-{timestamp}',
                    SKIP, NOREWIND, NOUNLOAD, STATS = 10";

                // BACKUP DATABASE can take a while — use a generous timeout
                var conn = context.Database.GetDbConnection();
                var wasOpen = conn.State == System.Data.ConnectionState.Open;
                if (!wasOpen) await conn.OpenAsync();

                try
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = backupSql;
                    cmd.CommandTimeout = 300; // 5 minutes
                    await cmd.ExecuteNonQueryAsync();
                }
                finally
                {
                    if (!wasOpen) await conn.CloseAsync();
                }

                // Query backup metadata from msdb to confirm and get size
                double backupSizeMB = 0;
                try
                {
                    var sizeSql = @"
                        SELECT TOP 1
                            CAST(bs.backup_size / 1048576.0 AS DECIMAL(10,2)) AS SizeMB
                        FROM msdb.dbo.backupset bs
                        WHERE bs.database_name = 'ProjectTrackerDB'
                        ORDER BY bs.backup_finish_date DESC";

                    if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
                    using var sizeCmd = conn.CreateCommand();
                    sizeCmd.CommandText = sizeSql;
                    sizeCmd.CommandTimeout = 30;
                    var result = await sizeCmd.ExecuteScalarAsync();
                    if (result != null && result != DBNull.Value)
                        backupSizeMB = Convert.ToDouble(result);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not query backup size from msdb");
                }

                // Get recent backup history
                var recentBackups = new List<string>();
                try
                {
                    var historySql = @"
                        SELECT TOP 5
                            bs.backup_finish_date,
                            CAST(bs.backup_size / 1048576.0 AS DECIMAL(10,2)) AS SizeMB,
                            bmf.physical_device_name
                        FROM msdb.dbo.backupset bs
                        JOIN msdb.dbo.backupmediafamily bmf ON bs.media_set_id = bmf.media_set_id
                        WHERE bs.database_name = 'ProjectTrackerDB'
                        ORDER BY bs.backup_finish_date DESC";

                    if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
                    using var histCmd = conn.CreateCommand();
                    histCmd.CommandText = historySql;
                    histCmd.CommandTimeout = 30;
                    using var reader = await histCmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var finishDate = reader.GetDateTime(0);
                        var sizeMb = reader.GetDecimal(1);
                        var fileName = System.IO.Path.GetFileName(reader.GetString(2));
                        recentBackups.Add($"| {finishDate:dd MMM yyyy HH:mm} | {sizeMb:N2} MB | {fileName} |");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not query backup history from msdb");
                }

                // Write audit log
                try
                {
                    var auditLog = new AuditLog
                    {
                        UserId = user.UserId,
                        Action = "Database Backup",
                        Category = "backup",
                        EntityType = "Database",
                        Description = $"Database backup created: {backupFileName} ({backupSizeMB:N2} MB)",
                        Details = System.Text.Json.JsonSerializer.Serialize(new
                        {
                            fileName = backupFileName,
                            sizeMB = backupSizeMB,
                            path = containerBackupPath,
                            notes,
                            requestedBy = user.FullName
                        }),
                        UserName = user.FullName,
                        UserEmail = user.Email,
                        UserRole = user.Role,
                        Severity = "info",
                        IsSuccess = true,
                        CreatedAt = DateTime.UtcNow
                    };
                    context.AuditLogs.Add(auditLog);
                    await context.SaveChangesAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to write backup audit log");
                }

                // Build response message
                var lines = new List<string>
                {
                    "✅ **Database backup completed successfully!**",
                    "",
                    $"- **File:** {backupFileName}",
                    $"- **Size:** {backupSizeMB:N2} MB",
                    $"- **Location:** SQL Server container (`/var/opt/mssql/backup/`)",
                    $"- **Requested by:** {user.FullName}",
                    $"- **Time:** {DateTime.Now:dd MMM yyyy, HH:mm:ss}"
                };

                if (!string.IsNullOrWhiteSpace(notes))
                    lines.Add($"- **Notes:** {notes}");

                if (recentBackups.Count > 0)
                {
                    lines.Add("");
                    lines.Add("### 📋 Recent Backups");
                    lines.Add("| Date | Size | File |");
                    lines.Add("|------|------|------|");
                    lines.AddRange(recentBackups);
                }

                _logger.LogInformation("AI Action: Database backup completed — {FileName} ({SizeMB:N2} MB) by {User}",
                    backupFileName, backupSizeMB, user.FullName);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "BACKUP_DATABASE",
                    Message = string.Join("\n", lines)
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Database backup failed (requested by {User})", user.FullName);

                // Write failure audit log
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    context.AuditLogs.Add(new AuditLog
                    {
                        UserId = user.UserId,
                        Action = "Database Backup Failed",
                        Category = "backup",
                        EntityType = "Database",
                        Description = $"Database backup FAILED: {ex.Message}",
                        UserName = user.FullName,
                        UserEmail = user.Email,
                        UserRole = user.Role,
                        Severity = "critical",
                        IsSuccess = false,
                        ErrorMessage = ex.Message,
                        CreatedAt = DateTime.UtcNow
                    });
                    await context.SaveChangesAsync();
                }
                catch { /* don't fail on audit failure */ }

                return new AIActionResult
                {
                    Success = false,
                    ActionType = "BACKUP_DATABASE",
                    Message = $"❌ Database backup failed: {ex.Message}"
                };
            }
        }

        #endregion

        #region AI worker jobs

        /// <summary>"Welly, tonight summarise…" — queue work for a background model (the night worker) and tell the user when it will run.</summary>
        private async Task<AIActionResult> EnqueueAiJobAsync(string json, ChatUserContext user)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var prompt = root.TryGetProperty("prompt", out var p) ? p.GetString() ?? "" : "";
                var title = root.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                var when = root.TryGetProperty("when", out var w) && (w.GetString() ?? "").Equals("now", StringComparison.OrdinalIgnoreCase) ? "now" : "overnight";
                var dept = root.TryGetProperty("department", out var d) ? d.GetString() : null;
                if (string.IsNullOrWhiteSpace(prompt)) return new AIActionResult { Success = false, ActionType = "ENQUEUE_AI_JOB", Message = "Tell me what the job should do." };

                using var scope = _scopeFactory.CreateScope();
                var jobs = scope.ServiceProvider.GetRequiredService<Services.AI.IAiJobService>();
                var router = scope.ServiceProvider.GetRequiredService<Services.AI.IAiModelRouter>();
                var job = await jobs.EnqueueAsync(new Services.AI.AiJobRequest
                {
                    TaskKey = Services.AI.AiTaskCatalog.AdHoc, Title = title, Prompt = prompt, When = when, Source = "chat",
                    Department = string.IsNullOrWhiteSpace(dept) ? (string.IsNullOrWhiteSpace(user.Department) ? null : user.Department) : dept,
                    RequestedByUserId = user.UserId, RequestedByName = user.FullName, NotifyUserId = user.UserId
                });
                var model = await router.ResolveAsync(job.TaskKey);
                var eta = model == null ? "⚠️ no AI model is set up for background jobs yet — an admin needs to add one under Admin settings → AI models"
                    : when == "now" ? $"{model.Name} will pick it up as soon as it is free"
                    : router.InWindow(model) ? $"{model.Name} is in its working window — starting shortly"
                    : $"{model.Name} will run it when its window opens ({model.Window ?? "any time"})";
                return new AIActionResult { Success = true, ActionType = "ENQUEUE_AI_JOB", EntityId = job.Id, Message = $"✅ Queued job #{job.Id} \"{job.Title}\". {eta}. You'll get a notification when it's done, and it will appear under Overnight findings." };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ENQUEUE_AI_JOB failed");
                return new AIActionResult { Success = false, ActionType = "ENQUEUE_AI_JOB", Message = $"Couldn't queue the job: {ex.Message}" };
            }
        }

        /// <summary>"What did you do overnight?" — queue + worker status and the latest finished jobs the user may see.</summary>
        private async Task<AIActionResult> AiJobsStatusAsync(ChatUserContext user)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var jobs = scope.ServiceProvider.GetRequiredService<Services.AI.IAiJobService>();
                var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
                var s = await jobs.StatusAsync();
                var isAdmin = IsAdminRole(user.Role);
                var recent = await db.AiJobs.AsNoTracking()
                    .Where(j => j.Status == Models.AI.AiJobStatus.Done && (isAdmin || j.RequestedByUserId == user.UserId || j.NotifyUserId == user.UserId || j.Department == user.Department))
                    .OrderByDescending(j => j.FinishedAt).Take(8).Select(j => new { j.Id, j.Title, j.Summary, j.RanOnModelName, j.FinishedAt }).ToListAsync();
                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"**Background AI** — {s.Queued} queued · {s.Running} running · {s.DoneToday} done today · {s.FailedToday} failed today");
                foreach (var wk in s.Workers.Where(x => x.Enabled))
                    sb.AppendLine($"- {wk.Name} ({wk.ModelId}): {(wk.Online == true ? "online" : wk.Online == false ? "offline" : "not checked")}{(wk.Window != null ? $", window {wk.Window}{(wk.InWindow ? " (open)" : wk.WindowOpensIn != null ? $" opens in {wk.WindowOpensIn}" : "")}" : "")}, {wk.QueuedFor} waiting");
                if (s.RunningTitle != null) sb.AppendLine($"- Now working on: {s.RunningTitle}");
                if (recent.Count > 0)
                {
                    sb.AppendLine().AppendLine("**Latest results**");
                    foreach (var r in recent) sb.AppendLine($"- #{r.Id} {r.Title} — {r.Summary} _(by {r.RanOnModelName}, {r.FinishedAt:dd MMM HH:mm})_");
                }
                return new AIActionResult { Success = true, ActionType = "AI_JOBS_STATUS", Message = sb.ToString() };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AI_JOBS_STATUS failed");
                return new AIActionResult { Success = false, ActionType = "AI_JOBS_STATUS", Message = $"Couldn't read the job status: {ex.Message}" };
            }
        }

        #endregion

        #region Web Search Actions

        private async Task<AIActionResult> SearchWebAsync(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                var query = root.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "";
                var numResults = root.TryGetProperty("numResults", out var n) && n.TryGetInt32(out var nr) ? nr : 5;

                if (string.IsNullOrWhiteSpace(query))
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "SEARCH_WEB",
                        Message = "A search query is required."
                    };
                }

                using var scope = _scopeFactory.CreateScope();
                var searchService = scope.ServiceProvider.GetRequiredService<Services.Google.WebSearchService>();

                var result = await searchService.SearchAsync(query, numResults);

                if (!result.Success)
                {
                    return new AIActionResult
                    {
                        Success = false,
                        ActionType = "SEARCH_WEB",
                        Message = $"🔍 Search failed: {result.Error}"
                    };
                }

                if (result.Items.Count == 0)
                {
                    return new AIActionResult
                    {
                        Success = true,
                        ActionType = "SEARCH_WEB",
                        Message = $"🔍 No results found for \"{query}\". Try a different search query."
                    };
                }

                // Build a clean result summary for the AI to interpret
                var lines = new List<string>
                {
                    $"🔍 **Web Search Results for:** \"{query}\"",
                    $"*{result.Items.Count} results found*",
                    ""
                };

                for (var i = 0; i < result.Items.Count; i++)
                {
                    var item = result.Items[i];
                    lines.Add($"**{i + 1}. [{item.Title}]({item.Url})**");
                    if (!string.IsNullOrWhiteSpace(item.Snippet))
                        lines.Add($"   {item.Snippet}");
                    lines.Add("");
                }

                _logger.LogInformation("AI Action: Web search for \"{Query}\" returned {Count} results",
                    query, result.Items.Count);

                return new AIActionResult
                {
                    Success = true,
                    ActionType = "SEARCH_WEB",
                    Message = string.Join("\n", lines)
                };
            }
            catch (JsonException)
            {
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "SEARCH_WEB",
                    Message = "Invalid search request format."
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Web search action failed");
                return new AIActionResult
                {
                    Success = false,
                    ActionType = "SEARCH_WEB",
                    Message = $"❌ Web search failed: {ex.Message}"
                };
            }
        }

        #endregion
    }
}
