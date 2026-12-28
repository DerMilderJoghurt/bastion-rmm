using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Daten für den Rechte-Editor eines Benutzers oder einer Rolle.</summary>
public sealed class PermissionEditorView
{
    public sealed record Scope(Guid? CustomerId, string Label, int Count);

    /// <summary>Gewählter Bereich: <c>null</c> = alle Kunden.</summary>
    public Guid? CustomerId { get; init; }
    public string ScopeLabel { get; init; } = "Alle Kunden";
    public IReadOnlyList<Scope> Scopes { get; init; } = [];
    /// <summary>Kunden, für die noch keine eigenen Rechte vergeben sind (zum Hinzufügen).</summary>
    public IReadOnlyList<(Guid Id, string Name)> OtherCustomers { get; init; } = [];
    /// <summary>Eigene Rechte in diesem Bereich, samt allem, was sie einschließen.</summary>
    public IReadOnlySet<string> Granted { get; init; } = new HashSet<string>();
    /// <summary>Was ohnehin schon gilt, mit dem Grund: aus der Rolle des Benutzers oder weil es für alle Kunden vergeben ist (ab 0.107.0).</summary>
    public IReadOnlyDictionary<string, string> Inherited { get; init; } = new Dictionary<string, string>();
    /// <summary>Vollzugriff, der sich hier nicht ändern lässt: Systemrolle, Rolle des Benutzers oder für alle Kunden vergeben.</summary>
    public bool Everything { get; init; }
    public bool CanEdit { get; init; }
    /// <summary>Formular-Handler der Seite (z. B. „Permissions“).</summary>
    public string Handler { get; init; } = "Permissions";
}

/// <summary>Lädt und speichert Rechte je Bereich (alle Kunden oder ein Kunde) für einen Benutzer oder eine Rolle.</summary>
public static class GrantEditor
{
    public static async Task<PermissionEditorView> LoadAsync(BastionDbContext db, Guid? userId, Guid? roleId, Guid? customerId, bool canEdit, CancellationToken ct)
    {
        var grants = await Query(db, userId, roleId).AsNoTracking().ToListAsync(ct);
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

        var granted = grants.Where(g => g.CustomerId == customerId).SelectMany(g => Permissions.Expand(g.Permission)).ToHashSet();
        var inherited = new Dictionary<string, string>();
        if (customerId is not null)
            foreach (var p in grants.Where(g => g.CustomerId == null).SelectMany(g => Permissions.Expand(g.Permission))) inherited[p] = ForAll;
        // Die Rolle zuletzt: Sie ist der Grund, nach dem man sucht, wenn ein Benutzer etwas darf.
        if (userId is { } user && await db.Users.Where(u => u.Id == user).Select(u => u.RoleId).FirstOrDefaultAsync(ct) is { } role)
            foreach (var g in await Query(db, null, role).AsNoTracking().Where(g => g.CustomerId == null || g.CustomerId == customerId).ToListAsync(ct))
                foreach (var p in Permissions.Expand(g.Permission)) inherited[p] = FromRole;

        return new PermissionEditorView
        {
            CustomerId = customerId,
            ScopeLabel = customerId is { } c ? names[c] : "Alle Kunden",
            Scopes = scopes,
            OtherCustomers = customers.Where(c => scopes.All(s => s.CustomerId != c.Id)).Select(c => (c.Id, c.Name)).ToList(),
            Granted = granted,
            Inherited = inherited,
            Everything = inherited.ContainsKey(Permissions.FullAccess) || (!canEdit && granted.Contains(Permissions.FullAccess)),
            CanEdit = canEdit,
        };
    }

    public const string FromRole = "aus der Rolle", ForAll = "für alle Kunden";
    /// <summary>Der Grund, wenn das Recht zusätzlich hier angehakt ist.</summary>
    public static string Also(string reason) => reason == FromRole ? "auch aus der Rolle" : "auch für alle Kunden";

    /// <summary>
    /// Setzt die Rechte eines Bereichs. Unbekannte und nicht beschränkbare Rechte in einem Kundenbereich
    /// werden ignoriert. Gibt eine kurze Beschreibung der Änderung zurück (für das Protokoll), oder <c>null</c>.
    /// </summary>
    public static async Task<string?> ApplyAsync(BastionDbContext db, Guid? userId, Guid? roleId, Guid? customerId, IEnumerable<string> selected, CancellationToken ct)
    {
        // Was ein Recht einschließt, wird mit gespeichert, damit die Seite zeigt, was wirklich gilt. Namen von früher stehen für ihre ganze Gruppe.
        var wanted = selected.SelectMany(p => p == Permissions.FullAccess ? [p] : Permissions.Expand(p))
            .Where(p => customerId is null ? Permissions.IsKnown(p) : Permissions.Find(p) is { CustomerScoped: true }).ToHashSet();
        var existing = await Query(db, userId, roleId).Where(g => g.CustomerId == customerId).ToListAsync(ct);

        var removed = existing.Where(g => !wanted.Contains(g.Permission)).ToList();
        var added = wanted.Where(p => existing.All(g => g.Permission != p)).ToList();
        db.PermissionGrants.RemoveRange(removed);
        foreach (var p in added)
            db.PermissionGrants.Add(new PermissionGrantEntity { Id = Guid.CreateVersion7(), UserId = userId, RoleId = roleId, Permission = p, CustomerId = customerId });
        if (removed.Count == 0 && added.Count == 0) return null;

        var parts = new List<string>();
        if (added.Count > 0) parts.Add("+ " + Describe(added));
        if (removed.Count > 0) parts.Add("− " + Describe(removed.Select(g => g.Permission)));
        return string.Join("; ", parts);
    }

    /// <summary>„Taskmanager: Prozesse ansehen, Prozesse beenden; Dienste (alles)“, nach Thema gebündelt, damit auch große Änderungen ins Protokoll passen.</summary>
    public static string Describe(IEnumerable<string> rights)
    {
        var keys = rights.ToHashSet();
        var topics = Permissions.All.Where(p => keys.Contains(p.Key)).GroupBy(p => (p.Area, p.Topic))
            .Select(g => g.Count() is > 1 and var n && n == Permissions.All.Count(p => (p.Area, p.Topic) == g.Key) ? $"{g.Key.Topic} (alles)" : $"{g.Key.Topic}: {string.Join(", ", g.Select(p => p.Label))}");
        return string.Join("; ", keys.Where(k => Permissions.Find(k) is null).Select(Permissions.LabelOf).Concat(topics));
    }

    private static IQueryable<PermissionGrantEntity> Query(BastionDbContext db, Guid? userId, Guid? roleId)
        => userId is { } u ? db.PermissionGrants.Where(g => g.UserId == u) : db.PermissionGrants.Where(g => g.RoleId == roleId);
}
