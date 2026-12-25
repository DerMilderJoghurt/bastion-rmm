using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Queue;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Reiter „System“ (ab 0.70.4) und die gespeicherten Einzelheiten zu VMs und Containern.</summary>
public sealed partial class DetailsModel
{
    /// <summary>Sicherheit, Netzwerk, Ports, Freigaben, Drucker, Treiber, Zertifikate und Ereignisse. Wer Dienste sehen darf, sieht auch das.</summary>
    public bool CanSystem => CanServices;
    /// <summary>Was dieser Benutzer in welchem Bereich darf, „Bereich:Aktion“ mit Leerzeichen getrennt, für js/system.js.</summary>
    public string SystemRights { get; private set; } = "";

    /// <summary>„In diesem Gerät suchen“ (ab 0.79.0), nur im gespeicherten Stand.</summary>
    /// <param name="area">Nur dieser Bereich, dann mit mehr Treffern.</param>
    public async Task<IActionResult> OnGetSearchAsync(Guid id, string? q, string? area, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesView, track: false, ct);
        if (agent is null) return denied!;
        if (q is not { Length: >= Search.DeviceSearch.MinLength and <= 100 }) return new JsonResult(new { ok = true, groups = Array.Empty<object>() });
        var (access, remote, kind) = (await userAccess.GetAsync(ct), await Gate.SourceAsync(agent, ct), RemoteFunctions.GroupOf(agent));
        bool May(string permission) => access.Has(permission, agent.Site?.CustomerId) && (RemoteFunctions.For(permission) is not { } function || remote.Lock(kind, function) is null);
        var areas = await Search.DeviceSearch.AreasAsync(db, agent, May, access.HasGlobal(Permissions.AssignmentsView), HttpContext.RequestServices, ct);
        return new JsonResult(new { ok = true, groups = Search.DeviceSearch.Find(areas, q, area) });
    }

    /// <param name="kind">Mit refresh=1: nur diesen Bereich live abfragen.</param>
    public async Task<IActionResult> OnGetSystemAsync(Guid id, string? kind, bool refresh, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesView, track: false, ct);
        if (agent is null) return denied!;
        var events = (await AuthorizeAsync(id, Permissions.EventsView, track: false, ct)).Agent is not null;
        var kinds = AgentActions.SystemKinds.Where(k => k != AgentActions.SystemEvents || events).ToList();
        var online = tracker.IsConnected(agent.Id);
        var areas = new JsonObject();
        if (refresh)
        {
            if (kind is null || !kinds.Contains(kind)) return BadRequest();
            var live = await actions.RunAsync(agent.Id, AgentActions.SystemList, new Dictionary<string, string> { ["kind"] = kind }, CurrentUser, ct);
            if (!live.Ok) return new JsonResult(new { ok = false, message = live.Message, online });
            string? part;
            try { part = JsonNode.Parse(live.Output ?? "{}")?[kind]?.ToJsonString(); } catch (JsonException) { part = null; }
            var keep = live.Partial?.Contains(kind) == true && await InventoryGaps.HasAsync(db, agent.Id, kind);
            if ((keep ? SnapshotStore.Normalize(kind, part) : await StoreAsync(agent, kind, part, ct)) is not { } json) return new JsonResult(new { ok = false, message = "Antwort des Geräts unlesbar.", online });
            areas[kind] = Area(AreaRows.Short(kind, json), DateTimeOffset.UtcNow, live: true);
        }
        else foreach (var row in await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && kinds.Contains(s.Kind)).ToListAsync(ct)) areas[row.Kind] = Area(AreaRows.Short(row.Kind, row.DataJson), row.AtUtc, live: false);
        var old = !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.SystemMinVersion);
        // Eine Live-Abfrage hat den Fehler ihres Bereichs eben erledigt, die übrigen kennt die Seite schon.
        var errors = refresh ? null : new JsonObject(SnapshotStore.ParseErrors(agent.InventoryErrorsJson).Where(e => kinds.Contains(e.Key)).Select(e => KeyValuePair.Create(e.Key, (JsonNode?)Texts.Say(e.Value))));
        var message = areas.Count > 0 ? null : old ? $"Dieser Reiter braucht am Gerät mindestens Agent {AgentFeatures.SystemMinVersion}, installiert ist {agent.AgentVersion}." : "Noch nichts gespeichert, kommt mit der nächsten Inventarisierung";
        return Content(new JsonObject { ["ok"] = areas.Count > 0, ["message"] = Texts.Say(message), ["online"] = online, ["areas"] = areas, ["errors"] = errors }.ToJsonString(), "application/json; charset=utf-8");
        static JsonObject Area(string json, DateTimeOffset at, bool live) => new() { ["at"] = at.ToString("O"), ["live"] = live, ["data"] = JsonNode.Parse(json) };
    }

    /// <summary>Maschinen und Protokoll zu einem Lauf im Sicherungsverlauf (ab 0.74.0).</summary>
    public async Task<IActionResult> OnGetBackupRunAsync(Guid id, string? product, string? title, long start, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesView, track: false, ct);
        if (agent is null) return denied!;
        var json = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && s.Kind == BackupAreas.Runs).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        var run = AreaRows.Read(json).FirstOrDefault(r => r.GetValueOrDefault("start") is long at && at == start && r.GetValueOrDefault("product") as string == product && r.GetValueOrDefault("title") as string == title);
        return run is null ? NotFound() : new JsonResult(new { objects = run.GetValueOrDefault(BackupAreas.Objects) as string, log = run.GetValueOrDefault(BackupAreas.Log) as string });
    }

    /// <summary>Etwas in einem Bereich abfragen oder ändern (ab 0.71.0). Recht, Activity Feed und Vormerken stehen in <see cref="SystemOps"/>.</summary>
    public async Task<IActionResult> OnPostSystemActAsync(Guid id, string? area, string? op, string? data, CancellationToken ct)
    {
        if (SystemOps.Find(area, op) is not { } action || data is { Length: > SystemOps.MaxData }) return BadRequest();
        JsonObject? values;
        try { values = JsonNode.Parse(string.IsNullOrEmpty(data) ? "{}" : data) as JsonObject; } catch (JsonException) { values = null; }
        if (values is null) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, action.Permission, track: false, ct);
        if (agent is null) return denied!;
        var args = SystemOps.Args(action, values.ToJsonString());
        if (action.Audit is null) return await LiveAsync(id, AgentActions.SystemAction, args, ct);
        var result = await deviceActions.RunAsync(agent, action.Permission, AgentActions.SystemAction, args, action.Audit, action.Text!(values), ct);
        // Der Agent hat den Bereich nach der Änderung gleich neu gelesen.
        var state = result.Ok && !result.Queued() ? await SystemOps.StoreAsync(db, agent.Id, action.Area, result.Output, DateTimeOffset.UtcNow, ct) : null;
        if (state is not null) state = AreaRows.Short(action.Area, state);
        return Content(new JsonObject { ["ok"] = result.Ok, ["message"] = Texts.Say(result.Message), ["queued"] = result.Queued(), ["at"] = DateTimeOffset.UtcNow.ToString("O"), ["state"] = state is null ? null : JsonNode.Parse(state) }.ToJsonString(), "application/json; charset=utf-8");
    }

    /// <summary>Ordner auf dem Gerät für die Auswahl (ab 0.71.0). Wer Freigaben ändern darf, braucht dafür kein eigenes Recht an den Dateien: Er sieht nur Namen von Ordnern. Dasselbe gilt für Ausnahmen in Defender.</summary>
    public async Task<IActionResult> OnPostFoldersAsync(Guid id, string? path, CancellationToken ct)
    {
        if (path is { Length: > 1000 }) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SharesManage, track: false, ct);
        if (agent is null) (agent, denied) = await AuthorizeAsync(id, Permissions.DefenderManage, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(id, AgentActions.Folders, new() { ["path"] = path ?? "" }, ct);
    }

    /// <summary>Einzelheiten zu einer VM oder einem Container: online live, sonst der Stand aus dem Inventar (ab 0.70.4).</summary>
    /// <param name="saved">Unter dieser Art liegen die Einzelheiten aller Einträge, Kennung → Stand.</param>
    private async Task<IActionResult> DetailAsync(AgentEntity agent, string saved, string key, string kind, Dictionary<string, string> args, CancellationToken ct)
    {
        if (tracker.IsConnected(agent.Id)) return await LiveAsync(agent.Id, kind, args, ct);
        var (json, at) = await SnapshotStore.LoadAsync(db, agent, saved, ct);
        // Hyper-V schreibt seine Kennungen mal groß, mal klein.
        var data = json is null ? null : (JsonNode.Parse(json) as JsonObject)?.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Value;
        return data is null ? Json(new AgentActionResult(false, "Das Gerät ist offline, und dazu ist noch nichts gespeichert."), null)
            : Content(new JsonObject { ["ok"] = true, ["data"] = Texts.Node(data.DeepClone()), ["at"] = at?.ToString("O"), ["online"] = false }.ToJsonString(), "application/json; charset=utf-8");
    }
}
