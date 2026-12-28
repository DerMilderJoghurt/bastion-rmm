using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using Bastion.Sensors;

namespace Bastion.Server.Sensors;

/// <summary>
/// Lädt Sensoren, die der Server selbst ausführt, aus ihrem Paket (ab 0.110.0, siehe <see cref="ISnmpSensor"/>). Es gilt immer die höchste freigegebene Fassung. Wird eine neue freigegeben
/// oder zurückgezogen, wechselt der Server beim nächsten Messen, ohne Neustart. Ausgeführt wird nur, was der Herausgeber unterschrieben hat oder was mit Bastion selbst kam.
/// </summary>
public sealed class ServerSensors
{
    private readonly Func<IReadOnlyList<SensorVersion>> _all;
    private readonly ILogger _logger;
    public ServerSensors(SensorCatalog catalog, ILogger<ServerSensors> logger) : this(() => catalog.All, logger) { }
    /// <param name="all">Alle Fassungen, die neueste zuerst.</param>
    internal ServerSensors(Func<IReadOnlyList<SensorVersion>> all, ILogger logger) => (_all, _logger) = (all, logger);

    /// <param name="Error">Warum sich diese Fassung nicht laden lässt.</param>
    private sealed record Loaded(string Sha256, AssemblyLoadContext? Context, ISnmpSensor? Sensor, string? Error);
    private readonly ConcurrentDictionary<string, Loaded> _loaded = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    private static bool Runs(SensorVersion v) => v is { Released: true, Fits: true, Package: { Manifest.Server: true, Assembly.Length: > 0 } };

    /// <summary>Sensoren, die es als Paket für den Server gibt.</summary>
    public IReadOnlyList<string> Ids => [.. _all().Where(Runs).Select(v => v.Package.Manifest.Id).Distinct()];
    /// <summary>Zählt die gültige Fassung als Paket? Sonst wertet ihn der Server mit eigenem Code aus.</summary>
    public bool Has(string id) => _all().FirstOrDefault(v => v.Package.Manifest.Id == id && v.Released && v.Fits) is { } v && Runs(v);

    /// <summary>Der Sensor mit seiner Beschreibung. Lässt sich die gültige Fassung nicht laden, hilft die davor aus.</summary>
    /// <exception cref="SensorException">Keine lässt sich laden.</exception>
    public (ISnmpSensor Sensor, SensorManifest Manifest) For(string id)
    {
        var all = _all().Where(v => v.Package.Manifest.Id == id && Runs(v)).ToList();
        foreach (var v in all)
            if (Load(v).Sensor is { } sensor) return (sensor, v.Package.Manifest);
        throw new SensorException(all.Count == 0 ? "Diesen Sensor gibt es nicht mehr." : $"Der Sensor „{all[0].Package.Manifest.Name}“ {all[0].Version} lässt sich nicht laden.");
    }

    /// <summary>
    /// Der Sensor bekommt immer Bastion.Shared dieses Servers, egal gegen welche Fassung er gebaut ist. Ihre Nummer hängt davon ab, wie der Server gebaut wurde, und .NET lehnt sonst ab,
    /// was kleiner ist als verlangt.
    /// </summary>
    private sealed class SensorContext(string id) : AssemblyLoadContext("bastion-server-sensor-" + id, isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name) => name.Name == typeof(ISnmpSensor).Assembly.GetName().Name ? typeof(ISnmpSensor).Assembly : null;
    }

    private Loaded Load(SensorVersion v)
    {
        var key = SensorSchedule.Key(v.Package.Manifest.Id, v.Version);
        if (_loaded.TryGetValue(key, out var ready) && ready.Sha256 == v.Package.Sha256) return ready;
        lock (_lock)
        {
            if (_loaded.TryGetValue(key, out ready) && ready.Sha256 == v.Package.Sha256) return ready;
            var m = v.Package.Manifest;
            var context = new SensorContext(m.Id);
            try
            {
                if (context.LoadFromStream(new MemoryStream(v.Package.Assembly)).GetType(m.Entry) is not { } type || Activator.CreateInstance(type) is not ISnmpSensor sensor) throw new SensorException($"Im Sensor fehlt die Klasse {m.Entry}.");
                ready = new(v.Package.Sha256, context, sensor, null);
                _logger.LogInformation("Sensor {Sensor} im Server geladen, Quelle {Source}, SHA-256 {Sha256}", v.Label, v.Source, v.Package.Sha256);
            }
            // Ein kaputtes Paket darf den Server nicht stören, egal woran es liegt.
            catch (Exception ex)
            {
                context.Unload();
                _logger.LogError(ex, "Sensor {Sensor} lässt sich im Server nicht laden, die Fassung davor gilt weiter", v.Label);
                ready = new(v.Package.Sha256, null, null, ex.Message);
            }
            _loaded[key] = ready;
            // Was nicht mehr gilt, verschwindet, sobald keine Messung es mehr benutzt.
            var keep = _all().Where(Runs).Select(x => SensorSchedule.Key(x.Package.Manifest.Id, x.Version)).ToHashSet();
            foreach (var old in _loaded.Keys.Where(k => !keep.Contains(k)).ToList())
                if (_loaded.TryRemove(old, out var gone))
                {
                    gone.Context?.Unload();
                    _logger.LogInformation("Sensor {Sensor} im Server entladen", old);
                }
            return ready;
        }
    }
}
