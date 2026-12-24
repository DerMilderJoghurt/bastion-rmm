using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Eigener Name und Verknüpfungen eines Geräts (ab 0.70.2).</summary>
public sealed partial class DetailsModel
{
    public const int MaxName = 100;

    /// <summary>
    /// Eigener Name in Bastion; der Computername am Gerät bleibt, wie er ist. Leer oder gleich dem Computernamen heißt wieder automatisch.
    /// Beim Zurücksetzen wird das Gerät gleich inventarisiert, falls es inzwischen anders heißt.
    /// </summary>
    public async Task<IActionResult> OnPostRenameAsync(Guid id, string? name, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEdit, track: false, ct);
        if (agent is null) return denied!;
        var text = Validation.Clean(name, MaxName);
        var own = text.Length > 0 && text != agent.ComputerName;
        var back = RedirectToPage(new { id, tab = ReturnTab });
        if (own ? text == agent.Hostname : agent.SystemHostname is null) return back;
        // Der Computername kommt aus der Datenbank, ein Inventar kann ihn gerade geändert haben.
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(own
            ? s => s.SetProperty(a => a.SystemHostname, a => a.SystemHostname ?? a.Hostname).SetProperty(a => a.Hostname, text)
            : s => s.SetProperty(a => a.Hostname, a => a.SystemHostname ?? a.Hostname).SetProperty(a => a.SystemHostname, (string?)null), ct);
        var now = own ? text : agent.ComputerName;
        await audit.WriteAsync("device.rename", AuditTarget.Device(id, now, agent.SiteId), $"{agent.Hostname} → {now}{(own ? "" : ", wieder automatisch")}", ct);
        if (own) TempData["Message"] = $"Das Gerät heißt in Bastion jetzt „{text}“.";
        else if (!tracker.IsConnected(id)) TempData["Message"] = "Der Name kommt wieder vom Gerät. Es ist gerade offline und wird inventarisiert, sobald es sich verbindet.";
        else
        {
            await hub.RequestInventoryAsync(tracker, id);
            await audit.WriteAsync("device.inventory", AuditTarget.Device(id, now, agent.SiteId), ct: ct);
            TempData["Message"] = "Der Name kommt wieder vom Gerät. Die Inventarisierung läuft.";
        }
        return back;
    }

    public async Task<IActionResult> OnPostLinkAsync(Guid id, Guid? linkId, string? title, string? url, string? description, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEdit, track: false, ct);
        if (agent is null) return denied!;
        var saved = await WebLinks.SaveAsync(db, db.DeviceLinks.Where(l => l.AgentId == id), () => new DeviceLinkEntity { AgentId = id }, linkId, title, url, description, ct);
        if (saved.Error is not null) TempData["ActionError"] = saved.Error;
        else if (saved.Link is not { } link) return NotFound();
        else
        {
            await audit.WriteAsync("device.link", agent, $"{link.Title} {(linkId is null ? "angelegt" : "geändert")}", ct);
            TempData["Message"] = $"Verknüpfung „{link.Title}“ gespeichert.";
        }
        return RedirectToPage(new { id, tab = "links" });
    }

    public async Task<IActionResult> OnPostDeleteLinkAsync(Guid id, Guid linkId, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEdit, track: false, ct);
        if (agent is null) return denied!;
        if (await WebLinks.DeleteAsync(db, db.DeviceLinks.Where(l => l.AgentId == id), linkId, ct) is not { } link) return NotFound();
        await audit.WriteAsync("device.link", agent, $"{link.Title} gelöscht", ct);
        TempData["Message"] = $"Verknüpfung „{link.Title}“ gelöscht.";
        return RedirectToPage(new { id, tab = "links" });
    }
}
