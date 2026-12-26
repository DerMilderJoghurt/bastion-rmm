using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>
/// Wertet NetFlow von MikroTik-Routern aus (ab 0.83.0). Der Router schickt die Zusammenfassung seiner Verbindungen an das überwachende Gerät, dort holt Bastion sie jede halbe Minute ab.
/// Gespeichert wird nur, wer wie viel womit übertragen hat, je fünf Minuten.
/// </summary>
public sealed class RosFlows(IServiceScopeFactory scopes, AgentActionService actions, RosClient routers, AgentConnectionTracker tracker, TimeProvider time, ILogger<RosFlows> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    private readonly FlowBook _book = new();
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, IReadOnlyList<TalkerDto> List)> _last = new();

    /// <summary>Die größten Verbraucher der letzten Minuten für die Checks. null = keine frischen Daten.</summary>
    public IReadOnlyList<TalkerDto>? Talkers(Guid device, DateTimeOffset now) => _last.TryGetValue(device, out var last) && now - last.At < TimeSpan.FromMinutes(20) ? last.List : null;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "NetFlow konnte nicht ausgewertet werden"); }
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var rows = await db.MikroTiks.Include(m => m.Device).Where(m => m.Flow && m.Device!.MonitorId != null).ToListAsync(ct);
        var now = time.GetUtcNow();
        foreach (var group in rows.GroupBy(r => r.Device!.MonitorId!.Value).Where(g => tracker.IsConnected(g.Key)))
        {
            var sources = group.ToDictionary(r => r, Addresses);
            var nets = group.ToDictionary(r => r.DeviceId, Networks6);
            var result = await actions.RunAsync(group.Key, AgentActions.Flow, new Dictionary<string, string> { ["port"] = FlowLimits.DefaultPort.ToString(CultureInfo.InvariantCulture), ["sources"] = string.Join(',', sources.Values.SelectMany(s => s).Distinct()) }, "Bastion", ct);
            var answer = Zipped.Unpack<FlowAnswer>(result.Output, FlowLimits.MaxBytes * 2);
            foreach (var (row, own) in sources)
            {
                row.FlowProblem = answer is null ? Clip(result.Message) : Clip(answer.Error);
                var mine = answer?.Packets.Where(p => own.Contains(p.From)).ToList() ?? [];
                if (mine.Count > 0) row.FlowUtc = now;
                if (_book.Add(row.DeviceId, mine, own, nets[row.DeviceId], now) is not { } done) continue;
                db.MikroTikFlows.Add(new() { DeviceId = row.DeviceId, AtUtc = now, DataJson = JsonSerializer.Serialize(done.Slice) });
                var seconds = Math.Max(1, done.Took.TotalSeconds);
                _last[row.DeviceId] = (now, [.. done.Slice.Hosts.Take(25).Select(h => new TalkerDto(h.Ip, (long)(h.Down * 8 / seconds), (long)(h.Up * 8 / seconds)))]);
            }
            await db.SaveChangesAsync(ct);
        }
        await db.MikroTikFlows.Where(f => f.AtUtc < now.AddDays(-FlowBook.KeepDays)).ExecuteDeleteAsync(ct);
    }

    /// <summary>Unter welchen Adressen sich der Router melden kann.</summary>
    private static HashSet<string> Addresses(MikroTikEntity row)
    {
        var all = (MikroTikState.Parse(row.DataJson)?.Many("addresses") ?? []).Select(a => a.Get("address")?.Split('/')[0]).OfType<string>().ToHashSet();
        foreach (var ip in new[] { row.Device!.Host, row.Device.Ip }) if (IPAddress.TryParse(ip, out _)) all.Add(ip!);
        return all;
    }

    /// <summary>Bei IPv6 haben auch die Geräte im Netz öffentliche Adressen. Zum Netz gehört, was am Router anliegt.</summary>
    private static List<IPNetwork> Networks6(MikroTikEntity row) => [.. (MikroTikState.Parse(row.DataJson)?.Many("addresses6") ?? []).Select(a => IPNetwork.TryParse(FlowSum.Net(a.Get("address")), out var n) ? n : (IPNetwork?)null).OfType<IPNetwork>().Where(n => n.PrefixLength is >= 32 and < 128)];

    /// <summary>Summe für die Geräteseite.</summary>
    public async Task<object> SummaryAsync(BastionDbContext db, NetworkDeviceEntity device, int hours, CancellationToken ct)
    {
        var from = time.GetUtcNow().AddHours(-hours);
        var rows = await db.MikroTikFlows.AsNoTracking().Where(f => f.DeviceId == device.Id && f.AtUtc >= from).OrderBy(f => f.AtUtc).ToListAsync(ct);
        var state = await MikroTikState.LoadAsync(db, device.Id, ct);
        var names = (state?.Many("leases") ?? []).Where(l => l.Get("address") is not null).GroupBy(l => l.Get("address")!).ToDictionary(g => g.Key, g => g.Last().Get("comment") ?? g.Last().Get("host-name"));
        return FlowSum.Summary(rows.Select(r => (r.AtUtc, r.DataJson)), FlowBook.Slice, names);
    }

    /// <summary>Stellt den Router so ein, dass er an das überwachende Gerät meldet, oder nimmt das zurück.</summary>
    public async Task<ChangeResult> SwitchAsync(BastionDbContext db, NetworkDeviceEntity device, bool on, string user, CancellationToken ct)
    {
        if (await db.MikroTiks.FirstOrDefaultAsync(m => m.DeviceId == device.Id, ct) is not { } row) return ChangeResult.No("Bastion hat diesen Router noch nicht gelesen.");
        if (on && !AgentFeatures.Supports(await db.Agents.Where(a => a.Id == device.MonitorId).Select(a => a.AgentVersion).FirstOrDefaultAsync(ct), AgentFeatures.RestMinVersion)) return ChangeResult.No($"Dafür braucht das überwachende Gerät mindestens Agent {AgentFeatures.RestMinVersion}.");
        // Unter welcher Adresse der Router das überwachende Gerät sieht, weiß nur er selbst.
        var account = Ros.Quote((device.Rest ? device.RestUser : device.SshUser) ?? "");
        var find = $":local a \"\"; :foreach i in=[/user active find] do={{:local r [/user active get $i]; :if ((($r->\"name\") = {account}) && ((($r->\"via\") = \"ssh\") || (($r->\"via\") = \"rest-api\"))) do={{:set a ($r->\"address\")}}}}; :if ([:len $a] = 0) do={{:error \"Adresse des ueberwachenden Geraets nicht gefunden\"}}; "
            + $":foreach i in=[/ip traffic-flow target find] do={{:local r [/ip traffic-flow target get $i]; :if ((($r->\"dst-address\") = $a) && (($r->\"port\") = {FlowLimits.DefaultPort})) do={{/ip traffic-flow target remove $i}}}}; ";
        var command = new RosCommand(find + (on ? $"/ip traffic-flow target add dst-address=$a port={FlowLimits.DefaultPort} version=9; /ip traffic-flow set enabled=yes active-flow-timeout=1m" : ":if ([:len [/ip traffic-flow target find]] = 0) do={/ip traffic-flow set enabled=no}"));
        var error = await routers.DoAsync(device, command, CancellationToken.None, user);
        var what = on ? "NetFlow eingeschaltet" : "NetFlow ausgeschaltet";
        // Ausschalten geht auch, wenn der Router nicht antwortet. Er schickt dann ins Leere.
        if (error is not null && on) return new(ChangeResult.Failed, error, what);
        (row.Flow, row.FlowProblem) = (on, null);
        await db.SaveChangesAsync(CancellationToken.None);
        return new(ChangeResult.Done, error is null ? on ? "Eingeschaltet. Die ersten Zahlen stehen nach etwa fünf Minuten hier." : "Ausgeschaltet." : $"Ausgeschaltet, aber am Router steht es noch: {error}", what);
    }

    private static string? Clip(string? text) => text is { Length: > 500 } ? text[..500] : string.IsNullOrEmpty(text) ? null : text;
}
