using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Remote;

/// <summary>Weitere Netze ansehen, ändern und testen (ab 0.80.0, js/extra-networks.js).</summary>
public static class ExtraNetEndpoints
{
    public sealed record AddRequest(string? Text);
    public sealed record NetRequest(string? Net, bool On);

    public static void Map(IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/networks/{scope}/{id:guid}").RequireAuthorization();
        api.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Request.Method != "POST") return await next(context);
            try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            return await next(context);
        });

        api.MapGet("/", async (string scope, Guid id, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            if (await ExtraNets.FindAsync(db, scope, id, ct) is not { } place) return Results.NotFound();
            if (!MayView(access, place)) return Results.Forbid();
            var agent = place.AgentId is null ? null : await db.Agents.AsNoTracking().FirstAsync(a => a.Id == id, ct);
            return Results.Json(new
            {
                place.Name, scope, customer = place.CustomerName, customerId = place.CustomerId, site = place.SiteName, siteId = place.SiteId, max = ExtraNetworks.Max, canEdit = MayEdit(access, place),
                editCustomer = place.CustomerId is { } c && await ExtraNets.FindAsync(db, ExtraNets.Customer, c, ct) is { } above && MayEdit(access, above),
                nets = (await ExtraNets.ForAsync(db, place, ct)).Select(n => new { net = n.Cidr, n.Description, n.From, n.Source, n.On, n.OffAt }),
                online = agent is not null && tracker.IsConnected(id), supported = agent is null || ExtraNets.Supported(agent), picks = agent is not null && Agents.SmallAgents.PicksNetworks(agent), needs = AgentFeatures.ExtraNetsMinVersion, version = agent?.AgentVersion,
            });
        });

        api.MapPost("/add", async (string scope, Guid id, AddRequest request, UserAccess users, BastionDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (place, denied) = await EditableAsync(scope, id, users, db, ct);
            if (place is null || denied is not null) return denied!;
            var (entries, problem) = ExtraNetworks.Parse(request.Text);
            if (problem is null && entries.Count == 0) problem = "Bitte mindestens ein Netz angeben, zum Beispiel 10.20.0.0/24.";
            if (problem is not null) return Failed(problem);
            var (known, own) = (await ExtraNets.ForAsync(db, place, ct), await ExtraNets.Own(db, place).ToListAsync(ct));
            var (added, changed, already) = (new List<ExtraNetworkEntity>(), new List<string>(), new List<string>());
            foreach (var (net, description) in entries)
            {
                var text = net.ToString();
                if (own.Find(n => n.Net == text && !n.Off) is { } mine)
                {
                    if (mine.Description == description) already.Add(text); else { mine.Description = description; changed.Add(text); }
                    continue;
                }
                var above = known.FirstOrDefault(n => n.Cidr == text);
                if (above is { On: true }) { already.Add(text); continue; }
                // Hier ausgeschaltet: Wer es noch einmal einträgt, will es wieder haben.
                if (own.Find(n => n.Net == text && n.Off) is { } off)
                {
                    if (above is null) (off.Off, off.Description) = (false, description); else db.ExtraNetworks.Remove(off);
                    changed.Add(text);
                    continue;
                }
                added.Add(ExtraNets.Entry(place, text, description, off: false, users.UserName, DateTimeOffset.UtcNow));
            }
            if (added.Count > 0 && await ExtraNets.FullAsync(db, place, added, ct) is { } full)
                return Failed($"An einem Gerät gelten höchstens {ExtraNetworks.Max} Netze, die vom Kunden und Standort zählen mit. Bei „{full}“ wären es mehr.");
            db.ExtraNetworks.AddRange(added);
            await db.SaveChangesAsync(ct);
            foreach (var n in added) await audit.WriteAsync("networks.add", place.Audit, n.Description.Length > 0 ? $"{n.Net}, {n.Description}" : n.Net, CancellationToken.None);
            foreach (var n in changed) await audit.WriteAsync("networks.edit", place.Audit, n, CancellationToken.None);
            var message = (added.Count, changed.Count, already.Count) switch
            {
                (0, 0, _) => already.Count == 1 ? $"{already[0]} gilt hier schon." : "Diese Netze gelten hier schon.",
                (0, _, _) => "Gespeichert.",
                (1, _, _) => $"{added[0].Net} hinzugefügt.",
                var (n, _, _) => $"{n} Netze hinzugefügt.",
            };
            return Results.Json(new { ok = true, message, added = added.Select(n => n.Net) });
        });

        api.MapPost("/remove", async (string scope, Guid id, NetRequest request, UserAccess users, BastionDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (place, denied) = await EditableAsync(scope, id, users, db, ct);
            if (place is null || denied is not null) return denied!;
            if (await ExtraNets.Own(db, place).Where(n => n.Net == request.Net && !n.Off).ExecuteDeleteAsync(ct) == 0) return Failed("Das Netz ist hier nicht mehr eingetragen.");
            await audit.WriteAsync("networks.remove", place.Audit, request.Net!, CancellationToken.None);
            return Results.Json(new { ok = true, message = $"{request.Net} entfernt." });
        });

        api.MapPost("/toggle", async (string scope, Guid id, NetRequest request, UserAccess users, BastionDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (place, denied) = await EditableAsync(scope, id, users, db, ct);
            if (place is null || denied is not null) return denied!;
            var net = (await ExtraNets.ForAsync(db, place, ct)).FirstOrDefault(n => n.Cidr == request.Net);
            if (net is null || net.From == scope) return Failed("Dieses Netz kommt nicht von oben.");
            if (request.On)
            {
                if (net.OffAt is not null && net.OffAt != scope) return Failed("Es ist am Standort ausgeschaltet. Schalte es dort wieder ein.");
                await ExtraNets.Own(db, place).Where(n => n.Net == net.Cidr && n.Off).ExecuteDeleteAsync(ct);
            }
            else if (net.On)
            {
                db.ExtraNetworks.Add(ExtraNets.Entry(place, net.Cidr, "", off: true, users.UserName, DateTimeOffset.UtcNow));
                await db.SaveChangesAsync(ct);
            }
            await audit.WriteAsync(request.On ? "networks.on" : "networks.off", place.Audit, net.Cidr, CancellationToken.None);
            return Results.Json(new { ok = true, message = request.On ? $"{net.Cidr} gilt hier wieder." : $"{net.Cidr} gilt hier nicht mehr." });
        });

        // Von welchen Geräten aus lässt sich testen? Kunde und Standort erreichen selbst nichts.
        api.MapGet("/devices", async (string scope, Guid id, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, CancellationToken ct) =>
        {
            if (await ExtraNets.FindAsync(db, scope, id, ct) is not { } place) return Results.NotFound();
            if (!MayView(await users.GetAsync(ct), place)) return Results.Forbid();
            var devices = await db.Agents.AsNoTracking().Where(a => a.Site!.CustomerId == place.CustomerId && (place.SiteId == null || a.SiteId == place.SiteId) && a.RemovalRequestedUtc == null)
                .OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname, a.AgentVersion, Site = a.Site!.Name, Type = a.DeviceTypeOverride ?? a.DeviceType }).ToListAsync(ct);
            return Results.Json(devices.Where(d => tracker.IsConnected(d.Id) && AgentFeatures.Supports(d.AgentVersion, AgentFeatures.ExtraNetsMinVersion)).OrderByDescending(d => AgentEntity.IsServerLike(AgentEntity.Normalize(d.Type))).Take(500).Select(d => new { d.Id, name = d.Hostname, d.Site }));
        });

        // nets: nur diese, sonst alle, die am Gerät gelten.
        api.MapGet("/check", async (string scope, Guid id, string? nets, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, AgentActionService actions, CancellationToken ct) =>
        {
            if (scope != ExtraNets.Device || await ExtraNets.FindAsync(db, scope, id, ct) is not { } place) return Results.NotFound();
            var access = await users.GetAsync(ct);
            if (!MayView(access, place)) return Results.Forbid();
            var agent = await db.Agents.AsNoTracking().FirstAsync(a => a.Id == id, ct);
            if (!ExtraNets.Supported(agent)) return Failed($"Dafür braucht das Gerät mindestens Agent {AgentFeatures.ExtraNetsMinVersion}, installiert ist {agent.AgentVersion}.");
            if (!tracker.IsConnected(id)) return Failed("Das Gerät ist offline.");
            var known = (await ExtraNets.ForAsync(db, place, ct)).Select(n => n.Cidr).ToList();
            // Andere Netze darf nur testen, wer sie auch eintragen darf. Sonst ließe sich so jedes Netz abklopfen.
            var asked = nets is null ? known : nets.Split(',').Select(ExtraNetworks.Read).OfType<NetPrefix>().Select(n => n.ToString()).Where(n => known.Contains(n) || MayEdit(access, place)).Distinct().Take(ExtraNetworks.Max).ToList();
            var result = await actions.RunAsync(id, AgentActions.NetCheck, new Dictionary<string, string> { ["nets"] = string.Join(',', asked) }, users.UserName, ct);
            if (!result.Ok) return Failed(result.Message);
            var found = Read(result.Output);
            if (found is null) return Failed("Die Antwort des Geräts ist unlesbar.");
            return Results.Json(new { ok = true, found.Own, found.Results, routes = found.Routes.Where(r => !known.Contains(r.Net)) });
        });
    }

    private static NetCheckDto? Read(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<NetCheckDto>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    private static IResult Failed(string message) => Results.Json(new { ok = false, message });

    private static async Task<(ExtraNets.Place? Place, IResult? Denied)> EditableAsync(string scope, Guid id, UserAccess users, BastionDbContext db, CancellationToken ct)
        => await ExtraNets.FindAsync(db, scope, id, ct) is not { } place ? (null, Results.NotFound()) : MayEdit(await users.GetAsync(ct), place) ? (place, null) : (null, Results.Forbid());

    internal static bool MayView(EffectiveAccess access, ExtraNets.Place place) => access.Has(Permissions.Any.VpnNetwork, place.CustomerId) || MayEdit(access, place);

    /// <summary>Netze am Kunden und Standort gelten für viele Geräte. Dafür braucht es zusätzlich das Recht, Kunden zu bearbeiten.</summary>
    internal static bool MayEdit(EffectiveAccess access, ExtraNets.Place place)
        => access.Has(Permissions.NetworksEdit, place.CustomerId) && (place.Scope == ExtraNets.Device || access.Has(Permissions.CustomersEditRules, place.CustomerId));
}
