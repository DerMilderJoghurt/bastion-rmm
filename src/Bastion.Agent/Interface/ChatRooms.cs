using System.Net.Http.Json;
using System.Security.Cryptography;
using Bastion.Agent.Channels;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace Bastion.Agent.Interface;

/// <param name="Mine">Vom Benutzer selbst geschrieben.</param>
/// <param name="Auto">Automatische Antwort, Author ist dann leer.</param>
public sealed record ChatBubble(long Id, bool Mine, bool Auto, string Author, string Text, DateTimeOffset At, ChatFileDto? File = null);

/// <summary>Antwort auf „chat“: nur Nachrichten nach der, die das Fenster schon hat.</summary>
/// <param name="Read">Bis hier hat ein Techniker gelesen.</param>
/// <param name="Loading">Es kommt gleich noch etwas.</param>
/// <param name="Front">Der Benutzer hat in der Meldung „Antworten“ geklickt, das offene Fenster soll nach vorn.</param>
/// <param name="Typing">Wer von der Gegenseite gerade schreibt.</param>
/// <param name="Draft">Nachricht, auf die der Benutzer antworten will. In der Unterhaltung steht sie erst mit seiner Antwort.</param>
/// <param name="FileMb">So groß darf eine Datei sein, 0 = keine erlaubt.</param>
/// <param name="Start">Mit dieser Nachricht beginnt die Unterhaltung, Früheres ist gelöscht (ab 0.106.0). 0 = noch nicht bekannt.</param>
public sealed record ChatView(string Provider, bool CanWrite, bool Online, bool Loading, long Read, IReadOnlyList<ChatBubble> Messages, bool Front = false, IReadOnlyList<string>? Typing = null, int FileMb = 0, ChatBubble? Draft = null, long Start = 0);

/// <summary>Antwort auf „chatwait“: Sie kommt erst, wenn sich etwas getan hat, spätestens nach einer halben Minute.</summary>
/// <param name="Open">Der Benutzer hat auf die Meldung geklickt: Fenster zeigen, Bereich „Chat“.</param>
public sealed record ChatWake(string Stamp, bool Open);

/// <summary>Antwort an die Meldung neben der Uhr (<c>bastion-connect chat</c>). Quit: Es gibt nichts mehr zu melden.</summary>
public sealed record ChatNotice(bool Quit, long Id = 0, string Author = "", string Provider = "", string Text = "", int Count = 0, string Company = "", string Color = "", string LogoId = "");

/// <summary>
/// Chat mit dem Benutzer am Gerät (ab 0.70.0). Die Nachrichten liegen auf dem Server. Hier stehen sie nur im Arbeitsspeicher, solange sie jemand
/// ansehen kann, nie auf der Festplatte und nie im Log. Jeder Benutzer bekommt nur seine eigene Unterhaltung, wer fragt, sagt das Betriebssystem.
/// </summary>
public sealed class ChatRooms(OwnComputer ownComputer, ILogger<ChatRooms> logger, TimeProvider? clock = null, AgentStateStore? states = null, ServerCertificateValidator? certificates = null)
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
        /// <summary>Erste Nachricht seit dem ersten Laden, 0 = noch keine da.</summary>
        public long First;
        public bool Loading;
        /// <summary>So lange sieht vermutlich noch ein Fenster zu. Neues wird dann sofort geladen.</summary>
        public DateTimeOffset Watched;
        public IReadOnlyList<string> Typing = [];
        public DateTimeOffset TypingUntil;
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
    private readonly Dictionary<uint, DateTimeOffset> _panels = [], _typed = [], _front = [];
    /// <summary>Nachrichten, auf die jemand gerade antworten will, je Konto.</summary>
    private readonly Dictionary<string, (NoticeDto Notice, DateTimeOffset Until)> _drafts = [];
    private TaskCompletionSource _pulse = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
            foreach (var room in _rooms.Values) room.Typing = [];
            Pulse();
        }
    }

    public void Changed(ChatRoomDto state)
    {
        lock (_gate)
        {
            if (_config is not { Enabled: true }) return;
            Update(state);
            var room = _rooms[Key(state.Account)];
            // Auch die Meldung neben der Uhr braucht gleich den Text.
            if (_clock.GetUtcNow() < room.Watched || Wanted(room)) Fetch(state.Account, room);
            Pulse();
        }
    }

    /// <summary>Die Techniker, die gerade schreiben. Der Server meldet auch das Ende; geht das verloren, endet die Anzeige von selbst.</summary>
    public void Typing(ChatTypingDto typing)
    {
        lock (_gate)
        {
            if (_config is not { Enabled: true } || !_rooms.TryGetValue(Key(typing.Account), out var room)) return;
            (room.Typing, room.TypingUntil) = (typing.Names.Take(5).ToList(), _clock.GetUtcNow().AddMinutes(1));
            Pulse();
        }
    }

    // ---- Bescheid geben, sobald sich etwas tut ----

    private void Pulse()
    {
        _pulse.TrySetResult();
        _pulse = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Endet beim nächsten Ereignis.</summary>
    public Task Next { get { lock (_gate) return _pulse.Task; } }

    /// <param name="stamp">Stand, den das Fenster schon kennt.</param>
    /// <param name="panel">Das Fenster aus dem Tray. Es kann sich auf Wunsch der Meldung zeigen.</param>
    public async Task<ChatWake> WaitAsync(InterfaceCaller caller, string? stamp, bool panel, CancellationToken ct, TimeSpan? longest = null)
    {
        var session = caller.Session ?? 0;
        var until = _clock.GetUtcNow() + (longest ?? TimeSpan.FromSeconds(25));
        while (true)
        {
            Task pulse;
            TimeSpan left;
            lock (_gate)
            {
                var now = _clock.GetUtcNow();
                if (panel) _panels[session] = until;
                var room = _rooms.GetValueOrDefault(Key(caller.Account));
                if (room is not null) room.Watched = now.AddSeconds(30);
                var at = Stamp(room, caller.Account);
                var open = panel && Wished(session);
                left = until - now;
                if (open || at != stamp || left <= TimeSpan.Zero) { if (panel) _panels[session] = now; return new(at, open); }
                pulse = _pulse.Task;
            }
            await Task.WhenAny(pulse, Task.Delay(left, _clock, ct));
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Will der Benutzer das Fenster sehen? Gilt einmal und nicht ewig, falls es sich nie gemeldet hat.</summary>
    private bool Wished(uint session) => _front.Remove(session, out var at) && _clock.GetUtcNow() - at < TimeSpan.FromMinutes(2);

    private string Stamp(Room? room, string account) => $"{DraftOf(account)?.Id:N}{Stamp(room)}";
    private string Stamp(Room? room) => room is null ? $"{_config?.Enabled}-{_config?.SelfWrite}"
        : string.Join('-', room.Messages.Count > 0 ? room.Messages[^1].Id : 0, room.State.StaffReadId, room.State.ReadId, room.State.LastId, room.State.CanAnswer, room.Loading, Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', TypingIn(room)))).AsSpan(0, 6)));

    private IReadOnlyList<string> TypingIn(Room? room) => room is null || _clock.GetUtcNow() > room.TypingUntil ? [] : room.Typing;

    private void Update(ChatRoomDto state)
    {
        if (!_rooms.TryGetValue(Key(state.Account), out var room)) room = _rooms[Key(state.Account)] = new();
        // Was hier schon gelesen ist, weiß der Server vielleicht noch nicht.
        room.State = state with { ReadId = Math.Max(state.ReadId, room.State.ReadId), LastId = Math.Max(state.LastId, room.State.LastId), LastStaffId = Math.Max(state.LastStaffId, room.State.LastStaffId) };
        room.Next = default;
    }

    /// <summary>Gehört „Chat“ in das Agent-Fenster dieses Benutzers?</summary>
    public bool Shows(string account, bool window) { lock (_gate) return _config is { Enabled: true } c && (c.SelfWrite && window || _rooms.ContainsKey(Key(account)) || DraftOf(account) is not null); }

    private NoticeDto? DraftOf(string account) => _drafts.TryGetValue(Key(account), out var draft) && _clock.GetUtcNow() < draft.Until ? draft.Notice : null;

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

    private bool CanWrite(string account, bool window) => _config is { Enabled: true } c && (c.SelfWrite && window || _rooms.GetValueOrDefault(Key(account))?.State.CanAnswer == true || DraftOf(account) is not null);

    /// <summary>„Antworten“ auf eine Nachricht: Der Chat zeigt sie und wartet auf den Text. Schreibt der Benutzer nichts, entsteht auch keine Unterhaltung.</summary>
    public InterfaceResult Reply(InterfaceCaller caller, NoticeDto notice, bool window)
    {
        lock (_gate)
        {
            if (_config is not { Enabled: true }) return new(false, "denied");
            _drafts[Key(caller.Account)] = (notice, _clock.GetUtcNow() + TimeSpan.FromHours(1));
            Pulse();
        }
        return Open(caller, window);
    }

    /// <summary>Gehört zur nächsten Nachricht eine, auf die sie antwortet, legt der Server sie vorher in die Unterhaltung.</summary>
    private async Task<string?> StartReplyAsync(HubConnection server, InterfaceCaller caller, string name, CancellationToken ct)
    {
        NoticeDto? notice;
        lock (_gate) notice = DraftOf(caller.Account);
        if (notice is null) return null;
        var ok = await server.InvokeAsync<bool>(nameof(IAgentHubServer.NoticeReply), notice.Id, caller.Account, name, ct);
        lock (_gate) if (_drafts.TryGetValue(Key(caller.Account), out var draft) && draft.Notice.Id == notice.Id) _drafts.Remove(Key(caller.Account));
        return ok ? null : "denied";
    }

    /// <summary>Ein offenes Fenster fragt nach Neuem. Solange es dabei im Vordergrund ist, kommt keine Meldung.</summary>
    public ChatView? View(InterfaceCaller caller, long after, bool window, bool active)
    {
        lock (_gate)
        {
            if (_config is not { Enabled: true } config) return null;
            _views[caller.Session ?? 0] = _clock.GetUtcNow();
            if (active) _active[caller.Session ?? 0] = _clock.GetUtcNow();
            var room = _rooms.GetValueOrDefault(Key(caller.Account));
            if (room is not null) { room.Watched = _clock.GetUtcNow().AddSeconds(5); Fetch(caller.Account, room); }
            var draft = DraftOf(caller.Account);
            return new(config.Provider, CanWrite(caller.Account, window), Online, room is { Loading: true }, room?.State.StaffReadId ?? 0,
                (room?.Messages ?? []).Where(m => m.Id > after).Select(m => new ChatBubble(m.Id, m.Kind == ChatKinds.User, m.Kind == ChatKinds.Auto, m.Author, m.Text, m.AtUtc, m.File)).ToList(), !window && Wished(caller.Session ?? 0), TypingIn(room), CanWrite(caller.Account, window) ? config.FileMb : 0,
                draft is null ? null : new(0, false, false, draft.Author, $"{draft.Title}\n{draft.Text}", draft.AtUtc), room?.First ?? long.MaxValue);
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
                Pulse();
            }
        });
    }

    private void Add(Room room, ChatPageDto page)
    {
        var last = room.Messages.Count > 0 ? room.Messages[^1].Id : 0;
        room.Messages.AddRange(page.Messages.Where(m => m.Id > last));
        if (room.First == 0 && room.Messages.Count > 0) room.First = room.Messages[0].Id;
        if (room.Messages.Count > Keep) room.Messages.RemoveRange(0, room.Messages.Count - Keep);
        // Inzwischen gelöscht: Eine späte Antwort bringt die Unterhaltung nicht zurück.
        if (_rooms.GetValueOrDefault(Key(page.Room.Account)) == room) Update(page.Room);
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
        lock (_gate) if (!CanWrite(caller.Account, window)) return new(false, "denied");
        if (Server is not { } server) return new(false, "offline");
        ChatWriteResult result;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            var name = SessionPeople.NameOf(caller.Session ?? 0, caller.Account);
            if (await StartReplyAsync(server, caller, name, limit.Token) is { } problem) return new(false, problem);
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
                Pulse();
            }
        logger.LogDebug("Chat: Nachricht von {Account} {Result}", caller.Account, result.Ok ? "gesendet" : "abgelehnt");
        return new(result.Ok, result.Error);
    }

    /// <summary>Der Benutzer schreibt gerade. Mehr als alle zwei Sekunden braucht das niemand zu wissen.</summary>
    public InterfaceResult UserTypes(InterfaceCaller caller, bool window)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (!CanWrite(caller.Account, window) || _typed.TryGetValue(caller.Session ?? 0, out var last) && now - last < TimeSpan.FromSeconds(2)) return new(true);
            _typed[caller.Session ?? 0] = now;
        }
        if (Server is { } server)
            _ = Task.Run(async () =>
            {
                try { await server.InvokeAsync(nameof(IAgentHubServer.ChatTyping), caller.Account); }
                catch (Exception ex) { logger.LogDebug("Tippen nicht gemeldet: {Message}", ex.GetType().Name); } // ein älterer Server kennt das nicht
            });
        return new(true);
    }

    // ---- Dateien ----

    /// <summary>Darf dieser Benutzer eine Datei dieser Größe schicken? null = ja.</summary>
    public string? FileProblem(InterfaceCaller caller, string? id, long size, bool window)
    {
        lock (_gate)
        {
            if (!Guid.TryParse(id, out _) || !CanWrite(caller.Account, window) || _config is not { FileMb: > 0 } config) return "denied";
            if (size <= 0 || size > config.FileMb * 1024L * 1024) return "size";
        }
        return Server is null ? "offline" : null;
    }

    /// <summary>Reicht die Datei des Benutzers an den Server weiter. Auf der Festplatte landet sie dabei nicht.</summary>
    public async Task<InterfaceResult> UploadAsync(InterfaceCaller caller, string id, string? file, Stream content, long size, CancellationToken ct)
    {
        try
        {
            using var http = Http();
            if (http is null) return new(false, "offline");
            var name = SessionPeople.NameOf(caller.Session ?? 0, caller.Account);
            if (Server is { } server && await StartReplyAsync(server, caller, name, ct) is { } problem) return new(false, problem);
            using var body = new StreamContent(content);
            body.Headers.ContentLength = size;
            body.Headers.ContentType = new("application/octet-stream");
            using var answer = await http.PostAsync($"{ChatFiles.AgentPath}?account={Uri.EscapeDataString(caller.Account)}&name={Uri.EscapeDataString(name)}&id={Guid.Parse(id)}&file={Uri.EscapeDataString(ChatFiles.CleanName(file))}", body, ct);
            if (answer.StatusCode == System.Net.HttpStatusCode.RequestEntityTooLarge) return new(false, "size");
            if (!answer.IsSuccessStatusCode || await answer.Content.ReadFromJsonAsync<ChatWriteResult>(ct) is not { } result) return new(false, "offline");
            if (result.Page is { } page)
                lock (_gate)
                {
                    if (!_rooms.TryGetValue(Key(caller.Account), out var room)) room = _rooms[Key(caller.Account)] = new();
                    Add(room, page);
                    Pulse();
                }
            return new(result.Ok, result.Error);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException or HubException or InvalidOperationException && !ct.IsCancellationRequested)
        {
            logger.LogDebug("Datei nicht gesendet: {Message}", ex.GetType().Name);
            return new(false, "offline");
        }
    }

    /// <summary>Öffnet eine Datei aus der Unterhaltung dieses Benutzers. Ob sie dazugehört, prüft der Server.</summary>
    public async Task<(HttpResponseMessage? Answer, HttpClient? Client)> DownloadAsync(InterfaceCaller caller, string? id, CancellationToken ct)
    {
        lock (_gate) if (!Guid.TryParse(id, out _) || _config is not { Enabled: true } || !_rooms.ContainsKey(Key(caller.Account))) return default;
        var http = Http();
        if (http is null) return default;
        try
        {
            var answer = await http.GetAsync($"{ChatFiles.AgentPath}/{Guid.Parse(id!)}?account={Uri.EscapeDataString(caller.Account)}", HttpCompletionOption.ResponseHeadersRead, ct);
            if (answer is { IsSuccessStatusCode: true, Content.Headers.ContentLength: not null }) return (answer, http);
            answer.Dispose();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { logger.LogDebug("Datei nicht geladen: {Message}", ex.GetType().Name); }
        http.Dispose();
        return default;
    }

    private HttpClient? Http()
    {
        if (states?.Load() is not { } state || certificates is null) return null;
        var http = new HttpClient(certificates.CreateHandler()) { BaseAddress = new Uri(state.ServerUrl), Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.Add(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        http.DefaultRequestHeaders.Add(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        return http;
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

    /// <summary>
    /// „Antworten“ in der Meldung: Das Agent-Fenster aus dem Tray zeigt sich mit dem Bereich „Chat“. Läuft es gerade nicht, startet die Meldung es („panel“),
    /// der Wunsch bleibt so lange stehen. Ist das Agent-Fenster ausgeschaltet, gibt es dafür ein eigenes („closed“).
    /// </summary>
    public InterfaceResult Open(InterfaceCaller caller, bool window)
    {
        lock (_gate)
        {
            if (window)
            {
                _front[caller.Session ?? 0] = _clock.GetUtcNow();
                Pulse();
                return _panels.TryGetValue(caller.Session ?? 0, out var at) && _clock.GetUtcNow() - at < Alive ? new(true) : new(false, "panel");
            }
            if (!Recent(_views, caller.Session ?? 0)) return new(false, "closed");
            _front[caller.Session ?? 0] = _clock.GetUtcNow();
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

    public bool NeedsNotice(uint session, string account) { lock (_gate) return QuietTimes.Until(account) is null && Waiting(account) && !Recent(_active, session) && !Recent(_notices, session); }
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
