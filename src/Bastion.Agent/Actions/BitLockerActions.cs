using System.Management;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Verbindet <see cref="BitLockerControl"/> mit Windows. Es läuft immer nur ein Auftrag, damit sich zwei Techniker nicht in die Quere kommen.</summary>
[SupportedOSPlatform("windows")]
internal static class BitLockerActions
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static Task<AgentActionResult> StatusAsync()
        => WithControlAsync(c => new AgentActionResult(true, "", JsonSerializer.Serialize(c.Status(), JsonSerializerOptions.Web)));

    public static Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args) => WithControlAsync(c => c.Run(args));

    private static async Task<AgentActionResult> WithControlAsync(Func<BitLockerControl, AgentActionResult> work)
    {
        // Kürzer als die Wartezeit des Servers: Ein Auftrag, den er schon aufgegeben hat, soll nicht mehr anlaufen.
        if (!await Gate.WaitAsync(TimeSpan.FromSeconds(20))) return new AgentActionResult(false, "BitLocker ist auf dem Gerät gerade beschäftigt. Versuche es gleich noch einmal.");
        try
        {
            return await Task.Run(() =>
            {
                var volumes = WmiBitLockerVolume.All();
                try
                {
                    var (sku, server) = Edition();
                    return work(new BitLockerControl(volumes, server, IsHome(sku), TpmIssue));
                }
                finally { volumes?.ForEach(v => v.Dispose()); }
            });
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return new AgentActionResult(false, $"BitLocker konnte nicht ausgelesen werden. Windows meldet: {ex.Message.Trim().TrimEnd('.')}.");
        }
        finally { Gate.Release(); }
    }

    internal static (uint Sku, bool Server) Edition()
    {
        using var searcher = new ManagementObjectSearcher("SELECT OperatingSystemSKU, ProductType FROM Win32_OperatingSystem");
        using var results = searcher.Get();
        foreach (var o in results) using (o) return (Convert.ToUInt32(o["OperatingSystemSKU"] ?? 0u), Convert.ToUInt32(o["ProductType"] ?? 1u) != 1);
        return (0, false);
    }

    /// <summary>98 bis 101 sind die Home-Ausgaben.</summary>
    internal static bool IsHome(uint sku) => sku is >= 98 and <= 101;

    private static string? TpmIssue()
    {
        const string none = "Das Gerät hat keinen TPM-Chip, oder er ist im BIOS/UEFI ausgeschaltet. Dort heißt er oft „fTPM“ oder „PTT“. Ohne ihn verschlüsselt Bastion das Systemlaufwerk nicht.";
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\CIMV2\Security\MicrosoftTpm"),
                new ObjectQuery("SELECT IsEnabled_InitialValue, IsActivated_InitialValue FROM Win32_Tpm"));
            using var results = searcher.Get();
            foreach (var o in results)
                using (o)
                    return o["IsEnabled_InitialValue"] is false || o["IsActivated_InitialValue"] is false ? "Der TPM-Chip ist ausgeschaltet. Schalte ihn im BIOS/UEFI ein und starte das Gerät neu." : null;
            return none;
        }
        catch (ManagementException) { return none; }
    }
}
