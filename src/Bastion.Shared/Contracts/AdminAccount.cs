using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Verwaltetes Admin-Konto (ab Agent 0.74.0), Antwort auf <see cref="AgentActions.AdminAccount"/>.</summary>
/// <param name="State">Siehe <see cref="AdminAccountStates"/>.</param>
/// <param name="Changed">Das Kennwort ist gesetzt. Auch bei <see cref="AdminAccountStates.Failed"/> möglich, wenn erst danach etwas schiefging.</param>
/// <param name="LoggedOn">Jemand ist gerade mit dem Konto angemeldet.</param>
/// <param name="Stamp">Kennung des zuletzt gesetzten Kennworts, so wie es das Gerät kennt. Passt sie nicht zum Server, stammt das Gerät aus einer Sicherung.</param>
/// <param name="Account">Wie das eigene Konto am Gerät heißt (ab 0.75.0). Weicht der Name vom gewünschten ab, steht bei <see cref="AdminAccountStates.Rename"/> das Umbenennen noch aus, sonst steht der Grund in <paramref name="Message"/>.</param>
/// <param name="Identity">SID bzw. Benutzernummer des eigenen Kontos. Daran erkennt der Agent es wieder, auch unter einem anderen Namen.</param>
/// <param name="Access">Ob man sich gerade damit anmelden kann, nur beim eigenen Konto.</param>
public sealed record AdminAccountReply(string State, bool Changed = false, bool LoggedOn = false, string? Stamp = null, string? Message = null, string? Account = null, string? Identity = null, AdminAccessDto? Access = null);

/// <summary>Zustand des eigenen Admin-Kontos (ab Agent 0.75.0).</summary>
/// <param name="Active">Eingeschaltet, eine Anmeldung ist möglich.</param>
/// <param name="Hidden">Bei der Windows-Anmeldung ausgeblendet.</param>
/// <param name="Closing">Die Zeit ist um, es ist aber noch jemand damit angemeldet.</param>
/// <param name="Problem">Warum sich der gewünschte Zustand nicht herstellen ließ.</param>
/// <param name="Events">Was der Agent selbst getan hat, auch ohne Verbindung zum Server.</param>
public sealed record AdminAccessDto(bool Active, bool Hidden, bool Closing = false, string? Problem = null, IReadOnlyList<AdminAccessEvent>? Events = null);

/// <param name="Kind">Siehe <see cref="AdminAccessEvents"/>.</param>
public sealed record AdminAccessEvent(string Kind, DateTimeOffset AtUtc);

public static class AdminAccessEvents
{
    /// <summary>Ohne Verbindung zum Server eingeschaltet und wieder zurückgestellt.</summary>
    public const string OfflineOpen = "offline.open", OfflineClosed = "offline.closed";
    /// <summary>Die beim Ansehen gewählte Zeit ist vorbei.</summary>
    public const string Closed = "closed";
}

public static partial class AdminAccountStates
{
    public const string Ok = "ok";
    /// <summary>Domänencontroller: Es gibt keine lokalen Konten, der Wechsel träfe ein Domänenkonto.</summary>
    public const string DomainController = "dc";
    /// <summary>Windows LAPS oder das alte LAPS verwaltet die Kennwörter schon.</summary>
    public const string Laps = "laps";
    /// <summary>Das vorhandene Konto gibt es nicht (mehr).</summary>
    public const string Missing = "missing";
    /// <summary>Dienste, Aufgaben oder die automatische Anmeldung verwenden das Konto.</summary>
    public const string InUse = "inuse";
    /// <summary>Das eigene Konto heißt noch anders und lässt sich umbenennen (ab 0.75.0).</summary>
    public const string Rename = "rename";
    public const string Failed = "failed";

    /// <summary>Das Konto, das Bastion selbst anlegt, solange niemand einen anderen Namen festlegt.</summary>
    public const string OwnAccount = "bastion-admin";
    public const int MaxName = 20;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "administrator", "guest", "gast", "defaultaccount", "wdagutilityaccount", "system", "network", "local", "none", "users", "benutzer", "administrators", "administratoren",
        "root", "daemon", "nobody", "bin", "sys", "adm", "sudo", "wheel", "staff", "admin", "sync", "mail", "operator",
    };

    /// <summary>Namen, die unter Windows, macOS und Linux gehen und zu keinem mitgelieferten Konto gehören.</summary>
    public static bool IsOwnName(string? name) => name is not null && OwnName().IsMatch(name) && !Reserved.Contains(name);

    /// <summary>Linux und macOS kennen nur kleine Buchstaben.</summary>
    public static string NameFor(string name, bool windows) => windows ? name : name.ToLowerInvariant();

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_-]{0,19}\z")]
    private static partial Regex OwnName();
}
