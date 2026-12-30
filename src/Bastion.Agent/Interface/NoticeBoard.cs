using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Agent.Channels;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Interface;

/// <summary>Antwort an das Fenster für Nachrichten (<c>bastion-connect message</c>), siehe src/Bastion.Connect/message.go.</summary>
/// <param name="Left">Restzeit in Millisekunden, wenn <paramref name="Total"/> größer als 0 ist.</param>
public sealed record NoticeView(bool Quit, string Id = "", string Title = "", string Text = "", string Author = "", bool Reply = false, DateTimeOffset At = default, int Left = 0, int Total = 0,
    string Company = "", string Color = "", string LogoId = "");

/// <summary>Eine Sitzung, in der jemand angemeldet ist.</summary>
/// <param name="State">active, locked oder disconnected.</param>
public sealed record NoticeScreen(uint Key, string Account, string State);

/// <summary>
/// Nachrichten an die Benutzer dieses Geräts (ab 0.75.0) und was aus ihnen wird. Sie liegen auf der Festplatte, bis jeder Empfänger fertig ist und der
/// Server es weiß: So überstehen sie einen Neustart des Agents und eine Unterbrechung.
/// </summary>
public sealed class NoticeBoard(IOptions<AgentOptions> options, OwnComputer ownComputer, ChatRooms chat, ILogger<NoticeBoard> logger, TimeProvider? clock = null)
{
    private const int Keep = 50;
    /// <summary>So lange wartet eine Nachricht auf jemanden, der gesperrt hat oder getrennt ist.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromDays(7);
    /// <summary>Beim Wechsel des Benutzers ist kurz niemand angemeldet.</summary>
    private static readonly TimeSpan Absent = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Alive = TimeSpan.FromSeconds(4);

    internal sealed class Person
    {
        public string Account { get; set; } = "";
        public string Name { get; set; } = "";
        public string State { get; set; } = NoticeStates.Waiting;
        public DateTimeOffset At { get; set; }
        public DateTimeOffset? Shown { get; set; }
        /// <summary>Der Server kennt diesen Stand.</summary>
        public bool Told { get; set; }
        internal DateTimeOffset? Gone;
        internal bool Plain;
        internal bool Open => NoticeStates.Rank(State) < 2;
    }

    internal sealed class Entry
    {
        public required NoticeDto Notice { get; set; }
        public List<Person> People { get; set; } = [];
    }

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<uint, DateTimeOffset> _windows = [];
    private List<Entry>? _entries;
    private int _telling;
    private DateTimeOffset _nextTell;
    private TaskCompletionSource _pulse = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private string File => Path.Combine(options.Value.DataDirectory, "notices.json");

    /// <summary>Für Tests austauschbar.</summary>
    internal Func<IReadOnlyList<NoticeScreen>> Screens { get; init; } = SessionPeople.Screens;
    internal Func<string, string, Task>? Wall { get; init; }
    internal Func<IReadOnlyList<NoticeStateDto>, Task>? Report { get; init; }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private List<Entry> Entries
    {
        get
        {
            if (_entries is not null) return _entries;
            try { if (System.IO.File.Exists(File)) _entries = JsonSerializer.Deserialize<List<Entry>>(System.IO.File.ReadAllText(File), JsonSerializerOptions.Web); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { logger.LogWarning("Nachrichten an Benutzer nicht lesbar: {Message}", ex.Message); }
            return _entries ??= [];
        }
    }

    private void Save()
    {
        Entries.RemoveAll(e => e.People.All(p => p is { Open: false, Told: true }));
        if (Entries.Count > Keep) Entries.RemoveRange(0, Entries.Count - Keep);
        try
        {
            if (Entries.Count == 0) { System.IO.File.Delete(File); return; }
            System.IO.File.WriteAllText(File + ".new", JsonSerializer.Serialize(Entries, JsonSerializerOptions.Web));
            System.IO.File.Move(File + ".new", File, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Nachrichten an Benutzer nicht gespeichert: {Message}", ex.Message); }
    }

    private static string Clean(string? text, int max)
        => new string((text ?? "").Replace("\r\n", "\n").Where(c => c == '\n' || !char.IsControl(c)).Take(max).ToArray()).Trim();

    /// <summary>Nimmt eine Nachricht an. Zurück kommen die Empfänger, wie es ihnen ergeht, meldet der Agent danach von selbst.</summary>
    public async Task<AgentActionResult> AddAsync(string json)
    {
        NoticeDto? raw;
        try { raw = JsonSerializer.Deserialize<NoticeDto>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { raw = null; }
        if (raw is null || raw.Id == Guid.Empty || Clean(raw.Text, NoticeLimits.Text) is not { Length: > 0 } text) return new(false, "Die Nachricht ist leer.");
        var notice = raw with { Title = Clean(raw.Title, NoticeLimits.Title).Replace('\n', ' ') is { Length: > 0 } title ? title : "Nachricht vom IT-Support", Text = text, Timeout = Math.Clamp(raw.Timeout, 0, NoticeLimits.Timeout) };
        var now = _clock.GetUtcNow();
        var wanted = notice.Accounts ?? [];
        var present = Screens().GroupBy(s => s.Account.Trim().ToLowerInvariant()).Select(g => g.First()).ToList();
        var people = present.Where(s => wanted.Count == 0 || wanted.Any(a => Same(a, s.Account)))
            .Select(s => new Person { Account = s.Account, Name = Names(s.Key, s.Account), At = now }).ToList();
        people.AddRange(wanted.Where(a => !present.Any(s => Same(a, s.Account))).Select(a => new Person { Account = a, State = NoticeStates.Missed, At = now }));
        if (people.Count == 0)
        {
            if (!OperatingSystem.IsLinux() && Wall is null) return new(false, "Niemand angemeldet, die Nachricht wurde nicht angezeigt.");
            await (Wall ?? AgentActionRunner.WallAsync)(notice.Title, notice.Text);
            people.Add(new() { State = NoticeStates.Sent, At = now });
        }
        List<NoticeStateDto> states;
        lock (_gate)
        {
            if (Entries.Any(e => e.Notice.Id == notice.Id)) return new(false, "Diese Nachricht ist schon da.");
            states = people.Select(p => State(notice.Id, p)).ToList();
            foreach (var p in people) p.Told = true; // mit dieser Antwort
            Entries.Add(new() { Notice = notice, People = people });
            Save();
            Pulse();
        }
        logger.LogInformation("Nachricht an Benutzer: {Count} Empfänger", people.Count);
        return new(true, "", JsonSerializer.Serialize(states, JsonSerializerOptions.Web));
    }

    internal Func<uint, string, string> Names { get; init; } = SessionPeople.NameOf;

    private static NoticeStateDto State(Guid id, Person p) => new(id, p.Account, p.Name, p.State, p.At, p.Shown);

    private void Pulse()
    {
        _pulse.TrySetResult();
        _pulse = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public Task Next { get { lock (_gate) return _pulse.Task; } }

    private void Set(Person p, string state)
    {
        if (NoticeStates.Rank(state) <= NoticeStates.Rank(p.State)) return;
        var now = _clock.GetUtcNow();
        (p.State, p.At, p.Told, _nextTell) = (state, now, false, default);
        if (state is NoticeStates.Shown) p.Shown = now;
        Save();
        Pulse();
    }

    // ---- Für das Fenster ----

    private (Entry Entry, Person Person)? For(string account)
    {
        var quiet = QuietTimes.Until(account) is not null;
        foreach (var entry in Entries.Where(e => !quiet || e.Notice.Urgent))
            if (entry.People.FirstOrDefault(p => p is { Open: true, Plain: false } && Same(p.Account, account)) is { } person) return (entry, person);
        return null;
    }

    public NoticeView Current(InterfaceCaller caller)
    {
        var session = caller.Session ?? 0;
        lock (_gate)
        {
            _windows[session] = _clock.GetUtcNow();
            if (Expire()) Save();
            if (For(caller.Account) is not var (entry, person)) { _windows.Remove(session); return new(true); }
            // Ab jetzt ist sie zu sehen, und erst ab jetzt läuft die Zeit.
            Set(person, NoticeStates.Shown);
            var (notice, now) = (entry.Notice, _clock.GetUtcNow());
            return new(false, notice.Id.ToString(), notice.Title, notice.Text, notice.Author, notice.Reply && chat.Enabled, notice.AtUtc,
                notice.Timeout == 0 ? 0 : Math.Max(0, (int)(person.Shown!.Value.AddSeconds(notice.Timeout) - now).TotalMilliseconds), notice.Timeout * 1000, notice.Company, notice.Color,
                notice.Logo is { Length: > 0 } logo ? Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(logo)))[..16] : "");
        }
    }

    private (Entry Entry, Person Person)? Find(InterfaceCaller caller, string? id)
        => For(caller.Account) is var (entry, person) && entry.Notice.Id.ToString() == id ? (entry, person) : null;

    public string? Logo(InterfaceCaller caller, string? id) { lock (_gate) return Find(caller, id)?.Entry.Notice.Logo; }

    public InterfaceResult Confirm(InterfaceCaller caller, string? id)
    {
        lock (_gate)
        {
            if (Find(caller, id) is not var (_, person)) return new(true); // schon erledigt, etwa in einer zweiten Sitzung
            Set(person, NoticeStates.Confirmed);
            return new(true);
        }
    }

    /// <summary>Wer antworten will, hat sie gelesen.</summary>
    public InterfaceResult Reply(InterfaceCaller caller, string? id, bool window)
    {
        NoticeDto notice;
        lock (_gate)
        {
            if (Find(caller, id) is not var (entry, person)) return new(false, "none");
            notice = entry.Notice;
            Set(person, NoticeStates.Confirmed);
        }
        return notice.Reply ? chat.Reply(caller, notice, window) : new(false, "denied");
    }

    // ---- Für den Dienst ----

    public bool Any { get { lock (_gate) return Entries.Count > 0; } }

    private bool Expire()
    {
        var now = _clock.GetUtcNow();
        var changed = false;
        foreach (var entry in Entries)
            foreach (var p in entry.People.Where(p => p is { Open: true, Plain: false }))
            {
                var state = p.Shown is { } shown ? entry.Notice.Timeout > 0 && now >= shown.AddSeconds(entry.Notice.Timeout) ? NoticeStates.Closed : null
                    // Eine Nachricht für ein paar Minuten soll nicht Tage später erscheinen.
                    : now - entry.Notice.AtUtc > (entry.Notice.Timeout == 0 ? Longest : TimeSpan.FromSeconds(Math.Max(3600, entry.Notice.Timeout))) ? NoticeStates.Missed : null;
                if (state is null) continue;
                (p.State, p.At, p.Told, changed) = (state, now, false, true);
            }
        return changed;
    }

    /// <summary>Abgelaufene und verpasste Nachrichten abschließen.</summary>
    /// <returns>Sitzungen, in denen jetzt ein Fenster aufgehen soll.</returns>
    internal List<NoticeScreen> Check()
    {
        var screens = Screens();
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var changed = Expire();
            foreach (var p in Entries.SelectMany(e => e.People).Where(p => p.Open))
            {
                if (screens.Any(s => Same(s.Account, p.Account))) { p.Gone = null; continue; }
                p.Gone ??= now;
                if (now - p.Gone < Absent) continue;
                (p.State, p.At, p.Told, changed) = (NoticeStates.Missed, now, false, true);
            }
            if (changed) { Save(); Pulse(); }
            return screens.Where(s => s.State == "active" && For(s.Account) is not null && !(_windows.TryGetValue(s.Key, out var seen) && now - seen < Alive)).DistinctBy(s => s.Account.ToLowerInvariant()).ToList();
        }
    }

    /// <summary>Das eigene Fenster geht hier nicht auf: Das Betriebssystem zeigt sie. Jede Nachricht nur einmal.</summary>
    internal List<(NoticeDto Notice, Action<string> Set)> TakePlain(string account)
    {
        lock (_gate)
        {
            var list = new List<(NoticeDto, Action<string>)>();
            var quiet = QuietTimes.Until(account) is not null;
            foreach (var entry in Entries.Where(e => !quiet || e.Notice.Urgent))
                foreach (var p in entry.People.Where(p => p is { Open: true, Plain: false } && Same(p.Account, account)))
                {
                    p.Plain = true;
                    list.Add((entry.Notice, state => { lock (_gate) Set(p, state); }));
                }
            return list;
        }
    }

    /// <summary>Meldet dem Server alles, was er noch nicht weiß.</summary>
    public async Task TellAsync()
    {
        var server = ownComputer?.Server is { State: HubConnectionState.Connected } connected ? connected : null;
        if (server is null && Report is null || Interlocked.Exchange(ref _telling, 1) == 1) return;
        try
        {
            List<(Person Person, NoticeStateDto State)> open;
            lock (_gate)
            {
                if (_clock.GetUtcNow() < _nextTell) return;
                open = Entries.SelectMany(e => e.People.Where(p => !p.Told).Select(p => (p, State(e.Notice.Id, p)))).ToList();
                if (open.Count == 0) return;
                _nextTell = _clock.GetUtcNow() + TimeSpan.FromSeconds(30); // nach einem Fehler nicht gleich wieder
            }
            var states = open.Select(o => o.State).ToList();
            if (Report is not null) await Report(states); else await server!.InvokeAsync(nameof(IAgentHubServer.ReportNotices), states);
            lock (_gate)
            {
                foreach (var (person, state) in open) if (person.State == state.State) person.Told = true;
                _nextTell = default;
                Save();
            }
        }
        catch (Exception ex) { logger.LogDebug("Rückmeldung zu Nachrichten nicht gesendet: {Message}", ex.Message); }
        finally { Volatile.Write(ref _telling, 0); }
    }
}
