namespace Bastion.Server.Users;

/// <summary>
/// Berechnete Rechte eines Benutzers aus eigenen Rechten und denen seiner Rolle. Rechte addieren sich,
/// es gibt keine Verbote. Ein Recht gilt entweder für alle Kunden oder für eine Menge einzelner Kunden.
/// </summary>
public sealed class EffectiveAccess
{
    private readonly HashSet<string> _global = [];
    private readonly Dictionary<string, HashSet<Guid>> _perCustomer = [];

    public static readonly EffectiveAccess None = new([]);

    public EffectiveAccess(IEnumerable<(string Permission, Guid? CustomerId)> grants)
    {
        foreach (var (permission, customerId) in grants)
        {
            // Vollzugriff gilt nur ohne Kundenbeschränkung, sonst könnte man über einen Kunden Benutzer verwalten.
            if (permission == Permissions.FullAccess && customerId is not null) continue;
            foreach (var p in Permissions.Expand(permission))
            {
                var info = Permissions.Find(p);
                if (customerId is null || info is null || !info.CustomerScoped)
                {
                    // Nicht beschränkbare Rechte gelten nur, wenn sie global vergeben sind.
                    if (customerId is null) _global.Add(p);
                    continue;
                }
                if (!_perCustomer.TryGetValue(p, out var set)) _perCustomer[p] = set = [];
                set.Add(customerId.Value);
            }
        }
    }

    public bool IsFullAccess => _global.Contains(Permissions.FullAccess);

    /// <summary>Recht für alle Kunden (und für Geräte ohne Standort).</summary>
    public bool HasGlobal(string permission) => _global.Contains(permission);

    /// <summary>Recht für mindestens einen Kunden oder global, z. B. für Menüpunkte.</summary>
    public bool HasAny(string permission) => _global.Contains(permission) || _perCustomer.ContainsKey(permission);

    /// <summary>Recht für einen Kunden. <c>null</c> = Gerät ohne Standort: dafür zählt nur ein globales Recht.</summary>
    public bool Has(string permission, Guid? customerId)
        => _global.Contains(permission)
           || customerId is { } id && _perCustomer.TryGetValue(permission, out var set) && set.Contains(id);

    /// <summary>Kunden, für die das Recht gilt. <c>null</c> = alle Kunden.</summary>
    public IReadOnlySet<Guid>? CustomerIds(string permission)
        => _global.Contains(permission) ? null
            : _perCustomer.TryGetValue(permission, out var set) ? set : new HashSet<Guid>();

    /// <summary>Enthält dieser Zugang alles, was der andere darf? Wer einen API-Key anlegt, gibt damit nie mehr weiter, als er selbst darf.</summary>
    public bool Covers(EffectiveAccess other)
        => (!other.IsFullAccess || IsFullAccess) && other.List().All(p => HasGlobal(p.Permission) || p.Customers is { } customers && customers.All(c => Has(p.Permission, c)));

    /// <summary>Nur was beide dürfen, je Recht und Kunde.</summary>
    public EffectiveAccess Within(EffectiveAccess limit)
    {
        if (limit.IsFullAccess) return this;
        if (IsFullAccess) return limit;
        var both = new EffectiveAccess([]);
        foreach (var p in _global.Where(limit._global.Contains)) both._global.Add(p);
        foreach (var p in Permissions.All.Select(p => p.Key).Where(p => !both._global.Contains(p)))
        {
            var (mine, theirs) = (CustomerIds(p), limit.CustomerIds(p));
            var shared = mine is null ? theirs! : theirs is null ? mine : mine.Where(theirs.Contains).ToHashSet();
            if (shared.Count > 0) both._perCustomer[p] = [.. shared];
        }
        return both;
    }

    /// <summary>Alle wirksamen Rechte mit ihrem Geltungsbereich, z. B. für die Anzeige.</summary>
    public IEnumerable<(string Permission, IReadOnlySet<Guid>? Customers)> List()
        => Permissions.All.Select(p => p.Key).Where(HasAny).Select(p => (p, CustomerIds(p)));
}
