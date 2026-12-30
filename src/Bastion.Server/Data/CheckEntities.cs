using System.Text.Json;
using Bastion.Server.Assignments;

namespace Bastion.Server.Data;

/// <summary>Ein Check (ab 0.76.0): von Hand an einem Gerät angelegt oder Teil eines Check-Pakets. Genau eins von <see cref="AgentId"/>, <see cref="NetworkDeviceId"/>, <see cref="M365TenantId"/> und <see cref="PackageId"/> ist gesetzt.</summary>
public sealed class CheckEntity
{
    public Guid Id { get; set; }
    /// <summary>Kennung des Sensors.</summary>
    public string Sensor { get; set; } = "";
    public string Name { get; set; } = "";
    public Guid? AgentId { get; set; }
    /// <summary>Gehört zu einem Netzwerkgerät. Gemessen wird von dessen überwachendem Gerät, dort taucht der Check aber nirgends auf.</summary>
    public Guid? NetworkDeviceId { get; set; }
    /// <summary>Gehört zu einem verbundenen Microsoft 365 (ab 0.115.0). Gemessen wird am Server, aus dem zuletzt gelesenen Stand.</summary>
    public Guid? M365TenantId { get; set; }
    /// <summary>Kommt vom Haken „Ping“ am Netzwerkgerät und geht mit ihm.</summary>
    public bool Auto { get; set; }
    public Guid? PackageId { get; set; }
    /// <summary>Zweig im Paket, siehe <see cref="CheckPackageEntity.Branches"/>. null = läuft auf jedem Gerät des Pakets.</summary>
    public Guid? BranchId { get; set; }
    /// <summary>Reihenfolge im Paket.</summary>
    public int Position { get; set; }
    public int IntervalSeconds { get; set; } = 900;
    /// <summary>Täglich zu diesen Minuten des Tages, aufsteigend, in der Zeitzone des Geräts. <see cref="IntervalSeconds"/> ist dann der längste Abstand dazwischen.</summary>
    public int[]? DailyAt { get; set; }
    /// <summary>Misst ständig. Der Verlauf bekommt ein Ergebnis je Minute.</summary>
    public bool Live { get; set; }
    /// <summary>War das Gerät zur Uhrzeit aus, misst es beim nächsten Hochfahren.</summary>
    public bool CatchUp { get; set; } = true;
    /// <summary>Felder des Sensors.</summary>
    public string SettingsJson { get; set; } = "{}";
    /// <summary>Eingeschaltete Grenzwerte.</summary>
    public string LimitsJson { get; set; } = "{}";
    /// <summary>Erst nach so vielen schlechten Messungen in Folge ändert sich der Status.</summary>
    public int Confirm { get; set; } = 1;
    /// <summary>Nur im Paket: false = der Check kommt auf kein Gerät. Liegt er dort, entscheidet <see cref="Enabled"/>, ob er läuft.</summary>
    public bool Rollout { get; set; } = true;
    public bool Enabled { get; set; } = true;
    /// <summary>Der Check misst weiter, löst aber keinen Alarm aus.</summary>
    public bool Silent { get; set; }
    /// <summary>Paket, von dem der Check abgekoppelt wurde, mit seinem Namen von damals.</summary>
    public string? DetachedFrom { get; set; }
    /// <summary>Der Check im Paket, von dem er stammt. Es kann ihn inzwischen nicht mehr geben.</summary>
    public Guid? DetachedCheckId { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
    /// <summary>Liegt seitdem im Papierkorb (ab 0.79.0), siehe <see cref="Checks.CheckTrash"/>. Nur an einem Gerät oder Netzwerkgerät, nie im Paket.</summary>
    public DateTimeOffset? DeletedUtc { get; set; }
    public string? DeletedBy { get; set; }

    public Dictionary<string, string> Settings { get => Read<string>(SettingsJson); set => SettingsJson = Write(value); }
    public Dictionary<string, double> Limits { get => Read<double>(LimitsJson); set => LimitsJson = Write(value); }

    internal static Dictionary<string, T> Read<T>(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<Dictionary<string, T>>(json) ?? []; }
        catch (JsonException) { return []; }
    }
    internal static string Write<T>(IReadOnlyDictionary<string, T> values) => JsonSerializer.Serialize(values.OrderBy(v => v.Key, StringComparer.Ordinal).ToDictionary(v => v.Key, v => v.Value));
}

/// <summary>Bündel von Checks, das über Zuweisungen auf Geräte kommt.</summary>
public sealed class CheckPackageEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Gilt für jedes Gerät, ohne Zuweisung.</summary>
    public bool Everywhere { get; set; }
    /// <summary>Regeln von Zuweisungen, siehe <see cref="Assignments.AssignmentTarget"/>.</summary>
    public List<Guid> Rules { get; set; } = [];
    /// <summary>„Wenn“, „Sonst wenn“ und „Sonst“ im Paket. null = keine.</summary>
    public string? BranchesJson { get; set; }
    /// <summary>Was das Paket auslässt, wie bei einer Zuweisung (<see cref="AssignmentException"/>, ab 0.76.1). null = nichts.</summary>
    public string? ExceptionsJson { get; set; }
    /// <summary>Die globalen Ausnahmen aus den Einstellungen gelten hier nicht.</summary>
    public bool SkipGlobals { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";

    /// <summary>Anders als in einer Zuweisung gilt hier nur der erste Zweig, der passt.</summary>
    public AssignmentBranches Branches { get => AssignmentBranches.Parse(BranchesJson); set => BranchesJson = value.ToJson(); }
}

/// <summary>
/// Was an einem einzelnen Gerät von einem Paket abweicht. Der Check im Paket bleibt, wie er ist. Solange es die Zeile gibt, kommt ein hier gelöschter oder
/// abgekoppelter Check nicht von selbst wieder.
/// </summary>
public sealed class CheckOverrideEntity
{
    public Guid CheckId { get; set; }
    /// <summary>Gerät oder seit 0.83.0 auch Netzwerkgerät.</summary>
    public Guid AgentId { get; set; }
    /// <summary>Nur an diesem Gerät ausgeschaltet.</summary>
    public bool Paused { get; set; }
    /// <summary>Löst nur an diesem Gerät keinen Alarm aus.</summary>
    public bool Silent { get; set; }
    /// <summary>An diesem Gerät gelöscht oder abgekoppelt.</summary>
    public bool Removed { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public string By { get; set; } = "";
}

/// <summary>Letzter Stand eines Checks an einem Gerät.</summary>
public sealed class CheckStateEntity
{
    /// <summary>Status, bevor sich der erste Fehler bestätigt hat.</summary>
    public const short Pending = -1;

    public Guid CheckId { get; set; }
    /// <summary>Gerät, Netzwerkgerät oder Microsoft 365, zu dem der Check gehört, nicht das messende Gerät.</summary>
    public Guid DeviceId { get; set; }
    /// <summary>Gemeldeter Status, siehe <see cref="CheckEntity.Confirm"/>.</summary>
    public short Status { get; set; }
    /// <summary>Status der letzten Messung.</summary>
    public short Measured { get; set; }
    /// <summary>So viele Messungen hintereinander waren nicht in Ordnung.</summary>
    public int Streak { get; set; }
    public string Message { get; set; } = "";
    public string ValuesJson { get; set; } = "{}";
    public int DurationMs { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Seitdem ist der gemeldete Status derselbe.</summary>
    public DateTimeOffset SinceUtc { get; set; }

    /// <summary>Weder in Ordnung noch ausstehend. „Nicht verfügbar“ ist kein Problem: Das Gerät verrät es eben nicht.</summary>
    public static bool Problem(short status) => status is not ((short)Bastion.Sensors.SensorStatus.Ok or (short)Bastion.Sensors.SensorStatus.NotAvailable or Pending);
}

/// <summary>Was sich ein Check, den Bastion selbst auswertet, von Messung zu Messung merkt (ab 0.83.0), etwa die übliche Last je Stunde. Bei Fernwartungskarten steht hier das gemerkte Zertifikat, siehe <see cref="Checks.CardCertificate"/> (ab 0.92.0).</summary>
public sealed class CheckMemoryEntity
{
    public Guid CheckId { get; set; }
    public Guid DeviceId { get; set; }
    public string Json { get; set; } = "{}";
}

/// <summary>
/// Eine Störung, von ihrem Beginn bis zum ersten guten Ergebnis. Solange sie offen ist, bleiben auch Bestätigung und Zurückstellen bestehen, selbst wenn der Status um einen
/// Grenzwert pendelt. Beides fällt erst weg, wenn es schlimmer wird als je zuvor in dieser Störung.
/// </summary>
public sealed class CheckAlarmEntity
{
    public long Id { get; set; }
    /// <summary>null = das Gerät selbst meldet sich nicht mehr.</summary>
    public Guid? CheckId { get; set; }
    public Guid DeviceId { get; set; }
    /// <summary>Schlimmster Status in dieser Zeit.</summary>
    public short Status { get; set; }
    /// <summary>Zuletzt ließ sich der Check gar nicht bewerten. Ein Wechsel zu einem echten Befund ist eine neue Lage, umgekehrt auch.</summary>
    public bool Unclear { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    /// <summary>null = noch nicht vorbei.</summary>
    public DateTimeOffset? EndedUtc { get; set; }
    /// <summary>Nicht von selbst vorbei, sondern zum Beispiel, weil jemand den Kunden stillgelegt hat (<see cref="Customers.Commissioning.EndReason"/>, ab 0.80.0). null = normal beendet.</summary>
    public string? EndReason { get; set; }

    /// <summary>Jemand hat den Alarm bestätigt oder zurückgestellt. null = offen.</summary>
    public DateTimeOffset? HandledUtc { get; set; }
    public string? HandledBy { get; set; }
    public string? HandledNote { get; set; }
    /// <summary>Zurückgestellt bis dahin. null = bestätigt.</summary>
    public DateTimeOffset? SnoozeUntilUtc { get; set; }

    public bool Handled(DateTimeOffset now) => HandledUtc is not null && (SnoozeUntilUtc is null || SnoozeUntilUtc > now);
    public void Reopen() => (HandledUtc, HandledBy, HandledNote, SnoozeUntilUtc) = (null, null, null, null);
}

/// <summary>Eine Messung.</summary>
public sealed class CheckResultEntity
{
    public Guid CheckId { get; set; }
    public Guid DeviceId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public short Status { get; set; }
    public string Message { get; set; } = "";
    public string ValuesJson { get; set; } = "{}";
    public int DurationMs { get; set; }
    public bool Manual { get; set; }
    /// <summary>Längerer Text dazu, etwa der Weg zum Ziel (ab 0.83.0).</summary>
    public string? Detail { get; set; }
    /// <summary>Kam erst lange nach der Messung an, zum Beispiel weil das Gerät keine Verbindung hatte. Öffnet keinen Alarm.</summary>
    public bool Late { get; set; }
}

/// <summary>Sensor, der nicht aus dem Image kommt (ab 0.76.0): von GitHub geholt oder hochgeladen, immer vom Herausgeber signiert.</summary>
public sealed class SensorPackageEntity
{
    public const string FromImage = "image", FromUpload = "upload", FromGitHub = "github";

    public Guid Id { get; set; }
    public string Sensor { get; set; } = "";
    public string Version { get; set; } = "";
    public string Source { get; set; } = FromUpload;
    /// <summary>Datei mit der Signatur des Herausgebers. Sie wird bei jedem Start neu geprüft.</summary>
    public byte[] Data { get; set; } = [];
    public string Sha256 { get; set; } = "";
    public DateTimeOffset AddedUtc { get; set; }
    public string? AddedBy { get; set; }
    /// <summary>Geräte, die ihn vor der Freigabe schon bekommen.</summary>
    public List<Guid> TestDevices { get; set; } = [];
    /// <summary>Erst danach bekommen ihn alle Geräte.</summary>
    public DateTimeOffset? ReleasedUtc { get; set; }
    public string? ReleasedBy { get; set; }
    /// <summary>Von Hand zurückgezogen (ab 0.78.0). Das automatische Verteilen lässt sie dann liegen.</summary>
    public DateTimeOffset? WithdrawnUtc { get; set; }
}

/// <summary>Mit welcher Fassung eines Sensors ein Gerät misst (ab 0.78.0, meldet der Agent ab 0.83.0).</summary>
public sealed class DeviceSensorEntity
{
    public Guid AgentId { get; set; }
    public string Sensor { get; set; } = "";
    public string? Version { get; set; }
    /// <summary>Diese Fassung ließ sich auf dem Gerät nicht starten.</summary>
    public string? FailedVersion { get; set; }
    public string? Error { get; set; }
    /// <summary>Warum das Gerät nicht die vorgegebene Fassung nimmt, obwohl an ihr nichts falsch ist (ab 0.88.0).</summary>
    public string? Note { get; set; }
    public DateTimeOffset AtUtc { get; set; }
}

/// <summary>Was bei einem Alarm geholfen hat (ab 0.114.0). Beim nächsten gleichen Alarm steht es dabei, siehe <see cref="Checks.AlarmSolutions"/>.</summary>
public sealed class AlarmSolutionEntity
{
    public const int MaxText = 2000;

    public Guid Id { get; set; }
    /// <summary>Check oder Job des Alarms. Beide leer = das Gerät war offline, oder den Check gibt es nicht mehr.</summary>
    public Guid? CheckId { get; set; }
    public Guid? JobId { get; set; }
    /// <summary>Art und Name, damit derselbe Check auf einem anderen Gerät passt: Kennung des Sensors, „job“ oder „contact“.</summary>
    public string Sensor { get; set; } = "";
    public string Name { get; set; } = "";
    public Guid DeviceId { get; set; }
    /// <summary>Name des Geräts von damals, er überlebt das Gerät.</summary>
    public string Device { get; set; } = "";
    public Guid? CustomerId { get; set; }
    public string Text { get; set; } = "";
    public string By { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Beginn des Alarms.</summary>
    public DateTimeOffset AlarmUtc { get; set; }
    public string? ChangedBy { get; set; }
    public DateTimeOffset? ChangedUtc { get; set; }
}
