using System.Management;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Services;

/// <summary>Woran sich eine Änderung zeigt. Auslastung und Laufzeit gehören nicht dazu, sie ändern sich ständig.</summary>
/// <param name="Stand">Was in der Liste steht: Knoten, Name, Zustand.</param>
/// <param name="Config">Was die Einzelheiten betrifft: Konfiguration und Snapshots. null = hier nicht zu erkennen.</param>
public sealed record GuestMark(string Stand, string? Config);

/// <summary>
/// Sieht auf einem Hyper-V- oder Proxmox-Host jede Minute nach, ob eine VM oder ein Container neu, weg, umgezogen, gestartet oder beendet ist (ab 0.84.0),
/// und meldet nur Änderungen. Nachgesehen wird sparsam: Proxmox über Dateien im Arbeitsspeicher, Hyper-V über WMI im selben Prozess. Erst wenn sich etwas
/// geändert hat, startet das Programm, das die ganze Liste liefert.
/// </summary>
public sealed class GuestWatch(InventoryCollector inventory, ILogger<GuestWatch> logger, TimeProvider time) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    /// <summary>Geht das sparsame Nachsehen nicht, fragt der Agent nur jedes fünfte Mal richtig.</summary>
    private const int Rarely = 5;
    /// <summary>Einzelheiten je Runde, der Rest kommt eine Minute später.</summary>
    private const int MaxDetails = 10;

    private volatile Func<GuestChangesDto, Task>? _send;
    private Dictionary<string, GuestMark>? _known;
    private Dictionary<string, (long Version, string? Sum)> _sums = [];
    private int _round, _failures, _pause;

    public void Connected(Func<GuestChangesDto, Task> send) => (_send, _pause) = (send, 0);
    public void Disconnected() => _send = null;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Every, time);
        try
        {
            // Eine Runde nach der anderen: Hängt eine Abfrage, wartet die nächste.
            while (await timer.WaitForNextTickAsync(ct))
                if (_send is { } send && Host() is { } kind)
                {
                    if (_pause > 0) { _pause--; continue; }
                    try { await RoundAsync(kind, send); _failures = 0; }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Nach Fehlern immer seltener, höchstens jede Stunde. Ein älterer Server kennt die Meldung gar nicht.
                        if (_failures++ == 0) logger.LogDebug("VMs und Container nicht abgeglichen: {Message}", ex.Message);
                        _pause = Math.Min(60, 1 << Math.Min(6, _failures));
                    }
                }
        }
        catch (OperationCanceledException) { }
    }

    private static string? Host() => DeviceHealth.HyperV() == true ? AgentActions.HyperVList : DeviceHealth.Proxmox() == true ? AgentActions.ProxmoxList : null;

    private async Task RoundAsync(string kind, Func<GuestChangesDto, Task> send)
    {
        var proxmox = kind == AgentActions.ProxmoxList;
        var seen = proxmox ? Proxmox() : HyperV();
        AgentActionResult? list = null;
        if (seen is null)
        {
            if (_round++ % Rarely != 0) return;
            list = await ListAsync(proxmox);
            if (list is not { Ok: true, Output: { } output }) return;
            seen = Marks(kind, output);
        }
        var (changed, details) = Compare(_known, seen);
        if (!changed) return;

        list ??= await ListAsync(proxmox);
        if (list is not { Ok: true, Output: { } json }) return;
        var ids = Marks(kind, json);
        var now = details.Take(MaxDetails).ToList();
        var (more, snapshots) = (new Dictionary<string, string>(), new Dictionary<string, string>());
        foreach (var id in now.Where(ids.ContainsKey))
        {
            var args = proxmox ? new Dictionary<string, string> { ["id"] = id, ["node"] = Node(ids[id]) } : new() { ["id"] = id };
            if ((proxmox ? await ProxmoxActions.DetailAsync(args) : await HyperVActions.DetailAsync(args)) is { Ok: true, Output: { Length: > 0 } detail }) more[id] = detail;
            if (proxmox && await ProxmoxActions.SnapshotsAsync(args) is { Ok: true, Output: { Length: > 0 } found }) snapshots[id] = found;
        }
        inventory.Merge(proxmox ? AgentActions.ProxmoxDetails : AgentActions.HyperVDetails, more, ids.Keys);
        if (proxmox) inventory.Merge(AgentActions.ProxmoxAllSnapshots, snapshots, ids.Keys);
        await send(new GuestChangesDto(kind, json, more, proxmox ? snapshots : null));
        logger.LogDebug("VMs und Container abgeglichen: {Count} gemeldet, {Details} mit Einzelheiten", ids.Count, more.Count);
        // Was für diese Runde zu viel war, gilt weiter als neu.
        foreach (var id in details.Skip(MaxDetails)) if (_known?.GetValueOrDefault(id) is { } old) seen[id] = seen[id] with { Config = old.Config }; else seen.Remove(id);
        _known = seen;
    }

    private static Task<AgentActionResult> ListAsync(bool proxmox) => proxmox ? ProxmoxActions.ListAsync() : HyperVActions.ListAsync();

    /// <summary>
    /// Was hat sich geändert, und zu wem fehlen dadurch Einzelheiten? Beim ersten Mal kommt nur die Liste, die Einzelheiten liefert das Inventar nach dem Start.
    /// </summary>
    internal static (bool Changed, List<string> Details) Compare(Dictionary<string, GuestMark>? known, Dictionary<string, GuestMark> seen)
    {
        if (known is null) return (true, []);
        var details = seen.Where(g => !known.TryGetValue(g.Key, out var old) || g.Value.Config is not null && old.Config is not null && g.Value.Config != old.Config).Select(g => g.Key).Order(StringComparer.Ordinal).ToList();
        return (details.Count > 0 || known.Keys.Any(id => !seen.ContainsKey(id)) || seen.Any(g => known[g.Key].Stand != g.Value.Stand), details);
    }

    /// <summary>Merkmale aus der ganzen Liste, ohne Auslastung und Laufzeit. Der Knoten steht vorn.</summary>
    internal static Dictionary<string, GuestMark> Marks(string kind, string json) => kind == AgentActions.ProxmoxList
        ? (JsonSerializer.Deserialize<List<PveGuestDto>>(json, JsonSerializerOptions.Web) ?? []).DistinctBy(g => g.Id).ToDictionary(g => g.Id, g => new GuestMark($"{g.Node}|{g.Name}|{g.Status}|{g.Lock}|{g.Snapshots}", null))
        : (JsonSerializer.Deserialize<List<VmDto>>(json, JsonSerializerOptions.Web) ?? []).DistinctBy(v => v.Id).ToDictionary(v => v.Id, v => new GuestMark($"|{v.Name}|{v.State}|{v.Checkpoints}", null));

    private static string Node(GuestMark mark) => mark.Stand.Split('|')[0];

    private Dictionary<string, GuestMark>? Proxmox()
    {
        if (ProxmoxFiles.Read() is not { } guests) return null;
        // Die Konfiguration liest der Agent nur neu, wenn Proxmox eine neue Fassung nennt.
        var sums = guests.ToDictionary(g => g.Id, g => _sums.TryGetValue(g.Id, out var old) && old.Version == g.Version && old.Sum is not null ? old : (g.Version, ProxmoxFiles.Config(g.Node, g.Id)?.Sum));
        _sums = sums;
        return guests.ToDictionary(g => g.Id, g => new GuestMark($"{g.Node}|{g.Version}|{g.Status}", sums[g.Id].Sum));
    }

    private static Dictionary<string, GuestMark>? HyperV()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try { return ReadHyperV(); }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static Dictionary<string, GuestMark> ReadHyperV()
    {
        var checkpoints = Query("SELECT InstanceID, VirtualSystemIdentifier, ElementName FROM Msvm_VirtualSystemSettingData WHERE VirtualSystemType LIKE 'Microsoft:Hyper-V:Snapshot%'",
                o => (Vm: o.Text("VirtualSystemIdentifier") ?? "", Id: $"{o.Text("InstanceID")} {o.Text("ElementName")}")).ToLookup(c => c.Vm, c => c.Id, StringComparer.OrdinalIgnoreCase);
        // Der Host selbst steht mit seinem Rechnernamen dabei, jede VM mit ihrer Kennung.
        return Query("SELECT Name, ElementName, EnabledState FROM Msvm_ComputerSystem", o => (Id: o.Text("Name"), Name: o.Text("ElementName"), State: o.Text("EnabledState")))
            .Where(v => Guid.TryParse(v.Id, out _)).DistinctBy(v => v.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(v => Guid.Parse(v.Id!).ToString("D"), v => new GuestMark($"|{v.Name}|{v.State}", $"{v.Name}|{string.Join('|', checkpoints[v.Id!].Order(StringComparer.Ordinal))}"));
    }

    [SupportedOSPlatform("windows")]
    private static List<T> Query<T>(string wql, Func<ManagementBaseObject, T> read)
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\virtualization\v2"), new ObjectQuery(wql), new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(20) });
        using var found = searcher.Get();
        var result = new List<T>();
        foreach (var o in found) using (o) result.Add(read(o));
        return result;
    }
}
