using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>Beschreibt Auslöser und Schritte in Worten. Aus Kennungen werden Namen.</summary>
public sealed class WorkflowWords(IReadOnlyDictionary<string, string> names, AssignmentWords filters)
{
    public AssignmentWords Filters => filters;

    public static async Task<WorkflowWords> LoadAsync(BastionDbContext db, CancellationToken ct)
    {
        Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var x in await db.Jobs.AsNoTracking().Select(x => new { x.Id, x.Name }).ToListAsync(ct)) names[x.Id.ToString()] = x.Name;
        foreach (var x in await db.Scripts.AsNoTracking().Select(x => new { x.Id, x.Name }).ToListAsync(ct)) names[x.Id.ToString()] = x.Name;
        foreach (var x in await db.CustomFields.AsNoTracking().Select(x => new { x.Id, x.Name }).ToListAsync(ct)) names[x.Id.ToString()] = x.Name;
        foreach (var x in await db.Workflows.AsNoTracking().Select(x => new { x.Id, x.Name }).ToListAsync(ct)) names[x.Id.ToString()] = x.Name;
        foreach (var x in await db.Roles.AsNoTracking().Select(x => new { x.Id, x.Name }).ToListAsync(ct)) names[x.Id.ToString()] = x.Name;
        foreach (var x in await db.Users.AsNoTracking().Select(x => new { x.Id, x.DisplayName, x.Username }).ToListAsync(ct)) names[x.Id.ToString()] = x.DisplayName.Length > 0 ? x.DisplayName : x.Username;
        foreach (var x in await db.Sites.AsNoTracking().Select(x => new { x.Id, x.Name, Customer = x.Customer!.Name }).ToListAsync(ct)) names[x.Id.ToString()] = $"{x.Customer}, {x.Name}";
        foreach (var x in await db.AssignmentRules.AsNoTracking().Select(x => new { x.Id, x.Name }).ToListAsync(ct)) names[x.Id.ToString()] = x.Name;
        foreach (var x in await db.Agents.AsNoTracking().Select(x => new { x.Id, x.Hostname }).ToListAsync(ct)) names[x.Id.ToString()] = x.Hostname;
        foreach (var x in await db.OwnPackages.AsNoTracking().Select(x => new { x.Slug, x.Name }).ToListAsync(ct)) names["own:" + x.Slug] = x.Name;
        foreach (var x in await db.SoftwareSets.AsNoTracking().Select(x => new { x.Id, x.Name }).ToListAsync(ct)) names[Packages.SoftwareSets.IdOf(x.Id)] = x.Name;
        return new(names, await AssignmentWords.LoadAsync(db, ct));
    }

    public string Name(string? id) => string.IsNullOrEmpty(id) ? "(nichts gewählt)" : names.GetValueOrDefault(id) ?? (Guid.TryParse(id, out _) ? "(gelöscht)" : id);
    public bool Knows(string? id) => id is { Length: > 0 } && names.ContainsKey(id);

    private static string Minutes(string? text) => int.TryParse(text, out var n) ? n == 1 ? "1 Minute" : n % 1440 == 0 && n > 0 ? n == 1440 ? "1 Tag" : $"{n / 1440} Tage" : n % 60 == 0 && n > 0 ? n == 60 ? "1 Stunde" : $"{n / 60} Stunden" : $"{n} Minuten" : "? Minuten";
    private static string Hours(string? text) => text == "1" ? "1 Stunde" : $"{text} Stunden";

    /// <summary>Überschrift und Einzelheiten.</summary>
    public (string Title, string More) Trigger(WorkflowTrigger t)
    {
        var kind = WorkflowCatalog.TriggerOf(t.Kind);
        if (kind is null) return ("Unbekannter Auslöser", t.Kind);
        string W(string key) => t.With.GetValueOrDefault(key) ?? "";
        var delay = W("delay") is { Length: > 0 } d && d != "0" ? $", erst nach {Minutes(d)}" : "";
        var from = W(WorkflowCatalog.Source) switch { WorkflowCatalog.Cloud => "Nur Microsoft 365, ", "any" => "Geräte und Microsoft 365, ", _ => "" };
        var like = W("name") is { Length: > 0 } n ? $", Name enthält „{n}“" : "";
        return t.Kind switch
        {
            WorkflowCatalog.Schedule => (WorkflowSchedule.Parse(W("plan"))?.Text ?? "Zeitplan", W("for") == "none" ? "Einmal, ohne Gerät" : "Für jedes passende Gerät"),
            WorkflowCatalog.Offline => (kind.Label, (W("ignore") == "false" ? "Auch geplante Ausfälle" : "Ohne geplante Ausfälle") + delay),
            WorkflowCatalog.Unseen => (kind.Label, $"Seit {W("days")} Tagen nicht da"),
            WorkflowCatalog.Alarm => (kind.Label, from + (W("level") == "critical" ? "Nur kritisch" : "Warnung oder kritisch") + like + delay),
            WorkflowCatalog.AlarmEnd when from.Length > 0 => (kind.Label, from[..^2] + like),
            WorkflowCatalog.Check => (kind.Label, from + (W("to") switch { "0" => "Auf OK", "1" => "Auf Warnung", "2" => "Auf Kritisch", _ => "Jeder Wechsel" }) + like),
            WorkflowCatalog.Job => (W("result") switch { "ok" => "Job erfolgreich", "any" => "Job fertig", _ => "Job fehlgeschlagen" }, W("job").Length > 0 ? $"„{Name(W("job"))}“" : "Jeder Job"),
            WorkflowCatalog.Tag => (W("op") switch { "remove" => "Tag entfernt", "any" => "Tag geändert", _ => "Tag gesetzt" }, W("tag").Length > 0 ? $"Tag „{W("tag")}“" : "Jeder Tag"),
            WorkflowCatalog.Field => (kind.Label, $"„{Name(W("field"))}“" + (W("value").Length > 0 ? $" wird „{W("value")}“" : "")),
            WorkflowCatalog.Date => (kind.Label, $"{W("days")} Tage vor „{Name(W("field"))}“"),
            WorkflowCatalog.Inventory => (kind.Label, $"{Label(kind, "area", W("area"))}: {Label(kind, "op", W("op"))}{like}"),
            WorkflowCatalog.Role => (kind.Label, Label(kind, "op", W("op")) + like),
            WorkflowCatalog.Vuln => (kind.Label, "Ab Schwere " + Label(kind, "level", W("level")) + (W("exploited") == "true" ? ", nur schon ausgenutzte" : "")),
            WorkflowCatalog.Maintenance => (W("op") switch { "end" => "Wartung endet", "any" => "Wartung beginnt oder endet", _ => "Wartung beginnt" }, kind.Text),
            WorkflowCatalog.Button => (kind.Label, $"„{W("label")}“"),
            WorkflowCatalog.Mail => (kind.Label, $"Von {string.Join(", ", WorkflowMail.Senders(W("from")))}{(W("subject").Length > 0 ? $", Betreff enthält „{W("subject")}“" : "")}"),
            _ => (kind.Label, like.Length > 0 ? $"Name enthält „{W("name")}“" : kind.Text + delay),
        };
    }

    private static string Label(WorkflowKind kind, string field, string value) => kind.Fields.FirstOrDefault(f => f.Key == field)?.Choices?.FirstOrDefault(c => c.Value == value).Label ?? value;

    /// <summary>Was ein Schritt tut, als Überschrift und Einzelheiten.</summary>
    public (string Title, string More) Step(WorkflowStep s)
    {
        var kind = WorkflowCatalog.StepOf(s.Kind);
        if (kind is null) return ("Unbekannter Schritt", s.Kind);
        string W(string key) => s.With.GetValueOrDefault(key) ?? "";
        var (title, more) = s.Kind switch
        {
            "job" => (kind.Label, $"„{Name(W("job"))}“" + (W("wait") == "false" ? "" : $", auf das Ende warten, höchstens {Minutes(W("minutes"))}")),
            WorkflowCatalog.Script => (kind.Label, $"„{Name(W("script"))}“"),
            "maintenance" => W("op") == "end" ? ("Wartung beenden", "") : ("Wartung starten", Hours(W("hours"))),
            "message" => (kind.Label, $"„{W("title")}“"),
            "power" => (Label(kind, "op", W("op")), W("message").Length > 0 ? $"„{W("message")}“" : W("back") == "false" ? "" : "Wartet, bis das Gerät wieder da ist"),
            "service" => ($"Dienst {W("op") switch { "start" => "starten", "stop" => "beenden", _ => "neu starten" }}", $"„{W("name")}“"),
            "install" => (kind.Label, $"„{Name(W("package"))}“" + (W("version").Length > 0 ? $", Version {W("version")}" : "")),
            "uninstall" => (kind.Label, $"„{W("name")}“"),
            "updates" => (kind.Label, Label(kind, "what", W("what"))),
            "scan" => (Label(kind, "what", W("what")), ""),
            "tag" => (W("op") == "remove" ? "Tag entfernen" : "Tag setzen", $"„{W("tag")}“"),
            "field" => (kind.Label, $"{Name(W("field"))} = {(W("value").Length > 0 ? $"„{W("value")}“" : "leer")}{(W("empty") == "true" ? ", nur wenn es leer ist" : "")}"),
            "move" => (kind.Label, Name(W("site"))),
            "alarm" => (W("op") switch { "snooze" => $"Alarm zurückstellen, {Hours(W("hours"))}", "close" => "Alarm erledigt", _ => "Alarm bestätigen" }, Label(kind, "which", W("which"))),
            "assignment" => (W("op") == "remove" ? "Aus Zuweisung ausnehmen" : "Wieder in Zuweisung aufnehmen", $"„{Name(W("rule"))}“"),
            WorkflowCatalog.Remove => (kind.Label, (W("uninstall") == "false" ? "Der Agent bleibt installiert" : "Mit Deinstallation des Agents") + ", nach Rückfrage"),
            WorkflowCatalog.Notify => (kind.Label, $"{W("to") switch { "role" => $"An: {Name(W("role"))}", "user" => $"An: {Name(W("user"))}", "owner" => "An mich", _ => "An alle eingerichteten Wege" }}. „{W("text")}“{(W("collect") is "hour" or "day" ? ", gesammelt" : "")}"),
            WorkflowCatalog.Web => (kind.Label, $"{W("method")} {W("url")}"),
            WorkflowCatalog.Wait => W("again") == "false" ? ("Warten", Minutes(W("minutes"))) : (kind.Label, $"{Minutes(W("minutes"))}, danach weiter, wenn die Bedingungen noch zutreffen"),
            WorkflowCatalog.Branch => (kind.Label, If(s)),
            WorkflowCatalog.Each => (kind.Label, $"{(s.If is { } f && f.Descendants().Any(n => !n.IsGroup) ? Filter(f) : "Alle Geräte")}, höchstens {W("max")}, gleichzeitig {W("wave")}"),
            WorkflowCatalog.Approve => (kind.Label, $"„{W("text")}“"),
            WorkflowCatalog.Start => (kind.Label, $"„{Name(W("workflow"))}“" + (W("wait") == "true" ? ", auf das Ende warten" : "")),
            WorkflowCatalog.Block => (kind.Label, $"„{Name(W("block"))}“"),
            WorkflowCatalog.End => (W("as") == "failed" ? "Workflow als Fehler beenden" : kind.Label, W("message")),
            "adNew" => (kind.Label, $"{W("first")} {W("last")}, Anmeldename {W("user")}"),
            "adLeave" or "adPassword" => (kind.Label, W("user")),
            "adGroups" => (W("op") == "remove" ? "Aus Gruppen entfernen" : "In Gruppen aufnehmen", $"{W("user")}: {W("groups")}"),
            "netRestart" => (kind.Label, W("backup") == "false" ? "Ohne Sicherung" : "Vorher die Konfiguration sichern"),
            WorkflowCatalog.Any => (kind.Label, W("operation")),
            WorkflowCatalog.Ai => (kind.Label, $"„{W("ask")}“"),
            _ when kind.Ready is not null => (kind.Label, Library.ScriptIndex.Parse(W("values")).GetValueOrDefault(Blocks.BlockModes.Input)?.Value switch { Blocks.BlockModes.Check => "Nur nachsehen, nichts ändern", Blocks.BlockModes.Revert => "Zurückstellen, was Bastion geändert hat", _ => kind.Text }),
            _ => (kind.Label, kind.Text),
        };
        if (s.When == WorkflowStep.Window) more = Join(more, "in der nächsten Wartung");
        if (s.When == WorkflowStep.Strict) more = Join(more, "nur in einer Wartung");
        if (s.Retries > 0) more = Join(more, s.Retries == 1 ? "bei Fehler noch einmal versuchen" : $"bei Fehler bis zu {s.Retries}-mal wiederholen");
        return (title, more);
    }

    private static string Join(string a, string b) => a.Length == 0 ? char.ToUpperInvariant(b[0]) + b[1..] : $"{a}, {b}";

    public string If(WorkflowStep s) => s.With.GetValueOrDefault("by") == "value"
        ? $"{s.With.GetValueOrDefault("left")} {WorkflowCatalog.Compare.FirstOrDefault(c => c.Value == s.With.GetValueOrDefault("cmp")).Label} {s.With.GetValueOrDefault("right")}".Trim()
        : Filter(s.If);

    /// <summary>Bedingungen in einer Zeile.</summary>
    public string Filter(FilterNode? node)
    {
        if (node is null) return "Immer";
        if (!node.IsGroup) return filters.Describe(node);
        var parts = node.Parts.Select(p => p.Select(n => n.IsGroup ? Filter(n) is var inner && n.Items!.Count > 1 ? $"({inner})" : inner : filters.Describe(n)).Where(t => t.Length > 0 && t != "Immer").ToList()).Where(p => p.Count > 0).Select(p => string.Join(" und ", p)).ToList();
        return parts.Count == 0 ? "Immer" : string.Join(" oder ", parts);
    }

    /// <summary>Der ganze Workflow als Absatz.</summary>
    public string Whole(WorkflowDefinition d, bool block = false)
    {
        string Steps(IReadOnlyList<WorkflowStep> list) => string.Join(", ", list.Take(8).Select(s => Step(s) is var (t, m) && m.Length is > 0 and < 60 ? $"{t} ({m})" : t)) + (list.Count > 8 ? $" und {list.Count - 8} weitere" : "");
        if (block) return d.Then.Count == 0 ? "Noch keine Schritte." : Steps(d.Then) + ".";
        var when = d.Triggers.Count == 0 ? "Noch kein Auslöser" : string.Join(d.Together > 0 ? " und " : " oder ", d.Triggers.Select(t => Trigger(t) is var (a, b) && b.Length is > 0 and < 70 ? $"{a} ({b})" : a));
        return $"Wann: {when}{(d.Together > 0 ? $", am selben Gerät innerhalb von {Minutes(d.Together.ToString(System.Globalization.CultureInfo.InvariantCulture))}" : "")}. Wenn: {Filter(d.If)}. Dann: {(d.Then.Count == 0 ? "nichts" : Steps(d.Then))}." + (d.Else.Count > 0 ? $" Sonst: {Steps(d.Else)}." : "");
    }
}
