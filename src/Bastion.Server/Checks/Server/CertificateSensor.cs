using Bastion.Sensors;
using Bastion.Server.Certificates;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks.Server;

/// <summary>Zertifikate auf dem Gerät (ab 0.104.0): was abläuft oder sich nicht mehr erneuern lässt. Bewertet wird wie auf der Seite „Zertifikate“, Ausgeblendetes zählt nicht mit.</summary>
public sealed class CertificateSensor : IServerSensor
{
    public string Id => "certificates";

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        const string none = "Das Gerät hat noch keine Zertifikate gemeldet.";
        if (target.Network || await target.SnapshotAsync(AgentActions.SystemCertificates, ct) is not { } json) return Readings.Missing(none);
        var hidden = await target.Db.HiddenCertificates.AsNoTracking().Where(h => h.AgentId == target.Id).Select(h => h.Thumbprint).ToListAsync(ct);
        return Measure(CertificateBoard.Read(json), hidden, target.Services.GetRequiredService<CertificateSettings>().Current, measure);
    }

    internal static SensorReading Measure(IEnumerable<CertificateDto> all, IReadOnlyCollection<string> hidden, CertificateRules rules, ServerMeasure measure)
    {
        var list = all.GroupBy(c => c.Thumbprint, StringComparer.OrdinalIgnoreCase).Where(g => !hidden.Contains(g.Key, StringComparer.OrdinalIgnoreCase)).Select(g => CertificateBoard.Merge([.. g]))
            .Select(c => (Cert: c, Stand: rules.Judge(c, measure.Now))).Where(c => c.Stand.Tone.Length > 0).OrderBy(c => c.Stand.Days).ToList();
        var found = new Findings(measure);
        if (list.Count == 0) return found.Reading("Hier liegt kein Zertifikat, das jemand benutzt.");
        found.Values["count"] = list.Count;
        found.Values["trouble"] = list.Count(c => c.Stand.Trouble);
        // Wer sich selbst erneuert, macht die kleinste Zahl zu etwas, das niemanden beunruhigen muss.
        if (list.Where(c => c.Cert.Renew != CertificateRenew.Auto || c.Stand.Trouble).Select(c => (int?)c.Stand.Days).FirstOrDefault() is { } days) found.Values["days"] = days;
        foreach (var (c, s) in list.Where(c => c.Stand.Trouble))
            found.Bad(s.Tone == "bad" ? SensorStatus.Error : SensorStatus.Warning, c.Renew == CertificateRenew.Failed && s.Days >= 0 ? $"{c.Subject}: Erneuerung gescheitert, {Rest(s.Days)}" : $"{c.Subject}: {Rest(s.Days)}");
        found.Good(list.Count == 1 ? "1 Zertifikat, alles in Ordnung" : $"{list.Count} Zertifikate, alles in Ordnung");
        found.Detail = string.Join('\n', list.Where(c => c.Stand.Trouble && c.Cert.RenewNote is { Length: > 0 }).Select(c => $"{c.Cert.Subject}: {c.Cert.RenewNote}")) is { Length: > 0 } detail ? detail : null;
        return found.Reading("");
    }

    internal static string Rest(int days) => days switch { < -1 => $"seit {-days} Tagen abgelaufen", -1 => "seit heute abgelaufen", 0 => "läuft heute ab", 1 => "läuft morgen ab", _ => $"läuft in {days} Tagen ab" };
}
