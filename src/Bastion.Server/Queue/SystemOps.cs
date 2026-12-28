using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Queue;

/// <summary>Eine Aktion in einem Bereich des Reiters „System“ (ab 0.71.0).</summary>
/// <param name="Audit">Aktion im Activity Feed, null = nur eine Abfrage.</param>
/// <param name="Queue">Lässt sich vormerken, wenn das Gerät offline ist.</param>
/// <param name="Text">Einzelheiten für den Activity Feed, nie Kennwörter.</param>
public sealed record SystemOp(string Area, string Op, string Permission, string? Audit = null, bool Queue = false, Func<JsonObject, string>? Text = null)
{
    /// <summary>Was dieser Auftrag noch braucht, je nachdem was darin steht. Wer Freigaben ändern darf, setzt damit noch keine Rechte am Ordner (ab 0.107.0).</summary>
    public string? Also(JsonObject d) => (Area, Op) is (AgentActions.SystemShares, "save") && d["rights"] is not null ? Permissions.SharesManageRights : null;
}

/// <summary>
/// Alles, was sich in den Bereichen ändern lässt: Recht, Eintrag im Activity Feed und ob es sich vormerken lässt. Der Agent prüft jeden Auftrag selbst noch einmal,
/// auch ob der Eintrag noch so aussieht wie beim Ansehen. Deshalb darf ein vorgemerkter Auftrag später laufen.
/// </summary>
public static class SystemOps
{
    public const int MaxData = 60_000;

    public static readonly IReadOnlyList<SystemOp> All =
    [
        new(AgentActions.SystemShares, "inspect", Permissions.SharesManageEdit),
        new(AgentActions.SystemShares, "backups", Permissions.SharesManageRights),
        new(AgentActions.SystemShares, "save", Permissions.SharesManageEdit, "share.save", true, ShareText),
        new(AgentActions.SystemShares, "delete", Permissions.SharesManageDelete, "share.delete", true, d => $"{Of(d, "name")}: {Of(d, "path")}"),
        new(AgentActions.SystemShares, "restore", Permissions.SharesManageRights, "share.restore", false, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "inspect", Permissions.PrintersManageEdit),
        new(AgentActions.SystemPrinters, "save", Permissions.PrintersManageEdit, "printer.save", true, PrinterText),
        new(AgentActions.SystemPrinters, "delete", Permissions.PrintersManageDelete, "printer.delete", true, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "default", Permissions.PrintersManageEdit, "printer.default", false, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "test", Permissions.PrintersManageQueue, "printer.test", false, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "purge", Permissions.PrintersManageQueue, "printer.purge", false, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "pause", Permissions.PrintersManagePause, "printer.pause", true, d => Of(d, "name")),
        new(AgentActions.SystemPrinters, "resume", Permissions.PrintersManagePause, "printer.resume", true, d => Of(d, "name")),
        new(AgentActions.SystemCertificates, "delete", Permissions.CertificatesManageDelete, "certificate.delete", true, d => $"{Of(d, "subject")}, {Of(d, "store")}, Fingerabdruck {Of(d, "thumbprint")}"),
        new("sys.cron", "inspect", Permissions.AutostartEditTasks),
        new("sys.cron", "save", Permissions.AutostartEditTasks, "cron.save", true, CronText),
        new("sys.cron", "delete", Permissions.AutostartEditDelete, "cron.delete", true, CronText),
        new("sys.cron", "toggle", Permissions.AutostartManageTasks, "cron.toggle", true, d => $"{CronText(d)}: {(On(d, "wasOn") ? "aus" : "ein")}"),
        new("sys.cron", "run", Permissions.AutostartManageRun, "cron.run", false, CronText),
        new(BackupAreas.Jobs, "progress", Permissions.ServicesViewBackups),
        new(BackupAreas.Jobs, "start", Permissions.BackupStart, "backup.start", false, d => $"{BackupName(d)}, {BackupAreas.Mode(Of(d, "mode")) ?? "unbekannt"}{(Of(d, "only") is { Length: > 0 } only ? $", nur {only}" : "")}"),
        new(BackupAreas.Jobs, "stop", Permissions.BackupStop, "backup.stop", false, d => $"{BackupName(d)}, {(Of(d, "mode") == BackupAreas.StopSoft ? "nach der aktuellen Maschine" : "sofort")}"),
        new(BackupAreas.Jobs, "preview", Permissions.BackupPrune),
        new(BackupAreas.Jobs, "prune", Permissions.BackupPrune, "backup.prune", false, BackupName),
        // Benutzer und Kennwort gehen nur durch, im Activity Feed steht das Programm.
        new(BackupAreas.Jobs, "login", Permissions.BackupLogin, "backup.login", false, d => $"{Of(d, "product")}: {(Of(d, "user").Length > 0 ? "hinterlegt" : "entfernt")}"),
        new(BackupAreas.Space, "save", Permissions.BackupWarnings, "backup.space", true, SpaceText),
        new(DefenderExclusions.Area, "save", Permissions.DefenderManage, "defender.exclude", true, DefenderText),
        new(DefenderExclusions.Area, "delete", Permissions.DefenderManage, "defender.unexclude", true, DefenderText),
        new(AvArea.Area, AvArea.Scan, Permissions.AntivirusScanRun, "antivirus.scan", true, ScanText),
        new(AvArea.Area, AvArea.Update, Permissions.AntivirusScanUpdate, "antivirus.update", true, d => Of(d, "name")),
        new(AvArea.Area, AvArea.Cancel, Permissions.AntivirusScanRun, "antivirus.cancel", false, _ => ""),
        new(AvArea.Area, AvArea.Offline, Permissions.DevicesPowerRestart, "antivirus.offline", false, _ => "Das Gerät startet dafür neu"),
        new(AvArea.Area, AvArea.Pause, Permissions.DefenderWeakenPause, "defender.pause", false, d => $"{(d["minutes"] is JsonValue m ? AvArea.Span(m.TryGetValue(out int n) ? n : 0) : "?")}, Grund: {Of(d, "reason")}"),
        new(AvArea.Area, AvArea.Resume, Permissions.AntivirusScanEnable, "defender.resume", true, _ => ""),
        new(AvArea.Area, AvArea.Remove, Permissions.AntivirusScanClean, "defender.remove", true, d => Of(d, "name")),
        new(AvArea.Area, AvArea.Restore, Permissions.DefenderWeakenAllow, "defender.restore", false, d => $"{Of(d, "name")}: {Of(d, "file")}, Grund: {Of(d, "reason")}"),
        new(AvArea.Area, AvArea.Allow, Permissions.DefenderWeakenAllow, "defender.allow", false, d => $"{Of(d, "name")}, Grund: {Of(d, "reason")}"),
        new(AvArea.Area, AvArea.Unallow, Permissions.AntivirusScanClean, "defender.unallow", true, d => Of(d, "name")),
        new(DefaultApps.Area, "inspect", Permissions.DefaultAppsManage),
        new(DefaultApps.Area, "save", Permissions.DefaultAppsManage, "defaults.save", false, DefaultsText),
        new(PowerRules.Area, "save", Permissions.PowerManage, "power.save", true, PowerText),
        new(SystemAreas.HomeAssistantBackups, "create", Permissions.BackupStart, "backup.start", false, BackupText),
        new(SystemAreas.HomeAssistantApps, "start", Permissions.ServicesControlStart, "service.start", false, d => Of(d, "title")),
        new(SystemAreas.HomeAssistantApps, "stop", Permissions.ServicesControlStop, "service.stop", false, d => Of(d, "title")),
        new(SystemAreas.HomeAssistantApps, "restart", Permissions.ServicesControlRestart, "service.restart", false, d => Of(d, "title")),
        new(SystemAreas.HomeAssistantApps, "log", Permissions.EventsView),
        new(SystemAreas.HomeAssistantSystem, "log", Permissions.EventsView),
        new("sys.profiles", "delete", Permissions.ProfilesDelete, "profile.delete", false, d => $"{Of(d, "title")}: {Of(d, "path")}"),
    ];

    /// <summary>Was der Benutzer in einem Bereich darf, für die Menüs im Browser. „open“ bei Netzlaufwerken öffnet nur den Dateibrowser, „rights“ schaltet die Rechte im Fenster einer Freigabe frei. Beides ist kein Auftrag.</summary>
    public static IEnumerable<string> Allowed(string area, Func<string, bool> has)
        => All.Where(o => o.Area == area && has(o.Permission)).Select(o => o.Op).Concat(area == "sys.drives" && has(Permissions.FilesSession) ? ["open"] : [])
            .Concat(area == AgentActions.SystemShares && has(Permissions.SharesManageRights) ? ["rights"] : []);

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

    private static string BackupName(JsonObject d) => $"{Of(d, "product")}: {Of(d, "name")}";

    private static string BackupText(JsonObject d)
        => (Of(d, "name") is { Length: > 0 } name ? $"Home Assistant: {name}, " : "Home Assistant: ") + (On(d, "full") ? "Vollständig" : string.Join(", ", new[] { On(d, "core") ? "Home Assistant Core" : "", d["apps"] is JsonArray { Count: > 0 } apps ? apps.Count == 1 ? "1 App" : $"{apps.Count} Apps" : "" }.Where(p => p.Length > 0)));

    private static string DefenderText(JsonObject d) => $"{DefenderExclusions.Label(Of(d, "kind")) ?? "Unbekannt"}: {Of(d, "value")}";

    private static string ScanText(JsonObject d) => AvArea.ScanLabel(Of(d, "kind")) + (Of(d, "path") is { Length: > 0 } path ? $": {path}" : "") + (Of(d, "name") is { Length: > 0 } name ? $" ({name})" : "");

    /// <summary>Warum der Server einen Auftrag gar nicht erst losschickt, null = in Ordnung.</summary>
    public static string? Error(SystemOp op, JsonObject d)
        => op.Area == AvArea.Area && op.Op is AvArea.Pause or AvArea.Restore or AvArea.Allow && string.IsNullOrWhiteSpace(Of(d, "reason")) ? "Bitte einen Grund angeben. Er steht dann im Activity Feed."
            : op is { Area: AvArea.Area, Op: AvArea.Pause } && !(d["minutes"] is JsonValue m && m.TryGetValue(out int n) && n is >= 1 and <= AvArea.MaxPause) ? $"Möglich sind 1 Minute bis {AvArea.MaxPause / 60} Stunden."
            : op is { Area: AvArea.Area, Op: AvArea.Scan } ? AvArea.KindError(Of(d, "kind")) : null;

    /// <summary>
    /// Ergänzt, was der Activity Feed über einen Fund wissen will (ab 0.106.0). Die Oberfläche schickt Name und Datei mit, über die API kommt oft nur die Nummer.
    /// Gelesen wird aus dem gespeicherten Stand des Geräts.
    /// </summary>
    public static async Task FillAsync(BastionDbContext db, Guid agentId, SystemOp op, JsonObject d, CancellationToken ct)
    {
        if (op.Area != AvArea.Area || op.Op is not (AvArea.Remove or AvArea.Restore or AvArea.Allow or AvArea.Unallow) || Of(d, "name").Length > 0 && (Of(d, "file").Length > 0 || op.Op != AvArea.Restore)) return;
        var json = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agentId && s.Kind == AvArea.Area).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        Fill(op, d, Defender.DefenderCheck.Read(json)?.Threats ?? []);
    }

    internal static void Fill(SystemOp op, JsonObject d, IReadOnlyList<AvThreatDto> threats)
    {
        void Set(string key, string? value) { if (Of(d, key).Length == 0 && !string.IsNullOrEmpty(value)) d[key] = value; }
        if (op.Op == AvArea.Remove)
        {
            var open = threats.Where(t => t.State == "open").Select(t => t.Name).Distinct().ToList();
            Set("name", open.Count == 0 ? "Alle offenen Funde" : string.Join(", ", open.Take(10)) + (open.Count > 10 ? $" und {open.Count - 10} weitere" : ""));
            return;
        }
        var (id, threat) = (Of(d, "id"), Of(d, "threat"));
        var hit = threats.FirstOrDefault(t => id.Length > 0 && t.Id == id) ?? threats.FirstOrDefault(t => threat.Length > 0 && t.Threat == threat);
        Set("threat", hit?.Threat);
        Set("name", hit?.Name ?? $"Fund {(threat.Length > 0 ? threat : id.Length > 0 ? id : "ohne Nummer")}");
        Set("file", hit?.Files.FirstOrDefault());
    }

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
