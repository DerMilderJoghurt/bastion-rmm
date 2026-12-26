using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Server.Agents;

/// <summary>Stand der Inventarisierung eines Geräts (ab 0.84.3).</summary>
public enum InventoryPhase { None, Requested, Running }

/// <summary>
/// Merkt sich, welche Agents gerade eine offene Hub-Verbindung haben, und kann sie gezielt trennen.
/// Reicht für genau einen Server-Container; bei mehreren Instanzen bräuchte man einen gemeinsamen Speicher.
/// </summary>
public sealed class AgentConnectionTracker
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, HubCallerContext>> _connections = new();

    public void Connected(Guid agentId, HubCallerContext context)
    {
        _connections.GetOrAdd(agentId, _ => new())[context.ConnectionId] = context;
        _since[agentId] = DateTimeOffset.UtcNow;
    }

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _since = new();
    /// <summary>Seit wann die jetzige Verbindung steht; null, wenn keine besteht.</summary>
    public DateTimeOffset? ConnectedSince(Guid agentId) => IsConnected(agentId) && _since.TryGetValue(agentId, out var since) ? since : null;

    public void Disconnected(Guid agentId, string connectionId)
    {
        if (!_connections.TryGetValue(agentId, out var set)) return;
        set.TryRemove(connectionId, out _);
        if (!set.IsEmpty) return;
        _connections.TryRemove(new KeyValuePair<Guid, ConcurrentDictionary<string, HubCallerContext>>(agentId, set));
        _inventoryRequests.TryRemove(agentId, out _); // Mit der Verbindung ist auch die Anforderung verloren.
    }

    /// <summary>Eine offene Verbindung des Agents (für Aufrufe mit Antwort), sonst null.</summary>
    public string? ConnectionIdOf(Guid agentId)
        => _connections.TryGetValue(agentId, out var set) ? set.Keys.FirstOrDefault() : null;

    public bool IsConnected(Guid agentId) => _connections.TryGetValue(agentId, out var set) && !set.IsEmpty;

    // ---- Laufende Inventarisierung (ab 0.58.0) ----
    /// <summary>Kommt bis dahin kein Inventar, gilt der Lauf als ausgefallen.</summary>
    public static readonly TimeSpan InventoryLimit = TimeSpan.FromMinutes(5);
    /// <summary>Meldet der Agent bis dahin keinen Beginn, gilt die Anforderung als nicht angekommen (ab 0.84.3).</summary>
    public static readonly TimeSpan InventoryRequestLimit = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _inventories = new(), _inventoryRequests = new();

    /// <summary>Der Server hat den Agent gebeten zu inventarisieren. Ob er damit beginnt, meldet er selbst.</summary>
    public void InventoryRequested(Guid agentId, DateTimeOffset now) => _inventoryRequests[agentId] = now;

    public void InventoryStarted(Guid agentId, DateTimeOffset now)
    {
        _inventories[agentId] = now;
        _inventoryRequests.TryRemove(agentId, out _);
    }

    public void InventoryFinished(Guid agentId, DateTimeOffset now)
    {
        // Ohne gemeldeten Beginn (Agents vor 0.61.3) war es das angeforderte.
        if (!_inventories.TryRemove(agentId, out _)) _inventoryRequests.TryRemove(agentId, out _);
        // Während eines Laufs angefordert: Der Agent kommt erst jetzt dazu.
        else if (_inventoryRequests.TryGetValue(agentId, out var asked)) _inventoryRequests.TryUpdate(agentId, now, asked);
    }

    /// <summary>Hat der Agent begonnen und noch nicht geliefert, oder ist ein Inventar erst angefordert?</summary>
    public InventoryPhase InventoryPhaseOf(Guid agentId, DateTimeOffset now)
        => !IsConnected(agentId) ? InventoryPhase.None
            : _inventories.TryGetValue(agentId, out var since) && now - since < InventoryLimit ? InventoryPhase.Running
            : _inventoryRequests.TryGetValue(agentId, out var asked) && now - asked < InventoryRequestLimit ? InventoryPhase.Requested
            : InventoryPhase.None;

    /// <summary>Trennt alle Verbindungen eines Agents, z. B. nachdem das Gerät gelöscht wurde.</summary>
    public void Abort(Guid agentId)
    {
        if (!_connections.TryRemove(agentId, out var set)) return;
        foreach (var context in set.Values)
            context.Abort();
    }

    public int Count => _connections.Count;
}
