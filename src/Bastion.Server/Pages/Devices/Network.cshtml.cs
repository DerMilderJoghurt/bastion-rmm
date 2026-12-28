using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Netzwerkscan (ab 0.65.0): Geräte im Netz des Agents finden und von dort direkt verbinden.</summary>
public sealed class NetworkModel(BastionDbContext db, UserAccess userAccess, AgentActionService actions, AgentConnectionTracker tracker, AuditLog audit)
    : DeviceToolPage(db, userAccess, actions)
{
    public string? Customer { get; private set; }
    public string? Site { get; private set; }
    public bool CanWeb { get; private set; }
    /// <summary>Gefundene Geräte als Netzwerkgerät anlegen. Dafür muss das Gerät einem Kunden gehören.</summary>
    public bool CanAdopt { get; private set; }
    /// <summary>Weitere Netze, die für dieses Gerät eingetragen sind (ab 0.80.0).</summary>
    public IReadOnlyList<Remote.ExtraNets.Net> Extra { get; private set; } = [];
    public NetworkScans.Choice Choice { get; private set; } = new();

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.Any.VpnNetwork, ct) is { } denied) return denied;
        CanWeb = await HasAsync(Permissions.RemoteTunnel, ct);
        CanAdopt = Device.Site is not null && await HasAsync(Permissions.DevicesEditNetcreate, ct);
        Choice = await NetworkScans.LoadChoiceAsync(Db, id, ct);
        if (await Remote.ExtraNets.FindAsync(Db, Remote.ExtraNets.Device, id, ct) is { } place) Extra = (await Remote.ExtraNets.ForAsync(Db, place, ct)).Where(n => n.On).ToList();
        Site = Device.Site?.Name;
        if (Device.Site is { } site) Customer = await Db.Customers.Where(c => c.Id == site.CustomerId).Select(c => c.Name).FirstOrDefaultAsync(ct);
        return Page();
    }

    /// <summary>Stand eines laufenden Scans, sonst das letzte gespeicherte Ergebnis.</summary>
    public async Task<IActionResult> OnGetStateAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.Any.VpnNetwork, ct) is { } denied) return denied;
        var online = tracker.IsConnected(id);
        NetScanDto? live = null;
        if (online && AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.NetScanMinVersion))
            live = Read((await Actions.RunAsync(id, AgentActions.NetScan, new Dictionary<string, string> { ["op"] = "state" }, "", ct)).Output);
        var stored = live is null ? await NetworkScans.LoadAsync(Db, id, ct) : await NetworkScans.SaveAsync(Db, id, live, ct);
        var running = live is { FinishedUtc: null };
        return new JsonResult(new
        {
            online, running, percent = live?.Percent, error = live?.Error,
            networks = running && live!.Networks.Count > 0 ? live.Networks : stored?.Scan.Networks ?? [], limited = stored?.Scan.Limited ?? false,
            id = stored?.Scan.Id, at = stored?.Scan.FinishedUtc,
            hosts = stored is null ? [] : await NetworkScans.RowsAsync(Db, Device, stored, ct),
        });
    }

    /// <param name="ranges">Eigene IP-Bereiche, leer = das Netz des Geräts.</param>
    /// <param name="local">Das Netz des Geräts zusätzlich durchsuchen.</param>
    /// <param name="extra">Ports zusätzlich zu denen aus den Einstellungen.</param>
    public async Task<IActionResult> OnPostStartAsync(Guid id, string? ranges, bool local, string? extra, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.VpnNetworkScan, ct) is { } denied) return denied;
        var (own, problem) = ScanRanges.Parse(ranges);
        if (problem is not null) return new JsonResult(new { ok = false, message = problem });
        var more = string.IsNullOrWhiteSpace(extra) ? [] : ScanPorts.Parse(extra, ScanPorts.MaxExtra);
        if (more is null) return new JsonResult(new { ok = false, message = $"Zusätzliche Ports: Bitte nur Portnummern von 1 bis 65535 angeben, höchstens {ScanPorts.MaxExtra}." });
        // Ein älterer Agent würde die Bereiche stillschweigend übergehen.
        if (own.Count > 0 && !AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.NetScanRangesMinVersion))
            return new JsonResult(new { ok = false, message = $"Eigene IP-Bereiche brauchen mindestens Agent {AgentFeatures.NetScanRangesMinVersion}, installiert ist {Device.AgentVersion}." });
        var text = string.Join(", ", own.Select(r => r.Text));
        await NetworkScans.SaveChoiceAsync(Db, id, new(text, own.Count == 0 || local, string.Join(", ", more)), ct);
        // Die zusätzlichen zuerst: Ein Agent bis 0.61.2 prüft höchstens 64.
        var ports = more.Union(await ScanPorts.LoadAsync(Db, ct)).ToList();
        var args = new Dictionary<string, string> { ["op"] = "start", ["ports"] = string.Join(',', ports), ["ranges"] = text, ["local"] = local ? "1" : "0" };
        var result = await Actions.RunAsync(id, AgentActions.NetScan, args, User.Identity?.Name ?? "", ct);
        await audit.WriteAsync("network.scan", Device, $"{(own.Count == 0 ? "Netz des Geräts" : local ? "Netz des Geräts, " + text : text)}, {ports.Count} Ports je Gerät{(more.Count == 0 ? "" : ", zusätzlich " + string.Join(", ", more))}", CancellationToken.None, result.Ok ? null : result.Message);
        return new JsonResult(new { ok = result.Ok, message = result.Message });
    }

    private static NetScanDto? Read(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<NetScanDto>(json); }
        catch (JsonException) { return null; }
    }
}
