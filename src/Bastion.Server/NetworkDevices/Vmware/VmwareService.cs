using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.ServerRoles.Services;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.Vmware;

using Row = Dictionary<string, object?>;

/// <summary>ESXi-Hosts und vCenter (ab 0.105.0): lesen, speichern, anzeigen und steuern. Gelesen wird mit den übrigen Netzwerkgeräten, siehe <see cref="NetworkDeviceMonitor"/>.</summary>
public sealed class VmwareService(VimClient client, VimActions actions, AgentConnectionTracker tracker, IServiceProvider services, TimeProvider time, ILogger<VmwareService> logger)
{
    public const string Mark = "VMware: ";

    // ---- Lesen ----
    /// <summary>Für die regelmäßige Abfrage, in derselben Form wie über SSH.</summary>
    public async Task<SshOutcome> ReadAsync(NetworkDeviceEntity device, bool manual, CancellationToken ct)
    {
        ServiceStateDto? before;
        await using (var scope = services.CreateAsyncScope()) before = await LoadAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), device.Id, ct) is (var last, _) ? last : null;
        var (state, answer) = await VimReader.ReadAsync(calls => client.RunAsync(device, calls, ct, manual: manual), before, time.GetUtcNow());
        return Outcome(state, answer, time.GetUtcNow());
    }

    /// <summary>„Verbindung testen“ im Dialog.</summary>
    public async Task<SshOutcome> TestAsync(Guid agent, string host, RestAccess access, CancellationToken ct)
    {
        var (state, answer) = await VimReader.ReadAsync(calls => client.AskAsync(agent, host, access, calls, ct), null, time.GetUtcNow());
        return Outcome(state, answer, time.GetUtcNow());
    }

    private static SshOutcome Outcome(ServiceStateDto? state, VimAnswer answer, DateTimeOffset now) => new(
        new(state is null && answer.State == SshStates.Ok ? SshStates.Failed : answer.State, answer.Problem ?? "", answer.Ip, answer.Certificate, null, []), state is null ? null : Reading(state, now), Mark);

    /// <summary>Was die Seite des Netzwerkgeräts und seine Checks brauchen.</summary>
    internal static SshReading Reading(ServiceStateDto state, DateTimeOffset now)
    {
        var f = state.Facts;
        string? T(string key) => InsightBuilder.Text(f, key) is { Length: > 0 } text ? text : null;
        List<Row> Rows(string table) => state.Tables.GetValueOrDefault(table) ?? [];
        var host = Rows("hosts") is [var only] && f.GetValueOrDefault("vcenter") is false ? only : null;
        var name = host is null ? T("product") : InsightBuilder.Text(host, "title");
        var ram = host is null ? null : InsightBuilder.Number(host, "ram");
        var load = new DeviceLoadDto(host is null ? null : InsightBuilder.Number(host, "cpu"), ram is null || InsightBuilder.Number(host!, "memory") is not { } used ? null : (long)(ram.Value * used / 100), (long?)ram, null,
            [.. Rows("stores").Where(s => InsightBuilder.Number(s, "size") > 0).Select(s => new VolumeDto(InsightBuilder.Text(s, "title"), (long)InsightBuilder.Number(s, "size")!, (long)(InsightBuilder.Number(s, "free") ?? 0)))],
            [.. Rows("hardware").Select(h => (Row: h, Kind: InsightBuilder.Text(h, "kind") switch { "Lüfter" => "fan", "Strom" => "power", "Datenträger" => "disk", _ => "" })).Where(h => h.Kind.Length > 0 && InsightBuilder.Text(h.Row, "tone").Length > 0)
                .Select(h => new DevicePartDto(h.Kind, InsightBuilder.Text(h.Row, "title"), InsightBuilder.Text(h.Row, "state"), InsightBuilder.Text(h.Row, "tone")))]);
        var version = string.Join(" ", new[] { T("version"), T("build") is { } build ? $"({build})" : null }.Where(x => x is not null));
        return new(new("vmware", T("model") ?? T("product"), version, T("serial")), new(name, string.Join(" ", new[] { T("product"), version }), InsightBuilder.Time(f, "since") is { } since ? Math.Max(0, (long)(now - since).TotalSeconds) : null, null, null, null, now), null, load, Vmware: state);
    }

    /// <summary>Warum Starten, Stoppen und Snapshots nicht gehen.</summary>
    internal static string OnlyReading(ServiceStateDto state) => state.Facts.GetValueOrDefault("free") is true ? "Der kostenlose ESXi lässt über seine Schnittstelle nur Ansehen zu."
        : state.Facts.GetValueOrDefault("canChange") is false ? "Starten, Stoppen und Snapshots fehlen noch: Der Benutzer darf nur ansehen. Gib ihm eine Rolle mit Rechten auf VMs und Snapshots." : "Ob Starten, Stoppen und Snapshots gehen, sagt das Gerät nicht.";

    // ---- Speichern ----
    public static async Task<(ServiceStateDto State, DateTimeOffset At)?> LoadAsync(BastionDbContext db, Guid device, CancellationToken ct)
        => await db.Vmwares.AsNoTracking().Where(v => v.DeviceId == device).Select(v => new { v.DataJson, v.AtUtc }).FirstOrDefaultAsync(ct) is { } row && ServiceStore.Read(row.DataJson) is { } state ? (state, row.AtUtc ?? DateTimeOffset.UnixEpoch) : null;

    /// <summary>Übernimmt eine Abfrage. Speichern muss der Aufrufer.</summary>
    public static async Task StoreAsync(BastionDbContext db, Guid device, ServiceStateDto state, DateTimeOffset now, CancellationToken ct)
    {
        var row = await db.Vmwares.FirstOrDefaultAsync(v => v.DeviceId == device, ct);
        if (row is null) db.Vmwares.Add(row = new() { DeviceId = device });
        // Was diesmal nicht zu lesen war, bleibt vom letzten Mal stehen.
        row.DataJson = ServiceStore.Keep(row.DataJson, ServiceStore.Normalize(ServerServices.Vmware, ServiceStore.Write(state)));
        (row.AtUtc, row.VCenter, row.Version) = (now, state.Facts.GetValueOrDefault("vcenter") is true, InsightBuilder.Text(state.Facts, "version") is var v && v.Length > 64 ? v[..64] : v);
    }

    /// <summary>Jetzt neu lesen und speichern.</summary>
    /// <returns>Fehlertext oder null.</returns>
    public async Task<string?> RefreshAsync(BastionDbContext db, NetworkDeviceEntity device, CancellationToken ct)
    {
        var outcome = await ReadAsync(device, manual: true, ct);
        if (outcome.Reading?.Vmware is not { } state) return outcome.Problem;
        await StoreAsync(db, device.Id, state, time.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        await db.NetworkDevices.Where(d => d.Id == device.Id && d.Problem != null && d.Problem.StartsWith(Mark)).ExecuteUpdateAsync(s => s.SetProperty(d => d.Problem, (string?)null), ct);
        return null;
    }

    // ---- vCenter und Host gehören zusammen ----
    /// <summary>Das vCenter, das diesen Host verwaltet, wenn auch Bastion es abfragt.</summary>
    public static async Task<(NetworkDeviceEntity Device, ServiceStateDto State)?> ManagerAsync(BastionDbContext db, NetworkDeviceEntity host, ServiceStateDto state, CancellationToken ct)
    {
        if (state.Facts.GetValueOrDefault("vcenter") is not false || InsightBuilder.Text(state.Facts, "uuid") is not { Length: > 0 } uuid) return null;
        foreach (var row in await db.Vmwares.AsNoTracking().Where(v => v.VCenter && v.DeviceId != host.Id && v.Device!.CustomerId == host.CustomerId && v.Device.Vmware && v.DataJson != null && v.DataJson.Contains(uuid)).Include(v => v.Device).ToListAsync(ct))
            if (ServiceStore.Read(row.DataJson) is { } other && other.Tables.GetValueOrDefault("hosts")?.Any(h => InsightBuilder.Text(h, "uuid") == uuid) == true) return (row.Device!, other);
        return null;
    }

    /// <summary>Alles für die Seite und die API.</summary>
    public async Task<(JsonObject Node, ServiceStateDto State)?> ViewAsync(BastionDbContext db, NetworkDeviceEntity device, bool live, CancellationToken ct)
    {
        if (await LoadAsync(db, device.Id, ct) is not (var state, var at)) return null;
        await JoinAsync(db, device, state, ct);
        (state.Facts["monitor"], state.Facts["login"], state.Facts["every"], state.Facts["certificate"]) = (device.Monitor?.Hostname, device.VmwareUser, device.AutoRefresh ? (long)device.RefreshMinutes : 0L, device.VmwareCertificate);
        return (await services.GetRequiredService<ServiceView>().BuildAsync(db, ServerServices.Vmware, state, at, live, device.CustomerId, device.SiteId, ct), state);
    }

    /// <summary>Hängt der Host an einem vCenter, das Bastion kennt, gelten dessen Alarme. Bestätigt wird dann auch dort.</summary>
    public async Task JoinAsync(BastionDbContext db, NetworkDeviceEntity device, ServiceStateDto state, CancellationToken ct)
    {
        if (await ManagerAsync(db, device, state, ct) is not (var center, var theirs)) return;
        var uuid = InsightBuilder.Text(state.Facts, "uuid");
        var vms = (state.Tables.GetValueOrDefault("vms") ?? []).ToLookup(v => InsightBuilder.Text(v, "title"), v => v.GetValueOrDefault("id"));
        var stores = (state.Tables.GetValueOrDefault("stores") ?? []).ToLookup(v => InsightBuilder.Text(v, "title"), v => v.GetValueOrDefault("id"));
        state.Tables["alarms"] = [.. (theirs.Tables.GetValueOrDefault("alarms") ?? []).Where(a => InsightBuilder.Text(a, "uuids").Split(',').Contains(uuid)).Select(a =>
        {
            var (row, name) = (new Row(a) { ["via"] = center.Id.ToString() }, InsightBuilder.Text(a, "target"));
            row["goId"] = InsightBuilder.Text(a, "goTable") switch { "vms" => vms[name].FirstOrDefault(), "stores" => stores[name].FirstOrDefault(), _ => null };
            return row;
        })];
        (state.Facts["center"], state.Facts["centerId"]) = (center.Name, center.Id.ToString());
    }

    // ---- Ändern ----
    public async Task<VimOutcome> RunAsync(BastionDbContext db, NetworkDeviceEntity device, ServiceOp op, IReadOnlyList<string> ids, IReadOnlyDictionary<string, string> values, ServiceStateDto state, string user, CancellationToken ct)
    {
        if (op.Table != "alarms")
        {
            var outcome = await actions.RunAsync(device, op, ids, values, state, user, ct);
            await AfterAsync(db, device, ct);
            return outcome;
        }
        var rows = (state.Tables.GetValueOrDefault("alarms") ?? []).Where(r => ids.Contains(InsightBuilder.Text(r, "id"))).ToList();
        if (rows.Count == 0) return new(false, "Diese Alarme stehen nicht mehr an.");
        // Alarme aus dem vCenter gelten dort, auch wenn jemand sie auf der Seite des Hosts sieht.
        if (rows.Any(r => InsightBuilder.Text(r, "via").Length > 0) && await ManagerAsync(db, device, state, ct) is (var center, var theirs))
        {
            var outcome = await actions.RunAsync(center, op, ids, values, theirs, user, ct);
            await AfterAsync(db, center, ct);
            return outcome;
        }
        if (state.Facts.GetValueOrDefault("vcenter") is true)
        {
            var outcome = await actions.RunAsync(device, op, ids, values, state, user, ct);
            await AfterAsync(db, device, ct);
            return outcome;
        }
        if (op.Key != "alarm.ack" || await db.Vmwares.FirstOrDefaultAsync(v => v.DeviceId == device.Id, ct) is not { } own || ServiceStore.Read(own.DataJson) is not { } stored) return new(false, "Das geht nur bei Alarmen aus einem vCenter.");
        foreach (var row in (stored.Tables.GetValueOrDefault("alarms") ?? []).Where(r => ids.Contains(InsightBuilder.Text(r, "id")))) (row["ackKey"], row["open"], row["acked"]) = (1L, "Bestätigt", VimReader.Acked(user, time.GetUtcNow().ToUnixTimeMilliseconds()));
        own.DataJson = ServiceStore.Write(stored);
        await db.SaveChangesAsync(ct);
        return new(true, rows.Count == 1 ? "Bestätigt." : $"{rows.Count} Alarme bestätigt.");
    }

    private async Task AfterAsync(BastionDbContext db, NetworkDeviceEntity device, CancellationToken ct)
    {
        if (await RefreshAsync(db, device, ct) is { } problem) logger.LogInformation("VMware {Name}: nach der Änderung nicht lesbar, {Problem}", device.Name, problem);
    }

    /// <summary>Kann Bastion gerade fragen?</summary>
    public bool Reachable(NetworkDeviceEntity device) => device is { Vmware: true, MonitorId: { } agent } && tracker.IsConnected(agent);
}
