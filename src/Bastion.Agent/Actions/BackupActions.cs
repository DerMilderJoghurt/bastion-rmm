using System.Text.Json;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Fortschritt, Start (ab 0.79.0) und Abbruch (ab 0.102.0) von Sicherungen.</summary>
internal static class BackupActions
{
    public static async Task<AgentActionResult> RunAsync(string op, string data)
    {
        if (!OperatingSystem.IsWindows()) return new(false, "Sicherungen steuert dieser Agent nur unter Windows.");
        if (op == "progress") return new(true, "", JsonSerializer.Serialize(BackupJobs.Progress(), JsonSerializerOptions.Web));
        if (op == "login")
        {
            var login = JsonSerializer.Deserialize<BackupLogin>(data, JsonSerializerOptions.Web) ?? throw new JsonException();
            // Ohne eigene Ausgabe liest der Agent den Bereich danach neu, die Aufträge stehen dann gleich da.
            return login.Product == BackupAreas.Nakivo ? new(true, NakivoBackup.Login(login.User, login.Password)) : new(false, "Dieses Programm braucht keine Anmeldung.");
        }
        if (op is not ("start" or "stop")) return new(false, "Diese Aktion kennt der Agent nicht.");
        var order = JsonSerializer.Deserialize<BackupStart>(data, JsonSerializerOptions.Web) ?? throw new JsonException();
        return op == "start" ? await StartAsync(order) : await StopAsync(order);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> StartAsync(BackupStart order)
    {
        if (BackupAreas.Mode(order.Mode) is not { } mode) return new(false, "Diese Art der Sicherung gibt es nicht.");
        if (BackupJobs.Progress().Jobs.Any(j => j.Product == order.Product && (order.Id is { Length: > 0 } ? j.Id == order.Id : j.Name == order.Name))) return new(false, "Dieser Auftrag läuft gerade schon.");
        switch (order.Product)
        {
            case BackupAreas.VeeamServer when Guid.TryParse(order.Id, out _): await VeeamServer.StartAsync(order); break;
            case BackupAreas.Windows: await WindowsBackup.StartAsync(); break;
            case BackupAreas.VeeamAgent when VeeamAgent.Installed: await StartAgentAsync(order); break;
            case BackupAreas.Cove when CoveBackup.Installed: await CoveBackup.StartAsync(order); break;
            case BackupAreas.Nakivo when NakivoBackup.Installed: await NakivoBackup.StartAsync(order); break;
            case BackupAreas.Acronis: return new(false, AcronisBackup.NoStart);
            default: return new(false, "Diesen Auftrag gibt es auf dem Gerät nicht.");
        }
        return new(true, $"{mode} von „{order.Name}“ gestartet.", "{}");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> StopAsync(BackupStart order)
    {
        if (order.Mode is not (BackupAreas.StopSoft or BackupAreas.StopNow)) return new(false, "Diese Art abzubrechen gibt es nicht.");
        switch (order.Product)
        {
            case BackupAreas.VeeamServer when Guid.TryParse(order.Id, out _): await VeeamServer.StopAsync(order); break;
            case BackupAreas.Windows: await WindowsBackup.StopAsync(); break;
            case BackupAreas.Cove when CoveBackup.Installed: await CoveBackup.StopAsync(); return new(true, "Cove bricht alle laufenden Sicherungen dieses Geräts ab.", "{}");
            case BackupAreas.Nakivo when NakivoBackup.Installed: await NakivoBackup.StopAsync(order); break;
            default: return new(false, $"{order.Product} lässt sich von hier nicht abbrechen.");
        }
        return new(true, order.Mode == BackupAreas.StopSoft ? $"„{order.Name}“ hält nach der aktuellen Maschine an." : $"„{order.Name}“ wird abgebrochen.", "{}");
    }

    /// <summary>https://helpcenter.veeam.com/docs/agentforwindows/userguide/backup_cmd.html</summary>
    private static Task StartAgentAsync(BackupStart order)
    {
        var args = new List<string> { order.Mode switch { "full" => "/activefull", "standalone" => "/standalone", _ => "/backup" } };
        if (order.Id is { Length: > 0 } text) args.Add(Guid.TryParse(text, out var id) ? id.ToString() : throw new InvalidOperationException("Das ist keine gültige Job-ID."));
        return BackupStarter.RunAsync(VeeamAgent.Manager, args, code => code switch
        {
            5 => "Dieser Auftrag läuft gerade schon.",
            -1 => "Veeam Agent hat die Sicherung nicht gestartet oder mit einem Fehler beendet. Den Grund zeigt der Verlauf." + (order.Id is { Length: > 0 } ? "" : " Gibt es mehrere Aufträge, braucht der Start die Job-ID."),
            _ => $"Veeam Agent hat die Sicherung nicht gestartet (Code {code}).",
        });
    }
}
