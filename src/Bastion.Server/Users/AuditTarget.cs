using Bastion.Server.Data;

namespace Bastion.Server.Users;

/// <summary>
/// Worauf sich ein Protokolleintrag bezieht (ab 0.46.0). Entitäten lassen sich direkt übergeben; ein bloßer Text
/// bekommt seine Art aus der Aktion (<see cref="AuditActions.TypeOf"/>). Der Kunde wird beim Schreiben ergänzt.
/// </summary>
public sealed record AuditTarget(string Type, string Name)
{
    /// <summary>Id des Ziels (Standort, Benutzer, Gruppe …) für den Link im Activity Feed. Bei Geräten <see cref="AgentId"/>.</summary>
    public Guid? Id { get; init; }
    public Guid? AgentId { get; init; }
    public Guid? SiteId { get; init; }
    public Guid? CustomerId { get; init; }

    public static AuditTarget Device(Guid id, string hostname, Guid? siteId = null) => new("device", hostname) { AgentId = id, SiteId = siteId };

    public static implicit operator AuditTarget(string name) => new("", name);
    public static implicit operator AuditTarget(AgentEntity a) => Device(a.Id, a.Hostname, a.SiteId);
    public static implicit operator AuditTarget(NetworkDeviceEntity d) => new("network", d.Name) { Id = d.Id, SiteId = d.SiteId, CustomerId = d.CustomerId };
    public static implicit operator AuditTarget(M365TenantEntity t) => new("m365", t.Name) { Id = t.Id, CustomerId = t.CustomerId };
    public static implicit operator AuditTarget(CustomerEntity c) => new("customer", c.Name) { Id = c.Id, CustomerId = c.Id };
    public static implicit operator AuditTarget(SiteEntity s) => new("site", s.Name) { Id = s.Id, SiteId = s.Id, CustomerId = s.CustomerId };
    public static implicit operator AuditTarget(UserEntity u) => new("user", u.Username) { Id = u.Id };
    public static implicit operator AuditTarget(RoleEntity g) => new("role", g.Name) { Id = g.Id };
    public static implicit operator AuditTarget(AssignmentRuleEntity r) => new("assignment", r.Name) { Id = r.Id };
    public static implicit operator AuditTarget(CheckPackageEntity p) => new("checkpackage", p.Name) { Id = p.Id };
    public static implicit operator AuditTarget(CustomFieldEntity f) => new("customfield", f.Name) { Id = f.Id };
}
