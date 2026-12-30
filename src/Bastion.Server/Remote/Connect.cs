using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Remote;

/// <summary>Was „Bastion Connect“ auf dem PC des Technikers aufbauen soll (Menü „VPN“, ab 0.49.0).</summary>
public static class ConnectModes
{
    public const string Ssh = "ssh", Rdp = "rdp", Device = "device", Network = "network";
    /// <summary>Keine Verbindung: Ein eigener Computer soll dazukommen (ab 0.108.0).</summary>
    public const string Own = ConnectLinkInfo.Own;

    public static bool IsValid(string? mode) => mode is Ssh or Rdp or Device or Network;
    public static bool IsVpn(string mode) => mode is Device or Network;
    public static string Permission(string mode) => mode switch { Network => Permissions.VpnNetworkTunnel, Ssh or Rdp => Permissions.VpnDevicePorts, _ => Permissions.VpnDeviceTunnel };
    public static int DefaultPort(string mode) => mode == Ssh ? 22 : 3389;

    public static string Label(string mode) => mode switch { Ssh => "SSH", Rdp => "RDP", Device => "VPN zum Gerät", Own => "Eigener Computer", _ => "VPN ins Agent-Netzwerk" };
    public static string AuditAction(string mode) => "connect." + mode;

    /// <summary>Auftrag an den Agent: Er lässt nur zu, was hier steht, egal was der PC verlangt.</summary>
    public static string Scope(string mode, int port, string? host = null) => mode switch
    {
        Ssh or Rdp when host is not null => $"{RemoteNetProtocol.ScopeHost}{host}:{port}",
        Device => RemoteNetProtocol.ScopeDevice,
        Network => RemoteNetProtocol.ScopeNetwork,
        _ => RemoteNetProtocol.ScopePort + port,
    };
}

/// <summary>Stand, den das Programm meldet; die Webseite zeigt ihn an.</summary>
/// <param name="State">connected, error oder ended.</param>
/// <param name="Address">Adresse, unter der das Gerät vom PC aus erreichbar ist.</param>
/// <param name="Routes">Netze hinter dem Agent und unter welchen Adressen der PC sie erreicht.</param>
/// <param name="Skipped">Netze, die sich nicht einbinden ließen.</param>
/// <param name="Domains">Namen darunter löst der PC jetzt über das VPN auf (ab 0.65.0).</param>
public sealed record ConnectClientState(string State, string? Message = null, string? Address = null,
    IReadOnlyList<ConnectRoute>? Routes = null, IReadOnlyList<string>? Skipped = null, IReadOnlyList<string>? Domains = null);

/// <param name="Local">Abweichend, wenn der PC selbst im gleichen Adressbereich hängt.</param>
public sealed record ConnectRoute(string Remote, string Local);

/// <summary>Auftrag an das Programm, erste Nachricht über den WebSocket.</summary>
/// <param name="Zone">Eigene Namen der Geräte im VPN, siehe <see cref="ConnectNames"/>.</param>
public sealed record ConnectConfig(string Mode, string Device, string DeviceId, int Port, string? User,
    string? Zone = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? Names = null, bool NamesOff = false, string? Domain = null, string? Password = null)
{
    /// <summary>Das Kennwort darf in keinem Log auftauchen.</summary>
    public override string ToString() => $"{Mode} {Device}";
}

/// <summary>Gespeicherter Zugang für Remotedesktop. Steht nur im Speicher und geht erst an das Programm, wenn es das Ticket einlöst (ab 0.113.0).</summary>
public sealed record ConnectLogin(string User, string Domain, string Password)
{
    /// <summary>Ab dieser Version kann Bastion Connect damit etwas anfangen.</summary>
    internal static readonly Version MinVersion = new(1, 24, 0);
    public override string ToString() => "***";
}

/// <param name="Remember">Danach geht es ohne Link. Unter Linux und macOS nicht: Dort erreicht der Agent die Sitzung des Benutzers nur über den Link.</param>
public sealed record ConnectComputer(Guid Id, string Name, bool Allowed, bool Remember = true);

public sealed partial class ConnectSession
{
    public required Guid Id { get; init; }
    public required string Ticket { get; init; }
    public required string Mode { get; init; }
    public required int Port { get; init; }
    public required string? SshUser { get; init; }
    public required Guid AgentId { get; init; }
    public required Guid? CustomerId { get; init; }
    public required string DeviceName { get; init; }
    public required Guid UserId { get; init; }
    public required string UserName { get; init; }
    public required DateTimeOffset CreatedUtc { get; init; }
    /// <summary>SSH und RDP zu einem anderen Gerät im Netz des Agents: dessen IPv4-Adresse (Netzwerkscan, ab 0.65.0).</summary>
    public string? Host { get; init; }
    /// <summary>Was der Agent zulassen soll, wenn weitere Netze im Spiel sind (ab 0.80.0), siehe <see cref="ExtraNets.Scope"/>. null = wie bisher.</summary>
    public string? Scope { get; init; }
    /// <summary>Womit sich das Programm auf dem PC anmeldet, null = der Benutzer gibt es selbst ein.</summary>
    internal ConnectLogin? Login { get; init; }
    /// <summary>Für das Protokoll, zum Beispiel der Name des Zugangs.</summary>
    internal string? Details { get; init; }
    /// <summary>Was auf der Webseite neben „Verbunden“ stehen soll.</summary>
    public string? Note => Login is not null && ClientVersion is { } old && old < ConnectLogin.MinVersion ? $"Bastion Connect {old} auf diesem Computer kann das gespeicherte Kennwort noch nicht übernehmen, das geht ab Version {ConnectLogin.MinVersion}." : State == "connected" ? Message : null;
    public string Permission => Host is null ? ConnectModes.Permission(Mode) : Permissions.VpnNetworkTunnel;
    /// <summary>Wohin die Verbindung geht, für Programm und Webseite.</summary>
    public string Target => Host ?? DeviceName;

    /// <summary>waiting (Programm noch nicht da), connecting, connected, error, ended. Bei <see cref="Own"/> auch asking (am Gerät steht die Frage) und added.</summary>
    public string State { get; private set; } = "waiting";
    public ConnectClientState? Client { get; private set; }
    /// <summary>Voller Name des Geräts im VPN.</summary>
    public string? HostName { get; internal set; }
    public string? Message { get; private set; }
    public DateTimeOffset? FinishedUtc { get; private set; }

    /// <summary>Kein Tunnel, sondern die Frage, ob ein Computer dazukommt.</summary>
    public bool Own => Mode == ConnectModes.Own;
    /// <summary>Bis dahin steht die Rückfrage am ausgesuchten Gerät.</summary>
    public DateTimeOffset? Until { get; private set; }
    /// <summary>Computer und Konto, die dazugekommen sind.</summary>
    public (string Name, string Account)? AddedAs { get; private set; }

    internal void Asking(DateTimeOffset until) => (State, Until) = ("asking", until);
    /// <returns>false = inzwischen abgebrochen.</returns>
    internal bool Added(string name, string account)
    {
        lock (Ended)
        {
            if (Finished) return false;
            AddedAs = (name, account);
            Finish("added", null);
            return true;
        }
    }

    /// <summary>PC mit Agent, auf dem der Link aufging (ab 0.51.0). Allowed: Dort wurde zugestimmt, jetzt oder früher.</summary>
    public ConnectComputer? Computer { get; private set; }

    /// <summary>Ab dieser Version leitet Bastion Connect Namen um.</summary>
    internal static readonly Version NamesMinVersion = new(1, 6, 1);
    /// <summary>Der PC soll Namen beim Kunden nachschlagen. Lässt sich im laufenden VPN umschalten.</summary>
    public bool NamesOn { get; private set; } = true;
    public bool CanSwitchNames => ConnectModes.IsVpn(Mode) && ClientVersion >= NamesMinVersion;
    /// <summary>Schickt die Wahl zum PC, sobald die Verbindung steht.</summary>
    internal Func<bool, Task>? SendNames { get; set; }

    internal Task SwitchNamesAsync(bool on)
    {
        NamesOn = on;
        return SendNames?.Invoke(on) ?? Task.CompletedTask;
    }

    /// <summary>Der erste PC gewinnt, danach nimmt die Verbindung keinen anderen mehr an.</summary>
    internal bool TryOpenOn(Guid computer, string name, bool remember = true)
    {
        lock (Ended)
        {
            if (Computer is not null || State != "waiting") return false;
            Computer = new ConnectComputer(computer, name, false, remember);
            return true;
        }
    }

    internal void Allow() => Computer = Computer! with { Allowed = true };
    internal CancellationTokenSource Ended { get; } = new();

    /// <summary>PC, dessen Agent die Verbindung aufbaut. Null heißt: Bastion Connect.</summary>
    internal Guid? OnAgent => Computer?.Id ?? _startedOn;
    private Guid? _startedOn;
    internal void StartOn(Guid computer) => _startedOn = computer;

    /// <summary>Woher das Programm kam und welche Version es hat (ab 0.52.0).</summary>
    internal string? ClientAddress { get; private set; }
    public Version? ClientVersion { get; private set; }

    internal void Identify(string address, string userAgent)
    {
        const string prefix = "Bastion-Connect/";
        ClientAddress = address;
        if (userAgent.StartsWith(prefix, StringComparison.Ordinal) && Version.TryParse(userAgent[prefix.Length..], out var v)) ClientVersion = v;
    }

    private int _claimed;
    /// <summary>Ein Ticket gilt genau einmal.</summary>
    internal bool TryClaim()
    {
        if (Interlocked.Exchange(ref _claimed, 1) != 0) return false;
        State = "connecting";
        return true;
    }

    public bool Finished => State is "error" or "ended" or "added";

    /// <summary>Meldung des Programms. Unbekanntes wird verworfen, Texte werden gekürzt.</summary>
    internal void Report(ReadOnlySpan<byte> json)
    {
        ConnectClientState? s;
        try { s = JsonSerializer.Deserialize<ConnectClientState>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return; }
        if (s is null || Finished || s.State is not ("connected" or "error" or "ended")) return;
        Message = s.Message is { Length: > 300 } m ? m[..300] : s.Message;
        Client = s with { Message = null, Routes = s.Routes?.Take(64).ToList(), Skipped = s.Skipped?.Take(64).ToList(),
            Domains = s.Domains?.Where(d => d is { Length: > 0 and <= 253 }).Take(32).ToList() };
        if (s.State == "connected") State = "connected"; else Finish(s.State, Message);
    }

    internal void Finish(string state, string? message)
    {
        if (Finished) return;
        (State, Message, FinishedUtc) = (state, message, DateTimeOffset.UtcNow);
        Ended.Cancel();
    }

    /// <summary>Nur Zeichen, die in einem Benutzernamen vorkommen: Der Name landet auf dem PC in einer Befehlszeile.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._@\\-]{0,63}$")]
    private static partial Regex UserPattern();
    public static bool IsValidUser(string user) => UserPattern().IsMatch(user);
}

/// <summary>Verbindungen von „Bastion Connect“ im Speicher. Ein Ticket verfällt nach <see cref="TicketLifetime"/>.</summary>
public sealed class ConnectStore(TimeProvider time)
{
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromMinutes(2), MaxLifetime = TimeSpan.FromHours(12), KeepFinished = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<Guid, ConnectSession> _sessions = new();

    public ConnectSession Create(string mode, int port, string? sshUser, Guid agentId, Guid? customerId, string deviceName, Guid userId, string userName, string? host = null, string? scope = null, ConnectLogin? login = null, string? details = null)
    {
        Cleanup();
        var session = new ConnectSession
        {
            Id = Guid.NewGuid(), Ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), Mode = mode, Port = port, SshUser = sshUser,
            AgentId = agentId, CustomerId = customerId, DeviceName = deviceName, UserId = userId, UserName = userName, CreatedUtc = time.GetUtcNow(), Host = host, Scope = scope, Login = login, Details = details,
        };
        _sessions[session.Id] = session;
        return session;
    }

    private readonly Lock _asking = new();

    /// <summary>Rückfrage an einem ausgesuchten Gerät. Je Gerät steht höchstens eine, und eine neue des Benutzers beendet seine vorige.</summary>
    public ConnectSession? AskFor(Guid userId, Guid agentId, Guid? customerId, string deviceName, string userName, TimeSpan duration)
    {
        lock (_asking)
        {
            var now = time.GetUtcNow();
            var open = _sessions.Values.Where(s => s is { Own: true, Until: { } until } && until > now && (s.State == "asking" || s.State == "ended")).ToList();
            if (open.Any(s => s.AgentId == agentId)) return null;
            foreach (var s in open.Where(s => s.UserId == userId)) s.Finish("ended", "Abgebrochen.");
            var session = Create(ConnectModes.Own, 0, null, agentId, customerId, deviceName, userId, userName);
            session.Asking(now + duration);
            return session;
        }
    }

    public ConnectSession? Claim(string? ticket) => ByTicket(ticket) is { } match && match.TryClaim() ? match : null;

    /// <summary>
    /// Mehrere VPNs dürfen nebeneinander laufen. Nur dasselbe Ziel vom selben PC gibt es einmal: Das neue ersetzt das alte.
    /// </summary>
    internal void ReplaceOlder(ConnectSession session)
    {
        if (!ConnectModes.IsVpn(session.Mode)) return;
        foreach (var s in _sessions.Values)
            if (s != session && s.State is ("connecting" or "connected") && s.UserId == session.UserId && s.AgentId == session.AgentId && s.Mode == session.Mode
                && s.OnAgent == session.OnAgent && s.ClientAddress == session.ClientAddress)
                s.Finish("ended", "Durch eine neue Verbindung zum selben Ziel ersetzt.");
    }

    /// <summary>Ticket nachschlagen, ohne es zu verbrauchen.</summary>
    public ConnectSession? ByTicket(string? ticket)
    {
        Cleanup();
        if (string.IsNullOrEmpty(ticket)) return null;
        var given = Encoding.UTF8.GetBytes(ticket);
        return _sessions.Values.FirstOrDefault(s => !s.Finished && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(s.Ticket), given));
    }

    public ConnectSession? Find(Guid id, Guid? userId)
    {
        Cleanup();
        return _sessions.TryGetValue(id, out var s) && s.UserId == userId ? s : null;
    }

    public IReadOnlyList<ConnectSession> Active(Guid? userId)
    {
        Cleanup();
        return _sessions.Values.Where(s => s.UserId == userId && s.State is "connecting" or "connected").OrderBy(s => s.CreatedUtc).ToList();
    }

    private void Cleanup()
    {
        var now = time.GetUtcNow();
        foreach (var s in _sessions.Values)
        {
            if (s.State == "waiting" && now - s.CreatedUtc > TicketLifetime) s.Finish("error", s.Own ? "Dieser Computer hat sich nicht gemeldet. Hier fehlt der Agent oder „Bastion Connect“, oder der Browser durfte den Link nicht öffnen." : "Bastion Connect hat sich nicht gemeldet.");
            if (s.Finished && now - s.FinishedUtc > KeepFinished) _sessions.TryRemove(s.Id, out _);
        }
    }
}
