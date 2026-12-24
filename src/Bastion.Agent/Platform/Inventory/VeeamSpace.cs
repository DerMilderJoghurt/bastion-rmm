using System.Diagnostics;
using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>
/// Platzwarnungen des Veeam Agent (ab 0.80.0), siehe <see cref="VeeamSpaceOrder"/>. Der Dienst liest die Werte nur beim Start. Läuft gerade eine Sicherung oder
/// Wiederherstellung, startet ihn der Agent erst danach neu.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class VeeamSpace
{
    private const string KeyPath = @"SOFTWARE\Veeam\Veeam Endpoint Backup", Percent = "BackupRepositoryFreeSpaceThresholdPercent", Quiet = "DisableVolumeFreeSpaceCheckWarning", Service = "VeeamEndpointBackupSvc";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60), Again = TimeSpan.FromMinutes(5), Patience = TimeSpan.FromHours(24);
    private static int _waiting;

    public static List<AreaRow>? Collect()
    {
        if (!VeeamAgent.Installed) return null;
        using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
        return [Row(key?.GetValue(Percent) as int?, key?.GetValue(Quiet) as int? is > 0, CleanText.Of(FileVersionInfo.GetVersionInfo(VeeamAgent.Manager).ProductVersion), Volatile.Read(ref _waiting) == 1)];
    }

    internal static AreaRow Row(int? percent, bool quiet, string? version, bool waiting) => new(("title", "Veeam Agent"), ("version", version), ("target", VeeamSpaceOrder.TargetText(percent)), ("disks", VeeamSpaceOrder.DisksText(!quiet)), ("tone", quiet ? "warn" : "ok"),
        ("note", waiting ? "Gilt nach der laufenden Sicherung, sobald der Dienst von Veeam neu gestartet ist." : null), ("percent", percent), ("quiet", quiet ? 1 : 0));

    public static Task<AgentActionResult> RunAsync(string op, string data) => Task.Run(() => Run(op, data));

    private static AgentActionResult Run(string op, string data)
    {
        if (!VeeamAgent.Installed) return new(false, "Auf diesem Gerät ist kein Veeam Agent für Windows installiert.");
        if (op != "save") return new(false, "Diese Aktion kennt der Agent nicht.");
        var order = JsonSerializer.Deserialize<VeeamSpaceOrder>(data, JsonSerializerOptions.Web) ?? throw new JsonException();
        if (order.Error is { } error) return new(false, error);
        using (var key = Registry.LocalMachine.CreateSubKey(KeyPath, writable: true))
        {
            if (order.Target) Set(key, Percent, order.Percent);
            if (order.Disks is { } on) Set(key, Quiet, on ? null : 1);
        }
        if (!Busy()) return new(true, Restart() ? "Platzwarnungen gespeichert, der Dienst von Veeam ist neu gestartet." : "Platzwarnungen gespeichert. Der Dienst von Veeam läuft nicht, sie gelten ab seinem nächsten Start.");
        if (Interlocked.Exchange(ref _waiting, 1) == 0) _ = Task.Run(LaterAsync);
        return new(true, "Platzwarnungen gespeichert. Veeam arbeitet gerade, der Agent startet den Dienst danach neu. Erst dann gelten sie.");
    }

    private static void Set(RegistryKey key, string name, int? value)
    {
        if (value is { } v) key.SetValue(name, v, RegistryValueKind.DWord);
        else key.DeleteValue(name, throwOnMissingValue: false);
    }

    /// <summary>Außer Sicherungen auch Wiederherstellungen: Beide übertragen ihre Daten mit VeeamAgent.exe.</summary>
    private static bool Busy()
    {
        if (VeeamAgent.Running().Count > 0) return true;
        var mover = Process.GetProcessesByName("VeeamAgent");
        foreach (var p in mover) p.Dispose();
        return mover.Length > 0;
    }

    /// <returns>false = der Dienst lief nicht und bleibt aus.</returns>
    private static bool Restart()
    {
        if (!WindowsServices.Installed(Service)) return false;
        using var service = new ServiceController(Service);
        if (service.Status != ServiceControllerStatus.Running) return false;
        service.Stop();
        try { service.WaitForStatus(ServiceControllerStatus.Stopped, Wait); }
        catch (System.ServiceProcess.TimeoutException)
        {
            // Aus darf er nicht bleiben, sonst fehlen die nächsten Sicherungen.
            _ = Task.Run(StartLater);
            throw new InvalidOperationException("Die Werte sind gespeichert, der Dienst von Veeam beendet sich aber nicht rechtzeitig. Der Agent startet ihn, sobald er aus ist.");
        }
        Start(service);
        return true;
    }

    private static void Start(ServiceController service)
    {
        service.Start();
        try { service.WaitForStatus(ServiceControllerStatus.Running, Wait); }
        catch (System.ServiceProcess.TimeoutException) { throw new InvalidOperationException("Die Werte sind gespeichert, der Dienst von Veeam startet aber nicht rechtzeitig. Bitte sieh unter „Dienste“ nach."); }
    }

    private static void StartLater()
    {
        try
        {
            using var service = new ServiceController(Service);
            service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromMinutes(30));
            Start(service);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException) { SystemInventory.Notice?.Invoke("Neustart des Dienstes von Veeam", ex.Message); }
    }

    private static async Task LaterAsync()
    {
        try
        {
            for (var until = DateTime.UtcNow + Patience; DateTime.UtcNow < until;)
            {
                await Task.Delay(Again);
                if (Busy()) continue;
                Restart();
                return;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { SystemInventory.Notice?.Invoke("Neustart des Dienstes von Veeam", ex.Message); }
        finally { Volatile.Write(ref _waiting, 0); SystemInventory.Again?.Invoke(BackupAreas.Space); }
    }
}
