using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Queue;

/// <summary>Eine Aktion in einem Bereich des Reiters „System“ (ab 0.71.0).</summary>
/// <param name="Audit">Aktion im Activity Feed, null = nur eine Abfrage.</param>
/// <param name="Queue">Lässt sich vormerken, wenn das Gerät offline ist.</param>
/// <param name="Text">Einzelheiten für den Activity Feed, nie Kennwörter.</param>
public sealed record SystemOp(string Area, string Op, string Permission, string? Audit = null, bool Queue = false, Func<JsonObject, string>? Text = null);

/// <summary>
/// Alles, was sich in den Bereichen ändern lässt: Recht, Eintrag im Activity Feed und ob es sich vormerken lässt. Der Agent prüft jeden Auftrag selbst noch einmal,
/// auch ob der Eintrag noch so aussieht wie beim Ansehen. Deshalb darf ein vorgemerkter Auftrag später laufen.
/// </summary>
public static class SystemOps
{
    public const int MaxData = 60_000;

    public static readonly IReadOnlyList<SystemOp> All =
    [
        new(AgentActions.SystemShares, "inspect", Permissions.SharesManage),
        new(AgentActions.SystemShares, "backups", Permissions.SharesManage),
        new(AgentActions.SystemShares, "save", Permissions.SharesManage, "share.save", true, ShareText),
        new(AgentActions.SystemShares, "delete", Permissions.SharesManage, "share.delete", true, d => $"{Of(d, "name")}: {Of(d, "path")}"),
        new(AgentActions.SystemShares, "restore", Permissions.SharesManage, "share.restore", false, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "inspect", Permissions.PrintersManage),
        new(AgentActions.SystemPrinters, "save", Permissions.PrintersManage, "printer.save", true, PrinterText),
        new(AgentActions.SystemPrinters, "delete", Permissions.PrintersManage, "printer.delete", true, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "default", Permissions.PrintersManage, "printer.default", false, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "test", Permissions.PrintersManage, "printer.test", false, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "purge", Permissions.PrintersManage, "printer.purge", false, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "pause", Permissions.PrintersManage, "printer.pause", true, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "resume", Permissions.PrintersManage, "printer.resume", true, d => Of(d, "name")),
        new("sys.cron", "inspect", Permissions.AutostartEdit),
        new("sys.cron", "save", Permissions.AutostartEdit, "cron.save", true, CronText),
        new("sys.cron", "delete", Permissions.AutostartEdit, "cron.delete", true, CronText),
        new("sys.cron", "toggle", Permissions.AutostartManage, "cron.toggle", true, d => $"{CronText(d)}: {(On(d, "wasOn") ? "aus" : "ein")}"),
        new("sys.cron", "run", Permissions.AutostartManage, "cron.run", false, CronText),
        new(BackupAreas.Jobs, "progress", Permissions.ServicesView),
        new(BackupAreas.Jobs, "start", Permissions.BackupStart, "backup.start", false, d => $"{Of(d, "product")}: {Of(d, "name")}, {BackupAreas.Mode(Of(d, "mode")) ?? "unbekannt"}"),
        new(BackupAreas.Space, "save", Permissions.BackupWarnings, "backup.space", true, SpaceText),
        new(DefenderExclusions.Area, "save", Permissions.DefenderManage, "defender.exclude", true, DefenderText),
        new(DefenderExclusions.Area, "delete", Permissions.DefenderManage, "defender.unexclude", true, DefenderText),
        new(DefaultApps.Area, "inspect", Permissions.DefaultAppsManage),
        new(DefaultApps.Area, "save", Permissions.DefaultAppsManage, "defaults.save", false, DefaultsText),
        new(PowerRules.Area, "save", Permissions.PowerManage, "power.save", true, PowerText),
        new(SystemAreas.HomeAssistantBackups, "create", Permissions.BackupStart, "backup.start", false, BackupText),
        new(SystemAreas.HomeAssistantApps, "start", Permissions.ServicesControl, "service.start", false, d => Of(d, "title")),
        new(SystemAreas.HomeAssistantApps, "stop", Permissions.ServicesControl, "service.stop", false, d => Of(d, "title")),
        new(SystemAreas.HomeAssistantApps, "restart", Permissions.ServicesControl, "service.restart", false, d => Of(d, "title")),
        new(SystemAreas.HomeAssistantApps, "log", Permissions.EventsView),
        new(SystemAreas.HomeAssistantSystem, "log", Permissions.EventsView),
        new("sys.profiles", "delete", Permissions.ProfilesDelete, "profile.delete", false, d => $"{Of(d, "title")}: {Of(d, "path")}"),
    ];

    /// <summary>Was der Benutzer in einem Bereich darf, für die Menüs im Browser. „open“ bei Netzlaufwerken öffnet nur den Dateibrowser und ist deshalb kein Auftrag.</summary>
    public static IEnumerable<string> Allowed(string area, Func<string, bool> has)
        => All.Where(o => o.Area == area && has(o.Permission)).Select(o => o.Op).Concat(area == "sys.drives" && has(Permissions.FilesSession) ? ["open"] : []);

    public static SystemOp? Find(string? area, string? op) => All.FirstOrDefault(o => o.Area == area && o.Op == op);
    public static SystemOp? Find(IReadOnlyDictionary<string, string> args) => Find(args.GetValueOrDefault("area"), args.GetValueOrDefault("op"));

    public static Dictionary<string, string> Args(SystemOp op, string data) => new() { ["area"] = op.Area, ["op"] = op.Op, ["data"] = data };

    private static string Of(JsonObject d, string key) => d[key] is JsonValue v ? v.ToString() is { Length: > 200 } long_ ? long_[..200] + " …" : v.ToString() : "";
    private static bool On(JsonObject d, string key) => d[key] is JsonValue v && v.TryGetValue(out bool b) && b;

    internal static string RightsLabel(string rights) => rights switch { "read" => "Lesen", "change" => "Ändern", "full" => "Vollzugriff", _ => "Besondere Rechte" };

    private static string ShareText(JsonObject d)
    {
        var (old, name) = (Of(d, "old"), Of(d, "name"));
        var text = $"{(old.Length == 0 ? $"Neu: {name}" : old == name ? name : $"{old} → {name}")}: {Of(d, "path")}{(On(d, "hidden") ? ", versteckt" : "")}";
        if (d["rights"] is not JsonArray rights) return text;
        var list = rights.OfType<JsonObject>().Where(r => !On(r, "inherited")).Select(r => $"{Of(r, "name")} {RightsLabel(Of(r, "rights"))}").Take(40).ToList();
        return $"{text}. Rechte: {(list.Count == 0 ? "nur Administratoren" : string.Join(", ", list))}{(On(d, "inherit") ? ", dazu die vom übergeordneten Ordner" : "")}";
    }

    private static string PrinterText(JsonObject d)
    {
        var (old, name) = (Of(d, "old"), Of(d, "name"));
        var parts = new List<string> { old == name ? name : $"{old} → {name}" };
        if (Of(d, "address") is { Length: > 0 } address) parts.Add($"Adresse {address}");
        if (Of(d, "driver") is { Length: > 0 } driver) parts.Add($"Treiber {driver}");
        parts.Add(On(d, "shared") ? $"freigegeben als {Of(d, "shareName")}" : "nicht freigegeben");
        if (Of(d, "location") is { Length: > 0 } location) parts.Add($"Standort {location}");
        return string.Join(", ", parts);
    }

    /// <summary>Ohne den Befehl: In Cronjobs stehen oft Zugangsdaten.</summary>
    private static string CronText(JsonObject d)
        => string.Join(", ", new[] { Of(d, "comment"), CronExpression.Describe(Of(d, "when")), Of(d, "user"), Of(d, "file") is { Length: > 0 } file ? file : "neu" }.Where(p => p.Length > 0));

    private static string DefaultsText(JsonObject d)
        => d["choices"] is JsonObject { Count: > 0 } choices ? string.Join(", ", choices.Take(20).Select(c => $"{DefaultApps.Types.FirstOrDefault(t => t.Key == c.Key).Title ?? "?"}: {Of(choices, c.Key)}")) + (On(d, "once") ? " (einmal)" : " (bei jeder Anmeldung)") : "Vorgabe entfernt";

    private static string BackupText(JsonObject d)
        => (Of(d, "name") is { Length: > 0 } name ? $"Home Assistant: {name}, " : "Home Assistant: ") + (On(d, "full") ? "Vollständig" : string.Join(", ", new[] { On(d, "core") ? "Home Assistant Core" : "", d["apps"] is JsonArray { Count: > 0 } apps ? apps.Count == 1 ? "1 App" : $"{apps.Count} Apps" : "" }.Where(p => p.Length > 0)));

    private static string DefenderText(JsonObject d) => $"{DefenderExclusions.Label(Of(d, "kind")) ?? "Unbekannt"}: {Of(d, "value")}";

    private static string SpaceText(JsonObject d)
    {
        try { return d.Deserialize<VeeamSpaceOrder>(JsonSerializerOptions.Web) is { Error: null } order ? order.Describe() : "Ungültiger Auftrag"; }
        catch (JsonException) { return "Ungültiger Auftrag"; }
    }

    private static string PowerText(JsonObject d)
    {
        try { return d.Deserialize<PowerOrder>(JsonSerializerOptions.Web) is { } order && PowerRules.Error(order) is null ? PowerRules.Describe(order, Of(d, "planName") is { Length: > 0 } name ? name : null) : "Ungültiger Auftrag"; }
        catch (JsonException) { return "Ungültiger Auftrag"; }
    }

    /// <summary>Speichert den Stand, den der Agent nach einer Änderung mitschickt.</summary>
    /// <returns>Der neue Stand, null = keiner dabei.</returns>
    public static async Task<string?> StoreAsync(BastionDbContext db, Guid agentId, string area, string? output, DateTimeOffset at, CancellationToken ct)
    {
        string? part = null;
        try { part = (JsonNode.Parse(output ?? "null") as JsonObject)?[area]?.ToJsonString(); } catch (JsonException) { }
        if (SnapshotStore.Normalize(area, part) is not { } json) return null;
        await SnapshotStore.SaveAsync(db, agentId, area, json, at, ct);
        return json;
    }
}
