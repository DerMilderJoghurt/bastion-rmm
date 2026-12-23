using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Assignments;

/// <summary>Zuweisungen (ab 0.28.0): Liste der Regeln und Reiter Check-Pakete.</summary>
[RequirePermission(Permissions.AssignmentsView)]
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, AuditLog audit, Updates.AgentRollout rollout, Agents.InterfaceSettings interfaces, Bastion.Server.Remote.RemoteRules remoteRules) : PageModel
{
    public sealed record Row(Guid Id, string Name, int Priority, string Type, bool Active, int Uses);

    public IReadOnlyList<Row> Rules { get; private set; } = [];
    public bool CanEdit { get; private set; }
    public string Section { get; private set; } = "rules";

    public async Task OnGetAsync(string? section, CancellationToken ct)
    {
        Section = section == "packages" ? "packages" : "rules";
        CanEdit = (await userAccess.GetAsync(ct)).HasGlobal(Permissions.AssignmentsEdit);
        var used = (rollout.Settings.Stages ?? []).Where(s => s.RuleId is not null).Select(s => s.RuleId!.Value).Concat(interfaces.Assignments.Select(a => a.RuleId)).Concat(remoteRules.Assignments.Select(a => a.RuleId)).CountBy(id => id).ToDictionary();
        Rules = (await db.AssignmentRules.AsNoTracking()
            .OrderBy(r => r.Name)
            // Verwendung: Reihenfolge der Agent-Updates und Agent-Oberfläche. Check-Pakete, Jobs und Richtlinien kommen später.
            .Select(r => new Row(r.Id, r.Name, r.Priority, r.Type, r.Active, 0))
            .ToListAsync(ct)).Select(r => r with { Uses = used.GetValueOrDefault(r.Id) }).ToList();
    }

    private async Task<bool> CanEditAsync(CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(Permissions.AssignmentsEdit);

    private static JsonResult Result(bool ok, string message, object? extra = null) => new(new { ok, message, extra });

    public async Task<IActionResult> OnPostCreateAsync(string? name, CancellationToken ct)
    {
        if (!await CanEditAsync(ct)) return Forbid();
        var clean = Validation.Clean(name, 200);
        if (clean.Length == 0) return Result(false, "Bitte einen Namen angeben.");
        var now = DateTimeOffset.UtcNow;
        var rule = new AssignmentRuleEntity
        {
            Id = Guid.CreateVersion7(), Name = clean, CreatedUtc = now, UpdatedUtc = now,
            CreatedBy = User.Identity?.Name ?? "",
            FilterJson = AssignmentFilter.Serialize(FilterNode.EmptyGroup()),
        };
        db.AssignmentRules.Add(rule);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("assignment.create", rule, ct: ct);
        return Result(true, "Angelegt.", new { id = rule.Id });
    }

    public async Task<IActionResult> OnPostDuplicateAsync(Guid id, CancellationToken ct)
    {
        if (!await CanEditAsync(ct)) return Forbid();
        var src = await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (src is null) return Result(false, "Die Regel gibt es nicht mehr.");
        var now = DateTimeOffset.UtcNow;
        var copy = new AssignmentRuleEntity
        {
            Id = Guid.CreateVersion7(), Name = Validation.Clean($"{src.Name} (Kopie)", 200), Priority = src.Priority, Type = src.Type,
            Active = false, AllCustomers = src.AllCustomers, CustomerIds = [.. src.CustomerIds], SiteIds = [.. src.SiteIds],
            FilterJson = src.FilterJson, CreatedUtc = now, UpdatedUtc = now, CreatedBy = User.Identity?.Name ?? "",
        };
        db.AssignmentRules.Add(copy);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("assignment.duplicate", copy, $"Vorlage: {src.Name}", ct);
        return Result(true, $"„{copy.Name}“ angelegt (inaktiv).", new { id = copy.Id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? ids, CancellationToken ct)
    {
        if (!await CanEditAsync(ct)) return Forbid();
        var list = ParseIds(ids);
        if (list.Count == 0) return Result(false, "Keine Regel markiert.");
        var all = await db.AssignmentRules.ToListAsync(ct);
        var doomed = all.Where(r => list.Contains(r.Id)).ToList();
        // Regeln, die eine zu löschende Regel über „Mitglied von Regel“ verwenden, verlören ihre Bedingung still.
        var users = all.Where(r => !list.Contains(r.Id))
            .Where(r => AssignmentFilter.Parse(r.FilterJson).Descendants().Any(n => n.Field == "rule" && Guid.TryParse(n.Value, out var g) && list.Contains(g)))
            .Select(r => r.Name).ToList();
        if (users.Count > 0)
            return Result(false, $"Wird noch in {string.Join(", ", users.Take(5).Select(n => $"„{n}“"))}{(users.Count > 5 ? " …" : "")} über „Mitglied von Regel“ verwendet.");
        if (doomed.FirstOrDefault(r => rollout.StageOf(r.Id) is not null) is { } inUse)
            return Result(false, $"„{inUse.Name}“ wird noch in der Reihenfolge der Agent-Updates verwendet (Einstellungen → Agent-Version).");
        if (doomed.FirstOrDefault(r => interfaces.Assignments.Any(a => a.RuleId == r.Id)) is { } shown)
            return Result(false, $"„{shown.Name}“ wird noch für die Agent-Oberfläche verwendet (Einstellungen → Agent-Oberfläche).");
        if (doomed.FirstOrDefault(r => remoteRules.Assignments.Any(a => a.RuleId == r.Id)) is { } asked)
            return Result(false, $"„{asked.Name}“ wird noch für die Fernwartung verwendet (Einstellungen → Fernwartung).");
        db.AssignmentRules.RemoveRange(doomed);
        await db.SaveChangesAsync(ct);
        foreach (var r in doomed) await audit.WriteAsync("assignment.delete", r, ct: ct);
        return Result(true, doomed.Count == 1 ? $"„{doomed[0].Name}“ gelöscht." : $"{doomed.Count} Regeln gelöscht.");
    }

    public async Task<IActionResult> OnPostActiveAsync(string? ids, bool active, CancellationToken ct)
    {
        if (!await CanEditAsync(ct)) return Forbid();
        var list = ParseIds(ids);
        var rules = await db.AssignmentRules.Where(r => list.Contains(r.Id) && r.Active != active).ToListAsync(ct);
        foreach (var r in rules) { r.Active = active; r.UpdatedUtc = DateTimeOffset.UtcNow; }
        await db.SaveChangesAsync(ct);
        await rollout.RefreshAsync(db, ct);
        await interfaces.RefreshAssignedAsync(db, ct);
        foreach (var r in rules) await audit.WriteAsync("assignment.active", r, active ? "aktiv" : "inaktiv", ct);
        return Result(true, active ? "Aktiviert." : "Deaktiviert.");
    }

    internal static List<Guid> ParseIds(string? ids)
        => (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().Take(500).ToList();
}
