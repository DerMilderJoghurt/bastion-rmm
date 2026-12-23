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
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, AuditLog audit, Updates.AgentRollout rollout, Agents.InterfaceSettings interfaces, AssignmentUsage usage) : PageModel
{
    public sealed record Row(Guid Id, string Name, int Priority, string Type, bool Active, int Uses);

    public IReadOnlyList<Row> Rules { get; private set; } = [];
    public bool CanEdit { get; private set; }
    public string Section { get; private set; } = "rules";

    public async Task OnGetAsync(string? section, CancellationToken ct)
    {
        Section = section == "packages" ? "packages" : "rules";
        CanEdit = (await userAccess.GetAsync(ct)).HasGlobal(Permissions.AssignmentsEdit);
        var used = await usage.LoadAsync(ct);
        Rules = (await db.AssignmentRules.AsNoTracking()
            .OrderBy(r => r.Name)
            .Select(r => new Row(r.Id, r.Name, r.Priority, r.Type, r.Active, 0))
            .ToListAsync(ct)).Select(r => r with { Uses = used[r.Id].Count(u => !u.Loose) }).ToList();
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

    /// <summary>Verwendungen der markierten Regeln. Regeln, die mit gelöscht werden, zählen nicht.</summary>
    private async Task<List<AssignmentUse>> UsesAsync(List<Guid> ids, CancellationToken ct)
    {
        var uses = await usage.LoadAsync(ct);
        var together = ids.Select(id => $"/assignments/{id}").ToHashSet();
        return ids.SelectMany(id => uses[id]).Where(u => u.Href is null || !together.Contains(u.Href)).ToList();
    }

    /// <summary>Für den Dialog vor dem Löschen: Wo werden die Regeln verwendet?</summary>
    public async Task<IActionResult> OnGetUsesAsync(string? ids, CancellationToken ct)
    {
        var uses = await UsesAsync(ParseIds(ids), ct);
        var targets = uses.Select(u => u.Target).ToHashSet();
        var names = await db.AssignmentRules.AsNoTracking().Where(r => targets.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        return new JsonResult(uses.Select(u => new { target = names.GetValueOrDefault(u.Target), u.Name, u.Note, u.Href, rule = u.Type is not null, u.Loose }));
    }

    /// <param name="confirmed">Der Benutzer hat gesehen, welche Regeln allgemein von anderen Zuweisungen abhängen.</param>
    public async Task<IActionResult> OnPostDeleteAsync(string? ids, bool confirmed, CancellationToken ct)
    {
        if (!await CanEditAsync(ct)) return Forbid();
        var list = ParseIds(ids);
        if (list.Count == 0) return Result(false, "Keine Regel markiert.");
        var all = await db.AssignmentRules.ToListAsync(ct);
        var doomed = all.Where(r => list.Contains(r.Id)).ToList();
        // Andere Regeln träfen sonst still mehr oder weniger Geräte.
        var uses = await UsesAsync(list, ct);
        if (uses.FirstOrDefault(u => !u.Loose) is { } use)
            return Result(false, $"„{all.First(r => r.Id == use.Target).Name}“ wird noch verwendet: {use.Name}.");
        if (uses.Count > 0 && !confirmed)
            return Result(false, "Andere Zuweisungen hängen davon ab. Bitte die Seite neu laden und das Löschen bestätigen.");
        db.AssignmentRules.RemoveRange(doomed);
        await db.SaveChangesAsync(ct);
        await rollout.RefreshAsync(db, ct);
        await interfaces.RefreshAssignedAsync(db, ct);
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
