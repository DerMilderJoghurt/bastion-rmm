using System.Text.Json;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Fortschritt und Start von Sicherungen (ab 0.79.0).</summary>
internal static class BackupActions
{
    public static async Task<AgentActionResult> RunAsync(string op, string data)
    {
        if (!OperatingSystem.IsWindows()) return new(false, "Sicherungen steuert Bastion nur unter Windows.");
        if (op == "progress") return new(true, "", JsonSerializer.Serialize(BackupJobs.Progress(), JsonSerializerOptions.Web));
        if (op != "start") return new(false, "Diese Aktion kennt der Agent nicht.");
        var order = JsonSerializer.Deserialize<BackupStart>(data, JsonSerializerOptions.Web) ?? throw new JsonException();
        if (BackupAreas.Mode(order.Mode) is not { } mode) return new(false, "Diese Art der Sicherung gibt es nicht.");
        if (BackupJobs.Progress().Jobs.Any(j => j.Product == order.Product && (order.Id is { Length: > 0 } ? j.Id == order.Id : j.Name == order.Name))) return new(false, "Dieser Auftrag läuft gerade schon.");
        switch (order.Product)
        {
            case BackupAreas.VeeamServer when Guid.TryParse(order.Id, out _): await VeeamServer.StartAsync(order); break;
            case BackupAreas.Windows: await WindowsBackup.StartAsync(); break;
            case BackupAreas.VeeamAgent when VeeamAgent.Installed: await StartAgentAsync(order); break;
            default: return new(false, "Diesen Auftrag gibt es auf dem Gerät nicht.");
        }
        return new(true, $"{mode} von „{order.Name}“ gestartet.", "{}");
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
