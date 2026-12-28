using Bastion.Sensors;
using Bastion.Server.Checks.Server;
using Bastion.Server.Data;
using Bastion.Server.ServerRoles.Services;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.Vmware;

/// <summary>Sensor „VMware-Alarme“: die Alarme aus dem vCenter oder die, die Bastion aus den Meldungen eines einzelnen Hosts bildet.</summary>
public sealed class VmwareSensor : IServerSensor
{
    public const string Key = "vmware";
    public string Id => Key;

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (target.Device is not { Vmware: true } device) return Readings.Missing("Dafür muss „VMware“ am Netzwerkgerät eingeschaltet sein.");
        if (await VmwareService.LoadAsync(target.Db, device.Id, ct) is not (var state, var at)) return Readings.Missing("Der Host wurde noch nicht gelesen.");
        await target.Services.GetRequiredService<VmwareService>().JoinAsync(target.Db, device, state, ct);
        return Evaluate(state.Tables.GetValueOrDefault("alarms") ?? [], at, measure);
    }

    internal static SensorReading? Evaluate(IReadOnlyList<Dictionary<string, object?>> alarms, DateTimeOffset at, ServerMeasure measure)
    {
        var (both, skip, wait) = (measure.Input.Text("level") == "both", measure.Input.On("skip"), TimeSpan.FromMinutes(measure.Input.Number("wait", 5)));
        // Nichts Neues gelesen, und auch keine Wartezeit ist inzwischen abgelaufen.
        if (!measure.Manual && measure.Last >= at && !alarms.Any(a => InsightBuilder.Time(a, "since") is { } since && since + wait > measure.Last && since + wait <= measure.Now)) return null;
        var found = new Findings(measure);
        var open = alarms.Where(a => !(skip && InsightBuilder.On(a, "ackKey")) && !(InsightBuilder.Time(a, "since") > measure.Now - wait)).ToList();
        var (red, yellow) = (open.Where(a => InsightBuilder.Text(a, "tone") == "bad").ToList(), open.Where(a => InsightBuilder.Text(a, "tone") != "bad").ToList());
        (found.Values["red"], found.Values["yellow"]) = (red.Count, yellow.Count);
        string Line(Dictionary<string, object?> a) => InsightBuilder.Text(a, "target") is { Length: > 0 } where ? $"{InsightBuilder.Text(a, "title")}: {where}" : InsightBuilder.Text(a, "title");
        foreach (var a in red) found.Bad(SensorStatus.Error, Line(a));
        if (both) foreach (var a in yellow) found.Bad(SensorStatus.Warning, Line(a));
        found.Good(yellow.Count == 0 || both ? "Kein Alarm steht an" : yellow.Count == 1 ? "Kein roter Alarm, 1 gelber" : $"Kein roter Alarm, {yellow.Count} gelbe");
        if (red.Count + (both ? yellow.Count : 0) > 4) found.Detail = string.Join('\n', red.Concat(both ? yellow : []).Take(60).Select(Line));
        return found.Reading("");
    }
}
