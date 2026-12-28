using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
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
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEditName, track: false, ct);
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
            TempData["Message"] = "Der Name kommt wieder vom Gerät. Die Inventarisierung ist angefordert.";
        }
        return back;
    }

    // Name im Betriebssystem (ab 0.78.0), eine eigene Funktion neben dem Namen in Bastion.

    /// <summary>Alles für den Dialog „Computername ändern“, mit den Hinweisen nach dem letzten Inventar.</summary>
    public async Task<IActionResult> OnGetComputerNameAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesComputerName, track: false, ct);
        if (agent is null) return denied!;
        var (windows, domain) = (agent.OsPlatform == "windows", DomainOf(agent));
        List<ComputerNames.Risk> risks = [.. ComputerNames.Of(EnabledServices(agent.ServicesJson))];
        if (domain is not null && !risks.Any(r => r.Blocks)) risks.Add(new($"Das Gerät gehört zur Domäne „{domain}“. Sein Computerkonto wird dort mit umbenannt. Meist braucht es dafür ein Domänenkonto.", false));
        if (agent.EffectiveDeviceType == "Server") risks.Add(new("Freigaben, Drucker, Sicherungen und Programme auf anderen Geräten, die diesen Server beim Namen nennen, finden ihn danach nicht mehr.", false));
        return new JsonResult(new
        {
            name = agent.ComputerName, windows, domain, max = ComputerNames.MaxLength(windows), risks = risks.Select(r => new { r.Text, r.Blocks }), own = agent.SystemHostname is null ? null : agent.Hostname,
            mayRestart = (await userAccess.GetAsync(ct)).Has(Permissions.DevicesPowerRestart, await CustomerOfAsync(agent, ct)), online = tracker.IsConnected(id),
        });
    }

    /// <param name="restart">Sekunden bis zum Neustart, -1 = später. Nur unter Windows.</param>
    /// <param name="account">Domänenkonto. Bastion reicht es nur weiter und speichert es nirgends.</param>
    public async Task<IActionResult> OnPostComputerNameAsync(Guid id, string? name, int restart, string? account, string? password, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesComputerName, track: false, ct);
        if (agent is null) return denied!;
        var (windows, old, text) = (agent.OsPlatform == "windows", agent.ComputerName, (name ?? "").Trim());
        JsonResult Answer(bool ok, string message) => new(new { ok, message });
        if (ComputerNames.Problem(text, windows) is { } problem) return Answer(false, problem);
        if (text == old) return Answer(false, "So heißt der Computer schon.");
        if (ComputerNames.Of(EnabledServices(agent.ServicesJson)).FirstOrDefault(r => r.Blocks) is { } risk) return Answer(false, risk.Text);
        var customer = await CustomerOfAsync(agent, ct);
        if (await db.Agents.AsNoTracking().AnyAsync(a => a.Id != id && a.Site!.CustomerId == customer && (a.SystemHostname ?? a.Hostname).ToLower() == text.ToLowerInvariant(), ct))
            return Answer(false, "Bei diesem Kunden heißt schon ein anderes Gerät so.");
        var args = new Dictionary<string, string> { ["name"] = text };
        if (windows && DomainOf(agent) is not null && !string.IsNullOrWhiteSpace(account)) (args["joinUser"], args["joinPassword"]) = (account.Trim(), password ?? "");
        var result = await deviceActions.RunAsync(agent, Permissions.DevicesComputerName, AgentActions.ComputerName, args, "device.computername", $"{old} → {text}", ct);
        if (!result.Ok) return Answer(false, result.Message);
        if (windows && restart >= 0 && (await userAccess.GetAsync(ct)).Has(Permissions.DevicesPowerRestart, customer))
        {
            var delay = Math.Clamp(restart, 0, 24 * 3600);
            var power = await deviceActions.RunAsync(agent, Permissions.DevicesPowerRestart, AgentActions.Restart, new Dictionary<string, string> { ["delay"] = delay.ToString(), ["message"] = "Der Computer bekommt einen neuen Namen." },
                "device.restart", delay > 0 ? $"in {delay} s" : "sofort", ct);
            return Answer(true, power.Ok ? $"Der Computer heißt nach dem Neustart „{text}“. {power.Message}" : $"Der Name ist geändert, aber der Neustart hat nicht geklappt: {power.Message}");
        }
        // Bastion zeigt den neuen Namen mit dem nächsten Inventar, unter Windows bis dahin den ausstehenden Neustart.
        if (tracker.IsConnected(id)) await hub.RequestInventoryAsync(tracker, id);
        return Answer(true, result.Message);
    }

    private static string? DomainOf(AgentEntity agent) => agent.OsPlatform == "windows" && agent.Domain is { Length: > 0 } domain && !domain.EndsWith("(Arbeitsgruppe)", StringComparison.Ordinal) ? domain : null;

    private static IEnumerable<string> EnabledServices(string? json)
    {
        try { return json is null ? [] : (System.Text.Json.JsonSerializer.Deserialize<List<ServiceDto>>(json, System.Text.Json.JsonSerializerOptions.Web) ?? []).Where(s => s.StartType != "disabled" && s.Name is not null).Select(s => s.Name).ToList(); }
        catch (System.Text.Json.JsonException) { return []; }
    }

    private async Task<Guid?> CustomerOfAsync(AgentEntity agent, CancellationToken ct) => await db.Sites.AsNoTracking().Where(s => s.Id == agent.SiteId).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct);

    public async Task<IActionResult> OnPostLinkAsync(Guid id, Guid? linkId, string? title, string? url, string? description, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEditLinks, track: false, ct);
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
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEditLinks, track: false, ct);
        if (agent is null) return denied!;
        if (await WebLinks.DeleteAsync(db, db.DeviceLinks.Where(l => l.AgentId == id), linkId, ct) is not { } link) return NotFound();
        await audit.WriteAsync("device.link", agent, $"{link.Title} gelöscht", ct);
        TempData["Message"] = $"Verknüpfung „{link.Title}“ gelöscht.";
        return RedirectToPage(new { id, tab = "links" });
    }
}
