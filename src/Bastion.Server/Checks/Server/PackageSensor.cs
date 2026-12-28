using Bastion.Sensors;
using Bastion.Server.Sensors;
using Bastion.Server.Snmp;

namespace Bastion.Server.Checks.Server;

/// <summary>
/// Sensor aus einem Paket, den der Server ausführt (ab 0.110.0). Bastion liest die SNMP-Werte, merkt sich den Stand und sammelt die Meldungen des Geräts, das Paket wertet nur aus.
/// So kommen neue Werte, Grenzen und Korrekturen als Update des Sensors.
/// </summary>
public sealed class PackageSensor(string id, ServerSensors packages, ILogger logger) : WalkSensor
{
    public override string Id => id;
    protected override string Missing => "Das Gerät nennt die nötigen Werte über SNMP nicht.";
    protected override Task<SensorReading?> AgentAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
        => Task.FromResult<SensorReading?>(measure.Manual || measure.Last is null ? Readings.Missing("Trage im Check die Adresse des Geräts und den Zugang für SNMP ein.") : null);

    protected override async Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        var (sensor, manifest) = packages.For(id);
        var wants = manifest.Traps is { } field && measure.Input.Text(field) is not ("" or "off");
        var (traps, problem) = wants ? target.Services.GetRequiredService<SnmpTraps>().For(measure.Check, target.Id) : ([], null);
        SnmpSensorInput input = new()
        {
            Values = r, Settings = measure.Input, Manifest = manifest, Limits = measure.Limits, ReadUtc = measure.ReadUtc, NowUtc = measure.Now, Zone = measure.Zone,
            Maintained = at => target.MaintainedAsync(at, ct), Memory = measure.Memory, Traps = traps, TrapProblem = problem,
        };
        // Der Sensor rechnet nur. Bleibt er trotzdem hängen, warten die übrigen Checks nicht auf ihn.
        var limit = TimeSpan.FromSeconds(manifest.TimeoutSeconds);
        SnmpSensorResult result;
        try { result = await Task.Run(() => sensor.EvaluateAsync(input, ct), ct).WaitAsync(limit, ct); }
        catch (TimeoutException)
        {
            logger.LogWarning("Sensor {Sensor} {Version} für {Device} war nach {Seconds} s nicht fertig", id, manifest.Version, target.Id, manifest.TimeoutSeconds);
            found.Whole = Readings.Unclear($"Die Auswertung war nach {manifest.TimeoutSeconds} Sekunden nicht fertig.");
            return;
        }
        foreach (var line in result.Log.Take(100)) logger.LogInformation("Sensor {Sensor} {Device}: {Line}", id, target.Id, line);
        found.Whole = result.Reading;
        if (result.Memory is { } memory) measure.RememberRaw(memory);
    }
}
