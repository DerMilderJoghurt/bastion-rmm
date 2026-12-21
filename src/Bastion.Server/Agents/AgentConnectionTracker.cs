using System.Collections.Concurrent;

namespace Bastion.Server.Agents;

/// <summary>
/// Merkt sich, welche Agents gerade eine offene Hub-Verbindung haben.
/// Reicht für genau einen Server-Container; bei mehreren Instanzen bräuchte man einen gemeinsamen Speicher.
/// </summary>
public sealed class AgentConnectionTracker
{
    private readonly ConcurrentDictionary<Guid, int> _connections = new();

    public void Connected(Guid agentId) => _connections.AddOrUpdate(agentId, 1, (_, n) => n + 1);

    public void Disconnected(Guid agentId)
    {
        while (_connections.TryGetValue(agentId, out var n))
        {
            if (n <= 1 ? _connections.TryRemove(new KeyValuePair<Guid, int>(agentId, n))
                       : _connections.TryUpdate(agentId, n - 1, n))
                return;
        }
    }

    public bool IsConnected(Guid agentId) => _connections.ContainsKey(agentId);

    public int Count => _connections.Count;
}
