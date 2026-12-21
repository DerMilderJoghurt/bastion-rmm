using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Daten für den Rechte-Editor eines Benutzers oder einer Gruppe.</summary>
public sealed class PermissionEditorView
{
    public sealed record Scope(Guid? CustomerId, string Label, int Count);

    /// <summary>Gewählter Bereich: <c>null</c> = alle Kunden.</summary>
    public Guid? CustomerId { get; init; }
    public string ScopeLabel { get; init; } = "Alle Kunden";
    public IReadOnlyList<Scope> Scopes { get; init; } = [];
    /// <summary>Kunden, für die noch keine eigenen Rechte vergeben sind (zum Hinzufügen).</summary>
    public IReadOnlyList<(Guid Id, string Name)> OtherCustomers { get; init; } = [];
    public IReadOnlySet<string> Granted { get; init; } = new HashSet<string>();
    public bool CanEdit { get; init; }
    /// <summary>Formular-Handler der Seite (z. B. „Permissions“).</summary>
    public string Handler { get; init; } = "Permissions";
}

/// <summary>Lädt und speichert Rechte je Bereich (alle Kunden oder ein Kunde) für einen Benutzer oder eine Gruppe.</summary>
public static class GrantEditor
{
    public static async Task<PermissionEditorView> LoadAsync(BastionDbContext db, Guid? userId, Guid? groupId, Guid? customerId, bool canEdit, CancellationToken ct)
    {
        var grants = await Query(db, userId, groupId).AsNoTracking().ToListAsync(ct);
        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var names = customers.ToDictionary(c => c.Id, c => c.Name);
        if (customerId is { } cid && !names.ContainsKey(cid)) customerId = null;

        var scopes = new List<PermissionEditorView.Scope> { new(null, "Alle Kunden", grants.Count(g => g.CustomerId == null)) };
        scopes.AddRange(grants.Where(g => g.CustomerId != null).GroupBy(g => g.CustomerId!.Value)
            .Where(g => names.ContainsKey(g.Key))
            .Select(g => new PermissionEditorView.Scope(g.Key, names[g.Key], g.Count()))
            .OrderBy(s => s.Label));
        if (customerId is { } selected && scopes.All(s => s.CustomerId != selected))
            scopes.Add(new(selected, names[selected], 0));

        return new PermissionEditorView
        {
            CustomerId = customerId,
            ScopeLabel = customerId is { } c ? names[c] : "Alle Kunden",
            Scopes = scopes,
            OtherCustomers = customers.Where(c => scopes.All(s => s.CustomerId != c.Id)).Select(c => (c.Id, c.Name)).ToList(),
            Granted = grants.Where(g => g.CustomerId == customerId).Select(g => g.Permission).ToHashSet(),
            CanEdit = canEdit,
        };
    }

    /// <summary>
    /// Setzt die Rechte eines Bereichs. Unbekannte und nicht beschränkbare Rechte in einem Kundenbereich
    /// werden ignoriert. Gibt eine kurze Beschreibung der Änderung zurück (für das Protokoll), oder <c>null</c>.
    /// </summary>
    public static async Task<string?> ApplyAsync(BastionDbContext db, Guid? userId, Guid? groupId, Guid? customerId, IEnumerable<string> selected, CancellationToken ct)
    {
        var wanted = selected.Where(p => customerId is null
                ? Permissions.IsKnown(p)
                : Permissions.Find(p) is { CustomerScoped: true })
            .ToHashSet();
        var existing = await Query(db, userId, groupId).Where(g => g.CustomerId == customerId).ToListAsync(ct);

        var removed = existing.Where(g => !wanted.Contains(g.Permission)).ToList();
        var added = wanted.Where(p => existing.All(g => g.Permission != p)).ToList();
        db.PermissionGrants.RemoveRange(removed);
        foreach (var p in added)
            db.PermissionGrants.Add(new PermissionGrantEntity { Id = Guid.CreateVersion7(), UserId = userId, GroupId = groupId, Permission = p, CustomerId = customerId });
        if (removed.Count == 0 && added.Count == 0) return null;

        var parts = new List<string>();
        if (added.Count > 0) parts.Add("+ " + string.Join(", ", added.Select(Permissions.LabelOf)));
        if (removed.Count > 0) parts.Add("− " + string.Join(", ", removed.Select(g => Permissions.LabelOf(g.Permission))));
        return string.Join("; ", parts);
    }

    private static IQueryable<PermissionGrantEntity> Query(BastionDbContext db, Guid? userId, Guid? groupId)
        => userId is { } u ? db.PermissionGrants.Where(g => g.UserId == u) : db.PermissionGrants.Where(g => g.GroupId == groupId);
}
