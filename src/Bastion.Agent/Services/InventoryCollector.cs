using System.Reflection;
using System.Runtime.InteropServices;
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

    public InventoryDto Collect()
    {
        var result = CollectAll();
        // Wiederherstellungsschlüssel bleiben nicht im Speicher und erreichen nie das Agent-Fenster.
        (Last, LastUtc) = (result with { BitLocker = null }, DateTimeOffset.UtcNow);
        return result;
    }

    private InventoryDto CollectAll()
    {
        // Jeder Lauf sammelt neu: Was beim letzten Mal fehlschlug und jetzt klappt, ist erledigt.
        log?.Resolve(nameof(InventoryCollector));
        var bitLocker = Safe<(IReadOnlyList<BitLockerVolumeDto>? Volumes, BitLockerIssueDto? Issue)>(BitLockerCollector.Collect, default, "BitLocker");
        if (bitLocker.Issue is { Kind: BitLockerIssueDto.Error } issue) logger.LogWarning("BitLocker nicht ausgelesen: {Message}", issue.Text);
        var result = new InventoryDto(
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
            Details: Safe<SystemDetailsDto?>(platform.GetDetails, null, "Systemangaben"),
            Drives: Safe<IReadOnlyList<DriveDto>?>(DriveCollector.Collect, null, "Laufwerke"),
            Network: Safe<IReadOnlyList<NetworkAdapterDto>?>(NetworkCollector.Collect, null, "Netzwerkkarten"),
            Software: Safe(Bastion.Agent.Actions.SoftwareActions.Collect, null, "Software"),
            Services: Safe(Bastion.Agent.Actions.ServiceActions.Collect, null, "Dienste"),
            Hardware: Safe(HardwareCollector.Collect, null, "Hardware"),
            Users: Safe(Bastion.Agent.Actions.LocalUserActions.Collect, null, "Benutzer"),
            Roles: Safe(Bastion.Agent.Actions.RolesActions.Collect, null, "Rollen"),
            Snapshots: Safe<IReadOnlyDictionary<string, string>?>(Snapshots, null),
            BitLocker: bitLocker.Volumes,
            BitLockerIssue: bitLocker.Issue);
        // Zuletzt, damit der Zustand auch Fehler aus diesem Lauf enthält.
        return result with { Health = Safe<AgentHealthDto?>(() => Health(result.Services), null, "Zustand") };
    }

    /// <summary>Stand der Reiter, die es nur auf manchen Geräten gibt (ab 0.46.0), damit der Server sie auch offline zeigen kann.</summary>
    private Dictionary<string, string> Snapshots()
    {
        var result = new Dictionary<string, string>();
        void Add(string kind, bool? present, Func<AgentActionResult?> query)
        {
            if (present != true) return;
            var name = kind.Split('.')[0];
            var r = Safe(query, null, name);
            if (r is { Ok: false }) logger.LogWarning("{Name} nicht abgefragt: {Message}", name, r.Message);
            if (r is { Ok: true, Output: { Length: > 0 and <= AgentActions.MaxSnapshotChars } output }) result[kind] = output;
        }
        Add(AgentActions.HyperVList, Safe(DeviceHealth.HyperV, null), () => Bastion.Agent.Actions.HyperVActions.ListAsync().GetAwaiter().GetResult());
        Add(AgentActions.DockerList, Safe(DeviceHealth.Docker, null), () => Bastion.Agent.Actions.DockerActions.ListAsync().GetAwaiter().GetResult());
        Add(AgentActions.ProxmoxList, Safe(DeviceHealth.Proxmox, null), () => Bastion.Agent.Actions.ProxmoxActions.ListAsync().GetAwaiter().GetResult());
        if (OperatingSystem.IsWindows())
            Add(AgentActions.TerminalSessions, Safe(DeviceHealth.TerminalServer, null), Bastion.Agent.Actions.TerminalSessionActions.List);
        Add(AgentActions.Firewall, Safe(Bastion.Agent.Actions.FirewallActions.Kind, null) is not null, Bastion.Agent.Actions.FirewallActions.List);
        Add(AgentActions.Autostart, true, () => Bastion.Agent.Actions.Autostart.AutostartActions.ListAsync().GetAwaiter().GetResult());
        Add(AgentActions.Updates, updates is not null, () => updates!.Snapshot());
        return result;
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
            Security: Safe(() => SecurityCollector.Collect(services), null, "Virenschutz"),
            FailedServices: Safe(SecurityCollector.FailedServices, null, "Fehlgeschlagene Dienste"),
            Desktop: OperatingSystem.IsLinux() ? Channels.UnixLinks.HasDesktop() : null,
            Firewall: Safe(Bastion.Agent.Actions.FirewallActions.Kind, null),
            Office: Safe(Bastion.Agent.Actions.OfficeUpdate.Read, null, "Office"),
            ProxmoxVersion: Safe(DeviceHealth.ProxmoxVersion, null),
            Extensions: extensions?.Status(),
            PackageTool: packages is null ? null : Safe(packages.Status, null, "Paketquellen"));
    }

    private T Safe<T>(Func<T> query, T fallback, string name = "Grunddaten")
    {
        try { return query(); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{Name} nicht abgefragt", name);
            return fallback;
        }
    }
}
