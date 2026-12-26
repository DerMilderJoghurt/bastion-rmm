namespace Bastion.Shared.Contracts;

/// <summary>Auftrag für ein Gerät ohne Agent (Switch, NAS, Drucker), das ein Agent im selben Netz abfragt (ab 0.62.0).</summary>
/// <param name="Host">IPv4-Adresse oder Name.</param>
/// <param name="Snmp">null = SNMP ist nicht eingeschaltet.</param>
/// <param name="Tr064">null = TR-064 ist nicht eingeschaltet.</param>
/// <param name="Full">Zusätzlich Systeminformationen und Schnittstellen auslesen, nicht nur prüfen, ob es antwortet.</param>
public sealed record NetDeviceTarget(Guid Id, string Host, bool Ping, SnmpAccess? Snmp, Tr064Access? Tr064, bool Full);

/// <summary>Zugang per SNMP. Der Agent merkt sich nichts davon, der Server schickt ihn bei jeder Abfrage mit.</summary>
/// <param name="Version">1, 2c oder 3 (<see cref="SnmpOptions"/>).</param>
/// <param name="Community">Nur v1 und v2c.</param>
public sealed record SnmpAccess(string Version, int Port, string? Community = null, string? User = null, string Level = SnmpOptions.NoAuth,
    string? Auth = null, string? AuthPassword = null, string? Privacy = null, string? PrivacyPassword = null);

/// <summary>Zugang per TR-064. Ohne Benutzer und Passwort verrät eine FRITZ!Box nur Modell und Version.</summary>
public sealed record Tr064Access(string? User, string? Password);

public static class SnmpOptions
{
    public const string V1 = "1", V2 = "2c", V3 = "3";
    public const string NoAuth = "noAuthNoPriv", AuthOnly = "authNoPriv", AuthPriv = "authPriv";
    public const int DefaultPort = 161;

    public static readonly IReadOnlyList<string> Versions = [V1, V2, V3];
    public static readonly IReadOnlyList<string> Levels = [NoAuth, AuthOnly, AuthPriv];
    /// <summary>Reihenfolge wie in der Auswahl, das Übliche zuerst.</summary>
    public static readonly IReadOnlyList<string> AuthMethods = ["SHA-256", "SHA-512", "SHA-1", "MD5"];
    public static readonly IReadOnlyList<string> PrivacyMethods = ["AES-128", "AES-192", "AES-256", "DES"];
}

/// <param name="Ip">Adresse, unter der das Gerät gefragt wurde. null = der Name ließ sich nicht auflösen.</param>
/// <param name="PingMs">null = keine Antwort oder nicht gefragt.</param>
/// <param name="SnmpError">Warum SNMP nicht ging. null = ging oder nicht gefragt.</param>
public sealed record NetDeviceResult(Guid Id, string? Ip, string? Mac, double? PingMs, bool SnmpOk, string? SnmpError, bool Tr064Ok, string? Tr064Error,
    SnmpSystemDto? System = null, IReadOnlyList<SnmpInterfaceDto>? Interfaces = null, Tr064Dto? Tr064 = null, string? Error = null);

/// <param name="UptimeSeconds">Betriebszeit des Geräts (sysUpTime), springt nach 497 Tagen auf 0.</param>
/// <param name="MeasuredUtc">Zeitpunkt, zu dem die Zähler der Schnittstellen gelesen wurden.</param>
public sealed record SnmpSystemDto(string? Name, string? Description, long? UptimeSeconds, string? Contact, string? Location, string? ObjectId, DateTimeOffset MeasuredUtc);

/// <param name="Wide">Zähler mit 64 Bit. Sonst laufen sie nach 4 GB über.</param>
/// <param name="Speed">Bit pro Sekunde, 0 = unbekannt.</param>
/// <param name="FullDuplex">null = unbekannt. SNMP verrät es nicht.</param>
/// <param name="Status">up, down, testing, unknown, dormant, notPresent oder lowerLayerDown.</param>
public sealed record SnmpInterfaceDto(int Index, string Name, string? Alias, int Type, long Speed, string? Mac, bool Enabled, string Status,
    ulong? InBytes, ulong? OutBytes, bool Wide, long InErrors, long OutErrors, long InDiscards, long OutDiscards, bool? FullDuplex = null);

/// <summary>Eigene Schnittstellen eines Geräts mit Agent (ab Agent 0.87.0), so aufgebaut wie die eines Geräts ohne.</summary>
/// <param name="Areas">Bereiche des Inventars, die Checks öfter brauchen, etwa die Gateways einer Firewall.</param>
public sealed record AgentPortsDto(DateTimeOffset MeasuredUtc, long? UptimeSeconds, IReadOnlyList<SnmpInterfaceDto>? Interfaces, DeviceLoadDto? Load = null, IReadOnlyDictionary<string, string>? Areas = null, IReadOnlyList<TalkerDto>? Talkers = null);

/// <summary>Verkehr eines Geräts im eigenen Netz mit dem Internet (ab 0.83.0), im Schnitt seit der letzten Abfrage.</summary>
/// <param name="Down">Zum Gerät hin, Bit pro Sekunde.</param>
public sealed record TalkerDto(string Ip, long Down, long Up);

/// <summary>Zustand eines Geräts für Checks (ab 0.83.0). Was sich nicht messen lässt, ist null.</summary>
/// <param name="Cpu">Prozent.</param>
/// <param name="Temperature">Höchster Wert in °C.</param>
/// <param name="FailedLogins">Fehlgeschlagene Anmeldungen am Gerät in der letzten Stunde.</param>
public sealed record DeviceLoadDto(double? Cpu, long? MemoryUsed, long? MemoryTotal, double? Temperature, IReadOnlyList<VolumeDto>? Volumes = null, IReadOnlyList<DevicePartDto>? Parts = null, int? FailedLogins = null);
public sealed record VolumeDto(string Name, long Total, long Free);
/// <param name="Kind">fan, power, raid oder disk.</param>
/// <param name="Level">ok, warn oder bad.</param>
public sealed record DevicePartDto(string Kind, string Name, string State, string Level);

/// <summary>Was eine FRITZ!Box oder ein anderer Router über TR-064 verrät. Ab <paramref name="Serial"/> nur mit Anmeldung.</summary>
/// <param name="Down">Geschwindigkeit der Internetleitung in Bit pro Sekunde.</param>
/// <param name="Notice">Warum die Angaben mit Anmeldung fehlen.</param>
public sealed record Tr064Dto(string? Name, string? Manufacturer, string? Model, string? Firmware, string? Serial = null, long? UptimeSeconds = null,
    bool? Connected = null, string? ExternalIp = null, long? ConnectedSeconds = null, long? Down = null, long? Up = null,
    IReadOnlyList<Tr064HostDto>? Hosts = null, string? Notice = null, Tr064FeaturesDto? Features = null);

/// <summary>Gerät, das der Router aus seinem Netz kennt.</summary>
/// <param name="Link">Ethernet, 802.11 (WLAN) oder leer.</param>
/// <param name="Blocked">Internet gesperrt (ab 0.63.0). null = der Router sagt es nicht.</param>
public sealed record Tr064HostDto(string? Name, string? Ip, string? Mac, bool Active, string? Link, bool? Blocked = null);

/// <summary>Was sich am Router steuern lässt und wie es gerade steht (ab 0.63.0).</summary>
/// <param name="Actions">Aktionen aus <see cref="Tr064Actions"/>, die der Router laut seiner eigenen Beschreibung kann.</param>
/// <param name="OwnForwardsOnly">Portfreigaben nimmt der Router nur für das Gerät an, das sie einträgt. So ist es bei der FRITZ!Box.</param>
public sealed record Tr064FeaturesDto(IReadOnlyList<string> Actions, IReadOnlyList<Tr064WlanDto>? Wlans = null, Tr064UpdateDto? Update = null,
    IReadOnlyList<Tr064ForwardDto>? Forwards = null, IReadOnlyList<Tr064PlugDto>? Plugs = null, bool OwnForwardsOnly = false);

/// <param name="Index">Stelle des WLANs in der Beschreibung des Routers, ab 0.</param>
/// <param name="Band">Frequenz, so wie der Router sie nennt (2400, 5000), oder null.</param>
public sealed record Tr064WlanDto(int Index, string? Name, bool Enabled, bool Guest, string? Band, string? Channel);

/// <param name="Version">Neue Version, wenn <paramref name="Available"/>.</param>
/// <param name="State">Started, Stopped, Error, NoUpdate, UpdateAvailable oder Unknown.</param>
public sealed record Tr064UpdateDto(bool Available, string? Version, string? State);

public sealed record Tr064ForwardDto(string? RemoteHost, int ExternalPort, string Protocol, int InternalPort, string? Client, bool Enabled, string? Description);

/// <summary>Schaltbare Steckdose, die am Router angemeldet ist.</summary>
/// <param name="Id">Kennung des Geräts (AIN).</param>
/// <param name="On">null = unbekannt.</param>
/// <param name="Watts">null = misst nicht.</param>
public sealed record Tr064PlugDto(string Id, string? Name, bool Present, bool? On, double? Watts);

public static class Tr064Actions
{
    public const string Reboot = "reboot", Reconnect = "reconnect", Wlan = "wlan", Wake = "wake", Block = "block", UpdateSearch = "update.search", UpdateInstall = "update.install",
        Backup = "backup", ForwardAdd = "forward.add", ForwardRemove = "forward.remove", Plug = "plug";

    /// <summary>So viele Ports darf ein Bereich haben (ab Agent 0.64.0). TR-064 kennt nur einzelne, darum bekommt der Router je Port einen Eintrag.</summary>
    public const int MaxRange = 64;

    /// <summary>Schritte eines Auftrags: ausführen, nach der Bestätigung am Router noch einmal versuchen, abbrechen.</summary>
    public const string Run = "run", Confirm = "confirm", Cancel = "cancel";
}

/// <summary>Einen Router steuern (ab 0.63.0). Enthält Zugangsdaten und darf nie ins Log.</summary>
/// <param name="Args">wlan: index, on. wake: mac. block: ip, on. backup: password. forward.add: external, internal, count (Ports ab external und internal, ab 0.64.0), protocol, client (leer = das ausführende Gerät), description.
/// forward.remove: external, count, protocol, remote. plug: id, on.</param>
/// <param name="Token">Aus <see cref="Tr064Answer"/>, wenn der Router eine Bestätigung verlangt hat.</param>
public sealed record Tr064Command(string Host, Tr064Access Access, string Action, IReadOnlyDictionary<string, string> Args, string Step = Tr064Actions.Run, string? Token = null);

/// <param name="State">done, failed, confirm (jemand muss am Router bestätigen) oder waiting (noch nicht bestätigt).</param>
/// <param name="Methods">Wie sich bestätigen lässt: button oder dtmf;*11234.</param>
/// <param name="File">Sicherung, mit gzip gepackt, als Base64.</param>
public sealed record Tr064Answer(string State, string Message, string? Token = null, IReadOnlyList<string>? Methods = null, string? File = null)
{
    public const string Done = "done", Failed = "failed", Confirm = "confirm", Waiting = "waiting";
}
