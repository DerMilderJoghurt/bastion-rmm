using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Firewalls;

/// <summary>Änderung, die an der Firewall noch läuft oder die sie zurückgenommen hat.</summary>
/// <param name="State">running, waiting (wartet auf Bestätigung), undone (zurückgenommen) oder broken (Zurücknehmen ging nicht).</param>
/// <param name="UntilUtc">Bis dahin muss jemand bestätigen.</param>
public sealed record OpnPending(string Id, string What, string? By, DateTimeOffset AtUtc, string? Area, string State = OpnPending.Running, DateTimeOffset? UntilUtc = null, string? Message = null)
{
    public const string Running = "running", Waiting = "waiting", Undone = "undone", Broken = "broken";
    public bool Open => State is Running or Waiting;
    public static OpnPending? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<OpnPending>(json); }
        catch (JsonException) { return null; }
    }
}

/// <summary>Stand einer Änderung, wie ihn der Agent meldet (manage.go, opnState).</summary>
public sealed record OpnProgress(string Id, string State, string? Phase, string? Reason, string? Detail, JsonElement[]? Results, DateTimeOffset? DeadlineUtc, bool Saved, string? After);

/// <summary>
/// Ändert Einstellungen einer OPNsense (ab 0.85.0). Der Agent sichert vorher die Einstellungen und prüft danach mit einer neuen Verbindung, ob Bastion noch erreichbar ist.
/// Wenn nicht, spielt er die Sicherung von selbst wieder ein. Hier wird der Auftrag gestellt, verfolgt und das Ergebnis in Worte gefasst.
/// </summary>
public sealed class OpnChanges(IServiceScopeFactory scopes, AgentActionService actions, OpnReader reader, ConfigBackups backups, AgentConnectionTracker tracker, TimeProvider time, ILogger<OpnChanges> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(5), Patience = TimeSpan.FromSeconds(75), Longest = TimeSpan.FromMinutes(20);
    internal const string Running = "Gerade läuft eine andere Änderung an dieser Firewall.", Undecided = "Die letzte Änderung ist noch nicht entschieden. Warte bitte, bis sie bestätigt oder zurückgenommen ist.";
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    /// <summary>Stellt den Auftrag aus dem gespeicherten Stand zusammen und führt ihn aus.</summary>
    /// <param name="confirm">Erst behalten, wenn jemand bestätigt.</param>
    /// <param name="toEnd">Warten, bis die Firewall fertig ist. Sonst kommt nach gut einer Minute eine Zwischenmeldung, und Bastion verfolgt es im Hintergrund.</param>
    public async Task<ChangeResult> RunAsync(BastionDbContext db, AgentEntity agent, Func<OpnState, (OpnOrder?, string?)> make, bool confirm, string user, CancellationToken ct, bool toEnd = false)
    {
        var gate = _gates.GetOrAdd(agent.Id, _ => new(1, 1));
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(20), ct)) return ChangeResult.No(Running);
        try
        {
            if (!OpnReader.Supports(agent)) return ChangeResult.No($"Dafür braucht die Firewall OPNsense ab Version 24.7 und mindestens Agent {AgentFeatures.OpnManageMinVersion}.");
            if (!tracker.IsConnected(agent.Id)) return ChangeResult.No(AgentActionService.Offline);
            if (await db.Firewalls.FirstOrDefaultAsync(f => f.AgentId == agent.Id, ct) is not { } row || OpnState.Parse(row.DataJson) is not { } state) return ChangeResult.No("Bastion hat diese Firewall noch nicht gelesen.");
            if (OpnPending.Parse(row.PendingJson) is { Open: true }) return ChangeResult.No(Undecided);
            var (order, error) = make(state);
            if (order is null) return ChangeResult.No(error ?? "Das geht an dieser Firewall nicht.");
            // Der Agent sichert selbst und bricht ohne Sicherung ab. Diese hier bleibt in Bastion.
            if (!agent.ConfigBackupOff) await backups.TakeAsync(db, agent.Id, null, ct);

            var pending = new OpnPending(Guid.NewGuid().ToString("N"), order.What, user, time.GetUtcNow(), order.Area);
            await SetAsync(db, row, pending);
            var plan = new JsonObject { ["id"] = pending.Id, ["by"] = user, ["label"] = Clip(order.What, 200), ["confirm"] = confirm, ["steps"] = order.Steps, ["apply"] = order.Apply };
            if (order.Config is not null) plan["config"] = order.Config;
            // Ab hier läuft es an der Firewall zu Ende, auch wenn der Tab zugeht.
            var sent = await actions.RunAsync(agent.Id, AgentActions.OpnChange, new Dictionary<string, string> { ["plan"] = plan.ToJsonString() }, user, CancellationToken.None);
            var now = Progress(sent, pending.Id);
            if (now is null && !sent.Ok && tracker.IsConnected(agent.Id))
            {
                // Entweder hat der Agent abgelehnt, oder die Antwort ging mit der alten Verbindung verloren.
                now = await StateAsync(agent.Id, pending.Id, user);
                if (now is null && tracker.IsConnected(agent.Id)) { await SetAsync(db, row, null); return new(ChangeResult.Failed, sent.Message ?? "Die Firewall hat nicht geantwortet.", order.What); }
            }
            for (var end = time.GetUtcNow() + (toEnd ? Longest : Patience); now is null or { State: "running" } && time.GetUtcNow() < end;)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), time, CancellationToken.None);
                if (tracker.IsConnected(agent.Id)) now = await StateAsync(agent.Id, pending.Id, user) ?? now;
            }
            return await SettleAsync(db, row, pending, now);
        }
        finally { gate.Release(); }
    }

    /// <summary>Behalten oder zurücknehmen, solange die Frist läuft.</summary>
    public async Task<ChangeResult> DecideAsync(BastionDbContext db, Guid agent, bool keep, string user, CancellationToken ct)
    {
        if (await db.Firewalls.FirstOrDefaultAsync(f => f.AgentId == agent, ct) is not { } row || OpnPending.Parse(row.PendingJson) is not { Open: true } pending) return ChangeResult.No("Es ist keine Änderung mehr offen.");
        var result = await actions.RunAsync(agent, AgentActions.OpnGuard, new Dictionary<string, string> { ["op"] = keep ? "keep" : "undo", ["id"] = pending.Id }, user, CancellationToken.None);
        if (Progress(result, pending.Id) is not { } now) return ChangeResult.No(result.Message ?? "Die Firewall hat nicht geantwortet.");
        return await SettleAsync(db, row, pending, now);
    }

    private async Task<OpnProgress?> StateAsync(Guid agent, string id, string user)
        => Progress(await actions.RunAsync(agent, AgentActions.OpnGuard, new Dictionary<string, string> { ["op"] = "state", ["id"] = id }, user, CancellationToken.None), id);

    private static OpnProgress? Progress(AgentActionResult result, string id)
    {
        try { return result.Ok && JsonSerializer.Deserialize<OpnProgress>(result.Output ?? "", OpnState.Json) is { } p && p.Id == id ? p : null; }
        catch (JsonException) { return null; }
    }

    private async Task SetAsync(BastionDbContext db, FirewallEntity row, OpnPending? pending)
    {
        // Gelesen wird zwischendurch auch, darum nur dieses eine Feld schreiben.
        row.PendingJson = pending is null ? null : JsonSerializer.Serialize(pending);
        await db.Firewalls.Where(f => f.AgentId == row.AgentId).ExecuteUpdateAsync(s => s.SetProperty(f => f.PendingJson, row.PendingJson), CancellationToken.None);
        db.Entry(row).Property(f => f.PendingJson).IsModified = false;
    }

    private async Task<ChangeResult> SettleAsync(BastionDbContext db, FirewallEntity row, OpnPending pending, OpnProgress? now)
    {
        var agent = row.AgentId;
        switch (now?.State)
        {
            case null or "running":
                return new(ChangeResult.Waits, "Die Firewall übernimmt die Änderung noch. Ist sie danach nicht mehr erreichbar, nimmt sie alles von selbst zurück.", pending.What);
            case "waiting":
                if (pending.State != OpnPending.Waiting) await SetAsync(db, row, pending = pending with { State = OpnPending.Waiting, UntilUtc = now.DeadlineUtc });
                await RereadAsync(db, agent, pending.Area);
                return new(ChangeResult.Waits, "Übernommen. Bestätige bitte, dass alles noch geht, sonst nimmt die Firewall es wieder zurück.", pending.What);
            case "done":
                // Erst lesen: Eine offene Seite lädt neu, sobald nichts mehr läuft, und soll dann schon den neuen Stand bekommen.
                await RereadAsync(db, agent, pending.Area);
                await SetAsync(db, row, null);
                _ = SaveAfterAsync(agent);
                return new(ChangeResult.Done, now.Detail is { Length: > 0 } ? $"Gespeichert, aber beim Übernehmen meldet die Firewall: {now.Detail}" : Ignored(now) is { } left ? $"Übernommen. Diese Version kennt nicht: {left}" : "Übernommen.", pending.What, NewId: Created(now));
            case "failed":
                await SetAsync(db, row, null);
                return new(ChangeResult.Failed, Failure(now, pending.Area), pending.What, Fields(now));
            default:
                var message = Undone(now);
                await RereadAsync(db, agent, pending.Area);
                await SetAsync(db, row, now.Reason == "asked" ? null : pending with { State = now.State == "broken" ? OpnPending.Broken : OpnPending.Undone, UntilUtc = null, Message = message });
                return new(now.Reason == "asked" && now.State != "broken" ? ChangeResult.Done : ChangeResult.Failed, message, pending.What);
        }
    }

    /// <summary>Die geänderten Bereiche sofort, alles andere gleich danach: Auswahllisten verweisen darauf.</summary>
    private async Task RereadAsync(BastionDbContext db, Guid agent, string? area)
    {
        if (area is not null) await reader.ReadAsync(db, agent, [.. area.Split(' ').Select(a => OpnCatalog.Find(a)?.Source ?? a)], "Bastion", CancellationToken.None);
        reader.Refresh(agent);
    }

    private async Task SaveAfterAsync(Guid id)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            if (!await db.Agents.AnyAsync(a => a.Id == id && a.ConfigBackupOff)) await backups.TakeAsync(db, id, null, CancellationToken.None);
        }
        catch (Exception ex) { logger.LogWarning(ex, "Einstellungen von {AgentId} nach der Änderung nicht gesichert", id); }
    }

    // ---- In Worten ----
    private static JsonElement? Last(OpnProgress p) => p.Results is [.., var last] ? last : null;
    private static string? Text(JsonElement? line, string key) => line is { ValueKind: JsonValueKind.Object } l && l.TryGetProperty(key, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind is JsonValueKind.True ? "1" : null : null;

    private static Dictionary<string, string> Refusals(OpnProgress p)
        => Last(p) is { ValueKind: JsonValueKind.Object } l && l.TryGetProperty("validations", out var v) && v.ValueKind == JsonValueKind.Object ? v.EnumerateObject().ToDictionary(f => f.Name, f => f.Value.ToString()) : [];

    /// <summary>Meldungen zu einzelnen Feldern, damit das Fenster sie dort zeigt.</summary>
    private static string? Fields(OpnProgress p) => Refusals(p) is { Count: > 0 } all ? JsonSerializer.Serialize(all, OpnState.Json) : null;

    internal static string Failure(OpnProgress p, string? area)
    {
        var last = Last(p);
        switch (p.Reason)
        {
            case "offline": return "Nichts geändert: Die Firewall bekam vorher keine zweite Verbindung zu Bastion. Ohne sie könnte sie eine misslungene Änderung nicht erkennen." + Because(p.Detail);
            case "backup": return "Nichts geändert, denn die Sicherung vorher ging nicht." + Because(p.Detail);
        }
        if (Refusals(p) is { Count: > 0 } all) return "Die Firewall hat die Änderung abgelehnt. " + string.Join(" ", all.Select(f => $"{OpnCatalog.Label(area ?? "", f.Key)}: {f.Value.TrimEnd('.')}."));
        if (Text(last, "changed") is { } field) return $"„{OpnCatalog.Label(area ?? "", field)}“ wurde inzwischen an der Firewall geändert und steht jetzt auf „{(OpnPlans.IsSecret(field) ? "…" : Text(last, "now"))}“. Bitte neu laden.";
        if (Text(last, "gone") is not null) return "Den Eintrag gibt es an der Firewall nicht mehr. Bitte neu laden.";
        if (Text(last, "missing") is not null) return "Das kann diese Version der OPNsense nicht.";
        return "Die Firewall hat die Änderung abgelehnt." + Because(p.Detail);
    }

    internal static string Undone(OpnProgress p) => p.State == "broken" ? "Die Änderung ging schief und ließ sich nicht zurücknehmen. Bitte an der Firewall nachsehen, die Einstellungen von vorher liegen unter „Sicherungen“." + Because(p.Detail) : p.Reason switch
    {
        "asked" => "Zurückgenommen.",
        "late" => "Niemand hat die Änderung bestätigt, die Firewall hat sie zurückgenommen.",
        "aborted" => "Die Firewall wurde währenddessen neu gestartet und hat die Änderung zurückgenommen.",
        _ => "Die Firewall war danach nicht mehr erreichbar und hat die Änderung zurückgenommen.",
    };

    private static string Because(string? detail) => detail is { Length: > 0 } ? $" Sie meldet: {detail}" : "";
    private static string? Created(OpnProgress p) => (p.Results ?? []).Reverse().Select(r => Text(r, "created") is not null ? Text(r, "id") : null).FirstOrDefault(i => i is not null);
    private static string? Ignored(OpnProgress p) => string.Join(", ", (p.Results ?? []).Where(r => r.ValueKind == JsonValueKind.Object && r.TryGetProperty("ignored", out var i) && i.ValueKind == JsonValueKind.Array).SelectMany(r => r.GetProperty("ignored").EnumerateArray()).Select(i => OpnCatalog.Label("", i.ToString())).Distinct()) is { Length: > 0 } text ? text : null;
    private static string Clip(string text, int most) => text.Length > most ? text[..most] : text;

    // ---- Offene Änderungen verfolgen ----
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await FollowAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Offene Änderungen an Firewalls nicht geprüft"); }
        }
    }

    private async Task FollowAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        foreach (var row in await db.Firewalls.Include(f => f.Agent).Where(f => f.PendingJson != null).ToListAsync(ct))
        {
            if (OpnPending.Parse(row.PendingJson) is not { Open: true } pending || !tracker.IsConnected(row.AgentId)) continue;
            var gate = _gates.GetOrAdd(row.AgentId, _ => new(1, 1));
            // Läuft der Auftrag noch von der Seite aus, meldet er sein Ergebnis selbst.
            if (!await gate.WaitAsync(0, ct)) continue;
            try
            {
                var now = await StateAsync(row.AgentId, pending.Id, "Bastion");
                if (now is null && time.GetUtcNow() - pending.AtUtc > Longest) { await SetAsync(db, row, null); reader.Refresh(row.AgentId); continue; }
                if (now is null or { State: "running" } || now.State == "waiting" && pending.State == OpnPending.Waiting) continue;
                var result = await SettleAsync(db, row, pending, now);
                if (now.State != "waiting") await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, pending.By ?? "Bastion", "opnsense.guard", row.Agent!, pending.What, CancellationToken.None, result.Error);
            }
            finally { gate.Release(); }
        }
    }
}
