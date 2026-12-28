using System.Text.Json;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Änderungen in den Bereichen des Reiters „System“ (ab 0.79.0). Eine Abfrage antwortet mit ihrer eigenen Ausgabe. Nach einer Änderung liest der Agent
/// den Bereich gleich neu und schickt den Stand mit, damit ihn der Server speichert.
/// </summary>
public static class SystemActions
{
    public static async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args, string by)
    {
        var (area, op, data) = (args.GetValueOrDefault("area") ?? "", args.GetValueOrDefault("op") ?? "", args.GetValueOrDefault("data") is { Length: > 0 } d ? d : "{}");
        AgentActionResult result;
        try
        {
            result = area switch
            {
                AgentActions.SystemShares => await Task.Run(() => ShareActions.Run(op, data, by)),
                AgentActions.SystemPrinters => await PrinterActions.RunAsync(op, data),
                AgentActions.SystemCertificates => await Task.Run(() => CertificateActions.Run(op, data, by)),
                "sys.profiles" => await Task.Run(() => ProfileActions.Run(op, data)),
                BackupAreas.Jobs => await BackupActions.RunAsync(op, data),
                BackupAreas.Space when OperatingSystem.IsWindows() => await VeeamSpace.RunAsync(op, data),
                DefenderExclusions.Area when OperatingSystem.IsWindows() => await DefenderActions.RunAsync(op, data),
                AvArea.Area => await AntivirusActions.RunAsync(op, data, by),
                DefaultApps.Area => await DefaultAppsActions.RunAsync(op, data),
                PowerRules.Area => await Task.Run(() => PowerActions.Run(op, data)),
                "sys.cron" => await CronActions.RunAsync(op, data, by),
                _ => new(false, "Diesen Bereich kennt der Agent nicht."),
            };
        }
        catch (JsonException) { return new(false, "Der Auftrag ist unvollständig."); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException) { return new(false, ex.Message); }
        if (!result.Ok || result.Output is not null) return result;
        var state = SystemInventory.List(area);
        return state.Ok ? result with { Output = state.Output } : result;
    }
}
