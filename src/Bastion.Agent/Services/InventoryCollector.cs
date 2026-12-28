using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Services;

/// <summary>Sammelt das Basis-Inventar des Geräts.</summary>
public sealed class InventoryCollector(IPlatformInfo platform, ILogger<InventoryCollector> logger, Bastion.Agent.Actions.LogBuffer? log = null,
    Bastion.Agent.Actions.UpdateManager? updates = null, Bastion.Agent.Updates.ExtensionInstaller? extensions = null,
    Bastion.Agent.Updates.PackageSetup? packages = null)
{
    public static string AgentVersion { get; } =
        typeof(InventoryCollector).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? "0.0.0";

    /// <summary>Ergebnis des letzten Laufs, für das Agent-Fenster (ab 0.53.0).</summary>
    public InventoryDto? Last { get; private set; }
    public DateTimeOffset? LastUtc { get; private set; }

    public InventoryDto Collect(bool fresh = false)
    {
        if (fresh)
        {
            _slow.Clear();
            log?.Settle();
        }
        var result = CollectAll();
        if (result.Incomplete is { } gaps) logger.LogInformation("Inventar unvollständig, nicht alles hat geantwortet: {Areas}", string.Join(", ", gaps));
        // Wiederherstellungsschlüssel bleiben nicht im Speicher und erreichen nie das Agent-Fenster.
        (Last, LastUtc) = (result with { BitLocker = null }, DateTimeOffset.UtcNow);
        return result;
    }

    /// <summary>
    /// Nur, was sofort da ist (ab 0.78.0): gleich nach dem Verbinden, damit der Server Version und Netzwerk kennt, während das vollständige Inventar
    /// noch wartet, und beim Herunterfahren. Mit <paramref name="software"/> auch Programme und Benutzer, soweit sie bis zum Ablauf fertig sind.
    /// </summary>
    public InventoryDto Quick(bool software = false, CancellationToken stop = default)
    {
        var gaps = new List<string>();
        T Part<T>(string section, Func<T> query)
        {
            var (value, gap) = Gaps.Watch(query);
            if (gap) gaps.Add(section);
            return value;
        }
        var result = Part(InventorySections.Details, Basics) with
        {
            Drives = Part(InventorySections.Drives, () => Safe<IReadOnlyList<DriveDto>?>(DriveCollector.Collect, null, "Laufwerke")),
            Network = Safe<IReadOnlyList<NetworkAdapterDto>?>(NetworkCollector.Collect, null, "Netzwerkkarten"),
        };
        if (software && !stop.IsCancellationRequested) result = result with { Software = Part(AgentActions.Software, () => Safe(Bastion.Agent.Actions.SoftwareActions.Collect, null, "Software")) };
        if (software && !stop.IsCancellationRequested) result = result with { Users = Part(AgentActions.LocalUsers, () => Safe(Bastion.Agent.Actions.LocalUserActions.Collect, null, "Benutzer")) };
        return result with { Incomplete = gaps.Count > 0 ? gaps : null };
    }

    /// <summary>
    /// Ein Teil für die Karten am Gerät (ab 0.84.0), siehe <see cref="LiveSections"/>. Null = unbekannter Teil. Die Hardware kommt dabei nie ganz, deshalb
    /// steht sie unter den Lücken: Der Server füllt den Rest aus dem gespeicherten Stand auf.
    /// </summary>
    public InventoryDto? Section(string name)
    {
        if (!LiveSections.All.Contains(name)) return null;
        var gaps = new HashSet<string>();
        T Part<T>(string section, Func<T> query)
        {
            var (value, gap) = Gaps.Watch(query);
            if (gap) gaps.Add(section);
            return value;
        }
        var result = Part(InventorySections.Details, Basics);
        if (name is LiveSections.Drives) result = result with { Details = null, Drives = Part(InventorySections.Drives, () => Safe<IReadOnlyList<DriveDto>?>(DriveCollector.Collect, null, "Laufwerke")) };
        if (name is LiveSections.Status) result = result with { Health = Part(InventorySections.Security, () => Safe<AgentHealthDto?>(() => Health(Safe(Bastion.Agent.Actions.ServiceActions.Collect, null, "Dienste")), null, "Zustand")) };
        if (name is LiveSections.Memory or LiveSections.Monitors) result = result with { Details = null };
        if (name is LiveSections.Network) result = result with { Network = Safe<IReadOnlyList<NetworkAdapterDto>?>(NetworkCollector.Collect, null, "Netzwerkkarten") };
        if (name is LiveSections.Network or LiveSections.Hardware or LiveSections.Memory or LiveSections.Monitors)
        {
            result = result with { Hardware = Safe(() => HardwareCollector.Collect(name is LiveSections.Hardware, name is LiveSections.Network, name is LiveSections.Memory, name is LiveSections.Monitors), null, "Hardware") };
            gaps.Add(InventorySections.Hardware);
        }
        return result with { Incomplete = [.. gaps], Sync = new(new Dictionary<string, string>(), InventoryReasons.Section) };
    }

    /// <summary>Ein einzelner Bereich, den der Agent von sich aus meldet, etwa nach einem neuen Fund (ab 0.106.0).</summary>
    internal InventoryDto Area(string kind, string json)
    {
        var (basics, gap) = Gaps.Watch(Basics);
        return basics with { Details = null, Snapshots = new Dictionary<string, string> { [kind] = json }, Incomplete = gap ? [InventorySections.Details] : null, Sync = new(new Dictionary<string, string>(), InventoryReasons.Section) };
    }

    /// <summary>So oft hintereinander gilt ein Bereich als vorübergehend unvollständig. Danach ist es auf diesem Gerät eben so, und der Server nimmt, was da ist.</summary>
    internal const int MaxGaps = 3;
    private readonly Dictionary<string, int> _gaps = [];

    /// <summary>Zuletzt hat etwas nicht geantwortet, was sonst antwortet (ab 0.80.1): bald noch einmal sammeln statt erst zur gewohnten Zeit.</summary>
    public bool Unfinished { get; private set; }

    /// <summary>Welche Bereiche der Server nicht für bare Münze nehmen soll. Angaben und Hardware setzt er Feld für Feld zusammen, dort gilt es immer.</summary>
    /// <param name="found">Bereiche mit Lücken aus diesem Lauf.</param>
    internal List<string> Doubtful(IReadOnlyCollection<string> found)
    {
        foreach (var done in _gaps.Keys.Where(k => !found.Contains(k)).ToList()) _gaps.Remove(done);
        foreach (var section in found) _gaps[section] = _gaps.GetValueOrDefault(section) + 1;
        Unfinished = _gaps.Values.Any(n => n <= MaxGaps);
        return found.Where(s => _gaps[s] <= MaxGaps || s is InventorySections.Details or InventorySections.Hardware).ToList();
    }

    /// <summary>Prüfsumme je Bereich, siehe <see cref="InventorySyncDto"/>. Zustand und BitLocker kommen immer, der Server rechnet sie bei jedem Inventar neu ein.</summary>
    internal static Dictionary<string, string> Sums(InventoryDto data)
    {
        var sums = new Dictionary<string, string>();
        void Add<T>(string section, T? value) where T : class { if (value is not null) sums[section] = Sum(JsonSerializer.SerializeToUtf8Bytes(value, CleanTextConverter.Web)); }
        Add(InventorySections.Drives, data.Drives);
        Add(InventorySections.Network, data.Network);
        Add(InventorySections.Hardware, data.Hardware);
        Add(AgentActions.Software, data.Software);
        Add(AgentActions.Services, data.Services);
        Add(AgentActions.LocalUsers, data.Users);
        Add(AgentActions.Roles, data.Roles);
        foreach (var (kind, json) in data.Snapshots ?? new Dictionary<string, string>()) sums[kind] = Sum(System.Text.Encoding.UTF8.GetBytes(json));
        return sums;
        static string Sum(byte[] bytes) => Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(bytes), 0, 18);
    }

    /// <summary>Lässt weg, was der Server schon hat.</summary>
    internal static InventoryDto Only(InventoryDto data, IReadOnlyCollection<string> needed) => data with
    {
        Drives = needed.Contains(InventorySections.Drives) ? data.Drives : null,
        Network = needed.Contains(InventorySections.Network) ? data.Network : null,
        Hardware = needed.Contains(InventorySections.Hardware) ? data.Hardware : null,
        Software = needed.Contains(AgentActions.Software) ? data.Software : null,
        Services = needed.Contains(AgentActions.Services) ? data.Services : null,
        Users = needed.Contains(AgentActions.LocalUsers) ? data.Users : null,
        Roles = needed.Contains(AgentActions.Roles) ? data.Roles : null,
        Snapshots = data.Snapshots?.Where(s => needed.Contains(s.Key)).ToDictionary(),
    };

    private InventoryDto Basics() => new(
        Hostname: Environment.MachineName,
        OsPlatform: platform.OsPlatform,
        OsDescription: Safe(platform.GetOsDescription, RuntimeInformation.OSDescription),
        OsVersion: Safe(platform.GetOsVersion, Environment.OSVersion.VersionString),
        Architecture: RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
        CpuModel: Safe(platform.GetCpuModel, "Unbekannt"),
        CpuCores: Environment.ProcessorCount,
        TotalMemoryBytes: Safe(platform.GetTotalMemoryBytes, 0L),
        AgentVersion: AgentVersion,
        RuntimeIdentifier: RuntimeInformation.RuntimeIdentifier,
        Details: Safe<SystemDetailsDto?>(platform.GetDetails, null, "Systemangaben"));

    private InventoryDto CollectAll()
    {
        // Jeder Lauf sammelt neu: Was beim letzten Mal fehlschlug und jetzt klappt, ist erledigt.
        log?.Resolve(nameof(InventoryCollector));
        Exception? failed = null;
        var bitLocker = Safe<(IReadOnlyList<BitLockerVolumeDto>? Volumes, BitLockerIssueDto? Issue)>(() => BitLockerCollector.Collect(ex => failed = ex), default, "BitLocker");
        if (failed is null) _silent.TryRemove(BitLockerDrives, out _);
        else if (!Later(BitLockerDrives, failed, booted: true)) logger.LogWarning("BitLocker nicht ausgelesen: {Message}", Gaps.Reason(failed));
        var gaps = new HashSet<string>();
        T Part<T>(string section, Func<T> query)
        {
            var (value, gap) = Gaps.Watch(query);
            if (gap) gaps.Add(section);
            return value;
        }
        var snapshots = Safe<(IReadOnlyDictionary<string, string>? Found, IReadOnlyDictionary<string, string>? Failed)>(() => Snapshots(gaps), default);
        var result = Part(InventorySections.Details, Basics) with
        {
            Drives = Part(InventorySections.Drives, () => Safe<IReadOnlyList<DriveDto>?>(DriveCollector.Collect, null, "Laufwerke")),
            Network = Safe<IReadOnlyList<NetworkAdapterDto>?>(NetworkCollector.Collect, null, "Netzwerkkarten"),
            Software = Part(AgentActions.Software, () => Safe(Bastion.Agent.Actions.SoftwareActions.Collect, null, "Software")),
            Services = Part(AgentActions.Services, () => Safe(Bastion.Agent.Actions.ServiceActions.Collect, null, "Dienste")),
            Hardware = Part(InventorySections.Hardware, () => Safe(() => HardwareCollector.Collect(), null, "Hardware")),
            Users = Part(AgentActions.LocalUsers, () => Safe(Bastion.Agent.Actions.LocalUserActions.Collect, null, "Benutzer")),
            Roles = Safe(Bastion.Agent.Actions.RolesActions.Collect, null, "Rollen"),
            Snapshots = snapshots.Found,
            SnapshotErrors = snapshots.Failed,
            BitLocker = bitLocker.Volumes,
            BitLockerIssue = bitLocker.Issue,
        };
        // Zuletzt, damit der Zustand auch Fehler aus diesem Lauf enthält.
        result = result with { Health = Part(InventorySections.Security, () => Safe<AgentHealthDto?>(() => Health(result.Services), null, "Zustand")) };
        return result with { Incomplete = Doubtful(gaps) is { Count: > 0 } doubtful ? doubtful : null };
    }

    /// <summary>Stand der Reiter, die es nur auf manchen Geräten gibt (ab 0.46.0), damit der Server sie auch offline zeigen kann.</summary>
    private (IReadOnlyDictionary<string, string> Found, IReadOnlyDictionary<string, string> Failed) Snapshots(HashSet<string> gaps)
    {
        Platform.Inventory.SystemInventory.Again = kind => _again[kind] = true;
        Platform.Inventory.SystemInventory.Fresh = (kind, json) => { if (_slow.ContainsKey(kind)) _slow[kind] = (DateTime.UtcNow, new(true, "", json)); };
        Platform.Inventory.SystemInventory.Notice = (what, why) =>
        {
            if (OperatingSystem.IsWindows() && Gaps.JustBooted(Environment.TickCount64) && why.StartsWith(Platform.Inventory.WindowsSystem.Refused, StringComparison.Ordinal)) Booting(what, why);
            else logger.LogWarning("{Name} nicht abgefragt: {Message}", what, why);
        };
        var failed = new Dictionary<string, string>();
        var result = new Dictionary<string, string>();
        void Add(string kind, bool? present, Func<AgentActionResult?> query)
        {
            if (present != true) return;
            var name = AgentActions.SystemTitle(kind) ?? AdKinds.Title(kind) ?? ServerServices.OfKind(kind)?.Title ?? kind.Split('.')[0];
            var max = kind.StartsWith(ServerServices.Prefix, StringComparison.Ordinal) ? ServerServices.MaxChars : AdKinds.MaxChars(kind);
            AgentActionResult? r = null;
            try
            {
                (r, var gap) = Gaps.Watch(query);
                if (gap) gaps.Add(kind);
            }
            catch (Exception ex) when (OperatingSystem.IsWindows() && Gaps.Early(ex, Environment.TickCount64))
            {
                // Der Server behält den vorigen Stand, und der Agent fragt bald noch einmal.
                Booting(name, Gaps.Reason(ex));
                gaps.Add(kind);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "{Name} nicht abgefragt", name);
                failed[kind] = Reason(ex.Message);
            }
            if (r is { Ok: false }) failed[kind] = Reason(r.Message);
            if (r is { Ok: true, Output: { } large } && large.Length > max) failed[kind] = "Es sind zu viele Einträge, um sie zu speichern.";
            if (r is { Ok: false }) logger.LogWarning("{Name} nicht abgefragt: {Message}", name, r.Message);
            if (r is { Ok: true, Output: { Length: > 0 } output } && output.Length <= max) result[kind] = output;
        }
        Add(AgentActions.HyperVList, Safe(DeviceHealth.HyperV, null), () => Bastion.Agent.Actions.HyperVActions.ListAsync().GetAwaiter().GetResult());
        Add(AgentActions.DockerList, Safe(DeviceHealth.Docker, null), () => Bastion.Agent.Actions.DockerActions.ListAsync().GetAwaiter().GetResult());
        Add(AgentActions.ProxmoxList, Safe(DeviceHealth.Proxmox, null), () => Bastion.Agent.Actions.ProxmoxActions.ListAsync().GetAwaiter().GetResult());
        if (OperatingSystem.IsWindows())
            Add(AgentActions.TerminalSessions, Safe(DeviceHealth.TerminalServer, null), Bastion.Agent.Actions.TerminalSessionActions.List);
        Add(AgentActions.Firewall, Safe(Bastion.Agent.Actions.FirewallActions.Kind, null) is not null, Bastion.Agent.Actions.FirewallActions.List);
        Add(AgentActions.Autostart, true, () => Bastion.Agent.Actions.Autostart.AutostartActions.ListAsync().GetAwaiter().GetResult());
        Add(AgentActions.Updates, updates is not null, () => updates!.Snapshot());
        // Active Directory, Gruppenrichtlinien und Entra Connect (ab 0.103.0). Was live gelesen wurde, ersetzt hier den gemerkten Stand.
        ActiveDirectory.AdReader.Fresh = (kind, fresh) => _slow[kind] = (DateTime.UtcNow, fresh);
        if (OperatingSystem.IsWindows())
            foreach (var kind in AdKinds.All)
                Add(kind, true, () => Slow(kind, kind is AdKinds.Policies ? 4 : kind is AdKinds.Deleted or AdKinds.GpoResult ? 2 : 1, () => ActiveDirectory.AdReader.StateAsync(kind).GetAwaiter().GetResult()));
        // Reiter „System“ (ab 0.78.0).
        foreach (var kind in AgentActions.SystemKinds)
            Add(kind, true, () => Slow(kind, kind is AgentActions.SystemDrivers ? 12 : kind is AgentActions.SystemEvents or AgentActions.SystemCertificates ? 1 : SystemAreas.Find(kind)?.Hours ?? 0, () => Platform.Inventory.SystemInventory.Collect(kind) is { } json ? new(true, "", json) : null));
        // Reiter „Serverrollen“ (ab 0.105.0).
        Bastion.Agent.Roles.RoleServices.Log = (level, text) => logger.Log(level, "Serverrollen: {Text}", text);
        foreach (var role in Bastion.Agent.Roles.RoleServices.Present()) Add(role.Service.Kind, true, () => Slow(role.Service.Kind, role.Service.Hours, () => Bastion.Agent.Roles.RoleServices.Collect(role)));
        // Einzelheiten zu jeder VM und jedem Container: bei vielen eine Abfrage je Eintrag, deshalb nicht jede Stunde.
        Details(AgentActions.HyperVList, AgentActions.HyperVDetails, (VmDto v) => (v.Id, new() { ["id"] = v.Id }), Bastion.Agent.Actions.HyperVActions.DetailAsync);
        Details(AgentActions.DockerList, AgentActions.DockerDetails, (ContainerDto c) => (c.Id, new() { ["id"] = c.Id }), Bastion.Agent.Actions.DockerActions.DetailAsync);
        Details(AgentActions.ProxmoxList, AgentActions.ProxmoxDetails, (PveGuestDto g) => (g.Id, new() { ["id"] = g.Id, ["node"] = g.Node }), Bastion.Agent.Actions.ProxmoxActions.DetailAsync);
        Details(AgentActions.ProxmoxList, AgentActions.ProxmoxAllSnapshots, (PveGuestDto g) => (g.Id, new() { ["id"] = g.Id, ["node"] = g.Node }), Bastion.Agent.Actions.ProxmoxActions.SnapshotsAsync);
        void Details<T>(string list, string kind, Func<T, (string Id, Dictionary<string, string> Args)> entry, Func<IReadOnlyDictionary<string, string>, Task<AgentActionResult>> query)
        {
            if (!result.TryGetValue(list, out var json)) return;
            Add(kind, true, () => Slow(kind, 6, () =>
            {
                var all = new Dictionary<string, JsonElement>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                foreach (var item in JsonSerializer.Deserialize<List<T>>(json, JsonSerializerOptions.Web) ?? [])
                {
                    if (clock.Elapsed > MaxDetailTime) { logger.LogDebug("{Kind}: nach {Seconds:0} s bei {Count} Einträgen aufgehört", kind, clock.Elapsed.TotalSeconds, all.Count); break; }
                    var (id, args) = entry(item);
                    if (Safe(() => query(args).GetAwaiter().GetResult(), null, kind.Split('.')[0]) is { Ok: true, Output: { Length: > 0 } output }) all[id] = JsonDocument.Parse(output).RootElement;
                    else Gaps.Note();
                }
                return new(true, "", JsonSerializer.Serialize(all, JsonSerializerOptions.Web));
            }));
        }
        return (result, failed);
    }

    private static string Reason(string message) => CleanText.Of(message.ReplaceLineEndings(" ")) is { } text ? text.Length > 300 ? text[..300] + "…" : text : "";

    private static readonly TimeSpan MaxDetailTime = TimeSpan.FromSeconds(90);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, AgentActionResult? Result)> _slow = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _again = new();

    /// <summary>Was lange dauert oder sich selten ändert, liest der Agent höchstens alle <paramref name="hours"/> Stunden neu, auf Knopfdruck und beim Start sofort.</summary>
    private AgentActionResult? Slow(string kind, int hours, Func<AgentActionResult?> query)
    {
        // Etwas kürzer als volle Stunden, sonst rutscht es bei stündlichem Inventar immer um einen Lauf weiter.
        if (hours > 0 && _slow.TryGetValue(kind, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromHours(hours) - TimeSpan.FromMinutes(5)) return known.Result;
        _again.TryRemove(kind, out _);
        var result = query();
        if (hours > 0 && !_again.ContainsKey(kind) && !Gaps.Noted) _slow[kind] = (DateTime.UtcNow, result);
        return result;
    }

    /// <summary>
    /// Neue oder geänderte Einzelheiten aus <see cref="GuestWatch"/> übernehmen. Sonst käme mit dem nächsten Inventar wieder der ältere Stand ohne sie.
    /// </summary>
    internal void Merge(string kind, IReadOnlyDictionary<string, string> changed, IReadOnlyCollection<string> present)
    {
        if (!_slow.TryGetValue(kind, out var known) || known.Result is not { Ok: true, Output: { Length: > 0 } output }) return;
        _slow[kind] = known with { Result = known.Result with { Output = GuestDetails.Merge(output, changed, present) } };
    }

    /// <summary>Die eben live geholten Einzelheiten zu einem Eintrag gelten auch für die nächsten Inventare (ab 0.97.0).</summary>
    internal void Put(string kind, string id, string json)
    {
        if (!_slow.TryGetValue(kind, out var known) || known.Result is not { Ok: true, Output: { Length: > 0 } output }) return;
        _slow[kind] = known with { Result = known.Result with { Output = GuestDetails.Put(output, id, json) } };
    }

    private AgentHealthDto Health(IReadOnlyList<ServiceDto>? services)
    {
        var reasons = Safe(DeviceHealth.RebootReasons, (IReadOnlyList<string>?)null);
        var counts = updates is null ? ((int?)null, (int?)null) : Safe(updates.Counts, ((int?)null, (int?)null));
        return new AgentHealthDto(
            WindowsUpdate: Safe(DeviceHealth.WindowsUpdateMode, null),
            RebootPending: reasons is null ? null : reasons.Count > 0,
            RebootReasons: reasons,
            Problems: log?.RecurringProblems() ?? [],
            HyperV: Safe(DeviceHealth.HyperV, null),
            Server: Safe(DeviceHealth.IsServer, null),
            Docker: Safe(DeviceHealth.Docker, null),
            Proxmox: Safe(DeviceHealth.Proxmox, null),
            TerminalServer: Safe(DeviceHealth.TerminalServer, null),
            OsUpdates: counts.Item1,
            AppUpdates: counts.Item2,
            AppUpdateList: updates is null ? null : Safe(updates.AppUpdateList, (IReadOnlyList<AppVersionDto>?)null),
            OsUpdateList: updates is null ? null : Safe(updates.OsUpdateList, (IReadOnlyList<UpdateDto>?)null),
            OptionalUpdates: updates is null ? null : Safe(updates.OptionalUpdateList, (IReadOnlyList<UpdateDto>?)null),
            Security: Safe(() => SecurityCollector.Collect(services), null, "Virenschutz"),
            FailedServices: Safe(SecurityCollector.FailedServices, null, "Fehlgeschlagene Dienste"),
            Desktop: OperatingSystem.IsLinux() ? Channels.UnixLinks.HasDesktop() : null,
            Firewall: Safe(Bastion.Agent.Actions.FirewallActions.Kind, null),
            Office: Safe(Bastion.Agent.Actions.OfficeUpdate.Read, null, "Office"),
            ProxmoxVersion: Safe(DeviceHealth.ProxmoxVersion, null),
            Extensions: extensions?.Status(),
            PackageTool: packages is null ? null : Safe(packages.Status, null, "Paketquellen"),
            UpdatesHeld: Safe(Bastion.Agent.Actions.WindowsAutomatic.Held, null),
            Wsus: Safe(Bastion.Agent.Actions.WindowsAutomatic.Wsus, null),
            Roles: Safe<IReadOnlyList<string>?>(() => [.. Bastion.Agent.Roles.RoleServices.Present().Select(r => r.Service.Key)], null));
    }

    private void Booting(string name, string message) => logger.LogInformation("{Name}: Windows ist gerade erst hochgefahren und noch nicht so weit, der Agent fragt bald noch einmal ({Message})", name, message);

    /// <summary>So oft hintereinander darf Windows bei einem Teil nicht antworten, bevor es eine Warnung wert ist.</summary>
    private const int QuietTries = 2;
    private const string BitLockerDrives = "BitLocker-Laufwerke";
    /// <summary>Wie oft ein Teil zuletzt hintereinander keine Antwort bekam.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _silent = new(StringComparer.Ordinal);

    private T Safe<T>(Func<T> query, T fallback, string name = "Grunddaten")
    {
        try
        {
            var value = query();
            _silent.TryRemove(name, out _);
            return value;
        }
        catch (Exception ex)
        {
            if (!Later(name, ex)) logger.LogWarning(ex, "{Name} nicht abgefragt: {Message}", name, Gaps.Reason(ex));
            return fallback;
        }
    }

    /// <summary>Windows ist nur gerade nicht so weit. Dann fragt der Agent bald noch einmal, statt bis zum nächsten Inventar zu warten, und es braucht keine Warnung.</summary>
    /// <param name="booted">Kurz nach dem Hochfahren zählt jeder Fehler dazu.</param>
    private bool Later(string name, Exception ex, bool booted = false)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (Gaps.Early(ex, Environment.TickCount64) || booted && Gaps.JustBooted(Environment.TickCount64))
        {
            Gaps.Note();
            Booting(name, Gaps.Reason(ex));
            return true;
        }
        if (!Gaps.Passing(ex)) return false;
        Gaps.Note();
        // Kurz nach dem Start sind manche Dienste von Windows noch nicht bereit. Das gibt sich von selbst, erst wenn es bleibt, stimmt etwas nicht.
        if (_silent.AddOrUpdate(name, 1, (_, n) => n + 1) > QuietTries) return false;
        logger.LogInformation("{Name}: Windows antwortet gerade nicht, der Agent fragt bald noch einmal ({Message})", name, Gaps.Reason(ex));
        return true;
    }
}
