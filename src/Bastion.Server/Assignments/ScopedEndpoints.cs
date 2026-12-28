using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Einstellungen mit Abweichungen je Kunde, Standort und Gerät (ab 0.70.2, js/scoped.js): Zeitzone für Zeitpläne und Verfügbarkeitsanzeige.</summary>
public static class ScopedEndpoints
{
    public sealed record ZoneRequest(string? Mode, string? Zone);
    public sealed record ShowRequest(string? Scope, Guid? Id, bool? Show);
    /// <param name="Sub">Zweite Zeile, zum Beispiel „Standort, Muster GmbH“.</param>
    private sealed record Target(string Scope, Guid Id, string Name, string Sub, Guid? CustomerId, AuditTarget Audit);

    public static void Map(IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/scoped").RequireAuthorization();
        api.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Request.Method != "POST") return await next(context);
            try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            return await next(context);
        });

        // Alle Ziele für „Hinzufügen“ in den Einstellungen.
        api.MapGet("/targets", async (UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            if (!(await users.GetAsync(ct)).HasGlobal(Permissions.SettingsMonitoring)) return Results.Forbid();
            var sites = await db.Sites.AsNoTracking().OrderBy(s => s.Name).Select(s => new { s.Id, s.Name, s.CustomerId }).ToListAsync(ct);
            return Results.Json(new
            {
                customers = (await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).Select(c => new { c.Id, c.Name, sites = sites.Where(s => s.CustomerId == c.Id).Select(s => new { s.Id, s.Name }) }),
                devices = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname).Select(a => new { a.Id, Name = a.Hostname, Customer = a.Site!.Customer!.Name, server = (a.DeviceTypeOverride ?? a.DeviceType) == "Server" }).ToListAsync(ct),
            });
        });

        api.MapGet("/zones", async (UserAccess users, BastionDbContext db, ScheduleZones zones, CancellationToken ct) =>
        {
            if (!(await users.GetAsync(ct)).HasGlobal(Permissions.SettingsLanguageView)) return Results.Forbid();
            var rows = new List<object>();
            foreach (var (target, rule) in await OwnAsync(db, zones, ct))
            {
                var device = target.Scope == ScheduleZones.Device ? await DeviceAsync(db, target.Id, ct) : null;
                var zone = device is not null ? zones.For(device) : rule.Zone is { } id && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var fixedZone) ? new ScheduleZone(fixedZone, "") : null;
                rows.Add(new { target.Scope, target.Id, target.Name, target.Sub, zone = zone?.Label, fixedZone = rule.Zone is not null, unknown = zone?.Unknown == true, now = zone is null ? null : Now(zone.Zone) });
            }
            return Results.Json(rows);
        });

        api.MapGet("/zone/{scope}/{id:guid}", async (string scope, Guid id, UserAccess users, BastionDbContext db, ScheduleZones zones, CancellationToken ct) =>
        {
            if (await FindAsync(db, scope, id, ct) is not { } target) return Results.NotFound();
            if (!May(await users.GetAsync(ct), target)) return Results.Forbid();
            var own = zones.Own(scope, id);
            ScheduleZone inherited;
            string? reported = null, device = null, deviceNow = null;
            if (scope == ScheduleZones.Device)
            {
                var a = (await DeviceAsync(db, id, ct))!;
                inherited = zones.For(a, inherited: true);
                reported = ZoneNames.Of(a.TimeZone);
                if (ScheduleZones.DeviceZone(a.TimeZone) is { } zone) (device, deviceNow) = (ScheduleZone.Name(zone), Now(zone));
            }
            else inherited = scope == ScheduleZones.Site ? zones.ForScope(null, null, target.CustomerId, await db.Customers.Where(c => c.Id == target.CustomerId).Select(c => c.Name).FirstAsync(ct)) : zones.ForScope(null, null, null, null);
            var ask = scope == ScheduleZones.Site && zones.Own(ScheduleZones.Customer, target.CustomerId!.Value) is { Zone: null };
            return Results.Json(new
            {
                target.Name, scope, mode = own is null ? "inherit" : own.Zone is null ? "device" : "fixed", zone = own?.Zone,
                inherited = ask ? null : new { zone = inherited.Label, inherited.From, now = Now(inherited.Zone), inherited.Unknown }, reported, device, deviceNow,
                zones = ServerTimeZone.Choices.Concat(own?.Zone is { } z ? [z] : []).Distinct().Select(x => new { id = x, label = x.Replace('_', ' '), now = Now(TimeZoneInfo.FindSystemTimeZoneById(x)) }),
            });
        });

        api.MapPost("/zone/{scope}/{id:guid}", async (string scope, Guid id, ZoneRequest request, UserAccess users, BastionDbContext db, ScheduleZones zones, AuditLog audit, CancellationToken ct) =>
        {
            if (await FindAsync(db, scope, id, ct) is not { } target) return Results.NotFound();
            if (!May(await users.GetAsync(ct), target)) return Results.Forbid();
            if (request.Mode is not ("inherit" or "device" or "fixed") || request.Mode == "fixed" && !ServerTimeZone.IsValid(request.Zone)) return Results.BadRequest();
            ZoneRule? rule = request.Mode switch { "inherit" => null, "device" => new(), _ => new() { Zone = request.Zone } };
            if (await zones.SaveAsync(db, scope, id, rule, ct))
            {
                await zones.RefreshAsync(db, ct);
                await audit.WriteAsync("schedule.timezone", target.Audit, rule?.Text ?? "erbt", ct);
            }
            return Results.Json(new { ok = true });
        });

        api.MapGet("/availability", async (UserAccess users, BastionDbContext db, AvailabilityRules rules, CancellationToken ct)
            => (await users.GetAsync(ct)).HasGlobal(Permissions.SettingsMonitoringView)
                ? Results.Json(new { global = rules.Global.Show, rows = (await OwnAsync(db, rules, ct)).Select(r => new { r.Target.Scope, r.Target.Id, r.Target.Name, r.Target.Sub, show = r.Rule.Show }) }) : Results.Forbid());

        api.MapPost("/availability", async (ShowRequest request, UserAccess users, BastionDbContext db, AvailabilityRules rules, AuditLog audit, CancellationToken ct) =>
        {
            if (!(await users.GetAsync(ct)).HasGlobal(Permissions.SettingsMonitoring)) return Results.Forbid();
            var global = request.Scope == AvailabilityRules.GlobalScope;
            var target = global ? null : await FindAsync(db, request.Scope, request.Id ?? default, ct);
            if (!global && target is null || global && request.Show is null) return Results.BadRequest();
            var rule = request.Show is { } show ? new AvailabilityRule { Show = show } : null;
            if (await rules.SaveAsync(db, request.Scope!, target?.Id ?? Guid.Empty, rule, ct))
                await audit.WriteAsync("settings.availability", target?.Audit, (global ? "Alle Kunden: " : "") + (rule is null ? "erbt" : rule.Show ? "anzeigen" : "ausblenden"), ct);
            return Results.Json(new { ok = true });
        });
    }

    private static string Now(TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).ToString("HH:mm");

    private static bool May(EffectiveAccess access, Target target)
        => access.HasGlobal(Permissions.SettingsLanguage) || access.Has(target.Scope == ScheduleZones.Device ? Permissions.DevicesConfigureTimezone : Permissions.CustomersEditRules, target.CustomerId);

    private static Task<AgentEntity?> DeviceAsync(BastionDbContext db, Guid id, CancellationToken ct) => db.Agents.AsNoTracking().Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == id, ct);

    private static async Task<Target?> FindAsync(BastionDbContext db, string? scope, Guid id, CancellationToken ct) => scope switch
    {
        ScheduleZones.Customer when await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } c => new(scope, id, c.Name, "Kunde", c.Id, c),
        ScheduleZones.Site when await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct) is { } s => new(scope, id, s.Name, $"Standort, {s.Customer!.Name}", s.CustomerId, s),
        ScheduleZones.Device when await DeviceAsync(db, id, ct) is { } a => new(scope, id, a.Hostname, $"Gerät, {a.Site?.Customer?.Name ?? "nicht zugeordnet"}", a.Site?.CustomerId, a),
        _ => null,
    };

    /// <summary>Alle eigenen Regeln außer der globalen, Kunden zuerst.</summary>
    private static async Task<List<(Target Target, T Rule)>> OwnAsync<T>(BastionDbContext db, ScopedRules<T> rules, CancellationToken ct) where T : class, IScopedRule<T>, new()
    {
        List<(Target Target, T Rule)> list = [];
        foreach (var (scope, id, rule) in rules.All)
            if (await FindAsync(db, scope, id, ct) is { } target) list.Add((target, rule));
        string[] order = [ScopedRules<T>.Customer, ScopedRules<T>.Site, ScopedRules<T>.Device];
        return list.OrderBy(x => Array.IndexOf(order, x.Target.Scope)).ThenBy(x => x.Target.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
