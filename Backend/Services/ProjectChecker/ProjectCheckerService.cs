using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ProjectTracker.API.Services.ProjectChecker
{
    // ───────────────────────────── Catalogue ─────────────────────────────

    /// <summary>One framework the user can pick for an app, with its effort factor (1.0 = baseline).</summary>
    public record FrameworkOption(string Id, string Label, double Factor, string Note);

    public record AppKindOption(string Kind, string Label, string Icon, IReadOnlyList<FrameworkOption> Frameworks);

    public static class ProjectCheckerCatalogue
    {
        public static readonly IReadOnlyList<AppKindOption> Apps = new List<AppKindOption>
        {
            new("web", "Web app", "language", new List<FrameworkOption>
            {
                new("angular", "Angular", 1.00, "Angular SPA (standalone components, Angular Material), served from a CDN / static host"),
                new("react", "React", 1.00, "React SPA (Vite, TypeScript, React Query), served from a CDN / static host"),
                new("vue", "Vue", 0.95, "Vue 3 SPA (Vite, TypeScript, Pinia), served from a CDN / static host"),
                new("blazor", ".NET Blazor", 1.05, "Blazor WebAssembly / Server on .NET, sharing C# models with the API"),
                new("nextjs", "Next.js (React SSR)", 1.10, "Next.js with server-side rendering, for public-facing or SEO-sensitive pages"),
            }),
            new("mobile", "Mobile app", "smartphone", new List<FrameworkOption>
            {
                new("ionic-angular", "Ionic / Capacitor + Angular", 1.00, "One Angular codebase packaged for Android and iOS with Capacitor; shares code with an Angular web app"),
                new("flutter", "Flutter", 1.05, "Flutter (Dart) single codebase for Android and iOS, compiled to native"),
                new("react-native", "React Native", 1.05, "React Native (TypeScript, Expo) single codebase for Android and iOS"),
                new("maui", ".NET MAUI", 1.15, ".NET MAUI single C# codebase for Android and iOS"),
                new("native", "Native Kotlin + Swift", 1.80, "Two native apps (Kotlin for Android, Swift for iOS) — best device access, roughly double the build"),
            }),
            new("desktop", "Desktop app", "desktop_windows", new List<FrameworkOption>
            {
                new("electron", "Electron", 1.00, "Electron (TypeScript) wrapping the web front end, auto-updating installer"),
                new("wpf", ".NET WPF", 1.10, ".NET WPF Windows client, MSIX / ClickOnce deployment"),
                new("maui-desktop", ".NET MAUI (Windows/macOS)", 1.15, ".NET MAUI desktop client for Windows and macOS"),
                new("tauri", "Tauri", 1.10, "Tauri (Rust shell + web front end), small footprint installer"),
            }),
        };

        public static FrameworkOption? Find(string kind, string? id) =>
            Apps.FirstOrDefault(a => a.Kind == kind)?.Frameworks.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    // ───────────────────────────── DTOs ─────────────────────────────

    public class ProjectCheckerSelections
    {
        public string? Web { get; set; }      // framework id, or null when not chosen
        public string? Mobile { get; set; }
        public string? Desktop { get; set; }
        public decimal RateLow { get; set; } = 850m;
        public decimal RateHigh { get; set; } = 1150m;
        public string? Notes { get; set; }
    }

    public class ScopeModule { public string Name { get; set; } = ""; public string? Description { get; set; } public string Complexity { get; set; } = "medium"; }
    public class ScopeIntegration { public string Name { get; set; } = ""; public string? Description { get; set; } }
    public class ArchitectureArea { public string Title { get; set; } = ""; public List<string> Points { get; set; } = new(); }
    public class RiskItem { public string Title { get; set; } = ""; public string? Detail { get; set; } public string? Mitigation { get; set; } }

    /// <summary>What the model (or the keyword rules) read out of the document.</summary>
    public class ScopeExtraction
    {
        public string? ProjectName { get; set; }
        public string? Client { get; set; }
        public string? Summary { get; set; }
        public List<ScopeModule> Modules { get; set; } = new();
        public List<ScopeIntegration> Integrations { get; set; } = new();
        public List<string> Compliance { get; set; } = new();
        public int? EstimatedUsers { get; set; }
        public int? Sites { get; set; }
        public bool OfflineRequired { get; set; }
        public bool DataMigration { get; set; }
        public bool HardwareRequired { get; set; }
        public List<ArchitectureArea> Architecture { get; set; } = new();
        public List<RiskItem> Risks { get; set; } = new();
        public List<string> Governance { get; set; } = new();
    }

    public record CostLine(string Workstream, int Hours, decimal Low, decimal High, string Basis);
    public record OngoingCost(string Item, string Frequency, decimal Low, decimal High, string Basis);
    public record RoadmapPhase(int Phase, string Name, int StartWeek, int EndWeek, int Weeks, List<string> Deliverables, string ExitGate);
    public record ChosenApp(string Kind, string Label, string FrameworkId, string Framework, double Factor);

    public class ProjectCheckerResult
    {
        public string ProjectName { get; set; } = "";
        public string? Client { get; set; }
        public string Summary { get; set; } = "";
        public string Provider { get; set; } = "rules";
        public string FileName { get; set; } = "";
        public object DocumentStats { get; set; } = new { };
        public List<ChosenApp> Apps { get; set; } = new();
        public object Assumptions { get; set; } = new { };
        public object Scope { get; set; } = new { };
        public List<ArchitectureArea> Architecture { get; set; } = new();
        public List<RoadmapPhase> Phases { get; set; } = new();
        public int TotalWeeks { get; set; }
        public List<CostLine> CostLines { get; set; } = new();
        public object Totals { get; set; } = new { };
        public List<OngoingCost> Ongoing { get; set; } = new();
        public List<RiskItem> Risks { get; set; } = new();
        public List<string> Governance { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
    }

    // ───────────────────────────── Word text ─────────────────────────────

    public record DocxText(string Text, int Words, int Headings, int Tables, List<string> HeadingTexts);

    public static class DocxTextExtractor
    {
        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        /// <summary>Reads word/document.xml from a .docx and returns its text in reading order, headings marked with '#', table rows as 'a | b | c'.</summary>
        public static DocxText Extract(Stream docx)
        {
            using var zip = new ZipArchive(docx, ZipArchiveMode.Read, leaveOpen: true);
            var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("This is not a Word .docx file (word/document.xml is missing).");
            XDocument xml;
            using (var s = entry.Open()) xml = XDocument.Load(s);

            var body = xml.Root?.Element(W + "body");
            if (body == null) return new DocxText("", 0, 0, 0, new());

            var sb = new StringBuilder();
            int headings = 0, tables = 0;
            var headingTexts = new List<string>();

            foreach (var el in body.Elements())
            {
                if (el.Name == W + "p")
                {
                    var text = ParagraphText(el);
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    var style = el.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val")?.Value ?? "";
                    var m = Regex.Match(style, @"^(?:Heading|Kop|berschrift)\s*(\d)", RegexOptions.IgnoreCase);
                    if (m.Success || style.Equals("Title", StringComparison.OrdinalIgnoreCase))
                    {
                        var level = m.Success ? int.Parse(m.Groups[1].Value) : 1;
                        sb.AppendLine().Append(new string('#', Math.Clamp(level, 1, 4))).Append(' ').AppendLine(text.Trim());
                        headings++;
                        if (level <= 2) headingTexts.Add(text.Trim());
                    }
                    else
                    {
                        var isList = el.Element(W + "pPr")?.Element(W + "numPr") != null;
                        sb.Append(isList ? "- " : "").AppendLine(text.Trim());
                    }
                }
                else if (el.Name == W + "tbl")
                {
                    tables++;
                    sb.AppendLine();
                    foreach (var row in el.Descendants(W + "tr"))
                    {
                        var cells = row.Elements(W + "tc").Select(tc => string.Join(" ", tc.Descendants(W + "p").Select(ParagraphText)).Trim());
                        var line = string.Join(" | ", cells);
                        if (!string.IsNullOrWhiteSpace(line.Replace("|", ""))) sb.AppendLine(line);
                    }
                    sb.AppendLine();
                }
            }

            var all = Regex.Replace(sb.ToString(), @"\n{3,}", "\n\n").Trim();
            var words = Regex.Matches(all, @"\b\w+\b").Count;
            return new DocxText(all, words, headings, tables, headingTexts);
        }

        private static string ParagraphText(XElement p)
        {
            var sb = new StringBuilder();
            foreach (var n in p.Descendants())
            {
                if (n.Name == W + "t") sb.Append(n.Value);
                else if (n.Name == W + "tab") sb.Append('\t');
                else if (n.Name == W + "br" || n.Name == W + "cr") sb.Append(' ');
            }
            return sb.ToString();
        }
    }

    // ───────────────────────────── Scope (LLM + rules) ─────────────────────────────

    public static class ScopeReader
    {
        public const string SystemPrompt =
            "You are a senior solutions architect at a South African software agency. You read project documents (tenders, proposals, " +
            "requirement specs) and break them down for estimating. Reply with ONE JSON object only — no markdown, no commentary.";

        public static string BuildPrompt(string docText, IReadOnlyList<ChosenApp> apps, string? notes)
        {
            var sb = new StringBuilder();
            sb.AppendLine("The client wants these applications built:");
            foreach (var a in apps) sb.AppendLine($"- {a.Label}: {a.Framework}");
            if (!string.IsNullOrWhiteSpace(notes)) sb.AppendLine($"Extra notes from our team: {notes}");
            sb.AppendLine();
            sb.AppendLine("=== PROJECT DOCUMENT ===");
            sb.AppendLine(docText);
            sb.AppendLine("=== END DOCUMENT ===");
            sb.AppendLine();
            sb.AppendLine("Return exactly this JSON shape (keep every string short; at most 14 modules, 8 integrations, 6 architecture areas with up to 4 points each, 6 risks, 6 governance items):");
            sb.AppendLine(@"{
  ""projectName"": ""short name of the system"",
  ""client"": ""the organisation the system is for, or null"",
  ""summary"": ""2-3 sentences on what must be built and why"",
  ""modules"": [{ ""name"": ""functional module"", ""description"": ""one line"", ""complexity"": ""low|medium|high"" }],
  ""integrations"": [{ ""name"": ""external system"", ""description"": ""what is exchanged"" }],
  ""compliance"": [""laws/standards named or implied, e.g. POPIA, PFMA""],
  ""estimatedUsers"": 0,
  ""sites"": 0,
  ""offlineRequired"": false,
  ""dataMigration"": false,
  ""hardwareRequired"": false,
  ""architecture"": [{ ""title"": ""e.g. Front end, Back end & API, Data, Integration, Security & identity, Hosting & DevOps"", ""points"": [""concrete recommendation using the chosen frameworks""] }],
  ""risks"": [{ ""title"": ""critical risk"", ""detail"": ""why it matters for THIS project"", ""mitigation"": ""safeguard"" }],
  ""governance"": [""governance safeguard, e.g. steering committee cadence, change control, sign-off gates""]
}");
            sb.AppendLine("Complexity guide: low = simple CRUD/lookups; medium = workflows, approvals, reports; high = real-time, offline sync, complex rules, clinical or financial logic.");
            sb.AppendLine("Use null for estimatedUsers/sites when the document does not say. Recommend hosting in South Africa (data residency).");
            return sb.ToString();
        }

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        /// <summary>Pulls the JSON object out of a model reply (tolerates ``` fences and chatter). Null when it can't.</summary>
        public static ScopeExtraction? Parse(string? reply)
        {
            if (string.IsNullOrWhiteSpace(reply)) return null;
            var start = reply.IndexOf('{');
            var end = reply.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            try
            {
                var s = JsonSerializer.Deserialize<ScopeExtraction>(reply[start..(end + 1)], JsonOpts);
                if (s == null) return null;
                s.Modules = s.Modules.Where(m => !string.IsNullOrWhiteSpace(m.Name)).Take(20).ToList();
                foreach (var m in s.Modules) m.Complexity = NormaliseComplexity(m.Complexity);
                s.Integrations = s.Integrations.Where(i => !string.IsNullOrWhiteSpace(i.Name)).Take(12).ToList();
                s.Architecture = s.Architecture.Where(a => !string.IsNullOrWhiteSpace(a.Title)).ToList();
                s.Risks = s.Risks.Where(r => !string.IsNullOrWhiteSpace(r.Title)).ToList();
                if (s.EstimatedUsers <= 0) s.EstimatedUsers = null;
                if (s.Sites <= 0) s.Sites = null;
                return s;
            }
            catch (JsonException) { return null; }
        }

        private static string NormaliseComplexity(string? c) => (c ?? "").Trim().ToLowerInvariant() switch
        {
            "low" or "simple" => "low",
            "high" or "complex" => "high",
            _ => "medium",
        };

        private static readonly string[] IntegrationWords =
        {
            "SAP", "Sage", "Syspro", "Pastel", "Oracle", "Dynamics", "Salesforce", "Active Directory", "Entra", "Azure AD", "LDAP",
            "BAS", "PERSAL", "LOGIS", "Medikredit", "NHLS", "FHIR", "HL7", "Payfast", "PayFast", "Paystack", "Peach Payments",
            "SMS", "WhatsApp", "e-mail gateway", "SMTP", "Google Maps", "GIS", "payroll", "Power BI",
        };

        private static readonly string[] ComplianceWords =
        {
            "POPIA", "POPI", "PFMA", "MFMA", "PAIA", "GDPR", "HIPAA", "ISO 27001", "ISO 9001", "SITA", "PCI", "MISS", "King IV", "B-BBEE", "SAHPRA", "Pharmacy Act", "Medicines and Related Substances",
        };

        /// <summary>Keyword fallback when no model is reachable: modules from the document's headings, integrations and laws from known names.</summary>
        public static ScopeExtraction FromRules(DocxText doc, string fileName)
        {
            var text = doc.Text;
            var s = new ScopeExtraction
            {
                ProjectName = doc.HeadingTexts.FirstOrDefault() ?? Path.GetFileNameWithoutExtension(fileName),
                Summary = "Scope read with keyword rules because no AI model was reachable — check the module list before quoting.",
            };

            var skip = new[] { "introduction", "background", "contents", "table of contents", "scope", "purpose", "overview", "appendix", "glossary", "definitions", "submission", "evaluation", "pricing", "terms", "conditions", "contact", "annexure", "integration", "compliance", "hardware", "requirements", "deliverables", "timeline", "budget", "methodology", "reference" };
            s.Modules = doc.HeadingTexts.Skip(1)
                .Where(h => h.Length is > 3 and < 80 && !skip.Any(k => h.Contains(k, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .Select(h => new ScopeModule { Name = h, Complexity = "medium", Description = "From a document heading" })
                .ToList();
            if (s.Modules.Count == 0)
            {
                // No usable headings — size from length: one module per ~600 words, 3..10.
                var n = Math.Clamp(doc.Words / 600, 3, 10);
                s.Modules = Enumerable.Range(1, n).Select(i => new ScopeModule { Name = $"Functional area {i}", Complexity = "medium", Description = "Sized from document length" }).ToList();
            }

            s.Integrations = IntegrationWords.Where(w => Regex.IsMatch(text, $@"\b{Regex.Escape(w)}\b", RegexOptions.IgnoreCase))
                .Select(w => new ScopeIntegration { Name = w, Description = "Named in the document" }).Take(8).ToList();
            if (s.Integrations.Any(i => i.Name == "FHIR")) s.Integrations.RemoveAll(i => i.Name == "HL7");
            s.Compliance = ComplianceWords.Where(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
            if (s.Compliance.Contains("POPIA")) s.Compliance.Remove("POPI");
            s.OfflineRequired = Regex.IsMatch(text, @"offline|poor connectivity|no connectivity|intermittent (network|connectivity)", RegexOptions.IgnoreCase);
            s.DataMigration = Regex.IsMatch(text, @"migrat|legacy system|existing data|historical data", RegexOptions.IgnoreCase);
            s.HardwareRequired = Regex.IsMatch(text, @"tablet|scanner|printer|hardware|handheld|kiosk", RegexOptions.IgnoreCase);

            s.EstimatedUsers = LargestNumberBefore(text, @"users|staff|employees|officials|pharmacists|nurses|clerks");
            s.Sites = LargestNumberBefore(text, @"sites|facilities|clinics|hospitals|pharmacies|branches|depots|warehouses|offices");
            return s;
        }

        private static int? LargestNumberBefore(string text, string nouns)
        {
            int? best = null;
            foreach (Match m in Regex.Matches(text, $@"(\d[\d ,]{{0,7}})\s+(?:\w+\s+)?(?:{nouns})\b", RegexOptions.IgnoreCase))
            {
                if (int.TryParse(Regex.Replace(m.Groups[1].Value, @"[ ,]", ""), out var n) && n > 0 && n < 1_000_000)
                    best = Math.Max(best ?? 0, n);
            }
            return best;
        }
    }

    // ───────────────────────────── Estimator ─────────────────────────────

    /// <summary>
    /// Turns the scope + chosen apps into hours, a roadmap and ZAR ranges. Every number comes from the
    /// formulas below and each cost line carries its working ('Basis') so a quote can be checked.
    /// </summary>
    public static class ProjectEstimator
    {
        public const int ProductiveHoursPerWeek = 32;   // per person, after meetings/leave
        public const double ContingencyPct = 0.10;

        private static double Points(string complexity) => complexity switch { "low" => 1.0, "high" => 3.5, _ => 2.0 };

        private static int R(double h) => (int)(Math.Round(h / 10.0) * 10);  // nearest 10 h
        private static decimal RoundTo(decimal v, decimal step) => Math.Round(v / step, MidpointRounding.AwayFromZero) * step;

        public static void Estimate(ProjectCheckerResult r, ScopeExtraction s, IReadOnlyList<ChosenApp> apps, decimal rateLow, decimal rateHigh)
        {
            var sp = s.Modules.Sum(m => Points(m.Complexity));
            var modCount = s.Modules.Count;
            var integ = s.Integrations.Count;
            var compliance = s.Compliance.Count;
            var sites = s.Sites ?? 0;
            var users = s.EstimatedUsers ?? 0;
            var appCount = Math.Max(apps.Count, 1);
            var web = apps.FirstOrDefault(a => a.Kind == "web");
            var mobile = apps.FirstOrDefault(a => a.Kind == "mobile");
            var desktop = apps.FirstOrDefault(a => a.Kind == "desktop");
            var spText = $"{modCount} modules = {sp:0.#} scope points (low 1, medium 2, high 3.5)";

            var lines = new List<(string ws, double h, string basis)>
            {
                ("Discovery & business analysis", 80 + 8 * sp, $"80 h + 8 h × {sp:0.#} scope points ({spText})"),
                ("UX / UI design", 60 + 40 * appCount + 5 * sp * appCount, $"60 h + 40 h × {appCount} app(s) + 5 h × {sp:0.#} points × {appCount} app(s)"),
                ("Back end, API & business rules", 200 + 30 * sp, $"200 h platform (auth, roles, audit, notifications) + 30 h × {sp:0.#} points"),
                ("Database design & data", 60 + 6 * sp + (s.DataMigration ? 160 : 0), $"60 h + 6 h × {sp:0.#} points" + (s.DataMigration ? " + 160 h data migration from legacy records" : "")),
            };

            double buildHours = lines.Sum(l => l.h);
            if (web != null)
            {
                var h = (120 + 28 * sp) * web.Factor;
                lines.Add(($"Web app — {web.Framework}", h, $"(120 h shell + 28 h × {sp:0.#} points) × {web.Factor:0.00} {web.Framework} factor"));
            }
            if (mobile != null)
            {
                var shared = web != null ? 0.85 : 1.0;  // shared design system/API client with the web app
                var offline = s.OfflineRequired ? 240 : 0;
                var h = ((160 + 24 * sp) * shared + offline) * mobile.Factor;
                lines.Add(($"Mobile app — {mobile.Framework}", h,
                    $"((160 h + 24 h × {sp:0.#} points)" + (web != null ? " × 0.85 reuse with web" : "") + (offline > 0 ? " + 240 h offline sync & conflict handling" : "") + $") × {mobile.Factor:0.00} {mobile.Framework} factor"));
            }
            if (desktop != null)
            {
                var shared = web != null ? 0.8 : 1.0;
                var h = (120 + 18 * sp) * shared * desktop.Factor;
                lines.Add(($"Desktop app — {desktop.Framework}", h,
                    $"(120 h + 18 h × {sp:0.#} points)" + (web != null ? " × 0.8 reuse with web" : "") + $" × {desktop.Factor:0.00} {desktop.Framework} factor"));
            }
            if (integ > 0)
                lines.Add(("Integrations", 40 + 110 * integ, $"40 h integration layer + 110 h × {integ} integration(s): {string.Join(", ", s.Integrations.Select(i => i.Name).Take(6))}"));
            lines.Add(("Security & compliance", 80 + 24 * compliance + 20 * appCount,
                $"80 h + 24 h × {compliance} compliance item(s)" + (compliance > 0 ? $" ({string.Join(", ", s.Compliance.Take(5))})" : "") + $" + 20 h × {appCount} app(s) pen-test fixes"));
            lines.Add(("DevOps, hosting & environments", 100 + 40 * appCount, $"100 h CI/CD, dev/test/prod environments, backups + 40 h × {appCount} app(s) build pipelines"));

            buildHours = lines.Sum(l => l.h);
            var qa = buildHours * 0.22;
            lines.Add(("Quality assurance & UAT support", qa, $"22% of {R(buildHours):N0} h design & build"));

            var rolloutSites = Math.Min(sites, 60);
            var rollout = 60 + 8 * rolloutSites + (users > 0 ? Math.Min(users, 2000) * 0.05 : 0);
            lines.Add(("Training, rollout & hypercare", rollout,
                $"60 h + 8 h × {rolloutSites} site(s)" + (sites > 60 ? " (capped at 60, train-the-trainer beyond)" : "") + (users > 0 ? $" + 0.05 h × {Math.Min(users, 2000):N0} users" : "")));

            var subtotal = lines.Sum(l => l.h);
            var pm = subtotal * 0.12;
            lines.Add(("Project management & governance", pm, $"12% of {R(subtotal):N0} h delivery effort"));

            r.CostLines = lines.Select(l =>
            {
                var h = Math.Max(R(l.h), 10);
                return new CostLine(l.ws, h, h * rateLow, h * rateHigh, l.basis);
            }).ToList();

            var totalHours = r.CostLines.Sum(c => c.Hours);
            var low = r.CostLines.Sum(c => c.Low);
            var high = r.CostLines.Sum(c => c.High);

            var team = Math.Clamp((int)Math.Ceiling(totalHours / 1000.0), 2, 8);
            var weeks = Math.Max(8, (int)Math.Ceiling(totalHours / (double)(team * ProductiveHoursPerWeek)));
            r.TotalWeeks = weeks;
            r.Phases = BuildPhases(r.CostLines, s, apps, weeks);

            r.Totals = new
            {
                hours = totalHours,
                low,
                high,
                mid = (low + high) / 2,
                contingencyPct = ContingencyPct,
                contingencyLow = Math.Round(low * (decimal)ContingencyPct, 0),
                contingencyHigh = Math.Round(high * (decimal)ContingencyPct, 0),
                teamSize = team,
                weeks,
                months = Math.Round(weeks / 4.33, 1),
            };
            r.Assumptions = new
            {
                rateLow,
                rateHigh,
                rateBlended = (rateLow + rateHigh) / 2,
                currency = "ZAR",
                vat = "Excludes 15% VAT",
                productiveHoursPerWeek = ProductiveHoursPerWeek,
                teamSize = team,
                teamNote = $"Team of {team} (≈ 1 per 1,000 h of effort, max 8) at {ProductiveHoursPerWeek} productive h/week each",
                contingencyPct = ContingencyPct,
                scopePoints = sp,
            };
            r.Ongoing = BuildOngoing(s, apps, low, high);
        }

        private static List<RoadmapPhase> BuildPhases(List<CostLine> lines, ScopeExtraction s, IReadOnlyList<ChosenApp> apps, int totalWeeks)
        {
            int H(string prefix) => lines.Where(l => l.Workstream.StartsWith(prefix)).Sum(l => l.Hours);
            var modules = s.Modules.Select(m => m.Name).ToList();
            var half = (modules.Count + 1) / 2;
            var first = modules.Take(half).ToList();
            var second = modules.Skip(half).ToList();
            var clients = apps.Where(a => a.Kind != "web").ToList();
            var web = apps.FirstOrDefault(a => a.Kind == "web");

            var defs = new List<(string name, double hours, List<string> deliv, string gate)>
            {
                ("Mobilisation & discovery", H("Discovery") + H("Project") * 0.15,
                    new() { "Project charter, team onboarding and steering committee", "Detailed requirements & user stories per module", "Current-state process maps" + (s.DataMigration ? " and data-migration inventory" : ""), "Signed-off scope baseline and change-control process" },
                    "Requirements and scope baseline signed off by the client"),
                ("Solution design & architecture", H("UX") + H("Database") * 0.4 + H("DevOps") * 0.4,
                    new() { "Solution architecture & security design", "Clickable prototypes for " + string.Join(", ", apps.Select(a => a.Label)), "Data model & integration specifications", "Dev / test environments and CI/CD pipelines live" },
                    "Architecture and UX prototypes approved; environments ready"),
                ("Core build — iteration 1", H("Back end") * 0.55 + (web != null ? H("Web app") * 0.5 : 0) + H("Database") * 0.4,
                    new() { "Platform: sign-in, roles, audit trail, notifications", first.Count > 0 ? "Modules: " + string.Join(", ", first) : "First half of functional modules", web != null ? $"{web.Framework} web app for these modules" : "API endpoints for these modules", "Fortnightly sprint demos" },
                    "Iteration 1 demo accepted by business owners"),
                ("Core build — iteration 2" + (clients.Count > 0 ? " & " + string.Join(" / ", clients.Select(c => c.Label.ToLower())) : ""),
                    H("Back end") * 0.45 + (web != null ? H("Web app") * 0.5 : 0) + H("Mobile") + H("Desktop") + H("Database") * 0.2,
                    new List<string> { second.Count > 0 ? "Modules: " + string.Join(", ", second) : "Remaining functional modules", "Reports & dashboards" }
                        .Concat(clients.Select(c => $"{c.Label} ({c.Framework})" + (c.Kind == "mobile" && s.OfflineRequired ? " with offline sync" : ""))).ToList(),
                    "Feature-complete build in the test environment"),
            };
            if (s.Integrations.Count > 0 || s.DataMigration)
                defs.Add(("Integrations & data migration", H("Integrations") + (s.DataMigration ? 160 : 0),
                    s.Integrations.Select(i => $"Integration: {i.Name}").Take(5).Concat(s.DataMigration ? new[] { "Data cleansing, trial migrations and reconciliation" } : Array.Empty<string>()).ToList(),
                    "End-to-end transactions pass with live interfaces" + (s.DataMigration ? "; migration reconciles" : "")));
            defs.Add(("Testing, security & UAT", H("Quality") + H("Security") + H("DevOps") * 0.2,
                new() { "System, regression and performance testing", "Independent penetration test & fixes" + (s.Compliance.Count > 0 ? $"; {string.Join(", ", s.Compliance.Take(3))} review" : ""), "User acceptance testing with business users", "Go-live readiness checklist" },
                "UAT sign-off, no open critical/high defects, security sign-off"));
            defs.Add(("Pilot, rollout & hypercare", H("Training") + H("Project") * 0.1 + H("DevOps") * 0.4,
                new List<string> { "Pilot at " + (s.Sites > 1 ? "1–3 representative sites" : "a pilot group of users"), "Training material, train-the-trainer and support desk" }
                    .Concat(apps.Any(a => a.Kind == "mobile") ? new[] { "App store / MDM release" } : Array.Empty<string>())
                    .Concat(new[] { (s.Sites > 1 ? $"Phased rollout to {s.Sites} sites" : "Full go-live") + " and 4–6 weeks hypercare", "Handover to support (SLA) and close-out report" }).ToList(),
                "Pilot success criteria met; formal handover to support"));

            // Spread the weeks by each phase's share of hours (min 1 week each), keeping the total.
            var total = defs.Sum(d => Math.Max(d.hours, 1));
            var minWeeks = defs.Select((d, i) => i == 0 || i == 1 ? 2 : i == defs.Count - 1 ? 3 : 1).ToList();  // discovery, design ≥ 2 wk; pilot ≥ 3 wk
            var alloc = defs.Select((d, i) => Math.Max(minWeeks[i], (int)Math.Round(totalWeeks * Math.Max(d.hours, 1) / total))).ToList();
            var diff = totalWeeks - alloc.Sum();
            var order = Enumerable.Range(0, alloc.Count).OrderByDescending(i => alloc[i]).ToList();
            for (int k = 0; diff != 0 && k < 200; k++)
            {
                var i = order[k % order.Count];
                if (diff > 0) { alloc[i]++; diff--; }
                else if (alloc[i] > minWeeks[i]) { alloc[i]--; diff++; }
            }

            var phases = new List<RoadmapPhase>();
            var week = 1;
            for (int i = 0; i < defs.Count; i++)
            {
                phases.Add(new RoadmapPhase(i, defs[i].name, week, week + alloc[i] - 1, alloc[i], defs[i].deliv, defs[i].gate));
                week += alloc[i];
            }
            return phases;
        }

        private static List<OngoingCost> BuildOngoing(ScopeExtraction s, IReadOnlyList<ChosenApp> apps, decimal buildLow, decimal buildHigh)
        {
            var list = new List<OngoingCost>();
            var users = s.EstimatedUsers ?? 0;
            var sites = s.Sites ?? 0;
            var mobile = apps.Any(a => a.Kind == "mobile");
            var desktop = apps.Any(a => a.Kind == "desktop");

            // Hosting: base + users tier, SA region.
            var tier = users switch { > 5000 => 3m, > 1000 => 2m, > 200 => 1.4m, _ => 1m };
            list.Add(new("Cloud hosting (South African region): app service, SQL database, storage, backups, monitoring", "Monthly",
                RoundTo(8000m * tier, 100m), RoundTo(18000m * tier, 100m),
                $"R8k–R18k base × {tier:0.#} for " + (users > 0 ? $"~{users:N0} users" : "an unknown user count (assumed < 200)")));

            list.Add(new("Maintenance, support & SLA (bug fixes, patches, minor enhancements)", "Annual",
                RoundTo(buildLow * 0.15m, 1000m), RoundTo(buildHigh * 0.20m, 1000m), "15–20% of build cost per year"));

            list.Add(new("Licences & certificates (SSL, e-mail/SMS gateway, monitoring tools)", "Annual", 6000m, 25000m, "Typical third-party service bundle"));

            if (mobile)
            {
                list.Add(new("App store accounts (Apple Developer + Google Play)", "Annual", 2500m, 3000m, "Apple US$99/yr + Google US$25 once-off"));
                var devices = DeviceCount(s);
                list.Add(new($"Mobile device management (MDM) for ~{devices:N0} devices", "Monthly",
                    devices * 60m, devices * 120m, $"R60–R120 per device per month × {devices:N0} ({DeviceRule(s)})"));
            }
            if (desktop)
                list.Add(new("Code-signing certificate for the desktop installer", "Annual", 4000m, 9000m, "OV/EV code-signing certificate"));

            if (s.HardwareRequired || (mobile && s.OfflineRequired))
            {
                var devices = DeviceCount(s);
                list.Add(new($"Hardware: rugged tablets / scanners / printers (~{devices:N0} units)", "Once-off",
                    devices * 7000m, devices * 14000m, $"R7k–R14k per unit × {devices:N0} ({DeviceRule(s)})"));
            }

            if (sites > 0)
            {
                var visited = Math.Min(sites, 60);
                var remote = sites - visited;
                list.Add(new($"Rollout logistics: travel, on-site training and go-live support at {sites:N0} sites", "Once-off",
                    visited * 6000m + remote * 1500m, visited * 15000m + remote * 3000m,
                    $"R6k–R15k × {visited} site visits" + (remote > 0 ? $" + R1.5k–R3k × {remote} sites trained remotely / in clusters" : "")));
            }

            return list;
        }

        private static int DeviceCount(ScopeExtraction s) =>
            s.Sites is > 0 ? s.Sites.Value * 2 : s.EstimatedUsers is > 0 ? Math.Clamp(s.EstimatedUsers.Value / 4, 10, 500) : 20;

        private static string DeviceRule(ScopeExtraction s) =>
            s.Sites is > 0 ? "2 per site" : s.EstimatedUsers is > 0 ? "1 per 4 users, 10–500" : "assumed 20";
    }
}
