using System.Security.Cryptography;
using Bastion.Agent.Channels;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR.Client;

namespace Bastion.Agent.Interface;

/// <param name="Mine">Vom Benutzer selbst geschrieben.</param>
/// <param name="Auto">Automatische Antwort, Author ist dann leer.</param>
public sealed record ChatBubble(long Id, bool Mine, bool Auto, string Author, string Text, DateTimeOffset At);

/// <summary>Antwort auf „chat“: nur Nachrichten nach der, die das Fenster schon hat.</summary>
/// <param name="Read">Bis hier hat ein Techniker gelesen.</param>
/// <param name="Loading">Es kommt gleich noch etwas.</param>
/// <param name="Front">Der Benutzer hat in der Meldung „Antworten“ geklickt, das offene Fenster soll nach vorn.</param>
public sealed record ChatView(string Provider, bool CanWrite, bool Online, bool Loading, long Read, IReadOnlyList<ChatBubble> Messages, bool Front = false);

/// <summary>Antwort an die Meldung neben der Uhr (<c>bastion-connect chat</c>). Quit: Es gibt nichts mehr zu melden.</summary>
public sealed record ChatNotice(bool Quit, long Id = 0, string Author = "", string Provider = "", string Text = "", int Count = 0, string Company = "", string Color = "", string LogoId = "");

/// <summary>
/// Chat mit dem Benutzer am Gerät (ab 0.70.0). Die Nachrichten liegen auf dem Server. Hier stehen sie nur im Arbeitsspeicher, solange sie jemand
/// ansehen kann, nie auf der Festplatte und nie im Log. Jeder Benutzer bekommt nur seine eigene Unterhaltung, wer fragt, sagt das Betriebssystem.
/// </summary>
public sealed class ChatRooms(OwnComputer ownComputer, ILogger<ChatRooms> logger, TimeProvider? clock = null)
{
    private const int Keep = 200;
    /// <summary>So lange gilt ein Fenster als offen, das sich nicht mehr meldet.</summary>
    private static readonly TimeSpan Alive = TimeSpan.FromSeconds(4);

    /// <summary>„Später“ heißt nicht nie: Danach meldet sich dieselbe Nachricht noch einmal. Ohne Agent-Fenster käme der Benutzer sonst nicht mehr an sie heran.</summary>
    private static readonly TimeSpan Again = TimeSpan.FromMinutes(30);

    private sealed class Room
    {
        public ChatRoomDto State = new("", 0, 0, 0, 0, false);
        public List<ChatMessageDto> Messages = [];
        public bool Loading;
        /// <summary>Bis hier hat der Benutzer „Später“ gesagt.</summary>
        public long Later;
        public DateTimeOffset LaterUntil;
        public long Delivered;
        /// <summary>Nach einem Fehler nicht gleich wieder fragen.</summary>
        public DateTimeOffset Next;
        public bool Stale => State.LastId > (Messages.Count > 0 ? Messages[^1].Id : 0);
        public bool Unseen => State.LastStaffId > State.ReadId;
    }

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<string, Room> _rooms = [];
    private readonly Dictionary<uint, DateTimeOffset> _views = [], _active = [], _notices = [], _locks = [];
    private readonly HashSet<uint> _front = [];
    private ChatConfigDto? _config;
    private string _logoId = "";

    /// <summary>Für Tests austauschbar.</summary>
    internal Func<uint, bool> IsLocked { get; init; } = SessionPeople.IsLocked;
    internal Func<string, long, Task<ChatPageDto?>>? Load { get; init; }

    private static string Key(string account) => account.Trim().ToLowerInvariant();
    private HubConnection? Server => ownComputer?.Server is { State: HubConnectionState.Connected } server ? server : null;
    private bool Online => Load is not null || Server is not null;

    public bool Enabled { get { lock (_gate) return _config is { Enabled: true }; } }

    public void Configure(ChatConfigDto config)
    {
        lock (_gate)
        {
            _config = config;
            _logoId = config.Logo is { Length: > 0 } logo ? Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(logo)))[..16] : "";
            var keys = config.Enabled ? config.Rooms.Select(r => Key(r.Account)).ToHashSet() : [];
            foreach (var gone in _rooms.Keys.Where(k => !keys.Contains(k)).ToList()) _rooms.Remove(gone);
            foreach (var room in config.Enabled ? config.Rooms : []) Update(room);
        }
    }

    public void Changed(ChatRoomDto room) { lock (_gate) if (_config is { Enabled: true }) Update(room); }

    private void Update(ChatRoomDto state)
    {
        if (!_rooms.TryGetValue(Key(state.Account), out var room)) room = _rooms[Key(state.Account)] = new();
        // Was hier schon gelesen ist, weiß der Server vielleicht noch nicht.
        room.State = state with { ReadId = Math.Max(state.ReadId, room.State.ReadId), LastId = Math.Max(state.LastId, room.State.LastId), LastStaffId = Math.Max(state.LastStaffId, room.State.LastStaffId) };
        room.Next = default;
    }

    /// <summary>Gehört „Chat“ in das Agent-Fenster dieses Benutzers?</summary>
    public bool Shows(string account, bool window) { lock (_gate) return _config is { Enabled: true } c && (c.SelfWrite && window || _rooms.ContainsKey(Key(account))); }

    public int Unread(string account)
    {
        lock (_gate)
        {
            if (!_rooms.TryGetValue(Key(account), out var room) || !room.Unseen) return 0;
            return Math.Max(1, room.Messages.Count(m => m.Kind == ChatKinds.Staff && m.Id > room.State.ReadId));
        }
    }

    public (string Company, string Color, string LogoId) Look { get { lock (_gate) return (_config?.Company ?? "", _config?.Color ?? "", _logoId); } }
    public string? Logo { get { lock (_gate) return _config?.Logo; } }

    private bool CanWrite(Room? room, bool window) => _config is { Enabled: true } c && (c.SelfWrite && window || room?.State.CanAnswer == true);

    /// <summary>Ein offenes Fenster fragt nach Neuem. Solange es dabei im Vordergrund ist, kommt keine Meldung.</summary>
    public ChatView? View(InterfaceCaller caller, long after, bool window, bool active)
    {
        lock (_gate)
        {
            if (_config is not { Enabled: true } config) return null;
            _views[caller.Session ?? 0] = _clock.GetUtcNow();
            if (active) _active[caller.Session ?? 0] = _clock.GetUtcNow();
            var room = _rooms.GetValueOrDefault(Key(caller.Account));
            if (room is not null) Fetch(caller.Account, room);
            return new(config.Provider, CanWrite(room, window), Online, room is { Loading: true }, room?.State.StaffReadId ?? 0,
                (room?.Messages ?? []).Where(m => m.Id > after).Select(m => new ChatBubble(m.Id, m.Kind == ChatKinds.User, m.Kind == ChatKinds.Auto, m.Author, m.Text, m.AtUtc)).ToList(), _front.Remove(caller.Session ?? 0));
        }
    }

    private void Fetch(string account, Room room)
    {
        if (room.Loading || !room.Stale || !Online || _clock.GetUtcNow() < room.Next) return;
        room.Loading = true;
        var after = room.Messages.Count > 0 ? room.Messages[^1].Id : 0;
        _ = Task.Run(async () =>
        {
            ChatPageDto? page = null;
            try { page = Load is { } load ? await load(account, after) : Server is { } server ? await server.InvokeAsync<ChatPageDto?>(nameof(IAgentHubServer.ChatMessages), account, after) : null; }
            catch (Exception ex) { logger.LogDebug("Chat nicht geladen: {Message}", ex.GetType().Name); }
            lock (_gate)
            {
                room.Loading = false;
                if (page is null || page.Messages.Count == 0) room.Next = _clock.GetUtcNow() + TimeSpan.FromSeconds(10);
                if (page is not null) Add(room, page);
            }
        });
    }

    private void Add(Room room, ChatPageDto page)
    {
        var last = room.Messages.Count > 0 ? room.Messages[^1].Id : 0;
        room.Messages.AddRange(page.Messages.Where(m => m.Id > last));
        if (room.Messages.Count > Keep) room.Messages.RemoveRange(0, room.Messages.Count - Keep);
        Update(page.Room);
    }

    /// <summary>Das Fenster zeigt alles bis zu dieser Nachricht. Hinter einem gesperrten Bildschirm hat sie niemand gesehen.</summary>
    public void Seen(InterfaceCaller caller, long id, bool read)
    {
        if (IsLocked(caller.Session ?? 0)) return;
        lock (_gate)
        {
            if (!_rooms.TryGetValue(Key(caller.Account), out var room)) return;
            id = Math.Min(id, room.State.LastId);
            if (read ? id <= room.State.ReadId : id <= Math.Max(room.Delivered, room.State.ReadId)) return;
            room.Delivered = Math.Max(room.Delivered, id);
            if (read) room.State = room.State with { ReadId = id };
        }
        if (Server is not { } server) return;
        _ = Task.Run(async () =>
        {
            try { await server.InvokeAsync(nameof(IAgentHubServer.ChatSeen), caller.Account, id, read); }
            catch (Exception ex) { logger.LogDebug("Lesestand nicht gemeldet: {Message}", ex.GetType().Name); }
        });
    }

    /// <param name="id">Kennung vom Fenster: Kommt derselbe Text noch einmal, weil die Antwort verloren ging, steht er trotzdem nur einmal da.</param>
    public async Task<InterfaceResult> SendAsync(InterfaceCaller caller, string? id, string? text, bool window, CancellationToken ct)
    {
        if (ChatLimits.Clean(text) is not { } clean || !Guid.TryParse(id, out var key)) return new(false, "denied");
        lock (_gate) if (!CanWrite(_rooms.GetValueOrDefault(Key(caller.Account)), window)) return new(false, "denied");
        if (Server is not { } server) return new(false, "offline");
        ChatWriteResult result;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            var name = SessionPeople.NameOf(caller.Session ?? 0, caller.Account);
            result = await server.InvokeAsync<ChatWriteResult>(nameof(IAgentHubServer.ChatWrite), caller.Account, name, key, clean, limit.Token);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug("Nachricht nicht gesendet: {Message}", ex.GetType().Name);
            return new(false, "offline");
        }
        if (result.Page is { } page)
            lock (_gate)
            {
                if (!_rooms.TryGetValue(Key(caller.Account), out var room)) room = _rooms[Key(caller.Account)] = new();
                Add(room, page);
            }
        logger.LogDebug("Chat: Nachricht von {Account} {Result}", caller.Account, result.Ok ? "gesendet" : "abgelehnt");
        return new(result.Ok, result.Error);
    }

    // ---- Meldung neben der Uhr ----

    public ChatNotice Notice(InterfaceCaller caller)
    {
        ChatNotice notice;
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (_config is not { Enabled: true } config || !_rooms.TryGetValue(Key(caller.Account), out var room) || !Wanted(room) || Recent(_active, caller.Session ?? 0)) { _notices.Remove(caller.Session ?? 0); return new(true); }
            _notices[caller.Session ?? 0] = now;
            Fetch(caller.Account, room);
            var fresh = room.Messages.Where(m => m.Kind == ChatKinds.Staff && m.Id > Known(room)).ToList();
            // Der Text kommt gleich, bis dahin wartet das Fenster unsichtbar.
            if (fresh.Count == 0) return new(false, Provider: config.Provider);
            var last = fresh[^1];
            notice = new(false, last.Id, last.Author, config.Provider, last.Text.Length > 300 ? last.Text[..300] + "…" : last.Text, fresh.Count, config.Company, config.Color, _logoId);
        }
        Seen(caller, notice.Id, read: false);
        return notice;
    }

    /// <summary>„Antworten“ in der Meldung: Ein Fenster, das schon offen ist, kommt nach vorn. Sonst muss die Meldung eins öffnen.</summary>
    public InterfaceResult Open(InterfaceCaller caller)
    {
        lock (_gate)
        {
            if (!Recent(_views, caller.Session ?? 0)) return new(false, "closed");
            _front.Add(caller.Session ?? 0);
            return new(true);
        }
    }

    public InterfaceResult Later(InterfaceCaller caller, long id)
    {
        lock (_gate) if (_rooms.TryGetValue(Key(caller.Account), out var room)) (room.Later, room.LaterUntil) = (Math.Max(room.Later, Math.Min(id, room.State.LastId)), _clock.GetUtcNow() + Again);
        return new(true);
    }

    /// <summary>Bis hier braucht es keine Meldung.</summary>
    private long Known(Room room) => Math.Max(room.State.ReadId, _clock.GetUtcNow() < room.LaterUntil ? room.Later : 0);
    private bool Wanted(Room room) => room.State.LastStaffId > Known(room);
    private bool Recent(Dictionary<uint, DateTimeOffset> seen, uint key) => seen.TryGetValue(key, out var at) && _clock.GetUtcNow() - at < Alive;

    /// <summary>Wartet auf diesen Benutzer eine Nachricht, von der er noch nichts weiß?</summary>
    public bool Waiting(string account) { lock (_gate) return _config is { Enabled: true } && _rooms.TryGetValue(Key(account), out var room) && Wanted(room); }
    public bool AnyWaiting { get { lock (_gate) return _config is { Enabled: true } && _rooms.Values.Any(Wanted); } }

    public bool NeedsNotice(uint session, string account) { lock (_gate) return Waiting(account) && !Recent(_active, session) && !Recent(_notices, session); }
    public bool NeedsLockNotice(uint session, string account) { lock (_gate) return Waiting(account) && !Recent(_locks, session); }

    /// <summary>Meldung auf dem Sperrbildschirm. Sie zeigt nur, dass es etwas gibt, darum bekommt sie auch nicht mehr.</summary>
    public ChatNotice LockNotice(InterfaceCaller caller)
    {
        lock (_gate)
        {
            if (!Waiting(caller.Account) || !IsLocked(caller.Session ?? 0)) { _locks.Remove(caller.Session ?? 0); return new(true); }
            _locks[caller.Session ?? 0] = _clock.GetUtcNow();
            return new(false, Company: _config!.Company, Color: _config.Color);
        }
    }
}
