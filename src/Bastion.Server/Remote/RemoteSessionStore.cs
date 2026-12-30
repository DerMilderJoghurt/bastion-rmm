using System.Collections.Concurrent;
using System.Net.WebSockets;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Remote;

/// <summary>Eine Fernwartungssitzung: ein Browser und ein Agent, die das Relay miteinander verbindet.</summary>
public sealed class RemoteSession(Guid id, Guid agentId, string requestedBy, DateTimeOffset createdUtc, Guid? userId = null, bool viewOnly = false,
    string kind = RemoteSession.DesktopKind)
{
    public const string DesktopKind = "desktop";
    /// <summary>Hintergrundmodus: gleiches Protokoll, aber eine verborgene Arbeitsfläche (ab 0.70.0).</summary>
    public const string BackgroundKind = "background";
    /// <summary>SSH im Browser mit einem gespeicherten Zugang (ab 0.113.0). SSH spricht der Server selbst, siehe <see cref="Credentials.SshTerminals"/>.</summary>
    public const string SshKind = "ssh";
    /// <summary>Option eines Dateikanals, der nur Dateien annimmt (Hintergrundmodus, „Datei ausführen“).</summary>
    public const string UploadOnly = "upload-only";

    /// <summary>"desktop", "shell" oder "files" (<see cref="Bastion.Shared.Contracts.RemoteChannelKinds"/>).</summary>
    public string Kind { get; } = kind;
    /// <summary>Gerät, für Protokolleinträge des Dateibrowsers.</summary>
    public string DeviceName { get; init; } = "";
    /// <summary>Option an den Agent (Shell, Container, VM), damit die Seite prüfen kann, wozu die Sitzung gehört.</summary>
    public string? Option { get; init; }

    /// <summary>Benutzer, der die Sitzung gestartet hat. Nur er darf sich als Betrachter verbinden.</summary>
    public Guid? UserId { get; } = userId;
    /// <summary>Nur zusehen: Eingaben des Browsers filtert das Relay heraus.</summary>
    public bool ViewOnly { get; } = viewOnly;
    /// <summary>Beim Dateibrowser: was erlaubt ist, siehe <see cref="FileRights"/> (ab 0.107.0). null = alles, was <see cref="ViewOnly"/> zulässt.</summary>
    public IReadOnlySet<string>? Files { get; init; }
    /// <summary>Entschlacken ist durch eine Regel gesperrt (ab 0.70.3). Das Relay verwirft die Nachricht.</summary>
    public bool NoDeclutter { get; init; }
    /// <summary>Darf Maus und Tastatur am Gerät sperren (ab 0.113.0).</summary>
    public bool InputLock { get; init; }
    /// <summary>Darf den Bildschirm aufnehmen (ab 0.113.0).</summary>
    public bool Record { get; init; }
    /// <summary>Darf Bildschirmfotos machen (ab 0.113.0).</summary>
    public bool Screenshot { get; init; }
    /// <summary>Ende-zu-Ende verschlüsselt (ab 0.113.0). Das Relay sieht dann nicht mehr, was der Browser schickt. Die Verbote setzt der Agent durch.</summary>
    public bool Sealed { get; init; }

    /// <summary>Nachrichten der Fernwartung, die dieser Benutzer hier nicht schicken darf.</summary>
    public IReadOnlyList<int> Deny => [
        .. NoDeclutter ? [RemoteDesktopProtocol.Declutter] : Array.Empty<int>(),
        .. InputLock ? Array.Empty<int>() : [RemoteDesktopProtocol.InputLock],
        .. Record ? Array.Empty<int>() : [RemoteDesktopProtocol.Record]];
    public Guid Id { get; } = id;
    public Guid AgentId { get; } = agentId;
    public string RequestedBy { get; } = requestedBy;
    public DateTimeOffset CreatedUtc { get; } = createdUtc;

    /// <summary>Anmeldung, aus der die Sitzung kommt (ab 0.70.3). Endet sie, endet auch die Sitzung.</summary>
    internal Guid? LoginId { get; init; }
    /// <summary>Zuletzt gingen Daten durch, wichtig nur beim Dateibrowser.</summary>
    internal long LastData;

    /// <summary>Bei SSH, RDP und VPN der Modus aus <see cref="ConnectModes"/>, für die Zeiten (ab 0.70.3).</summary>
    internal string? Mode { get; init; }
    private int _workClaimed;
    /// <summary>Beide Seiten melden den Beginn; nur die erste zählt.</summary>
    internal bool TryClaimWork() => Interlocked.Exchange(ref _workClaimed, 1) == 0;

    internal TaskCompletionSource<WebSocket> Viewer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<WebSocket> Agent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Statt eines Browsers spricht der Server selbst mit dem Agent (ab 0.68.8, <see cref="Updates.AgentRestarts"/>).</summary>
    internal Func<WebSocket, Task>? Handler { get; set; }

    /// <summary>Wird ausgelöst, sobald eine Seite die Verbindung beendet. Dann endet auch die andere.</summary>
    internal CancellationTokenSource Ended { get; } = new();

    /// <summary>Beim Dateibrowser: Dateien ganzer Ordner, die noch nicht im Protokoll stehen.</summary>
    internal UploadLog Uploads { get; } = new();
    /// <summary>Beim Dateibrowser: Nummer und Datei der letzten Übertragungen, damit das Abbrechen mit Namen im Protokoll steht.</summary>
    internal Dictionary<uint, string> Transfers { get; } = [];

    /// <summary>IP des Betrachters, fürs Protokoll beim Ende der Sitzung.</summary>
    internal string ViewerIp { get; set; } = "";
    private int _endLogged;
    /// <summary>Beide Seiten beenden die Sitzung; nur die erste schreibt den Eintrag.</summary>
    internal bool TryClaimEndLog() => Interlocked.Exchange(ref _endLogged, 1) == 0;

    private int _viewerClaimed;
    private int _agentClaimed;

    /// <summary>Ein Browser hat die Sitzung schon übernommen (z. B. vor F5). Dann braucht ein Neuladen eine neue Sitzung.</summary>
    public bool ViewerClaimed => Volatile.Read(ref _viewerClaimed) == 1;

    internal bool TryClaimViewer() => Interlocked.Exchange(ref _viewerClaimed, 1) == 0;
    internal bool TryClaimAgent() => Interlocked.Exchange(ref _agentClaimed, 1) == 0;
}

/// <summary>
/// Offene Fernwartungssitzungen im Speicher. Eine Sitzung muss innerhalb von <see cref="PairingTimeout"/>
/// von beiden Seiten angenommen werden, sonst verfällt sie. Reicht für genau einen Server-Container.
/// </summary>
public sealed class RemoteSessionStore(TimeProvider time, IHttpContextAccessor? http = null)
{
    public static readonly TimeSpan PairingTimeout = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<Guid, RemoteSession> _sessions = new();

    public RemoteSession Create(Guid agentId, string requestedBy, Guid? userId = null, bool viewOnly = false,
        string kind = RemoteSession.DesktopKind, string deviceName = "", string? option = null, string? mode = null, bool noDeclutter = false, IReadOnlySet<string>? files = null,
        bool inputLock = false, bool record = false, bool screenshot = false, bool e2e = false)
    {
        Cleanup();
        var session = new RemoteSession(Guid.NewGuid(), agentId, requestedBy, time.GetUtcNow(), userId, viewOnly, kind) { DeviceName = deviceName, NoDeclutter = noDeclutter, InputLock = inputLock, Record = record, Screenshot = screenshot, Sealed = e2e, Files = files, Option = option, Mode = mode, LoginId = Users.UserService.SessionId(http?.HttpContext?.User) };
        Add(session);
        return session;
    }

    private readonly ConcurrentDictionary<Guid, (RemoteSession Session, DateTimeOffset At)> _ended = new();

    /// <summary>Auch gerade erst beendet: Der Agent meldet das Ende einer Aufnahme oder Eingabesperre oft erst danach.</summary>
    internal RemoteSession? FindRecent(Guid id) => Find(id) ?? (_ended.TryGetValue(id, out var e) ? e.Session : null);

    internal void Add(RemoteSession session) => _sessions[session.Id] = session;

    public RemoteSession? Find(Guid id)
    {
        Cleanup();
        return _sessions.GetValueOrDefault(id);
    }

    public void Remove(RemoteSession session)
    {
        if (_sessions.TryRemove(new KeyValuePair<Guid, RemoteSession>(session.Id, session))) _ended[session.Id] = (session, time.GetUtcNow());
        try { session.Ended.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Arbeitet gerade jemand über Fernwartung, Shell, Dateien oder Tunnel auf dem Gerät?</summary>
    public bool HasActive(Guid agentId)
    {
        Cleanup();
        return _sessions.Values.Any(s => s.AgentId == agentId);
    }

    /// <summary>Hält etwas Offenes die Anmeldung am Leben? Ein Dateibrowser nur, solange Daten fließen.</summary>
    internal bool WorksFor(Guid login, DateTimeOffset now)
        => _sessions.Values.Any(s => s.LoginId == login && s.Viewer.Task.IsCompletedSuccessfully && s.Agent.Task.IsCompletedSuccessfully
            && (s.Kind != Bastion.Shared.Contracts.RemoteChannelKinds.Files || now.ToUnixTimeSeconds() - Interlocked.Read(ref s.LastData) < 30));

    internal void EndFor(Guid login) { foreach (var s in _sessions.Values.Where(s => s.LoginId == login)) Remove(s); }

    public int Count => _sessions.Count;

    /// <summary>Entfernt Sitzungen, die nie vollständig verbunden wurden.</summary>
    private void Cleanup()
    {
        var limit = time.GetUtcNow() - PairingTimeout - TimeSpan.FromSeconds(5);
        foreach (var (id, e) in _ended) if (e.At < limit) _ended.TryRemove(id, out _);
        foreach (var s in _sessions.Values)
        {
            var paired = s.Viewer.Task.IsCompleted && s.Agent.Task.IsCompleted;
            if (!paired && s.CreatedUtc < limit)
                Remove(s);
        }
    }
}
