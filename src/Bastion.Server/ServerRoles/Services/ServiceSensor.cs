using Bastion.Sensors;
using Bastion.Server.Checks.Server;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ServerRoles.Services;

/// <summary>Sensor „Serverrollen“: meldet, was auf den Seiten unter „Das braucht Aufmerksamkeit“ steht. Er liest nur das Inventar, am Server läuft dafür nichts.</summary>
public sealed class ServiceSensor(TimeProvider time) : IServerSensor
{
    public const string Key = "serverroles", Every = "all";
    public string Id => Key;

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        var wanted = measure.Input.Text("service") is { Length: > 0 } one and not Every ? one : null;
        if (wanted is not null && ServerServices.Find(wanted) is null) return Readings.Missing("Diesen Dienst kennt Bastion nicht.");
        List<(ServerService Service, IReadOnlyList<ServiceHint> Hints)> all = [];
        foreach (var service in ServerServices.All.Where(s => wanted is null || s.Key == wanted))
            if (ServiceStore.Read(await target.SnapshotAsync(service.Kind, ct)) is { } state) all.Add((service, ServiceInsights.Of(service, state, time.GetUtcNow()).Hints));
        return Evaluate(all, wanted is null, measure);
    }

    internal static SensorReading Evaluate(IReadOnlyList<(ServerService Service, IReadOnlyList<ServiceHint> Hints)> all, bool named, ServerMeasure measure)
    {
        if (all.Count == 0) return Readings.Missing(named ? "Auf dem Gerät ist keine dieser Serverrollen erkannt." : "Diese Serverrolle ist auf dem Gerät nicht erkannt.");
        var (found, both) = (new Findings(measure), measure.Input.On("warnings"));
        var lines = all.SelectMany(s => s.Hints.Select(h => (h.Tone, Text: named ? $"{s.Service.Title}: {h.Title}" : h.Title, Why: h.Text))).ToList();
        var (bad, warn) = (lines.Where(l => l.Tone == "bad").ToList(), lines.Where(l => l.Tone == "warn").ToList());
        (found.Values["red"], found.Values["yellow"]) = (bad.Count, warn.Count);
        foreach (var l in bad) found.Bad(SensorStatus.Error, l.Text);
        if (both) foreach (var l in warn) found.Bad(SensorStatus.Warning, l.Text);
        found.Good(warn.Count == 0 || both ? "Nichts braucht Aufmerksamkeit" : warn.Count == 1 ? "Nichts Rotes, 1 gelber Hinweis" : $"Nichts Rotes, {warn.Count} gelbe Hinweise");
        if (bad.Count + (both ? warn.Count : 0) > 0) found.Detail = string.Join('\n', bad.Concat(both ? warn : []).Take(40).Select(l => l.Why.Length > 0 ? $"{l.Text} ({l.Why})" : l.Text));
        return found.Reading("");
    }
}
