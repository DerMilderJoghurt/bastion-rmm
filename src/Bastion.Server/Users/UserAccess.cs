using System.Security.Claims;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Rechte des angemeldeten Benutzers für die laufende Anfrage (einmal geladen).</summary>
public sealed class UserAccess(IHttpContextAccessor http, BastionDbContext db)
{
    public const string UserIdClaim = "bastion:uid";
    public const string StampClaim = "bastion:stamp";

    private EffectiveAccess? _access;

    public Guid? UserId => GetUserId(http.HttpContext?.User);
    public string UserName => http.HttpContext?.User.Identity?.Name ?? "";

    public static Guid? GetUserId(ClaimsPrincipal? user)
        => Guid.TryParse(user?.FindFirst(UserIdClaim)?.Value, out var id) ? id : null;

    public async Task<EffectiveAccess> GetAsync(CancellationToken ct = default)
    {
        if (_access is not null) return _access;
        var id = UserId;
        _access = id is null ? EffectiveAccess.None : new EffectiveAccess(await LoadGrantsAsync(db, id.Value, ct));
        return _access;
    }

    private int? _pageSize;

    /// <summary>Einträge pro Seite aus dem Profil (ab 0.45.0).</summary>
    public async Task<int> GetPageSizeAsync(CancellationToken ct = default)
        => _pageSize ??= UserId is { } id
            ? PageSizes.Clean(await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => u.PageSize).FirstOrDefaultAsync(ct))
            : PageSizes.Default;

    public static async Task<List<(string, Guid?)>> LoadGrantsAsync(BastionDbContext db, Guid userId, CancellationToken ct)
    {
        var roleIds = db.Users.Where(u => u.Id == userId && u.RoleId != null).Select(u => u.RoleId!.Value);
        var rows = await db.PermissionGrants.AsNoTracking()
            .Where(g => g.UserId == userId || (g.RoleId != null && roleIds.Contains(g.RoleId.Value)))
            .Select(g => new { g.Permission, g.CustomerId })
            .ToListAsync(ct);
        return rows.Select(r => (r.Permission, r.CustomerId)).ToList();
    }

    /// <summary>Geräte, auf die der Benutzer mit diesem Recht zugreifen darf.</summary>
    public static IQueryable<AgentEntity> FilterDevices(IQueryable<AgentEntity> query, EffectiveAccess access, string permission)
    {
        var ids = access.CustomerIds(permission);
        if (ids is null) return query;
        var list = ids.ToList();
        return query.Where(a => a.Site != null && list.Contains(a.Site.CustomerId));
    }

    public static IQueryable<CustomerEntity> FilterCustomers(IQueryable<CustomerEntity> query, EffectiveAccess access, string permission)
    {
        var ids = access.CustomerIds(permission);
        if (ids is null) return query;
        var list = ids.ToList();
        return query.Where(c => list.Contains(c.Id));
    }
}
