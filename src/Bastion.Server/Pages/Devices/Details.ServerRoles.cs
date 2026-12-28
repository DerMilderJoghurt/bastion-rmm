using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Queue;
using Bastion.Server.ServerRoles.Services;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Bastion.Server.Pages.Devices;

/// <summary>Dienste im Reiter „Serverrollen“ (ab 0.105.0). Was es je Dienst gibt, steht in <see cref="ServerServices"/>, hier gibt es nur Lesen und Ausführen.</summary>
public sealed partial class DetailsModel
{
    private ServiceView ServiceViews => HttpContext.RequestServices.GetRequiredService<ServiceView>();

    /// <summary>Beschreibung eines Dienstes samt dem, was dieser Benutzer darf, für js/server-service.js.</summary>
    public async Task<string> ServiceJsonAsync(ServerService service)
    {
        var access = await userAccess.GetAsync(HttpContext.RequestAborted);
        return ServiceDefs.Json(service, op => access.Has(ServiceRights.For(service, op), Device.Site?.CustomerId));
    }

    /// <summary>Stand eines Dienstes: gespeichert oder mit refresh=1 live vom Gerät. Die Live-Antwort ersetzt den gespeicherten Stand.</summary>
    public async Task<IActionResult> OnGetServerServiceAsync(Guid id, string service, bool refresh, CancellationToken ct)
    {
        if (ServerServices.Find(service) is not { } role) return NotFound();
        var (agent, denied) = await AuthorizeAsync(id, ServiceRights.View(role.Key), track: false, ct);
        if (agent is null) return denied!;
        var online = tracker.IsConnected(agent.Id);
        var (json, at) = await SnapshotStore.LoadAsync(db, agent, role.Kind, ct);
        if (refresh || json is null && online)
        {
            if (!online) return ServiceAnswer(false, "Das Gerät ist offline.", online);
            var live = await actions.RunAsync(agent.Id, AgentActions.RoleList, new Dictionary<string, string> { ["service"] = role.Key }, CurrentUser, ct);
            if (!live.Ok) return ServiceAnswer(false, live.Message, online);
            if (SnapshotStore.Normalize(role.Kind, live.Output) is not { } fresh) return ServiceAnswer(false, "Antwort des Geräts unlesbar.", online);
            await SnapshotStore.SaveAsync(db, agent.Id, role.Kind, fresh, DateTimeOffset.UtcNow, ct);
            // Was diesmal nicht zu lesen war, steht dort noch vom letzten Mal.
            (json, at) = (ServiceStore.Keep(json, fresh), DateTimeOffset.UtcNow);
        }
        if (ServiceStore.Read(json) is not { } state) return ServiceAnswer(false, "Noch nichts gespeichert, kommt mit der nächsten Inventarisierung", online);
        return ServiceAnswer(true, null, online, await ServiceViews.BuildAsync(db, agent, role, state, at ?? DateTimeOffset.UtcNow, refresh, ct));
    }

    /// <summary>Aktion oder Abfrage an einem Dienst. Angaben stehen einzeln im Formular oder zusammen als JSON in <paramref name="values"/>.</summary>
    /// <param name="rows">Kennungen der Zeilen, je Zeile eine.</param>
    public async Task<IActionResult> OnPostServerServiceAsync(Guid id, string service, string op, string? rows, string? values, CancellationToken ct)
    {
        if (ServerServices.Find(service) is not { } role || role.Op(op) is not { } action || action is { Inner: true, Query: false } || values is { Length: > SystemOps.MaxData }) return NotFound();
        var permission = ServiceRights.For(role, action);
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        var online = tracker.IsConnected(agent.Id);
        if (!ServiceRules.TryRead(null, values, out _, out var given)) return ServiceAnswer(false, "Die Angaben sind unlesbar.", online);
        if (Request.HasFormContentType) foreach (var f in action.Fields) if (Request.Form.TryGetValue(f.Key, out var one)) given[f.Key] = one.ToString();
        var ids = (rows ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.TrimEnd('\r')).Distinct().ToList();
        if (ServiceRules.Check(action, ids, given, out var clean) is { } wrong) return ServiceAnswer(false, wrong, online);
        var (json, _) = await SnapshotStore.LoadAsync(db, agent, role.Kind, ct);
        var known = ServiceStore.Read(json);
        if (ServiceOrders.Refuse(action, ids, known) is { } refused) return ServiceAnswer(false, refused, online);

        if (action.Side.Length > 0 && ServiceRelay.RowOf(action, ids, known) is { } row && (action.Side == "partners" || InsightBuilder.Text(row, "partner").Length > 0))
        {
            var relay = HttpContext.RequestServices.GetRequiredService<ServiceRelay>();
            if (action.Side == "partners") return await CountFilesAsync(relay, agent, role, row, permission, online, json, ct);
            var peer = await relay.FindAsync(agent, InsightBuilder.Text(row, "partner"), ct);
            var needed = ServiceRelay.Needs(action, row);
            if (peer.Id != Guid.Empty && (needed || action.Key == "failover.now") && (await AuthorizeAsync(peer.Id, permission, track: false, ct)).Denied is not null) return ServiceAnswer(false, $"Dafür brauchst du dasselbe Recht auch auf {peer.Name}.", online);
            if (action.Query)
            {
                var (asked, both) = await relay.AskBothAsync(agent, peer, role, action, ids[0], InsightBuilder.Text(row, "title"), clean, CurrentUser, ct);
                var told = ServiceAnswerNode(asked.Ok, asked.Message, online, null);
                if (both?.Rows is { } lines) told["rows"] = ServiceStore.ToNode(lines);
                return Content(told.ToJsonString(), "application/json; charset=utf-8");
            }
            if (action.Key == "failover.now" && await relay.StillRunningAsync(peer, role, ids[0], InsightBuilder.Text(row, "title"), CurrentUser, ct) is { } alive) return ServiceAnswer(false, alive, online);
            if (needed)
            {
                var done = await relay.RunAsync(agent, peer, role, action, row, clean, ServiceOrders.Describe(role, action, ids, clean, known), userAccess.UserId, CurrentUser, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "", ct);
                // Den neuen Stand hat der Ablauf schon gespeichert, hier steht er gleich mit in der Antwort.
                var (later, when) = await SnapshotStore.LoadAsync(db, agent, role.Kind, ct);
                return ServiceAnswer(done.Ok, done.Message, online, ServiceStore.Read(later) is { } next ? await ServiceViews.BuildAsync(db, agent, role, next, when ?? DateTimeOffset.UtcNow, live: true, ct) : null);
            }
        }
        var args = ServiceOrders.Args(role, action, ids, clean);
        var result = action is { Query: true, Noted: false } ? await actions.RunAsync(agent.Id, AgentActions.RoleAction, args, CurrentUser, ct)
            : await deviceActions.RunAsync(agent, permission, AgentActions.RoleAction, args, ServiceOrders.Audit(role, action), ServiceOrders.Describe(role, action, ids, clean, known), ct);
        // Auch wenn es nur bei einem Teil der Zeilen ging, hat der Agent danach neu gelesen.
        var reply = result.Queued() ? null : ServiceStore.Reply(role, action, result.Output);
        JsonObject? state = null;
        if (await ServiceOrders.StoreAsync(db, agent.Id, role, reply, DateTimeOffset.UtcNow, ct) && ServiceStore.Read(ServiceStore.Keep(json, ServiceStore.Write(reply!.State!))) is { } now)
            state = await ServiceViews.BuildAsync(db, agent, role, now, DateTimeOffset.UtcNow, live: true, ct);
        var answer = ServiceAnswerNode(result.Ok, result.Message, online, state);
        answer["queued"] = result.Queued();
        if (reply?.Failed is { } failed) answer["failed"] = ServiceStore.ToNode(failed.ToDictionary(f => f.Key, f => Texts.Say(f.Value)));
        if (reply?.Rows is { } found) answer["rows"] = ServiceStore.ToNode(found);
        if (reply?.Facts is { } facts) answer["facts"] = ServiceStore.ToNode(facts);
        return Content(answer.ToJsonString(), "application/json; charset=utf-8");
    }

    /// <summary>Zählt den Rückstau der DFS-Replikation und merkt ihn sich im Inventar.</summary>
    private async Task<IActionResult> CountFilesAsync(ServiceRelay relay, AgentEntity agent, ServerService role, Dictionary<string, object?> row, string permission, bool online, string? json, CancellationToken ct)
    {
        var (result, reply, total) = await relay.BacklogAsync(agent, role, row, async id => (await AuthorizeAsync(id, permission, track: false, ct)).Agent is not null, CurrentUser, ct);
        JsonObject? state = null;
        if (reply?.Rows?.Any(r => r.GetValueOrDefault("count") is long) == true && ServiceStore.Read(json) is { } stored && ServiceRelay.RowOf(role.Op("dfsr.count")!, [InsightBuilder.Text(row, "id")], stored) is { } mine)
        {
            (mine["backlog"], mine["counted"]) = (total, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var (_, at) = await SnapshotStore.LoadAsync(db, agent, role.Kind, ct);
            await SnapshotStore.SaveAsync(db, agent.Id, role.Kind, ServiceStore.Write(stored), at ?? DateTimeOffset.UtcNow, ct);
            state = await ServiceViews.BuildAsync(db, agent, role, stored, at ?? DateTimeOffset.UtcNow, live: false, ct);
        }
        var answer = ServiceAnswerNode(result.Ok, result.Message, online, state);
        answer["rows"] = ServiceStore.ToNode(reply?.Rows ?? []);
        return Content(answer.ToJsonString(), "application/json; charset=utf-8");
    }

    private static JsonObject ServiceAnswerNode(bool ok, string? message, bool online, JsonObject? state) => new() { ["ok"] = ok, ["message"] = Texts.Say(message), ["online"] = online, ["state"] = state };
    private ContentResult ServiceAnswer(bool ok, string? message, bool online, JsonObject? state = null) => Content(ServiceAnswerNode(ok, message, online, state).ToJsonString(), "application/json; charset=utf-8");
}
