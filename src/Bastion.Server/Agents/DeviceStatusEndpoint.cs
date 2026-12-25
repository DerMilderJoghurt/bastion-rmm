using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Aktueller Verbindungsstatus eines Geräts, gefragt vor dem Öffnen eines eigenen Fensters (ab 0.45.1).</summary>
public static class DeviceStatusEndpoint
{
    public static IEndpointRouteBuilder MapDeviceStatus(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/devices/{id:guid}/online", async (Guid id, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, OfflineSettings offline, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            var agent = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).FirstOrDefaultAsync(a => a.Id == id, ct);
            if (agent is null) return Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            var online = tracker.IsConnected(id);
            var maintenance = Maintenance.Covers(agent, await Maintenance.SitesAsync(db, now, ct), now);
            return Results.Json(new { online, state = DeviceState.For(agent, online, maintenance || agent.SiteId is { } site && (await Commissioning.SitesAsync(db, ct)).Contains(site), now, offline.Current) });
        }).RequireAuthorization();
        // Kopf des Geräts und „Benutzer / Gruppen“ fragen alle paar Sekunden nach (ab 0.70.4).
        app.MapGet("/api/devices/{id:guid}/sessions", async (Guid id, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, CancellationToken ct) =>
            await UserAccess.FilterDevices(db.Agents.AsNoTracking(), await users.GetAsync(ct), Permissions.DevicesView).FirstOrDefaultAsync(a => a.Id == id, ct) is { } agent
                ? Results.Json(DeviceSessions.View(agent, tracker.IsConnected(id)) with { Desktop = AgentFeatures.HasRemoteDesktop(agent) }) : Results.NotFound()).RequireAuthorization();
        return app;
    }
}
