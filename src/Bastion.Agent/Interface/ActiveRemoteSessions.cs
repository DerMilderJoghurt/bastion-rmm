using System.Collections.Concurrent;

namespace Bastion.Agent.Interface;

/// <summary>Laufende Fernwartungen, damit der Benutzer am Gerät sie sehen und beenden kann (ab 0.53.0).</summary>
public sealed class ActiveRemoteSessions
{
    /// <param name="Screen">Windows-Sitzung, die gerade übertragen wird; null = Bildschirm am Gerät.</param>
    public sealed record Entry(Guid Id, string User, DateTimeOffset Since, Func<uint?> Screen, Action End);

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    public IDisposable Add(Guid id, string user, Func<uint?> screen, Action end)
    {
        _entries[id] = new Entry(id, user, DateTimeOffset.UtcNow, screen, end);
        return new Registration(() => _entries.TryRemove(id, out _));
    }

    /// <summary>Auf Terminalservern sieht jeder nur, wer den eigenen Bildschirm betrachtet.</summary>
    /// <param name="session">Sitzung des Benutzers, null = keine Unterscheidung.</param>
    /// <param name="console">Sitzung am Bildschirm des Geräts.</param>
    public IReadOnlyList<Entry> For(uint? session, uint? console)
        => _entries.Values.Where(e => session is null || (e.Screen() ?? console) == session).OrderBy(e => e.Since).ToList();

    private sealed class Registration(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }
}
