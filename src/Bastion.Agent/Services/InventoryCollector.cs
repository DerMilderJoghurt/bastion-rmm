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
            Roles: Safe(Bastion.Agent.Actions.RolesActions.Collect, null));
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
