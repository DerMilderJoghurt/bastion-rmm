using System.Security.Claims;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Rechte des angemeldeten Benutzers für die laufende Anfrage (einmal geladen).</summary>
public sealed class UserAccess(IHttpContextAccessor http, BastionDbContext db)
{
    public const string UserIdClaim = "bastion:uid";
    public const string StampClaim = "bastion:stamp";

    /// <summary>Kommt die Anfrage mit einem API-Key, dessen Id und Rolle (ab 0.93.0).</summary>
    public const string ApiKeyClaim = "bastion:apikey", ApiRoleClaim = "bastion:apirole";

    /// <summary>Bei einem verbundenen KI-Programm der Benutzer, der zugestimmt hat (ab 0.95.0). Seine Rechte sind die Obergrenze.</summary>
    public const string GrantorClaim = "bastion:grantor";

    private EffectiveAccess? _access;

    /// <summary>Welches Recht der laufenden Anfrage gefehlt hat, siehe <see cref="EffectiveAccess.Missing"/>.</summary>
    public string? Missing => _access?.Missing;

    public Guid? UserId => GetUserId(http.HttpContext?.User);
    public Guid? ApiKeyId => Id(http.HttpContext?.User, ApiKeyClaim);
    /// <summary>Wer handelt: der Benutzer oder der API-Key. Beides sind eindeutige Ids.</summary>
    public Guid? ActorId => UserId ?? ApiKeyId;
    public string UserName => http.HttpContext?.User.Identity?.Name ?? "";

    public static Guid? GetUserId(ClaimsPrincipal? user) => Id(user, UserIdClaim);
    private static Guid? Id(ClaimsPrincipal? user, string claim) => Guid.TryParse(user?.FindFirst(claim)?.Value, out var id) ? id : null;

    public async Task<EffectiveAccess> GetAsync(CancellationToken ct = default)
    {
        if (_access is not null) return _access;
        _access = UserId is { } id ? new EffectiveAccess(await LoadGrantsAsync(db, id, ct))
            : ApiKeyId is not null && Id(http.HttpContext?.User, ApiRoleClaim) is { } role ? await RoleAsync(db, role, Id(http.HttpContext?.User, GrantorClaim), ct)
            : EffectiveAccess.None;
        return _access;
    }

    private (int PageSize, RemotePrefs Prefs, string? Tables, bool Hidden, bool QuietRuns, bool LongTables, bool OneRowTabs)? _profile;

    private async Task<(int PageSize, RemotePrefs Prefs, string? Tables, bool Hidden, bool QuietRuns, bool LongTables, bool OneRowTabs)> GetProfileAsync(CancellationToken ct)
    {
        if (_profile is { } known) return known;
        var row = UserId is { } id ? await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => new { u.PageSize, u.RemotePrefsJson, u.TableLayoutsJson, u.ShowHiddenFiles, u.QuietRuns, u.LongTables, u.OneRowTabs }).FirstOrDefaultAsync(ct) : null;
        var profile = (row is null ? PageSizes.Default : PageSizes.Clean(row.PageSize), RemotePrefs.Parse(row?.RemotePrefsJson) ?? new(), row?.TableLayoutsJson, row?.ShowHiddenFiles ?? false, row?.QuietRuns ?? false, row?.LongTables ?? false, row?.OneRowTabs ?? true);
        _profile = profile;
        return profile;
    }

    /// <summary>Einträge pro Seite aus dem Profil (ab 0.45.0).</summary>
    public async Task<int> GetPageSizeAsync(CancellationToken ct = default) => (await GetProfileAsync(ct)).PageSize;

    /// <summary>Selbst eingestellte Spalten der Tabellen (ab 0.70.1).</summary>
    public async Task<Dictionary<string, TableLayout>> GetTableLayoutsAsync(CancellationToken ct = default) => TableLayouts.Parse((await GetProfileAsync(ct)).Tables);

    /// <summary>Ob Dateibrowser versteckte Dateien und Ordner zeigen (ab 0.71.0), siehe hidden-files.js.</summary>
    public async Task<bool> GetShowHiddenAsync(CancellationToken ct = default) => (await GetProfileAsync(ct)).Hidden;

    /// <summary>Ergebnisse von Checks, die jemand von Hand ausführt, nicht melden (ab 0.76.0), siehe check-alarm.js.</summary>
    public async Task<bool> GetQuietRunsAsync(CancellationToken ct = default) => (await GetProfileAsync(ct)).QuietRuns;

    /// <summary>Tabellen in voller Länge statt bis zum unteren Fensterrand (ab 0.79.0), siehe fit.js.</summary>
    public async Task<bool> GetLongTablesAsync(CancellationToken ct = default) => (await GetProfileAsync(ct)).LongTables;

    /// <summary>true = alle Reiter bei Geräten und Kunden, notfalls in zwei Zeilen, false = der Rest unter „Mehr“ (ab 0.98.0), siehe tab-row.js.</summary>
    public async Task<bool> GetOneRowTabsAsync(CancellationToken ct = default) => (await GetProfileAsync(ct)).OneRowTabs;

    /// <summary>Einstellungen der Fernwartung aus dem Profil, auch wo Fernwartung, Shell und „URL im Agentennetz“ aufgehen (ab 0.67.0).</summary>
    public async Task<RemotePrefs> GetRemotePrefsAsync(CancellationToken ct = default) => (await GetProfileAsync(ct)).Prefs;

    public static async Task<List<(string, Guid?)>> LoadGrantsAsync(BastionDbContext db, Guid userId, CancellationToken ct)
    {
        var roleIds = db.Users.Where(u => u.Id == userId && u.RoleId != null).Select(u => u.RoleId!.Value);
        var rows = await db.PermissionGrants.AsNoTracking()
            .Where(g => g.UserId == userId || (g.RoleId != null && roleIds.Contains(g.RoleId.Value)))
            .Select(g => new { g.Permission, g.CustomerId })
            .ToListAsync(ct);
        return rows.Select(r => (r.Permission, r.CustomerId)).ToList();
    }

    /// <summary>Was eine Rolle für sich allein erlaubt.</summary>
    public static async Task<EffectiveAccess> RoleAsync(BastionDbContext db, Guid role, CancellationToken ct)
        => new((await db.PermissionGrants.AsNoTracking().Where(g => g.RoleId == role).Select(g => new { g.Permission, g.CustomerId }).ToListAsync(ct)).Select(g => (g.Permission, g.CustomerId)));

    /// <param name="grantor">Benutzer, über dessen Rechte es nicht hinausgeht; null = die Rolle gilt allein.</param>
    public static async Task<EffectiveAccess> RoleAsync(BastionDbContext db, Guid role, Guid? grantor, CancellationToken ct)
        => await RoleAsync(db, role, ct) is var access && grantor is { } user ? access.Within(new(await LoadGrantsAsync(db, user, ct))) : access;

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
