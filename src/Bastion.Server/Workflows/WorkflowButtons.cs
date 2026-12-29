using System.Collections.Concurrent;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>
/// Knöpfe im Agent-Fenster: Benutzer starten selbst einen Workflow, den jemand dafür freigegeben hat. Das Fenster ist nicht vertrauenswürdig,
/// deshalb prüft der Server bei jedem Druck neu, ob es den Knopf an diesem Gerät gibt und ob die Antworten erlaubt sind.
/// </summary>
public sealed class WorkflowButtons(IServiceScopeFactory scopes, WorkflowEngine engine, WorkflowSettings settings, TimeProvider time, ILogger<WorkflowButtons> logger)
{
    // Diese Sätze übersetzt Bastion Connect am Gerät (actions.go).
    internal const string TooMany = "Das waren gerade sehr viele Aufträge. Bitte versuchen Sie es später noch einmal.", Invalid = "Bitte prüfen Sie Ihre Angaben.", Paused = "Das wurde gerade erst ausgeführt. Bitte warten Sie etwas.";
    private const int MaxPerHour = 30;
    /// <summary>So lange zeigt das Fenster, wie es ausgegangen ist.</summary>
    private static readonly TimeSpan Recent = TimeSpan.FromHours(24), Again = TimeSpan.FromMinutes(10);

    private volatile Dictionary<Guid, HashSet<Guid>> _offers = [];
    private string? _known;
    private DateTimeOffset _at;
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset Since, int Count)> _starts = new();

    /// <summary>Gibt es an diesem Gerät einen Knopf?</summary>
    public bool Offers(Guid agent) => settings.Stopped is null && _offers.Values.Any(o => o.Contains(agent));

    /// <summary>Rechnet aus, welches Gerät welche Knöpfe hat, und sagt den Agents Bescheid, bei denen der Bereich dazukommt oder wegfällt.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var now = time.GetUtcNow();
        var stamp = settings.Stopped is not null ? "stop" : string.Join(',', (await db.Workflows.AsNoTracking().Where(w => w.Enabled && w.Kind == WorkflowEntity.Whole).Select(w => new { w.Id, w.Number, w.OwnerId }).ToListAsync(ct)).OrderBy(w => w.Id).Select(w => $"{w.Id}/{w.Number}/{w.OwnerId}"));
        if (stamp == _known && (stamp is "" or "stop" || now - _at < Again)) return;

        Dictionary<Guid, HashSet<Guid>> offers = [];
        if (stamp is not ("" or "stop"))
        {
            var list = (await LoadAsync(db, null, ct)).ToList();
            if (list.Count > 0)
            {
                var agents = db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null);
                var filters = list.Select(w => w.Definition.If).OfType<FilterNode>().ToList();
                var matcher = filters.Count > 0 ? await WorkflowMatcher.LoadAsync(db, filters, agents, null, ct) : null;
                var all = await agents.Select(a => a.Id).ToListAsync(ct);
                foreach (var (w, d, _) in list) offers[w.Id] = [.. d.If is { } filter && d.Else.Count == 0 ? all.Where(a => matcher!.Matches(filter, a)) : all];
            }
        }
        var before = _offers.Values.SelectMany(o => o).ToHashSet();
        var after = offers.Values.SelectMany(o => o).ToHashSet();
        var first = _known is null;
        (_offers, _known, _at) = (offers, stamp, now);
        // Beim ersten Mal kennt schon verbundene Agents niemand mehr von vorhin: Wer Knöpfe hat, bekommt sie dann.
        var changed = first ? after : [.. before.Except(after).Concat(after.Except(before))];
        if (changed.Count == 0) return;
        await scope.ServiceProvider.GetRequiredService<InterfaceSettings>().PushAsync(db, db.Agents.Where(a => changed.Contains(a.Id)), ct);
        logger.LogInformation("Workflows: {Count} Geräte haben Knöpfe im Agent-Fenster, bei {Changed} hat sich etwas geändert", after.Count, changed.Count);
    }

    private static async Task<IEnumerable<(WorkflowEntity Entity, WorkflowDefinition Definition, WorkflowTrigger Button)>> LoadAsync(BastionDbContext db, Guid? id, CancellationToken ct)
        => (await db.Workflows.AsNoTracking().Where(w => w.Enabled && !w.Unchecked && w.OwnerId != null && w.Kind == WorkflowEntity.Whole && (id == null || w.Id == id)).OrderBy(w => w.Name).ToListAsync(ct))
            .Select(w => (Entity: w, Definition: WorkflowDefinition.Parse(w.DefinitionJson))).Select(w => (w.Entity, w.Definition, Button: w.Definition.Triggers.Find(t => t.Kind == WorkflowCatalog.Button)!)).Where(w => w.Button is not null);

    public async Task<IReadOnlyList<UserActionDto>> ListAsync(BastionDbContext db, Guid agent, CancellationToken ct)
    {
        if (!Offers(agent)) return [];
        var offers = _offers;
        var list = (await LoadAsync(db, null, ct)).Where(w => offers.TryGetValue(w.Entity.Id, out var devices) && devices.Contains(agent)).ToList();
        var last = await LastAsync(db, agent, [.. list.Select(w => w.Entity.Id)], ct);
        return [.. list.Select(w =>
        {
            var (state, at) = State(last.GetValueOrDefault(w.Entity.Id), w.Definition, time.GetUtcNow());
            return new UserActionDto(w.Entity.Id, w.Button.With.GetValueOrDefault("label") is { Length: > 0 } label ? label : w.Entity.Name, w.Button.With.GetValueOrDefault("hint") ?? "", state, at,
                [.. w.Definition.Questions.Where(q => q.Type != WorkflowQuestion.Password).Select(q => new UserQuestionDto(q.Key, q.Label, q.Type, q.Choices, q.Usual, q.Required))]);
        })];
    }

    private static async Task<Dictionary<Guid, WorkflowRunEntity>> LastAsync(BastionDbContext db, Guid agent, List<Guid> workflows, CancellationToken ct)
        => (await db.WorkflowRuns.AsNoTracking().Where(r => r.DeviceId == agent && r.Trigger == WorkflowCatalog.Button && r.WorkflowId != null && workflows.Contains(r.WorkflowId.Value)).GroupBy(r => r.WorkflowId!.Value)
            .Select(g => g.OrderByDescending(r => r.StartedUtc).First()).ToListAsync(ct)).ToDictionary(r => r.WorkflowId!.Value);

    internal static (string State, DateTimeOffset? At) State(WorkflowRunEntity? last, WorkflowDefinition d, DateTimeOffset now)
    {
        if (last is null) return (UserActionStates.Ready, null);
        if (last.State == WorkflowRunEntity.Approval) return (UserActionStates.Approval, null);
        if (WorkflowRunEntity.Open.Contains(last.State)) return (UserActionStates.Running, null);
        var failed = last.State is WorkflowRunEntity.Failed or WorkflowRunEntity.Partly or WorkflowRunEntity.Stopped;
        // Nach einem Fehler darf der Benutzer es sofort noch einmal versuchen.
        if (!failed && last.StartedUtc.AddMinutes(d.PauseMinutes) is var free && free > now) return (UserActionStates.Pause, free);
        if (last.FinishedUtc is not { } end || now - end > Recent) return (UserActionStates.Ready, null);
        return (failed ? UserActionStates.Failed : UserActionStates.Done, end);
    }

    /// <returns>null = angenommen, sonst denied, busy oder ein Text.</returns>
    public async Task<string?> StartAsync(BastionDbContext db, Guid agent, string account, Guid id, IReadOnlyDictionary<string, string>? answers, CancellationToken ct)
    {
        Texts.Current = Texts.Plain;
        if (settings.Stopped is not null || (await LoadAsync(db, id, ct)).FirstOrDefault() is not { Entity: { } w } found)
        {
            logger.LogWarning("Agent-Fenster: {Agent} wollte den Workflow {Workflow} starten, dafür gibt es dort keinen Knopf", agent, id);
            return "denied";
        }
        var now = time.GetUtcNow();
        if (_starts.AddOrUpdate(agent, _ => (now, 1), (_, old) => now - old.Since > TimeSpan.FromHours(1) ? (now, 1) : (old.Since, old.Count + 1)).Count > MaxPerHour) return TooMany;
        switch (State((await LastAsync(db, agent, [id], ct)).GetValueOrDefault(id), found.Definition, now).State)
        {
            case UserActionStates.Running or UserActionStates.Approval: return "busy";
            case UserActionStates.Pause: return Paused;
        }
        await using var scope = scopes.CreateAsyncScope();
        Dictionary<string, string> input;
        try { (input, _) = scope.ServiceProvider.GetRequiredService<WorkflowStore>().Answers(found.Definition, answers, plain: true); }
        catch (ArgumentException ex)
        {
            logger.LogInformation("Agent-Fenster: Antworten für „{Workflow}“ passen nicht: {Message}", w.Name, ex.Message);
            return Invalid;
        }
        // Die Bedingungen prüft AddAsync mit dem Stand von jetzt. Trifft nichts zu, entsteht kein Lauf.
        var runs = await engine.AddAsync(db, w, [new(agent, WorkflowCatalog.Button, "Knopf im Agent-Fenster")], "Benutzer am Gerät: " + account, false, ct, input);
        if (runs.Count == 0) return "denied";
        await db.SaveChangesAsync(ct);
        engine.Signal();
        return null;
    }
}
