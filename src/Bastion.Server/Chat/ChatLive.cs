using System.Collections.Concurrent;
using System.Threading.Channels;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Bastion.Server.Agents;

namespace Bastion.Server.Chat;

/// <summary>In einer Unterhaltung hat sich etwas geändert. Den Inhalt holt sich der Browser selbst, mit seinen Rechten.</summary>
/// <param name="Typing">Es geht nur darum, wer gerade schreibt.</param>
public sealed record ChatEvent(Guid Chat, Guid Device, bool Typing);

/// <summary>
/// Alles Flüchtige am Chat (ab 0.70.1): sagt den offenen Seiten sofort Bescheid und weiß, wer gerade schreibt oder hinsieht. Es steht nur im Arbeitsspeicher.
/// </summary>
public sealed class ChatLive(AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub, TimeProvider time)
{
    /// <summary>Wer tippt, meldet sich alle drei Sekunden.</summary>
    public static readonly TimeSpan TypingFor = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan ViewingFor = TimeSpan.FromSeconds(25);

    private sealed record Typist(string Name, DateTimeOffset Until);

    /// <param name="NewAgent">Der Agent versteht die Meldung.</param>
    public sealed record Room(Guid Chat, Guid Device, string Account, bool NewAgent);

    private readonly ConcurrentDictionary<Channel<ChatEvent>, byte> _pages = new();
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Dictionary<Guid, Typist>> _typing = [];
    private readonly Dictionary<Guid, Dictionary<Guid, DateTimeOffset>> _viewing = [];

    // ---- Offene Seiten ----

    public Channel<ChatEvent> Subscribe()
    {
        // Wer nicht nachkommt, verliert Altes: Jede Meldung bedeutet nur „sieh nach“.
        var channel = Channel.CreateBounded<ChatEvent>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });
        _pages[channel] = 0;
        return channel;
    }

    public void Unsubscribe(Channel<ChatEvent> channel) => _pages.TryRemove(channel, out _);

    public void Changed(Guid chat, Guid device, bool typing = false)
    {
        foreach (var page in _pages.Keys) page.Writer.TryWrite(new(chat, device, typing));
    }

    // ---- Wer schreibt ----

    /// <summary>Der Benutzer am Gerät hat keine Kennung, er ist <see cref="Guid.Empty"/>.</summary>
    /// <param name="name">Wie ihn die andere Seite sieht.</param>
    public Task TypesAsync(Room room, Guid who, string name)
    {
        bool fresh;
        lock (_gate)
        {
            if (!_typing.TryGetValue(room.Chat, out var list)) list = _typing[room.Chat] = [];
            fresh = !list.ContainsKey(who);
            list[who] = new(name, time.GetUtcNow() + TypingFor);
        }
        if (!fresh) return Task.CompletedTask;
        _ = ExpireAsync(room, who);
        return TellAsync(room, who);
    }

    private async Task ExpireAsync(Room room, Guid who)
    {
        while (true)
        {
            TimeSpan left;
            lock (_gate)
            {
                if (_typing.GetValueOrDefault(room.Chat)?.GetValueOrDefault(who) is not { } typist) return;
                left = typist.Until - time.GetUtcNow();
            }
            if (left <= TimeSpan.Zero) break;
            await Task.Delay(left + TimeSpan.FromMilliseconds(50), time);
        }
        await StopsAsync(room, who);
    }

    /// <summary>Hat abgeschickt oder tippt nicht mehr.</summary>
    public Task StopsAsync(Room room, Guid who)
    {
        lock (_gate)
        {
            if (!_typing.TryGetValue(room.Chat, out var list) || !list.Remove(who)) return Task.CompletedTask;
            if (list.Count == 0) _typing.Remove(room.Chat);
        }
        return TellAsync(room, who);
    }

    private async Task TellAsync(Room room, Guid who)
    {
        Changed(room.Chat, room.Device, typing: true);
        if (who == Guid.Empty || !room.NewAgent || !tracker.IsConnected(room.Device)) return;
        try { await hub.Clients.Group(AgentHub.GroupFor(room.Device)).ChatTyping(new(room.Account, Names(room.Chat, staff: true, null))); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException) { /* nur eine Anzeige, sie läuft am Gerät von selbst ab */ }
    }

    /// <param name="staff">Techniker, sonst der Benutzer.</param>
    /// <param name="except">Wer fragt, sieht sich nicht selbst.</param>
    public IReadOnlyList<string> Names(Guid chat, bool staff, Guid? except)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            return _typing.GetValueOrDefault(chat)?.Where(t => (t.Key != Guid.Empty) == staff && t.Key != except && t.Value.Until > now).Select(t => t.Value.Name).Distinct().ToList() ?? [];
        }
    }

    // ---- Wer hinsieht ----

    /// <summary>Ein Techniker hat die Unterhaltung sichtbar offen und fragt dabei regelmäßig nach.</summary>
    public void Views(Guid chat, Guid user)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            foreach (var old in _viewing.Where(v => v.Value.Values.All(at => now - at > ViewingFor)).Select(v => v.Key).ToList()) _viewing.Remove(old);
            if (!_viewing.TryGetValue(chat, out var list)) list = _viewing[chat] = [];
            list[user] = now;
        }
    }

    public bool Watched(Guid chat) { lock (_gate) return _viewing.GetValueOrDefault(chat)?.Values.Any(at => time.GetUtcNow() - at <= ViewingFor) == true; }
}
