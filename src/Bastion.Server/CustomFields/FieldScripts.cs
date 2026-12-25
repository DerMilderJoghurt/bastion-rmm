using System.Collections.Concurrent;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.CustomFields;

/// <summary>
/// Skripte, die eigene Felder füllen (ab 0.70.2). Sie laufen nach jedem Inventar auf dem Gerät, getrennt davon: Ein hängendes Skript
/// hält das Inventar nicht auf. Der Agent bekommt sie jedes Mal neu und speichert nichts.
/// </summary>
public sealed class FieldScripts(IHubContext<AgentHub, IAgentHubClient> hub, AgentConnectionTracker tracker, IServiceScopeFactory scopes, TimeProvider time, ILogger<FieldScripts> logger)
{
    private sealed record Pending(Guid Agent, HashSet<Guid> Fields, DateTimeOffset AtUtc, TaskCompletionSource<FieldScriptResultDto>? Test);

    private readonly ConcurrentDictionary<Guid, Pending> _pending = [];

    /// <param name="windows">Läuft auf dem Gerät Windows? Bei Netzwerkgeräten mit Agent sagt die Geräteart das nicht.</param>
    public static string ScriptFor(CustomFieldEntity field, string kind, bool windows = false) => kind switch
    {
        "server" or "client" => field.ScriptWindows, "mac" or "linux" => field.ScriptUnix, CustomFieldRules.AgentNetwork => windows ? field.ScriptWindows : field.ScriptUnix, _ => "",
    };

    /// <summary>Kann dieser Typ per Skript gefüllt werden? Passwörter liefen sonst im Klartext durch Protokolle des Geräts.</summary>
    public static bool Allowed(string type) => type is not ("password" or "user");

    /// <summary>Schickt dem Gerät die Skripte der Felder, die für es gelten. Von Hand gesetzte Werte brauchen keins.</summary>
    public async Task RunAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
    {
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct) is not { SmallJson: null } agent || !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.FieldScriptsMinVersion)) return;
        var kind = CustomFieldRules.KindOf(agent);
        var fields = (await db.CustomFields.AsNoTracking().Where(f => f.Targets.Contains(kind) && (f.ScriptWindows != "" || f.ScriptUnix != "")
                && !db.CustomFieldValues.Any(v => v.FieldId == f.Id && v.TargetId == agentId && !v.Scripted)).ToListAsync(ct))
            .Where(f => Allowed(f.Type) && ScriptFor(f, kind, agent.OsPlatform == "windows").Length > 0).ToList();
        var reach = await FieldReach.LoadAsync(db, fields, "device", [agentId], ct);
        fields.RemoveAll(f => !reach.Covers(f, agentId));
        if (fields.Count == 0 || tracker.ConnectionIdOf(agentId) is not { } connection) return;
        // Läuft das vorige Mal noch, kommt das nächste Inventar wieder vorbei.
        var now = time.GetUtcNow();
        foreach (var (id, p) in _pending) if (now - p.AtUtc > TimeSpan.FromHours(1)) _pending.TryRemove(id, out _);
        if (_pending.Values.Any(p => p.Agent == agentId && p.Test is null)) return;
        var run = Guid.NewGuid();
        _pending[run] = new(agentId, [.. fields.Select(f => f.Id)], now, null);
        try { await hub.Clients.Client(connection).RunFieldScripts(run, [.. fields.Select(f => new FieldScriptDto(f.Id, ScriptFor(f, kind, agent.OsPlatform == "windows")))]); }
        catch { _pending.TryRemove(run, out _); throw; }
    }

    /// <summary>Führt ein Skript einmal aus, ohne etwas zu speichern.</summary>
    public async Task<FieldScriptResultDto> TestAsync(Guid agentId, string script, CancellationToken ct)
    {
        FieldScriptResultDto Fail(string why) => new(Guid.Empty, "", why, 0);
        if (tracker.ConnectionIdOf(agentId) is not { } connection) return Fail("Das Gerät ist offline.");
        var run = Guid.NewGuid();
        var test = new TaskCompletionSource<FieldScriptResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[run] = new(agentId, [run], time.GetUtcNow(), test);
        try
        {
            await hub.Clients.Client(connection).RunFieldScripts(run, [new(run, script)]);
            return await test.Task.WaitAsync(FieldScriptResultDto.Limit + TimeSpan.FromSeconds(10), ct);
        }
        catch (TimeoutException) { return Fail("Das Gerät hat nicht rechtzeitig geantwortet."); }
        finally { _pending.TryRemove(run, out _); }
    }

    /// <summary>Ergebnisse vom Gerät. Es zählt nur, was der Server diesem Gerät gerade aufgetragen hat.</summary>
    public async Task ReportAsync(Guid agentId, Guid run, IReadOnlyList<FieldScriptResultDto> results, CancellationToken ct)
    {
        if (!_pending.TryGetValue(run, out var pending) || pending.Agent != agentId || !_pending.TryRemove(run, out _)) return;
        results = [.. (results ?? []).Where(r => r is not null && pending.Fields.Contains(r.Field)).DistinctBy(r => r.Field).Select(Clean)];
        if (pending.Test is { } test)
        {
            test.TrySetResult(results.FirstOrDefault() ?? new(run, "", "Das Gerät hat kein Ergebnis geschickt.", 0));
            return;
        }
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<CustomFieldService>();
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct) is not { } agent) return;
        var kind = CustomFieldRules.KindOf(agent);
        var ids = results.Select(r => r.Field).ToList();
        var fields = await db.CustomFields.AsNoTracking().Where(f => ids.Contains(f.Id) && f.Targets.Contains(kind)).ToDictionaryAsync(f => f.Id, ct);
        var reach = await FieldReach.LoadAsync(db, fields.Values, "device", [agentId], ct);
        foreach (var result in results)
        {
            if (!fields.TryGetValue(result.Field, out var field) || !Allowed(field.Type) || !reach.Covers(field, agentId)) continue;
            var error = result.Error;
            if (error is null)
            {
                try { await service.SetAsync(field, "device", agentId, result.Output, By, ct, scripted: true); }
                catch (ArgumentException e) { error = e.Message; }
                catch (Exception e) when (e is DbUpdateException)
                {
                    logger.LogWarning(e, "Wert für {Field} von {AgentId} nicht gespeichert", field.TechName, agentId);
                    db.ChangeTracker.Clear();
                    error = "Der Wert ließ sich nicht speichern.";
                }
            }
            error = error is { Length: > 500 } ? error[..500] : error;
            var now = time.GetUtcNow();
            if (await db.CustomFieldRuns.Where(r => r.FieldId == field.Id && r.AgentId == agentId).ExecuteUpdateAsync(s => s.SetProperty(r => r.AtUtc, now).SetProperty(r => r.Error, error), ct) == 0)
            {
                db.CustomFieldRuns.Add(new() { FieldId = field.Id, AgentId = agentId, AtUtc = now, Error = error });
                await db.SaveChangesAsync(ct);
            }
        }
    }

    /// <summary>So steht das Skript im Verlauf eines Felds.</summary>
    public const string By = "Skript";

    private static FieldScriptResultDto Clean(FieldScriptResultDto r)
    {
        string Text(string? s, int max) => (s ?? "").Replace("\0", "") is var t && t.Length > max ? t[..max] : t;
        return r with { Output = Text(r.Output, FieldScriptResultDto.MaxOutput).Trim(), Error = string.IsNullOrWhiteSpace(r.Error) ? null : Text(r.Error, 500).Trim() };
    }
}
