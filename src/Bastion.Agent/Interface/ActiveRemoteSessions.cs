using System.Collections.Concurrent;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Interface;

/// <summary>Laufende Fernwartungen, damit der Benutzer am Gerät sie sehen und beenden kann (ab 0.53.0).</summary>
public sealed class ActiveRemoteSessions
{
    /// <param name="Screen">Sitzung (Windows) oder Benutzer (Mac, Linux), dessen Bildschirm übertragen wird; null = der am Gerät.</param>
    /// <param name="Rules">Vorgaben des Servers für Frage und Meldung, null bei älteren Servern.</param>
    public sealed record Entry(Guid Id, string User, DateTimeOffset Since, Func<uint?> Screen, Action End, bool ViewOnly = false, RemoteUserDto? Rules = null)
    {
        /// <summary>Erst wenn die Verbindung erlaubt ist, steht sie in der Liste.</summary>
        public volatile bool Shown = true;
        public volatile bool EndedByUser;
        /// <summary>Der Techniker nimmt auf oder hat Maus und Tastatur gesperrt. Das steht immer in der Meldung, auch wenn sie sonst aus ist.</summary>
        public volatile bool Recording, InputLocked;
        /// <summary>Sicherheitscode der Verschlüsselung, leer = unverschlüsselt.</summary>
        public volatile string Code = "";
        public bool Noticed => Rules?.Notice == true || Recording || InputLocked;
    }

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    public Entry Add(Entry entry) => _entries[entry.Id] = entry;
    public void Remove(Entry entry) => _entries.TryRemove(entry.Id, out _);

    public IReadOnlyList<Entry> All => _entries.Values.Where(e => e.Shown).OrderBy(e => e.Since).ToList();

    /// <summary>Auch solche, die noch auf die Erlaubnis warten.</summary>
    public bool Any => !_entries.IsEmpty;

    /// <summary>Auf Terminalservern sieht jeder nur, wer den eigenen Bildschirm betrachtet.</summary>
    /// <param name="session">Sitzung des Benutzers, null = keine Unterscheidung.</param>
    /// <param name="console">Sitzung am Bildschirm des Geräts.</param>
    public IReadOnlyList<Entry> For(uint? session, uint? console)
        => All.Where(e => session is null || (e.Screen() ?? console) == session).ToList();
}
