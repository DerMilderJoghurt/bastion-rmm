using System.Reflection;
using System.Runtime.InteropServices;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Services;

/// <summary>Sammelt das Basis-Inventar des Geräts.</summary>
public sealed class InventoryCollector(IPlatformInfo platform, ILogger<InventoryCollector> logger)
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
            Network: Safe<IReadOnlyList<NetworkAdapterDto>?>(NetworkCollector.Collect, null));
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
