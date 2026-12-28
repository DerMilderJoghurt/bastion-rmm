namespace Bastion.Sensors;

/// <summary>
/// Sensor, der im Server auswertet, was Bastion per SNMP gelesen hat (ab 0.110.0). Er steckt wie jeder andere in einem eigenen signierten Paket mit „server“ in der sensor.json,
/// deshalb kommen neue Werte und Grenzen ohne Update von Bastion. Lesen, Merken und Bewerten macht der Server. Was hier steht, bleibt gleich: Neues kommt nur als weitere Eigenschaft
/// dazu, und ein Paket, das sie braucht, nennt die passende Version als „minServer“.
/// </summary>
public interface ISnmpSensor
{
    /// <summary>Eine Ausnahme heißt: Die Werte ließen sich nicht auswerten.</summary>
    Task<SnmpSensorResult> EvaluateAsync(SnmpSensorInput input, CancellationToken ct);
}

/// <summary>Gelesene Werte. Zeilen einer Tabelle heißen wie der Teil hinter der Nummer der Spalte.</summary>
public interface ISnmpValues
{
    /// <summary>null = das Gerät nennt ihn nicht.</summary>
    string? Text(string oid);
    double? Number(string oid);
    IReadOnlyDictionary<string, string> Column(string oid);
    IReadOnlyDictionary<string, double> NumbersOf(string oid);
}

/// <summary>Eine Meldung, die ein Gerät von sich aus geschickt hat.</summary>
/// <param name="Id">Steigt mit jeder Meldung. So erkennt ein Sensor, was er schon kennt.</param>
/// <param name="Oid">Art der Meldung.</param>
/// <param name="Values">Werte nach ihrer Nummer.</param>
public sealed record SnmpTrap(long Id, DateTimeOffset AtUtc, string Oid, IReadOnlyDictionary<string, string> Values);

public sealed class SnmpSensorInput
{
    public required ISnmpValues Values { get; init; }
    public required SensorInput Settings { get; init; }
    public required SensorManifest Manifest { get; init; }
    public required IReadOnlyDictionary<string, double> Limits { get; init; }
    /// <summary>Wann die Werte gelesen wurden.</summary>
    public required DateTimeOffset ReadUtc { get; init; }
    public required DateTimeOffset NowUtc { get; init; }
    /// <summary>Zeitzone des Geräts, für Tage und Stunden.</summary>
    public required TimeZoneInfo Zone { get; init; }
    /// <summary>War das Gerät zu diesem Zeitpunkt in Wartung?</summary>
    public required Func<DateTimeOffset, Task<bool>> Maintained { get; init; }
    /// <summary>Was sich der Sensor beim letzten Mal gemerkt hat.</summary>
    public string? Memory { get; init; }
    /// <summary>Was das Gerät in der letzten Zeit von sich aus gemeldet hat, siehe <see cref="SensorManifest.Traps"/>. Auch schon bekannte stehen darin.</summary>
    public IReadOnlyList<SnmpTrap> Traps { get; init; } = [];
    /// <summary>Warum gerade keine Meldungen ankommen können.</summary>
    public string? TrapProblem { get; init; }

    /// <summary>Was die Grenzwerte zu diesem einen Wert sagen.</summary>
    public SensorStatus Rate(string value, double number) => SensorRules.Rate(Manifest, Limits, new("", new Dictionary<string, double> { [value] = number }));
    public bool Hits(string value, double number) => Rate(value, number) != SensorStatus.Ok;
}

public sealed class SnmpSensorResult
{
    public required SensorReading Reading { get; init; }
    /// <summary>Kommt beim nächsten Mal als <see cref="SnmpSensorInput.Memory"/> zurück. null = nichts Neues.</summary>
    public string? Memory { get; init; }
    /// <summary>Zeilen für das Log des Servers.</summary>
    public IReadOnlyList<string> Log { get; init; } = [];
}
