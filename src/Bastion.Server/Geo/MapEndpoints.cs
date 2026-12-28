using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Geo;

/// <summary>Daten für die Weltkarte und den Dialog „Ort festlegen“ (js/map.js, js/worldmap.js).</summary>
public static class MapEndpoints
{
    /// <param name="Lat">null = wieder automatisch.</param>
    public sealed record PinRequest(string Scope, Guid Id, double? Lat, double? Lon, string? Place, string? Country);

    public static IEndpointRouteBuilder MapDeviceMap(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/map", async (UserAccess users, BastionDbContext db, GeoData geo, AgentConnectionTracker tracker, OfflineSettings offline, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            return access.HasAny(Permissions.DevicesViewMap) ? Results.Json(new { places = await DeviceMap.LoadAsync(db, access, geo, tracker, offline, ct), loading = geo.Running, error = geo.Sources.FirstOrDefault(s => s.On && s.Month is null)?.Error }) : Results.Forbid();
        }).RequireAuthorization();

        app.MapGet("/api/map/search", async (string? q, UserAccess users, GeoData geo, CancellationToken ct)
            => (await users.GetAsync(ct)).HasAny(Permissions.DevicesViewMap) ? Results.Json(geo.Search((q ?? "")[..Math.Min(q?.Length ?? 0, 100)])) : Results.Forbid()).RequireAuthorization();

        app.MapGet("/api/map/near", async (double lat, double lon, UserAccess users, GeoData geo, CancellationToken ct)
            => (await users.GetAsync(ct)).HasAny(Permissions.DevicesViewMap) ? Valid(lat, lon) ? Results.Json(geo.Near(lat, lon)) : Results.BadRequest() : Results.Forbid()).RequireAuthorization();

        app.MapPost("/api/map/pin", async (PinRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, GeoData geo, AuditLog audit, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            var access = await users.GetAsync(ct);
            AuditTarget name; string action; Guid target;
            if (req.Scope == "site")
            {
                if (await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == req.Id, ct) is not { } site || !access.Has(Permissions.CustomersView, site.CustomerId)) return Results.NotFound();
                if (!access.Has(Permissions.CustomersEditSites, site.CustomerId)) return Results.Forbid();
                (name, action, target) = (site, "site.location", site.Id);
            }
            else if (req.Scope == "device" && await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == req.Id, ct) is { } agent)
            {
                if (!access.Has(Permissions.DevicesViewMap, agent.Site?.CustomerId)) return Results.NotFound();
                if (!access.Has(Permissions.DevicesEditSite, agent.Site?.CustomerId)) return Results.Forbid();
                (name, action, target) = (agent, "device.location", agent.Id);
            }
            else if (req.Scope == "device" && await db.NetworkDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == req.Id, ct) is { } device)
            {
                if (!access.Has(Permissions.DevicesViewMap, device.CustomerId)) return Results.NotFound();
                if (!access.Has(Permissions.DevicesEditSite, device.CustomerId)) return Results.Forbid();
                (name, action, target) = (device, "netdevice.location", device.Id);
            }
            else return Results.NotFound();

            var pin = await db.GeoPins.FirstOrDefaultAsync(p => p.Scope == req.Scope && p.TargetId == target, ct);
            if (req.Lat is not { } lat || req.Lon is not { } lon)
            {
                if (pin is null) return Results.Ok();
                db.GeoPins.Remove(pin);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(action, name, "Wieder automatisch", ct);
                return Results.Ok();
            }
            if (!Valid(lat, lon)) return Results.BadRequest();
            var near = string.IsNullOrWhiteSpace(req.Place) ? geo.Near(lat, lon) : null;
            if (pin is null) db.GeoPins.Add(pin = new() { Scope = req.Scope, TargetId = target });
            (pin.Lat, pin.Lon, pin.AtUtc, pin.By) = (Math.Round(lat, 5), Math.Round(lon, 5), DateTimeOffset.UtcNow, http.User.Identity?.Name ?? "");
            pin.Place = Clip(near?.Place ?? req.Place ?? "");
            pin.Country = near?.Country ?? (req.Country is { Length: 2 } c && c.All(char.IsAsciiLetter) ? c.ToUpperInvariant() : null);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(action, name, pin.Place.Length > 0 ? pin.Place : FormattableString.Invariant($"{pin.Lat}, {pin.Lon}"), ct);
            return Results.Ok();
        }).RequireAuthorization();
        return app;
    }

    private static string Clip(string text) => text.Replace("\0", "", StringComparison.Ordinal).Trim() is var t && t.Length > 100 ? t[..100] : t;
    private static bool Valid(double lat, double lon) => double.IsFinite(lat) && double.IsFinite(lon) && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180;
}
