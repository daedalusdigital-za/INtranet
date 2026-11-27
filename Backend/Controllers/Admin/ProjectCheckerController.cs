using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProjectTracker.API.Services;
using ProjectTracker.API.Services.ProjectChecker;

namespace ProjectTracker.API.Controllers.Admin
{
    /// <summary>
    /// Admin Settings → Project Checker.
    /// Upload a Word (.docx) project document, pick the apps (web / mobile / desktop) and their frameworks, and get
    /// a breakdown: architecture, phased roadmap, ZAR price estimate per workstream, ongoing costs, risks and governance.
    /// The AI model only reads the scope (modules, integrations, compliance) and writes the narrative; hours and rands
    /// come from <see cref="ProjectEstimator"/> so every figure carries its working. Nothing is stored.
    /// </summary>
    [Authorize(Roles = "Super Admin,Admin")]
    [ApiController]
    [Route("api/admin/project-checker")]
    public class ProjectCheckerController : ControllerBase
    {
        private const int MaxClaudeChars = 60_000;
        private const int MaxLocalChars = 14_000;

        private readonly IClaudeAIService _claude;
        private readonly ILocalLlmService _localLlm;
        private readonly IConfiguration _config;
        private readonly ILogger<ProjectCheckerController> _logger;

        public ProjectCheckerController(IClaudeAIService claude, ILocalLlmService localLlm, IConfiguration config, ILogger<ProjectCheckerController> logger)
        {
            _claude = claude;
            _localLlm = localLlm;
            _config = config;
            _logger = logger;
        }

        /// <summary>The app kinds and frameworks the page offers, with their effort factors.</summary>
        [HttpGet("options")]
        public IActionResult Options() => Ok(new
        {
            apps = ProjectCheckerCatalogue.Apps,
            rateLow = 850m,
            rateHigh = 1150m,
        });

        [HttpPost("analyse")]
        [RequestSizeLimit(25 * 1024 * 1024)]
        public async Task<IActionResult> Analyse(
            [FromForm] IFormFile file,
            [FromForm] string? web,
            [FromForm] string? mobile,
            [FromForm] string? desktop,
            [FromForm] decimal? rateLow,
            [FromForm] decimal? rateHigh,
            [FromForm] string? notes,
            CancellationToken ct)
        {
            if (file == null || file.Length == 0) return BadRequest(new { message = "Upload the project's Word document (.docx)." });
            if (!file.FileName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                return BadRequest(new { message = "Only Word .docx files can be read. Open an older .doc in Word and save it as .docx first." });

            var apps = new List<ChosenApp>();
            foreach (var (kind, id) in new[] { ("web", web), ("mobile", mobile), ("desktop", desktop) })
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                var fw = ProjectCheckerCatalogue.Find(kind, id);
                if (fw == null) return BadRequest(new { message = $"Unknown {kind} framework '{id}'." });
                var label = ProjectCheckerCatalogue.Apps.First(a => a.Kind == kind).Label;
                apps.Add(new ChosenApp(kind, label, fw.Id, fw.Label, fw.Factor));
            }
            if (apps.Count == 0) return BadRequest(new { message = "Tick at least one application to build (web, mobile or desktop)." });

            var lo = rateLow is > 0 ? rateLow.Value : 850m;
            var hi = rateHigh is > 0 ? rateHigh.Value : 1150m;
            if (hi < lo) (lo, hi) = (hi, lo);

            DocxText doc;
            try
            {
                await using var ms = new MemoryStream();
                await file.CopyToAsync(ms, ct);
                ms.Position = 0;
                doc = DocxTextExtractor.Extract(ms);
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException)
            {
                return BadRequest(new { message = "That file couldn't be read as a Word document: " + ex.Message });
            }
            if (doc.Words < 20) return BadRequest(new { message = "The document has almost no text to read (is it a scanned image?)." });

            var result = new ProjectCheckerResult
            {
                FileName = file.FileName,
                Apps = apps,
                DocumentStats = new { doc.Words, doc.Headings, doc.Tables, characters = doc.Text.Length },
            };

            // 1) Read the scope with the AI model: Claude first (larger context), then the local LLM, then keyword rules.
            ScopeExtraction? scope = null;
            try
            {
                if (_config.GetValue<bool>("Claude:Enabled", false) && await _claude.IsAvailableAsync())
                {
                    var prompt = ScopeReader.BuildPrompt(Trim(doc.Text, MaxClaudeChars, result), apps, notes);
                    scope = ScopeReader.Parse(await _claude.AnalyzeDocumentAsync(ScopeReader.SystemPrompt, prompt, ct));
                    if (scope != null) result.Provider = "claude";
                }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Project checker: Claude call failed"); }

            if (scope == null)
            {
                try
                {
                    if (_config.GetValue<bool>("LocalLlm:Enabled", true) && await _localLlm.IsAvailableAsync())
                    {
                        result.Warnings.RemoveAll(w => w.StartsWith("The document is long"));
                        var prompt = ScopeReader.BuildPrompt(Trim(doc.Text, MaxLocalChars, result), apps, notes);
                        scope = ScopeReader.Parse(await _localLlm.AnalyzeDocumentAsync(ScopeReader.SystemPrompt, prompt, ct));
                        if (scope != null) result.Provider = "local-llm";
                    }
                }
                catch (Exception ex) { _logger.LogWarning(ex, "Project checker: local LLM call failed"); }
            }

            if (scope == null || scope.Modules.Count == 0)
            {
                var rules = ScopeReader.FromRules(doc, file.FileName);
                if (scope == null)
                {
                    scope = rules;
                    result.Provider = "rules";
                    result.Warnings.Add("No AI model was reachable, so the scope was read with keyword rules from the document's headings. Check the modules before using the figures.");
                }
                else
                {
                    scope.Modules = rules.Modules;
                    result.Warnings.Add("The AI model returned no modules, so modules were taken from the document's headings.");
                }
            }

            FillDefaults(scope, apps);

            result.ProjectName = string.IsNullOrWhiteSpace(scope.ProjectName) ? Path.GetFileNameWithoutExtension(file.FileName) : scope.ProjectName!;
            result.Client = scope.Client;
            result.Summary = scope.Summary ?? "";
            result.Scope = new
            {
                modules = scope.Modules,
                integrations = scope.Integrations,
                compliance = scope.Compliance,
                estimatedUsers = scope.EstimatedUsers,
                sites = scope.Sites,
                offlineRequired = scope.OfflineRequired,
                dataMigration = scope.DataMigration,
                hardwareRequired = scope.HardwareRequired,
            };
            result.Architecture = scope.Architecture;
            result.Risks = scope.Risks;
            result.Governance = scope.Governance;

            // 2) Hours, roadmap and rands from the formulas.
            ProjectEstimator.Estimate(result, scope, apps, lo, hi);

            _logger.LogInformation("Project checker: {File} → {Modules} modules, {Apps} apps, provider {Provider}",
                file.FileName, scope.Modules.Count, apps.Count, result.Provider);
            return Ok(result);
        }

        private static string Trim(string text, int max, ProjectCheckerResult r)
        {
            if (text.Length <= max) return text;
            r.Warnings.Add($"The document is long, so the AI read the first {max:N0} of {text.Length:N0} characters.");
            return text[..max];
        }

        /// <summary>Architecture, risks and governance the model left out, written from the chosen frameworks.</summary>
        private static void FillDefaults(ScopeExtraction s, List<ChosenApp> apps)
        {
            if (s.Architecture.Count == 0)
            {
                var front = apps.Select(a => $"{a.Label}: {ProjectCheckerCatalogue.Find(a.Kind, a.FrameworkId)?.Note}").ToList();
                if (apps.Any(a => a.Kind == "mobile") && s.OfflineRequired)
                    front.Add("Offline-first mobile storage (SQLite) with a sync queue and server-side conflict rules");
                s.Architecture = new()
                {
                    new() { Title = "Front end", Points = front },
                    new() { Title = "Back end & API", Points = new() { "ASP.NET Core (.NET) REST API, modular by business domain", "Role-based access, full audit trail on every change", "Background jobs for notifications, imports and reports" } },
                    new() { Title = "Data", Points = new() { "SQL Server / Azure SQL with point-in-time restore", "Reporting views or a read replica for dashboards", s.DataMigration ? "Staged migration from legacy data with reconciliation reports" : "Seed reference data loaded during build" } },
                    new() { Title = "Integration", Points = s.Integrations.Count > 0 ? s.Integrations.Select(i => $"{i.Name}: API / file interface with retries and an exceptions queue").Take(4).ToList() : new() { "Documented REST API for future integrations" } },
                    new() { Title = "Security & identity", Points = new() { "Single sign-on (Microsoft Entra ID / OIDC) with MFA", "Encryption in transit (TLS 1.2+) and at rest", "POPIA-aligned data handling and retention" } },
                    new() { Title = "Hosting & DevOps", Points = new() { "Hosted in a South African cloud region (data residency)", "CI/CD pipelines with dev, test and production environments", "Monitoring, alerting and daily backups" } },
                };
            }
            if (s.Risks.Count == 0)
            {
                s.Risks = new()
                {
                    new() { Title = "Scope creep", Detail = "Requirements grow during build and push out dates and cost.", Mitigation = "Signed scope baseline, formal change control with cost/time impact." },
                    new() { Title = "Integration dependencies", Detail = "Third-party systems or their owners are slow to provide access, specs or test environments.", Mitigation = "Confirm interface owners and test access in discovery; mock services until live." },
                    new() { Title = "User adoption", Detail = "Staff keep using old processes if training and support are thin.", Mitigation = "Pilot first, super-users per site, train-the-trainer and hypercare." },
                    new() { Title = "Data quality", Detail = "Poor source data undermines reports and trust at go-live.", Mitigation = "Early data profiling, cleansing rules and trial migrations." },
                    new() { Title = "Security & privacy", Detail = "Personal information is processed, so a breach carries POPIA penalties.", Mitigation = "Security by design, penetration test before go-live, least-privilege access." },
                };
                if (s.OfflineRequired)
                    s.Risks.Add(new() { Title = "Connectivity", Detail = "Sites with poor network lose data or work twice.", Mitigation = "Offline-first design with sync queue and conflict resolution, tested in the field." });
            }
            if (s.Governance.Count == 0)
            {
                s.Governance = new()
                {
                    "Monthly steering committee with the client sponsor; fortnightly sprint reviews with business owners",
                    "Phase exit gates signed off before the next phase starts",
                    "Change requests logged with cost and schedule impact and approved before work starts",
                    "RAID log (risks, assumptions, issues, decisions) reviewed weekly",
                    "Independent security review and UAT sign-off before go-live",
                    "Source code, documentation and credentials handed over to the client at close-out",
                };
            }
        }
    }
}
