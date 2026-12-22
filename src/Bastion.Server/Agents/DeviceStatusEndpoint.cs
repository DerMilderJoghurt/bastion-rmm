using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Aktueller Verbindungsstatus eines Geräts, gefragt vor dem Öffnen eines eigenen Fensters (ab 0.45.1).</summary>
public static class DeviceStatusEndpoint
{
    public static IEndpointRouteBuilder MapDeviceStatus(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/devices/{id:guid}/online", async (Guid id, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            var visible = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).AnyAsync(a => a.Id == id, ct);
            return visible ? Results.Json(new { online = tracker.IsConnected(id) }) : Results.NotFound();
        }).RequireAuthorization();
        return app;
    }
}
