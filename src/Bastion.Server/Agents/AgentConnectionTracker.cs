using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Server.Agents;

/// <summary>
/// Merkt sich, welche Agents gerade eine offene Hub-Verbindung haben, und kann sie gezielt trennen.
/// Reicht für genau einen Server-Container; bei mehreren Instanzen bräuchte man einen gemeinsamen Speicher.
/// </summary>
public sealed class AgentConnectionTracker
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, HubCallerContext>> _connections = new();

    public void Connected(Guid agentId, HubCallerContext context)
        => _connections.GetOrAdd(agentId, _ => new())[context.ConnectionId] = context;

    public void Disconnected(Guid agentId, string connectionId)
    {
        if (!_connections.TryGetValue(agentId, out var set)) return;
        set.TryRemove(connectionId, out _);
        if (set.IsEmpty)
            _connections.TryRemove(new KeyValuePair<Guid, ConcurrentDictionary<string, HubCallerContext>>(agentId, set));
    }

    /// <summary>Eine offene Verbindung des Agents (für Aufrufe mit Antwort), sonst null.</summary>
    public string? ConnectionIdOf(Guid agentId)
        => _connections.TryGetValue(agentId, out var set) ? set.Keys.FirstOrDefault() : null;

    public bool IsConnected(Guid agentId) => _connections.TryGetValue(agentId, out var set) && !set.IsEmpty;

    /// <summary>Trennt alle Verbindungen eines Agents, z. B. nachdem das Gerät gelöscht wurde.</summary>
    public void Abort(Guid agentId)
    {
        if (!_connections.TryRemove(agentId, out var set)) return;
        foreach (var context in set.Values)
            context.Abort();
    }

    public int Count => _connections.Count;
}
