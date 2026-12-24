using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>Aktionen für markierte Geräte, bei denen jedes Gerät sein eigenes Ergebnis hat (ab 0.70.2).</summary>
public sealed partial class IndexModel
{
    /// <summary>So viele Geräte bekommen ihren Auftrag gleichzeitig.</summary>
    private const int AtOnce = 32;

    /// <summary>Was mit einem der markierten Geräte geschehen ist.</summary>
    public sealed record BulkRow(string Name, bool Ok, string Text);

    private static string? BulkPermission(string? op) => op switch
    {
        "restart" or "shutdown" => Permissions.DevicesPower,
        "inventory" => Permissions.DevicesInventory,
        "scan" => Permissions.VulnerabilitiesManage,
        _ => null,
    };

    private async Task<IActionResult> BulkRunAsync(string op, IReadOnlyList<Guid> ids, int delay, string? message, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var permission = BulkPermission(op)!;
        if (!access.HasAny(permission)) return Result(false, "Für die markierten Geräte fehlt das Recht.");
        // Geräte, die der Benutzer nicht sehen darf, tauchen auch in der Antwort nicht mit Namen auf.
        var agents = await UserAccess.FilterDevices(db.Agents.Include(a => a.Site), access, Permissions.DevicesView).Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        var network = await NetworkDevices.NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access).Where(d => ids.Contains(d.Id)).Select(d => d.Name).ToListAsync(ct);
        List<BulkRow> rows = [.. network.Select(n => new BulkRow(n, false, "Netzwerkgerät ohne Agent"))];
        List<AgentEntity> chosen = [];
        foreach (var a in agents)
        {
            var problem = !access.Has(permission, a.Site?.CustomerId) ? "Dafür fehlt dir das Recht"
                : a.RemovalRequestedUtc is not null ? "Wird gerade entfernt"
                : op == "shutdown" && !tracker.IsConnected(a.Id) ? "Offline" : null;
            if (problem is null) chosen.Add(a);
            else rows.Add(new(a.Hostname, false, problem));
        }

        var user = User.Identity?.Name ?? "unbekannt";
        var waiting = 0;
        switch (op)
        {
            case "inventory":
                foreach (var a in chosen)
                {
                    if (!tracker.IsConnected(a.Id)) { rows.Add(new(a.Hostname, true, "Offline, inventarisiert sich beim nächsten Verbinden von selbst")); continue; }
                    await hub.RequestInventoryAsync(tracker, a.Id);
                    await audit.WriteAsync("device.inventory", a, "", ct);
                    rows.Add(new(a.Hostname, true, "Angefordert"));
                }
                break;
            case "scan":
                await scans.RequestAsync(db, chosen.Select(a => a.Id).ToList(), user, ct);
                foreach (var a in chosen)
                {
                    var online = tracker.IsConnected(a.Id);
                    if (!online) waiting++;
                    await audit.WriteAsync("vuln.scan", a, online ? "" : "sobald das Gerät online ist", ct);
                    rows.Add(new(a.Hostname, true, online ? "Vorgemerkt" : "Vorgemerkt, startet sobald es online ist"));
                }
                break;
            default:
                delay = Math.Clamp(delay, 0, 24 * 3600);
                var args = new Dictionary<string, string> { ["delay"] = delay.ToString() };
                if (message?.Trim() is { Length: > 0 } text) args["message"] = text.Length > 500 ? text[..500] : text;
                foreach (var a in chosen.Where(a => !tracker.IsConnected(a.Id)).ToList())
                {
                    chosen.Remove(a);
                    var later = await queue.AddAsync(db, audit, a, permission, AgentActions.Restart, args, "device.restart", delay > 0 ? $"in {delay} s" : "sofort", userAccess, ct);
                    if (later.Ok) waiting++;
                    rows.Add(new(a.Hostname, later.Ok, later.Ok ? "Vorgemerkt, startet neu, sobald es online ist" : later.Message));
                }
                using (var slots = new SemaphoreSlim(AtOnce))
                {
                    var tasks = chosen.Select(async a =>
                    {
                        await slots.WaitAsync(ct);
                        try { return (Agent: a, Reply: await actions.RunAsync(a.Id, op == "restart" ? AgentActions.Restart : AgentActions.Shutdown, args, user, ct)); }
                        finally { slots.Release(); }
                    }).ToList();
                    foreach (var (a, r) in await Task.WhenAll(tasks))
                    {
                        await audit.WriteAsync(op == "restart" ? "device.restart" : "device.shutdown", a, delay > 0 ? $"in {delay} s" : "sofort", ct, r.Failure());
                        rows.Add(new(a.Hostname, r.Ok, r.Ok ? "Beauftragt" : r.Failure() ?? "Fehlgeschlagen"));
                    }
                }
                break;
        }

        var done = rows.Count(r => r.Ok);
        var n = $"{done} {(done == 1 ? "Gerät" : "Geräten")}";
        var said = done == 0 ? "Bei keinem der markierten Geräte ausgeführt." : op switch
        {
            "inventory" => $"Inventar bei {n} angefordert.",
            "scan" => $"Schwachstellen-Scan bei {n} vorgemerkt." + (waiting > 0 ? $" {waiting} davon {(waiting == 1 ? "ist" : "sind")} offline und {(waiting == 1 ? "kommt" : "kommen")} dran, sobald {(waiting == 1 ? "es sich meldet" : "sie sich melden")}." : ""),
            "restart" => $"Neustart bei {n} beauftragt." + (waiting > 0 ? $" {waiting} davon {(waiting == 1 ? "ist" : "sind")} offline und {(waiting == 1 ? "startet" : "starten")} neu, sobald {(waiting == 1 ? "es sich meldet" : "sie sich melden")}." : ""),
            _ => $"Herunterfahren bei {n} beauftragt.",
        };
        return new JsonResult(new { ok = done > 0, message = said, rows = rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase) });
    }
}
