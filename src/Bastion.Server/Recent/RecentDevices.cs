using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Recent;

/// <summary>
/// Zuletzt verwendete Geräte im Benutzerprofil (ab 0.39.0, vorher nur im Browser): dieselbe Liste auf jedem Rechner.
/// Gespeichert werden nur Geräte-IDs und das Anheften; Name und Standort kommen beim Anzeigen frisch aus der Datenbank,
/// und nur für Geräte, die der Benutzer sehen darf.
/// </summary>
public static class RecentDevices
{
    /// <summary>Höchstens so viele nicht angeheftete Einträge; angeheftete zählen mit, bis zu <see cref="MaxTotal"/>.</summary>
    public const int MaxRecent = 8;
    public const int MaxTotal = 20;

    public sealed record Entry(Guid Id, bool Pinned);
    public sealed record View(Guid Id, string Name, string Sub, string Type, bool Pinned, string? Href = null, NetworkDevices.DeviceIcon? Look = null,
        string? Platform = null, bool Online = false, IReadOnlyList<string>? Acts = null, NetworkDevices.NetworkDeviceLink? Net = null, string? Site = null);

    public static List<Entry> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return (JsonSerializer.Deserialize<List<Entry>>(json, JsonSerializerOptions.Web) ?? []).DistinctBy(e => e.Id).Take(MaxTotal).ToList(); }
        catch (JsonException) { return []; }
    }

    public static string Serialize(List<Entry> list) => JsonSerializer.Serialize(list, JsonSerializerOptions.Web);

    /// <summary>Gerät nach vorne holen und die Liste kürzen. Angeheftete behalten ihren Platz, ihre Reihenfolge legt seit 0.76.1 der Benutzer fest.</summary>
    public static List<Entry> Visit(List<Entry> list, Guid id)
    {
        if (list.Any(e => e.Id == id && e.Pinned)) return Trim(list);
        var next = new List<Entry> { new(id, false) };
        next.AddRange(list.Where(e => e.Id != id));
        return Trim(next);
    }

    public static List<Entry> Trim(List<Entry> list)
    {
        var pinned = list.Where(e => e.Pinned).Take(MaxTotal).ToList();
        var rest = list.Where(e => !e.Pinned).Take(Math.Max(0, Math.Min(MaxRecent, MaxTotal - pinned.Count)));
        // Reihenfolge wie bisher: angeheftete zuerst, dann die zuletzt besuchten.
        return [.. pinned, .. rest];
    }

    /// <summary>Angeheftete in dieser Reihenfolge (ab 0.76.1). Was darin fehlt, zum Beispiel ein gerade nicht sichtbares Gerät, bleibt hinten stehen.</summary>
    public static List<Entry> Sort(List<Entry> list, IReadOnlyList<Guid> order)
    {
        int Place(Entry e) => order.Contains(e.Id) ? order.ToList().IndexOf(e.Id) : int.MaxValue;
        return [.. list.Where(e => e.Pinned).OrderBy(Place), .. list.Where(e => !e.Pinned)];
    }

    public static List<Entry> Apply(List<Entry> list, string op, Guid id) => op switch
    {
        "pin" => list.Select(e => e.Id == id ? e with { Pinned = true } : e).ToList(),
        "unpin" => list.Select(e => e.Id == id ? e with { Pinned = false } : e).ToList(),
        "remove" => list.Where(e => e.Id != id).ToList(),
        _ => list,
    };

    /// <summary>Für die Seitenleiste: Einträge mit aktuellem Namen, nur sichtbare Geräte.</summary>
    public static async Task<List<View>> LoadAsync(BastionDbContext db, Guid userId, EffectiveAccess access, AgentConnectionTracker tracker, RustDesk.RustDeskService rustDesk, Remote.RemoteRules remoteRules, CancellationToken ct)
    {
        var json = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.RecentDevicesJson).FirstOrDefaultAsync(ct);
        var list = Parse(json);
        if (list.Count == 0) return [];
        var ids = list.Select(e => e.Id).ToList();
        var devices = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView)
            .Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.Hostname, Customer = a.Site != null ? a.Site.Customer!.Name : null, Site = a.Site != null ? a.Site.Name : null, CustomerId = a.Site != null ? (Guid?)a.Site.CustomerId : null, Agent = a })
            .ToListAsync(ct);
        var byId = devices.ToDictionary(d => d.Id);
        var network = await NetworkDevices.NetworkDeviceLink.WithDetails(NetworkDevices.NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access).Where(d => ids.Contains(d.Id))).ToDictionaryAsync(d => d.Id, ct);
        // Für das Rechtsklickmenü, dieselben Aktionen wie in der Geräteliste.
        var usable = devices.Count == 0 ? new HashSet<Guid>() : await rustDesk.UsableAsync(db, ct);
        var locks = await remoteRules.ResolveAsync(db, devices.Select(d => d.Agent).ToList(), ct);
        var networkLocks = await remoteRules.NetworkLocksAsync(db, network.Values, ct);
        return list.Where(e => byId.ContainsKey(e.Id) || network.ContainsKey(e.Id)).Select(e =>
        {
            if (network.TryGetValue(e.Id, out var n))
            {
                var link = NetworkDevices.NetworkDeviceLink.For(n, access, tracker, networkLocks[n.Id]);
                return new View(e.Id, n.Name, n.Site is null ? n.Customer!.Name : $"{n.Customer!.Name} · {n.Site.Name}", NetworkDevices.NetworkDeviceKinds.Class, e.Pinned,
                    NetworkDevices.NetworkDeviceLink.HrefOf(e.Id), NetworkDevices.NetworkDeviceKinds.Find(n.Kind).View, Acts: link.Acts, Net: link, Site: n.SiteId?.ToString());
            }
            var d = byId[e.Id];
            var sub = d.Customer is null ? "nicht zugeordnet" : $"{d.Customer} · {d.Site}";
            return new View(e.Id, d.Hostname, sub, d.Agent.EffectiveDeviceType ?? "", e.Pinned, null, NetworkDevices.NetworkDeviceKinds.ForAgent(d.Agent).View,
                d.Agent.OsPlatform, tracker.IsConnected(e.Id), Pages.IndexModel.ActsFor(access, d.CustomerId, d.Agent, locks[e.Id], usable.Contains(e.Id)), Site: d.Agent.SiteId?.ToString());
        }).ToList();
    }

    /// <summary>Besuch einer Geräteseite merken (die Seite hat das Leserecht schon geprüft).</summary>
    public static async Task RecordVisitAsync(BastionDbContext db, Guid userId, Guid deviceId, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return;
        var before = user.RecentDevicesJson;
        user.RecentDevicesJson = Serialize(Visit(Parse(before), deviceId));
        if (user.RecentDevicesJson != before) await db.SaveChangesAsync(ct);
    }

    public sealed record ChangeRequest(string? Op, Guid? Id, List<Guid>? Import, List<Guid>? Order = null);

    public static IEndpointRouteBuilder MapRecentDevices(this IEndpointRouteBuilder app)
    {
        // Anheften, Lösen, Entfernen; „import“ übernimmt einmalig die alte Liste aus dem Browser, wenn das Profil noch leer ist.
        app.MapPost("/api/me/recent", async (ChangeRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, RustDesk.RustDeskService rustDesk, Remote.RemoteRules remoteRules, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid) return Results.Unauthorized();
            var access = await users.GetAsync(ct);
            if (!access.HasAny(Permissions.DevicesView)) return Results.Forbid();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct);
            if (user is null) return Results.Unauthorized();
            var list = Parse(user.RecentDevicesJson);
            if (req.Op == "import")
            {
                if (list.Count == 0 && req.Import is { Count: > 0 } import)
                {
                    var ids = import.Distinct().Take(MaxTotal).ToList();
                    var visible = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView)
                        .Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
                    list = Trim(ids.Where(visible.Contains).Select(id => new Entry(id, false)).ToList());
                }
            }
            else if (req.Op is "pin" or "unpin" or "remove" && req.Id is { } id) list = Trim(Apply(list, req.Op, id));
            else if (req is { Op: "sort", Order: { Count: > 0 and <= 200 } order }) list = Trim(Sort(list, order));
            else return Results.BadRequest();
            user.RecentDevicesJson = Serialize(list);
            await db.SaveChangesAsync(ct);
            return Results.Json(await LoadAsync(db, uid, access, tracker, rustDesk, remoteRules, ct));
        }).RequireAuthorization();
        return app;
    }
}
