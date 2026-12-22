using System.Reflection;
using System.Runtime.InteropServices;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Services;

/// <summary>Sammelt das Basis-Inventar des Geräts.</summary>
public sealed class InventoryCollector(IPlatformInfo platform, ILogger<InventoryCollector> logger, Bastion.Agent.Actions.LogBuffer? log = null,
    Bastion.Agent.Actions.UpdateManager? updates = null)
{
    public static string AgentVersion { get; } =
        typeof(InventoryCollector).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? "0.0.0";

    public InventoryDto Collect()
    {
        return new InventoryDto(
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
            Details: Safe<SystemDetailsDto?>(platform.GetDetails, null),
            Drives: Safe<IReadOnlyList<DriveDto>?>(DriveCollector.Collect, null),
            Network: Safe<IReadOnlyList<NetworkAdapterDto>?>(NetworkCollector.Collect, null),
            Health: Safe<AgentHealthDto?>(Health, null),
            Software: Safe(Bastion.Agent.Actions.SoftwareActions.Collect, null),
            Services: Safe(Bastion.Agent.Actions.ServiceActions.Collect, null),
            Hardware: Safe(HardwareCollector.Collect, null),
            Users: Safe(Bastion.Agent.Actions.LocalUserActions.Collect, null),
            Roles: Safe(Bastion.Agent.Actions.RolesActions.Collect, null),
            Snapshots: Safe<IReadOnlyDictionary<string, string>?>(Snapshots, null));
    }

    /// <summary>Stand der Reiter, die es nur auf manchen Geräten gibt (ab 0.46.0), damit der Server sie auch offline zeigen kann.</summary>
    private Dictionary<string, string> Snapshots()
    {
        var result = new Dictionary<string, string>();
        void Add(string kind, bool? present, Func<AgentActionResult?> query)
        {
            if (present != true) return;
            var r = Safe(query, null);
            if (r is { Ok: true, Output: { Length: > 0 and <= AgentActions.MaxSnapshotChars } output }) result[kind] = output;
        }
        Add(AgentActions.HyperVList, Safe(DeviceHealth.HyperV, null), () => Bastion.Agent.Actions.HyperVActions.ListAsync().GetAwaiter().GetResult());
        Add(AgentActions.DockerList, Safe(DeviceHealth.Docker, null), () => Bastion.Agent.Actions.DockerActions.ListAsync().GetAwaiter().GetResult());
        Add(AgentActions.ProxmoxList, Safe(DeviceHealth.Proxmox, null), () => Bastion.Agent.Actions.ProxmoxActions.ListAsync().GetAwaiter().GetResult());
        if (OperatingSystem.IsWindows())
            Add(AgentActions.TerminalSessions, Safe(DeviceHealth.TerminalServer, null), Bastion.Agent.Actions.TerminalSessionActions.List);
        Add(AgentActions.Updates, updates is not null, () => updates!.Snapshot());
        return result;
    }

    private AgentHealthDto Health()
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
            OsUpdateList: updates is null ? null : Safe(updates.OsUpdateList, (IReadOnlyList<UpdateDto>?)null));
    }

    private T Safe<T>(Func<T> query, T fallback)
    {
        try { return query(); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Inventarabfrage fehlgeschlagen, verwende Rückfallwert");
            return fallback;
        }
    }
}
