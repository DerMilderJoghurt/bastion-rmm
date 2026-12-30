using Bastion.Server.Defender;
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
    public bool CanSystem { get; private set; }
    /// <summary>Was dieser Benutzer in welchem Bereich darf, „Bereich:Aktion“ mit Leerzeichen getrennt, für js/system.js.</summary>
    public string SystemRights { get; private set; } = "";
    /// <summary>Ab wann ein Zertifikat gelb oder rot wird, als JSON für js/system.js.</summary>
    public string CertificateLimits => JsonSerializer.Serialize(HttpContext.RequestServices.GetRequiredService<Certificates.CertificateSettings>().Current, JsonSerializerOptions.Web);

    /// <summary>„In diesem Gerät suchen“ (ab 0.79.0), nur im gespeicherten Stand.</summary>
    /// <param name="area">Nur dieser Bereich, dann mit mehr Treffern.</param>
    public async Task<IActionResult> OnGetSearchAsync(Guid id, string? q, string? area, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesViewSearch, track: false, ct);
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
        var (agent, denied) = await AuthorizeAsync(id, Permissions.Any.ServicesView, track: false, ct);
        if (agent is null) return denied!;
        var access = await userAccess.GetAsync(ct);
        var events = (await AuthorizeAsync(id, Permissions.EventsView, track: false, ct)).Agent is not null;
        var kinds = AgentActions.SystemKinds.Where(k => Bastion.Server.Infrastructure.AreaRights.May(k, p => access.Has(p, agent.Site?.CustomerId)) && (k != AgentActions.SystemEvents || events)).ToList();
        var online = tracker.IsConnected(agent.Id);
        var areas = new JsonObject();
        if (refresh)
        {
            if (kind is null || !AgentActions.SystemKinds.Contains(kind)) return BadRequest();
            if (!kinds.Contains(kind)) return Forbid();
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
    public async Task<IActionResult> OnGetBackupRunAsync(Guid id, string? product, string? title, long start, string? job, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesViewBackups, track: false, ct);
        if (agent is null) return denied!;
        var json = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && s.Kind == BackupAreas.Runs).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        var run = AreaRows.Read(json).FirstOrDefault(r => r.GetValueOrDefault("start") is long at && at == start && r.GetValueOrDefault("product") as string == product && r.GetValueOrDefault("title") as string == title
            && (string.IsNullOrEmpty(job) || r.GetValueOrDefault("id") is not string own || own == job));
        if (run is null) return NotFound();
        var (note, tone) = (run.GetValueOrDefault("note") as string, run.GetValueOrDefault("tone") as string);
        // Bei einem Fehler zählt, von wann die letzte brauchbare Sicherung davor ist.
        var good = tone is "bad" ? AreaRows.Read(json).Where(r => r.GetValueOrDefault("start") is long at && at < start && Backups.BackupRuns.Same(run, r) && r.GetValueOrDefault("tone") is "ok" or "warn").Select(r => (long)r["start"]).DefaultIfEmpty().Max() : 0;
        var row = Backups.BackupRuns.Of(JsonSerializer.Serialize(new[] { run }), []).First();
        return new JsonResult(new { run = row, objects = run.GetValueOrDefault(BackupAreas.Objects) as string, log = run.GetValueOrDefault(BackupAreas.Log) as string, help = Backups.BackupAdvice.For(note, tone, run.GetValueOrDefault("target") as string), good = good > 0 ? good : (long?)null });
    }

    /// <summary>Darf der Benutzer das Gerät und dort die Bereiche sehen? Für Aufträge, die auf einem anderen Gerät laufen.</summary>
    private async Task<IQueryable<AgentEntity>> SystemDevicesAsync(CancellationToken ct)
        => UserAccess.FilterDevices(UserAccess.FilterDevices(db.Agents.AsNoTracking(), await userAccess.GetAsync(ct), Permissions.DevicesView), await userAccess.GetAsync(ct), Permissions.ServicesViewBackups).Where(a => a.RemovalRequestedUtc == null);

    /// <summary>Eintrag „Backup“ unter „Serverrollen“ (ab 0.102.0): Aufträge und Läufe. Alles gespeichert, mit refresh erst vom Gerät geholt.</summary>
    public async Task<IActionResult> OnGetBackupsAsync(Guid id, bool refresh, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesViewBackups, track: false, ct);
        if (agent is null) return denied!;
        string? problem = null;
        if (refresh)
        {
            // Beide Bereiche entstehen am Gerät zusammen, der zweite kommt deshalb sofort.
            foreach (var kind in new[] { BackupAreas.Jobs, BackupAreas.Runs })
            {
                var live = await actions.RunAsync(agent.Id, AgentActions.SystemList, new Dictionary<string, string> { ["kind"] = kind }, CurrentUser, ct);
                if (!live.Ok) { problem = live.Message; break; }
                string? part;
                try { part = JsonNode.Parse(live.Output ?? "{}")?[kind]?.ToJsonString(); } catch (JsonException) { part = null; }
                if (live.Partial?.Contains(kind) == true && await InventoryGaps.HasAsync(db, agent.Id, kind)) continue;
                if (await StoreAsync(agent, kind, part, ct) is null) { problem = "Antwort des Geräts unlesbar."; break; }
            }
            if (problem is not null) logger.LogWarning("Sicherungen von {Device} ließen sich nicht live abfragen: {Problem}", agent.Hostname, problem);
        }
        var book = HttpContext.RequestServices.GetRequiredService<Backups.BackupBook>();
        var device = await book.ForAsync(agent, await SystemDevicesAsync(ct), ct);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var jobs = device?.Data.Jobs.Select(j => Backups.BackupReading.At(j, now)).ToList() ?? [];
        var saved = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && (s.Kind == BackupAreas.Runs || s.Kind == BackupAreas.Space)).ToDictionaryAsync(s => s.Kind, s => s.DataJson, ct);
        var access = await userAccess.GetAsync(ct);
        return new JsonResult(new
        {
            ok = problem is null, message = problem, online = tracker.IsConnected(agent.Id), at = device?.At, live = refresh && problem is null,
            programs = jobs.Where(j => j.On is null).GroupBy(j => j.Product).Select(p => new { product = p.Key, version = p.FirstOrDefault(j => j.Version is not null)?.Version, about = p.FirstOrDefault(j => j.About is not null)?.About, fault = p.FirstOrDefault(j => j.Fault is not null) is { } f ? new { kind = f.Fault, note = f.Note, help = Backups.BackupAdvice.ForFault(f.Fault, p.Key) } : null }),
            jobs = jobs.Where(j => j.Fault is null), runs = Backups.BackupRuns.Of(saved.GetValueOrDefault(BackupAreas.Runs), jobs),
            space = AreaRows.Read(saved.GetValueOrDefault(BackupAreas.Space)).FirstOrDefault(),
            // Rechte an diesem Gerät und an denen, die hierher sichern, gelten je Kunde und sind deshalb dieselben.
            can = new[] { BackupAreas.Jobs, BackupAreas.Space }.SelectMany(area => SystemOps.Allowed(area, p => access.Has(p, agent.Site?.CustomerId)).Select(op => $"{area}:{op}")),
        });
    }

    /// <summary>Etwas in einem Bereich abfragen oder ändern (ab 0.71.0). Recht, Activity Feed und Vormerken stehen in <see cref="SystemOps"/>.</summary>
    public async Task<IActionResult> OnPostSystemActAsync(Guid id, string? area, string? op, string? data, CancellationToken ct)
    {
        if (SystemOps.Find(area, op) is not { } action || data is { Length: > SystemOps.MaxData }) return BadRequest();
        JsonObject? values;
        try { values = JsonNode.Parse(string.IsNullOrEmpty(data) ? "{}" : data) as JsonObject; } catch (JsonException) { values = null; }
        if (values is null) return BadRequest();
        if (SystemOps.Error(action, values) is { } problem) return Json(new AgentActionResult(false, problem), null);
        var (agent, denied) = await AuthorizeAsync(id, action.Permission, track: false, ct);
        if (agent is null) return denied!;
        if (action.Also(values) is { } also && (await AuthorizeAsync(id, also, track: false, ct)).Denied is { } missing) return missing;
        var resume = "";
        if (OfflineRisk.Concerns(area, op))
        {
            // Vor BitLocker: Dessen Schutz soll nicht umsonst anhalten.
            if (OfflineRisk.Never(agent) is { } never) return Json(new AgentActionResult(false, never), null);
            // Auch über die API und MCP: Wer das Gerät neu starten lässt, soll vorher wissen, dass es einen Schlüssel verlangen kann.
            var risk = await OfflineRisk.ForAsync(db, HttpContext.RequestServices.GetRequiredService<BitLockerKeys>(), agent.Id, ct);
            if (risk is not null && !OfflineRisk.Confirmed(values))
            {
                logger.LogInformation("Prüfung beim Neustart auf {Device} nicht gestartet, erst kommt der Hinweis zu BitLocker ({Kind})", agent.Hostname, risk.Kind);
                return Json(new AgentActionResult(false, risk.Refusal), null);
            }
            if (risk is { CanSuspend: true } && OfflineRisk.Suspends(values))
            {
                if (!(await userAccess.GetAsync(ct)).Has(Permissions.BitLockerManageSuspend, agent.Site?.CustomerId)) return Json(new AgentActionResult(false, $"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.BitLockerManageSuspend)}“."), null);
                var held = await ForScanAsync(agent, "suspend", risk.Drive);
                if (!held.Ok) return Json(new AgentActionResult(false, $"BitLocker ließ sich nicht anhalten, die Prüfung ist deshalb nicht gestartet. {held.Message}"), null);
                resume = risk.Drive;
            }
        }
        await SystemOps.FillAsync(db, agent.Id, action, values, ct);
        var args = SystemOps.Args(action, values.ToJsonString());
        if (action.Audit is null) return await LiveAsync(id, AgentActions.SystemAction, args, ct);
        var result = await deviceActions.RunAsync(agent, action.Permission, AgentActions.SystemAction, args, action.Audit, action.Text!(values), ct);
        // Startet das Gerät doch nicht neu, liefe der Schutz erst beim nächsten Neustart weiter.
        if (resume.Length > 0 && !result.Ok) await ForScanAsync(agent, "resume", resume);
        // Der Agent hat den Bereich nach der Änderung gleich neu gelesen.
        var state = result.Ok && !result.Queued() ? await SystemOps.StoreAsync(db, agent.Id, action.Area, result.Output, DateTimeOffset.UtcNow, ct) : null;
        if (state is not null) state = AreaRows.Short(action.Area, state);
        return Content(new JsonObject { ["ok"] = result.Ok, ["message"] = Texts.Say(result.Message), ["queued"] = result.Queued(), ["at"] = DateTimeOffset.UtcNow.ToString("O"), ["state"] = state is null ? null : JsonNode.Parse(state) }.ToJsonString(), "application/json; charset=utf-8");
    }

    /// <summary>Hält BitLocker für die Prüfung beim Neustart an oder setzt es fort, mit eigenem Eintrag im Activity Feed.</summary>
    private async Task<AgentActionResult> ForScanAsync(AgentEntity agent, string op, string drive)
    {
        var control = HttpContext.RequestServices.GetRequiredService<BitLockerControl>();
        // Auch wenn jemand den Tab schließt: Angehalten bleibt der Schutz sonst ohne Eintrag.
        var result = await control.RunAsync(agent.Id, op, drive, CurrentUser, CancellationToken.None, op == "suspend" ? [("restarts", "1")] : []);
        await audit.WriteAsync("device.bitlocker." + op, agent, $"Laufwerk {drive}{(op == "suspend" ? ", bis zum nächsten Neustart" : "")}, für die Prüfung beim Neustart", CancellationToken.None, result.Failure());
        logger.LogInformation("BitLocker auf {Device}, {Drive} für die Prüfung beim Neustart: {Op}, {Message}", agent.Hostname, drive, op, result.Message);
        return result;
    }

    /// <summary>Ordner auf dem Gerät für die Auswahl (ab 0.71.0). Wer Freigaben ändern darf, braucht dafür kein eigenes Recht an den Dateien: Er sieht nur Namen von Ordnern. Dasselbe gilt für Ausnahmen und Prüfungen in Defender.</summary>
    public async Task<IActionResult> OnPostFoldersAsync(Guid id, string? path, CancellationToken ct)
    {
        if (path is { Length: > 1000 }) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SharesManageEdit, track: false, ct);
        foreach (var right in new[] { Permissions.DefenderManage, Permissions.AntivirusScanRun }) if (agent is null) (agent, denied) = await AuthorizeAsync(id, right, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(id, AgentActions.Folders, new() { ["path"] = path ?? "" }, ct);
    }

    /// <summary>Einzelheiten zu einer VM oder einem Container: online live, sonst der gespeicherte Stand (ab 0.70.4).</summary>
    /// <param name="saved">Unter dieser Art liegen die Einzelheiten aller Einträge, Kennung → Stand.</param>
    private async Task<IActionResult> DetailAsync(AgentEntity agent, string saved, string key, string kind, Dictionary<string, string> args, CancellationToken ct)
    {
        // Was live kommt, ersetzt den Eintrag im gespeicherten Stand (ab 0.106.0).
        if (tracker.IsConnected(agent.Id))
            return await LiveAsync(agent.Id, kind, args, ct, live => live.Partial is null ? SnapshotStore.SaveEntryAsync(db, agent.Id, saved, key, live.Output, DateTimeOffset.UtcNow, CancellationToken.None) : Task.CompletedTask);
        var (json, at) = await SnapshotStore.LoadAsync(db, agent, saved, ct);
        return SnapshotStore.FindEntry(json, key) is not { } entry ? Json(new AgentActionResult(false, "Das Gerät ist offline, und dazu ist noch nichts gespeichert."), null)
            : Content(new JsonObject { ["ok"] = true, ["data"] = Texts.Node(entry.Data), ["at"] = (entry.At ?? at)?.ToString("O"), ["online"] = false }.ToJsonString(), "application/json; charset=utf-8");
    }
}
