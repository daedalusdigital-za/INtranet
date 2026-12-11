using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;
using ProjectTracker.API.Models.Finance.Creditors;

namespace ProjectTracker.API.Services.Finance;

/// <summary>
/// Who may do what on Finance › Creditors › Cashflow. Each action maps to a set of creditors roles
/// (Users.Permissions keys such as cred.bank). Defaults follow the spec; an admin can change the
/// mapping in Admin settings › Cashflow without code changes (stored as SystemSettings
/// <c>Cashflow.Perm.&lt;action&gt;</c> = comma-separated role keys). Company scoping comes from CompanyAccess.
/// </summary>
public static class CashflowAccess
{
    public const string View = "view";
    public const string Capture = "capture";
    public const string Delete = "delete";
    public const string Download = "download";
    public const string Log = "log";
    public const string Share = "share";
    public const string Settings = "settings";

    public static readonly (string Key, string Title, string Hint)[] Actions =
    {
        (View, "View Cashflow tab and balances", "See the group position, balances and history"),
        (Capture, "Upload statement or enter amount", "Capture balances one at a time or in bulk"),
        (Delete, "Delete a capture", "Soft-delete with a reason; kept in the audit log"),
        (Download, "Download statements", "Accountants and admins only, always. Everyone who can view gets a preview instead"),
        (Log, "View download log", "Who downloaded which statement, when and from where"),
        (Share, "Create external share links", "Time-limited links for auditors or external accountants"),
        (Settings, "Change staleness thresholds & permissions", "This page"),
    };

    /// <summary>Roles that can be ticked in the matrix.</summary>
    public static readonly (string Key, string Title)[] Roles =
    {
        (CreditorWorkflow.RoleBank, "Treasury"),
        (CreditorWorkflow.RoleAccountant, "Accountants"),
        (CreditorWorkflow.RoleClerk, "Creditors team"),
        (CreditorWorkflow.RoleDirector, "Directors"),
        (CreditorWorkflow.RoleReadOnly, "Other finance users"),
    };

    public static readonly Dictionary<string, string[]> Defaults = new()
    {
        [View] = new[] { CreditorWorkflow.RoleBank, CreditorWorkflow.RoleAccountant, CreditorWorkflow.RoleClerk, CreditorWorkflow.RoleDirector },
        [Capture] = new[] { CreditorWorkflow.RoleBank, CreditorWorkflow.RoleAccountant },
        [Delete] = new[] { CreditorWorkflow.RoleBank },
        [Download] = new[] { CreditorWorkflow.RoleAccountant },
        [Log] = new[] { CreditorWorkflow.RoleBank, CreditorWorkflow.RoleAccountant },
        [Share] = new[] { CreditorWorkflow.RoleBank },
        [Settings] = new[] { CreditorWorkflow.RoleBank },
    };

    public static string SettingKey(string action) => "Cashflow.Perm." + action;
    public const string StaleAmberKey = "Cashflow.Stale.Amber";
    public const string StaleRedKey = "Cashflow.Stale.Red";

    public sealed class Matrix
    {
        public Dictionary<string, string[]> RolesFor { get; init; } = new();
        public int StaleAmber { get; init; } = 8;
        public int StaleRed { get; init; } = 15;
    }

    public static async Task<Matrix> LoadMatrixAsync(ApplicationDbContext db)
    {
        var rows = await db.SystemSettings.AsNoTracking().Where(s => s.Key.StartsWith("Cashflow.")).ToDictionaryAsync(s => s.Key, s => s.Value ?? "");
        var map = new Dictionary<string, string[]>();
        foreach (var (key, _, _) in Actions)
            map[key] = rows.TryGetValue(SettingKey(key), out var csv)
                ? csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : Defaults[key];
        int Int(string k, int d) => rows.TryGetValue(k, out var v) && int.TryParse(v, out var i) && i > 0 ? i : d;
        return new Matrix { RolesFor = map, StaleAmber = Int(StaleAmberKey, 8), StaleRed = Int(StaleRedKey, 15) };
    }

    public sealed class Grants
    {
        public bool View { get; init; } public bool Capture { get; init; } public bool Delete { get; init; }
        public bool Download { get; init; } public bool Log { get; init; } public bool Share { get; init; } public bool Settings { get; init; }
        public string Role { get; init; } = "";
        public bool Has(string action) => action switch
        {
            CashflowAccess.View => View, CashflowAccess.Capture => Capture, CashflowAccess.Delete => Delete, CashflowAccess.Download => Download,
            CashflowAccess.Log => Log, CashflowAccess.Share => Share, CashflowAccess.Settings => Settings, _ => false
        };
    }

    /// <summary>Resolve the signed-in user's grants from their effective finance permissions ∪ the matrix.</summary>
    public static async Task<Grants> ForAsync(ApplicationDbContext db, ClaimsPrincipal user, Matrix? matrix = null)
    {
        matrix ??= await LoadMatrixAsync(db);
        var eff = await FinanceAuthority.EffectiveAsync(db, user);
        var admin = user.IsAdmin() || eff.Contains("*") || eff.Contains(CreditorWorkflow.RoleAdmin);
        bool Allowed(string action) => admin || matrix.RolesFor[action].Any(eff.Contains);
        var role = admin ? "Admin"
            : eff.Contains(CreditorWorkflow.RoleBank) ? "Treasury"
            : eff.Contains(CreditorWorkflow.RoleAccountant) ? "Accountant"
            : eff.Contains(CreditorWorkflow.RoleDirector) ? "Director"
            : eff.Contains(CreditorWorkflow.RoleClerk) ? "Creditors clerk"
            : eff.Contains(CreditorWorkflow.RoleReadOnly) ? "Read-only" : "Finance";
        return new Grants
        {
            View = Allowed(View), Capture = Allowed(Capture), Delete = Allowed(Delete),
            // Fixed rule, not the matrix: only accountants and admins take statement files away. Others preview them.
            Download = admin || eff.Contains(CreditorWorkflow.RoleAccountant),
            Log = Allowed(Log), Share = Allowed(Share), Settings = Allowed(Settings), Role = role
        };
    }
}
