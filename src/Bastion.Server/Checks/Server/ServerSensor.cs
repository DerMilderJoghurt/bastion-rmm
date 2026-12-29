using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Server.Snmp;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks.Server;

/// <summary>
/// Sensor, den Bastion selbst auswertet (ab 0.83.0). Er liest nur, was ohnehin gespeichert ist: Schnittstellen, SNMP-Werte, Inventar, MikroTik. Am Gerät läuft dafür nichts,
/// deshalb geht er auch bei Geräten ohne Agent und mit älteren Agents. Seine Beschreibung ist wie bei jedem Sensor eine sensor.json.
/// </summary>
public interface IServerSensor
{
    string Id { get; }
    /// <returns>null = seit der letzten Messung gibt es nichts Neues, dann entsteht kein Ergebnis.</returns>
    Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct);
}

/// <summary>Eine Messung eines Checks.</summary>
/// <param name="Manual">Von Hand oder zum Testen: Es kommt auf jeden Fall ein Ergebnis.</param>
/// <param name="Last">Letztes Ergebnis.</param>
public sealed class ServerMeasure(SensorInput input, DateTimeOffset now, bool manual, DateTimeOffset? last, string? memory, SensorManifest? sensor = null, IReadOnlyDictionary<string, double>? limits = null, TimeZoneInfo? zone = null, Guid check = default)
{
    /// <summary>Zeitzone des Geräts, für Tage und Stunden.</summary>
    public TimeZoneInfo Zone { get; } = zone ?? TimeZoneInfo.Local;
    /// <summary>Überschreitet dieser Wert einen eingestellten Grenzwert? Dann nennt die Meldung ihn.</summary>
    public bool Hits(string value, double number) => Rate(value, number) != SensorStatus.Ok;
    /// <summary>Was die Grenzwerte zu diesem einen Wert sagen.</summary>
    public SensorStatus Rate(string value, double number) => sensor is null ? SensorStatus.Ok : SensorRules.Rate(sensor, Limits, new("", new Dictionary<string, double> { [value] = number }));
    public IReadOnlyDictionary<string, double> Limits { get; } = limits ?? new Dictionary<string, double>();
    /// <summary>Das Gerät hat sich gerade selbst gemeldet. Dann liest Bastion es sofort neu.</summary>
    public bool Urgent { get; init; }
    /// <summary>„Jetzt testen“: Nichts davon kommt in den Verlauf.</summary>
    public bool Test { get; init; }
    /// <summary>Der Sensor hat sein Ergebnis schon selbst gespeichert.</summary>
    public CheckResultDto? Stored { get; set; }
    public SensorInput Input { get; } = input;
    public Guid Check { get; } = check;
    /// <summary>Wann die Werte gelesen wurden, um die es geht. Bis dahin gilt jetzt.</summary>
    public DateTimeOffset ReadUtc { get; set; } = now;
    public DateTimeOffset Now { get; } = now;
    public bool Manual { get; } = manual;
    public DateTimeOffset? Last { get; } = last;
    /// <summary>Was sich der Check bis zum nächsten Mal merkt, als JSON.</summary>
    public string? Memory { get; private set; } = memory;

    public T Recall<T>() where T : new()
    {
        try { return Memory is null ? new() : JsonSerializer.Deserialize<T>(Memory) ?? new(); }
        catch (JsonException) { return new(); }
    }
    public void Remember<T>(T value) => Memory = JsonSerializer.Serialize(value);
    /// <summary>Für Sensoren, die ihren Stand selbst als JSON schreiben.</summary>
    public void RememberRaw(string json) => Memory = json;
}

/// <summary>Gerät, um das es geht. Alles wird erst gelesen, wenn ein Sensor es braucht, und dann nur einmal.</summary>
public sealed class ServerTarget(BastionDbContext db, IServiceProvider services, Guid id, bool network)
{
    public BastionDbContext Db => db;
    public IServiceProvider Services => services;
    public Guid Id => id;
    /// <summary>Netzwerkgerät ohne Agent.</summary>
    public bool Network => network;

    private NetworkDeviceEntity? _device;
    private AgentEntity? _agent;
    private AgentPortsEntity? _ports;
    private SnmpReading? _walk;
    private IReadOnlyList<PortMacs>? _macs;
    private KnownDevices.List? _known;
    private Dictionary<string, string>? _snapshots;
    private MikroTikState? _router;
    private bool _loaded, _walked, _asked;

    public NetworkDeviceEntity? Device => _device;
    public AgentEntity? Agent => _agent;
    /// <summary>Letzte Schnittstellen und Systemangaben.</summary>
    public NetworkDeviceData? Data { get; private set; }
    public DateTimeOffset? DataUtc { get; private set; }

    public async Task LoadAsync(CancellationToken ct)
    {
        if (_loaded) return;
        _loaded = true;
        if (network)
        {
            _device = await db.NetworkDevices.AsNoTracking().Include(d => d.Monitor).FirstOrDefaultAsync(d => d.Id == id, ct);
            (Data, DataUtc) = (NetworkDeviceData.Parse(_device?.DataJson), _device?.DataUtc);
        }
        else
        {
            _agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
            _ports = await db.AgentPorts.AsNoTracking().FirstOrDefaultAsync(p => p.AgentId == id, ct);
            (Data, DataUtc) = (NetworkDeviceData.Parse(_ports?.DataJson), _ports?.DataUtc);
        }
    }

    /// <summary>Verkehr je Abfrage, die älteste zuerst.</summary>
    public async Task<List<(DateTimeOffset AtUtc, IReadOnlyList<TrafficRate> Rates)>> TrafficAsync(DateTimeOffset from, CancellationToken ct) => network
        ? [.. (await db.NetworkDeviceSamples.AsNoTracking().Where(s => s.DeviceId == id && s.AtUtc > from).OrderBy(s => s.AtUtc).Select(s => new { s.AtUtc, s.RatesJson }).ToListAsync(ct)).Select(s => (s.AtUtc, NetworkTraffic.Parse(s.RatesJson)))]
        : [.. (await db.AgentTraffic.AsNoTracking().Where(s => s.AgentId == id && s.AtUtc > from).OrderBy(s => s.AtUtc).Select(s => new { s.AtUtc, s.RatesJson }).ToListAsync(ct)).Select(s => (s.AtUtc, NetworkTraffic.Parse(s.RatesJson)))];

    /// <summary>War das Gerät zu diesem Zeitpunkt in Wartung?</summary>
    public async Task<bool> MaintainedAsync(DateTimeOffset at, CancellationToken ct)
        => await Customers.MaintenanceLog.CoversAsync(db, id, Site, _device?.CustomerId ?? (_agent?.SiteId is { } site ? await db.Sites.Where(s => s.Id == site).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct) : null), at, ct);

    /// <summary>Alle SNMP-Werte vom letzten Lesen, null = keine.</summary>
    public async Task<SnmpReading?> WalkAsync(CancellationToken ct)
    {
        if (_walked || !network) return _walk;
        _walked = true;
        return _walk = await services.GetRequiredService<SnmpWalks>().ReadingAsync(db, id, services.GetRequiredService<MibLibrary>().Index, ct);
    }
    /// <summary>Gelesener Stand eines MikroTik, null = kein MikroTik oder noch nichts über REST oder SSH gelesen.</summary>
    public async Task<MikroTikState?> RouterAsync(CancellationToken ct)
    {
        if (_asked || !network) return _router;
        _asked = true;
        if (await db.MikroTiks.AsNoTracking().Where(m => m.DeviceId == id).Select(m => new { m.DataJson, m.AtUtc }).FirstOrDefaultAsync(ct) is { } row) (_router, RouterUtc) = (MikroTikState.Parse(row.DataJson), row.AtUtc);
        return _router;
    }
    /// <summary>Wann der Stand aus <see cref="RouterAsync"/> gelesen wurde.</summary>
    public DateTimeOffset? RouterUtc { get; private set; }

    /// <summary>Geräte an den Anschlüssen eines Switches.</summary>
    public async Task<IReadOnlyList<PortMacs>> MacsAsync(CancellationToken ct) => _macs ??= network ? (await SwitchPorts.AllAsync(db, [id], ct)).FirstOrDefault().Ports ?? [] : [];
    public Guid? Site => _device?.SiteId ?? _device?.Monitor?.SiteId ?? _agent?.SiteId;
    /// <summary>Namen aller Geräte desselben Kunden.</summary>
    public async Task<KnownDevices.List> KnownAsync(CancellationToken ct)
        => _known ??= await services.GetRequiredService<KnownDevices>().ForAsync(db, _device?.CustomerId ?? (_agent?.SiteId is { } site ? await db.Sites.Where(s => s.Id == site).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct) : null), ct);
    public Task<DateTimeOffset?> WalkUtcAsync(CancellationToken ct) => db.SnmpWalks.Where(w => w.DeviceId == id).Select(w => (DateTimeOffset?)w.AtUtc).FirstOrDefaultAsync(ct);

    /// <summary>Gespeicherter Stand eines Bereichs aus dem Inventar, zum Beispiel „opn.gateways“.</summary>
    public async Task<string?> SnapshotAsync(string kind, CancellationToken ct)
    {
        if (network) return null;
        _snapshots ??= [];
        if (_snapshots.TryGetValue(kind, out var known)) return known.Length == 0 ? null : known;
        var json = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == id && s.Kind == kind).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        _snapshots[kind] = json ?? "";
        return json;
    }

    /// <summary>Zeilen eines Bereichs im Inventar.</summary>
    public async Task<IReadOnlyList<JsonElement>> RowsAsync(string kind, CancellationToken ct)
    {
        if (await SnapshotAsync(kind, ct) is not { } json) return [];
        try
        {
            var root = JsonDocument.Parse(json).RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.EnumerateObject().Select(p => p.Value).FirstOrDefault(v => v.ValueKind == JsonValueKind.Array) is { ValueKind: JsonValueKind.Array } inner) root = inner;
            return root.ValueKind == JsonValueKind.Array ? [.. root.EnumerateArray()] : [];
        }
        catch (JsonException) { return []; }
    }
}

/// <summary>Kleinigkeiten, die mehrere Sensoren brauchen.</summary>
public static class Readings
{
    private static readonly IReadOnlyDictionary<string, double> None = new Dictionary<string, double>();
    /// <summary>Das Gerät verrät es nicht. Das ist kein Fehler.</summary>
    public static SensorReading Missing(string why) => new(why, None, SensorStatus.NotAvailable);
    public static SensorReading Unclear(string why) => new(why, None, SensorStatus.Unknown);

    /// <summary>Höchstens vier Meldungen, sonst wird der Text zu lang.</summary>
    public static string Join(IReadOnlyList<string> parts) => string.Join(Languages.Language.Joint, parts.Count <= 4 ? parts : [.. parts.Take(3), $"und {parts.Count - 3} weitere"]);
}
