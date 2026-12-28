using Bastion.Sensors;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>
/// Meldet sich ein überwachtes Gerät nicht mehr, bekommt es selbst einen Alarm (ab 0.76.0 für Server, ab 0.76.1 auch für Clients, bei denen es eingeschaltet ist). Es gelten die Fristen aus Einstellungen, „Ausfälle &amp; Status“: erst Warnung, dann Kritisch.
/// Wer kontrolliert heruntergefahren wurde oder noch nie da war, löst nichts aus. Dasselbe gilt ab 0.76.1 für Netzwerkgeräte, deren Ausfall kein Ping-Check meldet.
/// </summary>
public sealed class ContactAlarms(IServiceScopeFactory scopes, AgentConnectionTracker tracker, OfflineSettings offline, CheckService checks, TimeProvider time, ILogger<ContactAlarms> logger, Topology.Dependencies dependencies) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await RunAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Offline-Alarme nicht ausgewertet"); }
        }
    }

    internal async Task RunAsync(BastionDbContext db, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var open = (await db.CheckAlarms.Where(a => a.CheckId == null && a.EndedUtc == null).ToListAsync(ct)).ToDictionary(a => a.DeviceId);
        var maintained = await CheckService.MaintainedAsync(db, null, now, ct);
        var (behind, lost) = await dependencies.NowAsync(db, ct);
        await QuietAsync(db, behind, open, now, ct);
        var seen = new HashSet<Guid>();
        // Kunden und Standorte in Einrichtung melden nichts. Was noch offen ist, endet damit.
        foreach (var id in await Commissioning.DevicesAsync(db, null, ct))
        {
            seen.Add(id);
            if (open.GetValueOrDefault(id) is { } alarm) (alarm.EndedUtc, alarm.EndReason) = (now, Commissioning.EndReason);
        }
        foreach (var a in await Columns(db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.LastSeenUtc != null)).ToListAsync(ct))
        {
            if (!seen.Add(a.Id)) continue;
            var alarm = open.GetValueOrDefault(a.Id);
            var online = tracker.IsConnected(a.Id);
            if (alarm is null && (online || behind.ContainsKey(a.Id))) continue;
            if (Judge(alarm, a, DeviceState.For(a, online, maintained.Contains(a.Id), now, offline.Current), now) is { } raised) db.CheckAlarms.Add(raised);
        }
        var networks = db.NetworkDevices.Where(d => d.Online == false || db.CheckAlarms.Any(a => a.CheckId == null && a.EndedUtc == null && a.DeviceId == d.Id));
        var measured = await checks.ForNetworkAsync(db, networks, ct);
        foreach (var d in await networks.AsNoTracking().Select(d => new NetworkContact(d.Id, d.Online, d.LastSeenUtc, (d.Ping || d.Snmp || d.Tr064 || d.Ssh || d.Rest || d.Vmware) && d.OfflineMonitoring)).ToListAsync(ct))
        {
            if (!measured.TryGetValue(d.Id, out var own)) continue;
            if (lost.ContainsKey(d.Id) || !seen.Add(d.Id)) continue;
            if (behind.ContainsKey(d.Id) && !open.ContainsKey(d.Id)) continue;
            if (Judge(open.GetValueOrDefault(d.Id), d, own.HasPing || own.Monitor is null, own.Monitor is { } monitor && tracker.IsConnected(monitor), maintained.Contains(d.Id), now) is { } raised) db.CheckAlarms.Add(raised);
        }
        // Hinter dem Router ist alles weg, auch das Gerät, das ihn sonst abfragt. Dann meldet er sich selbst.
        foreach (var (id, since) in lost)
            if (!seen.Contains(id) && seen.Add(id) && !open.ContainsKey(id) && !maintained.Contains(id) && now - since >= offline.Current.WarnAfter) db.CheckAlarms.Add(new() { DeviceId = id, Status = (short)SensorStatus.Error, StartedUtc = since });
        foreach (var (id, alarm) in open) if (!seen.Contains(id)) alarm.EndedUtc = now;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Der Ausfall davor zeigt sich oft erst nach dem der Geräte dahinter. Was in dieser Zeit aufgegangen ist, gehört dazu.</summary>
    private static async Task QuietAsync(BastionDbContext db, IReadOnlyDictionary<Guid, Topology.Dependencies.Blocked> behind, Dictionary<Guid, CheckAlarmEntity> open, DateTimeOffset now, CancellationToken ct)
    {
        if (behind.Count == 0) return;
        var ids = behind.Keys.ToList();
        foreach (var alarm in (await db.CheckAlarms.Where(a => a.CheckId != null && a.EndedUtc == null && ids.Contains(a.DeviceId)).ToListAsync(ct)).Concat(open.Values.Where(a => behind.ContainsKey(a.DeviceId)).ToList()))
        {
            var by = behind[alarm.DeviceId];
            if (alarm.StartedUtc < by.Since - TimeSpan.FromMinutes(10)) continue;
            (alarm.EndedUtc, alarm.EndReason) = (now, Follows(by.By.Name));
            if (alarm.CheckId is null) open.Remove(alarm.DeviceId);
        }
    }

    /// <summary>In der Datenbank ist Platz für 200 Zeichen.</summary>
    internal static string Follows(string name)
    {
        var text = $"Folge des Ausfalls von {name}";
        return text[..Math.Min(200, text.Length)];
    }

    /// <summary>Nur, was <see cref="DeviceState.For"/> braucht. Das Inventar eines Geräts ist groß.</summary>
    internal static IQueryable<AgentEntity> Columns(IQueryable<AgentEntity> agents) => agents.Select(a => new AgentEntity
    {
        Id = a.Id, Hostname = a.Hostname, OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride, LastSeenUtc = a.LastSeenUtc, ShutdownKind = a.ShutdownKind,
        ShutdownUtc = a.ShutdownUtc, OfflineMonitoring = a.OfflineMonitoring, MaintenanceUntilUtc = a.MaintenanceUntilUtc,
    });

    internal static CheckAlarmEntity? Judge(CheckAlarmEntity? alarm, AgentEntity a, DeviceState state, DateTimeOffset now)
    {
        if (state.Key != "offline" || !a.Watched) { if (alarm is not null) alarm.EndedUtc = now; return null; }
        // Wartung und die Frist nach einem Neustart von Bastion öffnen nichts, schließen aber auch nichts.
        if (state.Level == OfflineLevel.None) return null;
        var status = (short)(state.Fault ? SensorStatus.Error : SensorStatus.Warning);
        if (alarm is null) return new() { DeviceId = a.Id, Status = status, StartedUtc = a.LastSeenUtc ?? now };
        if (state.Fault && alarm.Status != status) { alarm.Status = status; alarm.Reopen(); }
        return null;
    }

    /// <param name="Asked">Bastion fragt das Gerät ab und soll einen Ausfall melden.</param>
    internal sealed record NetworkContact(Guid Id, bool? Online, DateTimeOffset? LastSeen, bool Asked);

    /// <param name="elsewhere">Ein Ping-Check meldet den Ausfall, oder niemand überwacht das Gerät.</param>
    /// <param name="measured">Das überwachende Gerät ist da. Ohne das weiß niemand, wie es gerade steht.</param>
    internal static CheckAlarmEntity? Judge(CheckAlarmEntity? alarm, NetworkContact d, bool elsewhere, bool measured, bool maintenance, DateTimeOffset now)
    {
        if (elsewhere || !d.Asked || measured && d.Online != false) { if (alarm is not null) alarm.EndedUtc = now; return null; }
        if (alarm is not null || !measured || maintenance || d.LastSeen is null) return null;
        return new() { DeviceId = d.Id, Status = (short)SensorStatus.Error, StartedUtc = d.LastSeen.Value };
    }

    /// <summary>Warum ein fehlendes Gerät keinen Alarm hat.</summary>
    internal static string Reason(AgentEntity a, DeviceState state, bool maintenance, bool setup = false, string? behind = null) => state.Key switch
    {
        "down" => "Heruntergefahren", "restarting" => "Startet neu", "removed" => "Agent deinstalliert",
        _ => !a.Watched ? "Überwachung ausgeschaltet" : setup ? Commissioning.Label : maintenance ? "In Wartung" : behind ?? "Kein Alarm",
    };
}
