using System.Text.Json.Nodes;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Sensors;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Api;

/// <summary>
/// Was ein KI-Programm ohne Plan ändern darf, wenn „Änderungen ohne Plan erlauben“ für seinen Zugang an ist (ab 0.95.0): einzelne Dinge in Bastion, die sich leicht
/// zurücknehmen lassen. Was hier nicht steht, braucht einen Plan. Das gilt für Löschen, Eingriffe auf Geräten, Änderungen an vielen Geräten, Nachrichten an Menschen und
/// alles, womit sich ein Programm mehr Rechte holen könnte. Neue Funktionen brauchen damit von selbst einen Plan.
/// </summary>
public static class McpDirect
{
    /// <summary>Steht im Ausweis der Anfrage, wenn der Schalter an ist.</summary>
    public const string Claim = "bastion:direct";
    /// <summary>Mehr Einträge auf einmal sind keine einzelne Änderung mehr.</summary>
    internal const int MaxEntries = 10;

    private static readonly string[] OfChecks = ["create_check", "update_check", "test_check", "run_checks", "toggle_checks", "restore_checks", "detach_check", "attach_check"];

    internal static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        // Gerät. Standort und Typ fehlen: Beide entscheiden mit, welche Vorgaben für das Gerät gelten.
        "rename_device", "set_device_notes", "set_device_contact", "set_device_timezone", "set_device_dependency", "set_offline_monitoring", "set_device_maintenance",
        "add_device_tag", "remove_device_tag", "link_device_vm", "dismiss_predecessor", "create_device_link", "update_device_link", "set_field_value", "set_tag_color",
        // Neu lesen
        "refresh_inventory", "refresh_inventory_section", "scan_updates", "scan_apps", "refresh_network_device", "opnsense_read", "mikrotik_read", "opnsense_compare_backup", "mikrotik_compare_backup",
        // Netzwerkgerät. Ändern fehlt: Mit einer neuen Adresse gingen die gespeicherten Kennwörter dorthin.
        "create_network_device", "set_network_device_notes", "add_network_device_tag", "remove_network_device_tag", "set_network_device_maintenance", "set_network_offline_monitoring", "set_network_device_dependency",
        "create_network_device_link", "update_network_device_link",
        // Kunde und Standort
        "create_customer", "update_customer", "update_customer_company", "set_customer_notes", "create_contact", "update_contact", "create_customer_link", "update_customer_link", "create_site", "set_headquarters",
        // Alarme
        "acknowledge_alarms", "snooze_alarms", "reopen_alarms", "silence_alarms",
        // Chat, ohne zu schreiben
        "read_chat", "take_chat", "finish_chat", "reopen_chat",
        // Prüfen, ohne etwas zu speichern
        "preview_check_package", "preview_assignment", "explain_assignment", "check_assignment_import", "preview_assignment_exceptions", "test_service_exceptions",
    }.Concat(OfChecks).Concat(OfChecks.Select(id => "network_" + id)).ToHashSet(StringComparer.Ordinal);

    public static bool Has(HttpContext http) => http.User.HasClaim(Claim, "1");

    private static bool TooMany(JsonNode? node) => node switch
    {
        JsonArray a => a.Count > MaxEntries || a.Any(TooMany),
        JsonObject o => o.Any(p => TooMany(p.Value)),
        // Manche Listen stehen als ein Text mit Kommas da.
        JsonValue v when v.TryGetValue(out string? text) => text.Split(',', StringSplitOptions.TrimEntries).Count(t => t.Split(':').All(p => Guid.TryParse(p, out _))) > MaxEntries,
        _ => false,
    };

    /// <param name="args">Ohne Rücksicht auf Groß- und Kleinschreibung, so wie sie danach auch der <see cref="ApiRunner"/> liest.</param>
    /// <returns>Warum diese Änderung trotzdem einen Plan braucht, oder null.</returns>
    public static async Task<string?> ProblemAsync(Operation op, JsonObject args, BastionDbContext db, SensorCatalog sensors, CancellationToken ct)
    {
        if (!Allowed.Contains(op.Id) || op.Danger) return $"„{op.Id}“ braucht auch hier einen Plan. Nimm „plan_change“.";
        if (TooMany(args)) return $"Mehr als {MaxEntries} Einträge auf einmal brauchen einen Plan. Nimm „plan_change“.";
        if (op.Id == "set_field_value" && args["scope"]?.ToString() != "device") return "Der Wert gilt für mehrere Geräte und braucht deshalb einen Plan. Nimm „plan_change“.";
        // Sonst ließe sich ein gespeichertes Kennwort an eine andere Adresse schicken, ohne dass es jemand sieht.
        if (op.Id is "update_check" or "test_check" or "network_update_check" or "network_test_check" && Guid.TryParse(args["check"]?.ToString(), out var id)
            && await db.Checks.AsNoTracking().Where(c => c.Id == id).Select(c => c.Sensor).FirstOrDefaultAsync(ct) is { } sensor && (sensors.Find(sensor) is not { } known || CheckSecrets.Any(known)))
            return "Zu diesem Check kann ein Kennwort gespeichert sein, deshalb braucht die Änderung einen Plan. Nimm „plan_change“.";
        if (await DecidesAsync(op.Id, args, db, ct)) return "Danach richtet sich eine Zuweisung, ein Check-Paket oder eine Ausnahme. Damit können sich Vorgaben auf Geräten ändern, deshalb braucht es einen Plan. Nimm „plan_change“.";
        return null;
    }

    /// <summary>
    /// Fragt eine Zuweisung, ein Check-Paket oder eine Ausnahme nach dem, was sich hier ändert? Dann könnte ein Tag zum Beispiel lokale Gruppen oder die Fernwartung eines Geräts
    /// umstellen. Im Zweifel ja, auch bei ausgeschalteten Zuweisungen.
    /// </summary>
    private static async Task<bool> DecidesAsync(string id, JsonObject args, BastionDbContext db, CancellationToken ct)
    {
        string[] fields = id switch
        {
            "add_device_tag" or "remove_device_tag" or "add_network_device_tag" or "remove_network_device_tag" => ["tags"],
            "set_field_value" => ["custom"],
            "rename_device" => ["name"],
            "update_customer" => ["customer", "customerNumber"],
            _ => [],
        };
        if (fields.Length == 0) return false;
        var rules = await db.AssignmentRules.AsNoTracking().ToListAsync(ct);
        var packages = await db.CheckPackages.AsNoTracking().ToListAsync(ct);
        var nodes = rules.SelectMany(r => AssignmentBranches.Of(r).Nodes).Concat(packages.SelectMany(p => p.Branches.Nodes)).Where(n => fields.Contains(n.Field));
        if (fields[0] == "custom") return nodes.Any(n => !Guid.TryParse(n.Key, out var key) || !Guid.TryParse(args["fieldId"]?.ToString(), out var field) || key == field);
        if (fields[0] != "tags") return nodes.Any();
        var tag = args["tag"]?.ToString().Trim() ?? "";
        var exceptions = rules.SelectMany(r => AssignmentException.Parse(r.ExceptionsJson)).Concat(packages.SelectMany(p => AssignmentException.Parse(p.ExceptionsJson))).Concat(await GlobalExceptions.LoadAsync(db, ct))
            .Concat((await db.CustomFields.AsNoTracking().Where(f => f.OnlyJson != null).ToListAsync(ct)).SelectMany(FieldReach.Of));
        return nodes.Any(n => TagMatters(n.Value, tag)) || exceptions.Any(e => e.Kind == "tag" && TagMatters(e.Tag, tag));
    }

    /// <summary>Weit gefasst: „beginnt mit“ und „enthält“ zählen in beide Richtungen, eine Bedingung ohne Wert („ist leer“) fragt nach jedem Tag. Beide Seiten können mehrere Tags nennen.</summary>
    internal static bool TagMatters(string? value, string tags) => Parts(value).Any(v => Parts(tags).Any(t => v.Contains(t, StringComparison.OrdinalIgnoreCase) || t.Contains(v, StringComparison.OrdinalIgnoreCase)));
    private static string[] Parts(string? text) => (text ?? "").Split([',', ';'], StringSplitOptions.TrimEntries);
}
