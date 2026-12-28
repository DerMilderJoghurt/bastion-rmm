using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.ActiveDirectory;

/// <summary>Hält die zuletzt benutzten Verzeichnisse fertig aufgebaut bereit: Bei 30.000 Objekten dauert das Einlesen sonst bei jedem Klick.</summary>
public sealed class AdCache
{
    private const int Max = 6;
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(20);
    private sealed record Entry(DateTimeOffset At, AdTree Tree) { public DateTimeOffset Used { get; set; } = DateTimeOffset.UtcNow; }
    private readonly ConcurrentDictionary<Guid, Entry> _trees = new();

    public AdTree? Get(Guid agent, DateTimeOffset at)
    {
        if (!_trees.TryGetValue(agent, out var e) || e.At != at) return null;
        e.Used = DateTimeOffset.UtcNow;
        return e.Tree;
    }

    public void Set(Guid agent, DateTimeOffset at, AdTree tree)
    {
        _trees[agent] = new(at, tree);
        foreach (var (key, _) in _trees.Where(t => t.Key != agent).OrderByDescending(t => t.Value.Used).Where((t, i) => i >= Max - 1 || DateTimeOffset.UtcNow - t.Value.Used > Keep).ToList()) _trees.TryRemove(key, out _);
    }
}

/// <summary>Ein Gerät desselben Kunden, um Computerkonten mit Bastion zu verbinden.</summary>
/// <param name="Name">Name, wie er in Bastion steht.</param>
/// <param name="Users">Wer dort gerade angemeldet ist, ohne Domäne.</param>
public sealed record AdDevice(Guid Id, string Name, string Computer, bool Online, IReadOnlyList<string> Users);

/// <summary>Was über eine Domäne gespeichert ist. Nicht Geladenes und nie Gemeldetes ist null.</summary>
public sealed record AdWorld(AdBaseDto? Base, AdTree? Tree, AdReplicationDto? Replication, AdPoliciesDto? Policies, AdDeletedDto? Deleted, IReadOnlyDictionary<string, DateTimeOffset> At)
{
    public AdPolicyDto? Policy(string? id) => Policies?.Items.FirstOrDefault(p => p.Id == id);

    /// <summary>Kennwortregel eines Benutzers: die eigene mit dem kleinsten Rang, sonst die der Domäne.</summary>
    public AdPasswordRuleDto? RuleFor(int user)
    {
        if (Base is null) return null;
        var mine = Tree is null || user < 0 ? [] : Tree.GroupsOf(user).Append(user).Select(i => Tree[i].Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Eine Regel direkt am Benutzer geht jeder an einer Gruppe vor.
        bool Direct(AdPasswordRuleDto r) => user >= 0 && r.For?.Any(f => AdTree.Key(f) == Tree?[user].Id) == true;
        return Base.Rules.Where(r => r.Id.Length > 0 && r.For?.Any(f => mine.Contains(AdTree.Key(f))) == true).OrderBy(r => Direct(r) ? 0 : 1).ThenBy(r => r.Order ?? int.MaxValue).FirstOrDefault() ?? Base.Rules.FirstOrDefault(r => r.Id.Length == 0);
    }
}

/// <summary>Lädt den gespeicherten Stand einer Domäne samt den Geräten des Kunden.</summary>
public sealed class AdDesk(BastionDbContext db, AdCache cache, AgentConnectionTracker tracker)
{
    public async Task<AdWorld> LoadAsync(Guid agent, CancellationToken ct, params string[] kinds)
    {
        // Den großen Baum nur holen, wenn er noch nicht bereitliegt.
        var at = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent && AdKinds.All.Contains(s.Kind)).ToDictionaryAsync(s => s.Kind, s => s.AtUtc, ct);
        var tree = kinds.Contains(AdKinds.Objects) && at.TryGetValue(AdKinds.Objects, out var when) ? cache.Get(agent, when) : null;
        var need = kinds.Where(k => at.ContainsKey(k) && !(k == AdKinds.Objects && tree is not null)).ToArray();
        var rows = need.Length == 0 ? [] : await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent && need.Contains(s.Kind)).ToDictionaryAsync(s => s.Kind, s => (s.DataJson, s.AtUtc), ct);
        if (rows.TryGetValue(AdKinds.Objects, out var raw) && Read<AdObjectsDto>(raw.DataJson) is { } objects && AdTree.Sound(objects)) cache.Set(agent, raw.AtUtc, tree = new(objects));
        T? Of<T>(string kind) where T : class => rows.TryGetValue(kind, out var r) ? Read<T>(r.DataJson) : null;
        return new(Of<AdBaseDto>(AdKinds.Base), tree, Of<AdReplicationDto>(AdKinds.Replication), Of<AdPoliciesDto>(AdKinds.Policies), Of<AdDeletedDto>(AdKinds.Deleted), at);
    }

    public static T? Read<T>(string? json) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); } catch (JsonException) { return null; }
    }

    /// <summary>Geräte desselben Kunden nach Computername. Ein Computerkonto bei Kunde A gehört nie zu einem gleichnamigen Gerät bei Kunde B.</summary>
    public async Task<IReadOnlyDictionary<string, AdDevice>> DevicesAsync(AgentEntity agent, CancellationToken ct)
    {
        if (agent.Site?.CustomerId is not { } customer) return new Dictionary<string, AdDevice>();
        var rows = await db.Agents.AsNoTracking().Where(a => a.Site!.CustomerId == customer).Select(a => new { a.Id, a.Hostname, a.SystemHostname, a.SessionsJson, a.LastSeenUtc }).ToListAsync(ct);
        return rows.GroupBy(a => (a.SystemHostname ?? a.Hostname).Split('.')[0], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g =>
        {
            // Nach einer Neuinstallation kann es das Gerät zweimal geben, dann zählt das, das sich zuletzt gemeldet hat.
            var a = g.OrderByDescending(x => tracker.IsConnected(x.Id)).ThenByDescending(x => x.LastSeenUtc).First();
            var online = tracker.IsConnected(a.Id);
            return new AdDevice(a.Id, a.Hostname, g.Key, online, online && DeviceSessions.Parse(a.SessionsJson) is { } s ? [.. s.Users.Select(u => u.User[(u.User.IndexOf('\\') + 1)..])] : []);
        }, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Was die Geräte des Kunden über ihre Gruppenrichtlinien gemeldet haben.</summary>
    public async Task<IReadOnlyDictionary<Guid, GpoResultDto>> ResultsAsync(IEnumerable<Guid> devices, CancellationToken ct)
    {
        var ids = devices.ToArray();
        var rows = await db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == AdKinds.GpoResult && ids.Contains(s.AgentId)).Select(s => new { s.AgentId, s.DataJson }).ToListAsync(ct);
        return rows.Select(r => (r.AgentId, Result: Read<GpoResultDto>(r.DataJson))).Where(r => r.Result is not null).ToDictionary(r => r.AgentId, r => r.Result!);
    }
}
