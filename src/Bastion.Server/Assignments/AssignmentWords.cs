using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Ein Schritt der Erklärung, warum eine Regel zutrifft oder nicht (ab 0.70.2).</summary>
/// <param name="Ok">null = zählt nicht (leere Gruppe) oder es fehlen noch Daten, siehe <paramref name="Open"/>.</param>
/// <param name="Actual">Was am Gerät wirklich steht.</param>
/// <param name="Join">Verknüpfung mit dem Schritt davor, „and“ oder „or“.</param>
public sealed record FilterStep(bool? Ok, string Text, string? Actual, string? Join, bool Open = false, IReadOnlyList<FilterStep>? Items = null);

/// <summary>Bedingungen in Worten. Kennungen von Geräten, Kunden, Standorten, Zuweisungen und eigenen Feldern werden zu Namen.</summary>
public sealed class AssignmentWords(IReadOnlyDictionary<Guid, string> names)
{
    public static async Task<AssignmentWords> LoadAsync(BastionDbContext db, CancellationToken ct)
    {
        Dictionary<Guid, string> names = [];
        foreach (var x in await db.Agents.AsNoTracking().Select(a => new { a.Id, Name = a.Hostname }).ToListAsync(ct)) names[x.Id] = x.Name;
        foreach (var x in await db.NetworkDevices.AsNoTracking().Select(a => new { a.Id, a.Name }).ToListAsync(ct)) names[x.Id] = x.Name;
        foreach (var x in await db.Customers.AsNoTracking().Select(a => new { a.Id, a.Name }).ToListAsync(ct)) names[x.Id] = x.Name;
        foreach (var x in await db.Sites.AsNoTracking().Select(a => new { a.Id, a.Name }).ToListAsync(ct)) names[x.Id] = x.Name;
        foreach (var x in await db.AssignmentRules.AsNoTracking().Select(a => new { a.Id, a.Name }).ToListAsync(ct)) names[x.Id] = x.Name;
        foreach (var x in await db.Scripts.AsNoTracking().Select(a => new { a.Id, a.Name }).ToListAsync(ct)) names[x.Id] = x.Name;
        foreach (var x in await db.CustomFields.AsNoTracking().Select(a => new { a.Id, a.Name }).ToListAsync(ct)) names[x.Id] = x.Name;
        return new(names);
    }

    public string NameOf(string? id) => Guid.TryParse(id, out var g) && names.TryGetValue(g, out var name) ? name : "(gelöscht)";
    public string NameOf(AssignmentException e) => e.Kind switch { "customer" => $"Kunde „{NameOf(e.Id)}“", "site" => $"Standort „{NameOf(e.Id)}“", "tag" => $"Tag „{e.Tag}“", "rule" => $"Zuweisung „{NameOf(e.Id)}“", _ => NameOf(e.Id) };
    public string NameOf(Guid id) => names.GetValueOrDefault(id, "(gelöscht)");

    public string Describe(FilterNode node)
    {
        if (AssignmentFilter.Find(node.Field) is not { } field) return "Unbekannte Bedingung";
        var label = field.Kind == FieldKind.Custom ? node.Key is null ? "Eigenes Feld (nicht gewählt)" : NameOf(node.Key) : field.Label;
        var op = AssignmentFilter.Operators.Values.SelectMany(o => o).Where(o => o.Key == node.Cmp).ToList() is { Count: > 0 } all
            ? AssignmentFilter.Operators[field.Kind].FirstOrDefault(o => o.Key == node.Cmp) ?? all[0] : null;
        var wait = node.Wait is > 0 and var minutes ? $" (seit {(minutes % 60 == 0 ? minutes == 60 ? "1 Stunde" : $"{minutes / 60} Stunden" : $"{minutes} Minuten")})" : "";
        switch (field.Kind)
        {
            case FieldKind.Path: return $"{label} „{node.Value}“ {op?.Label}";
            case FieldKind.Registry: return op is { NeedsValue: false } ? $"{label} „{node.Value}“ {op.Label}" : $"{label} „{node.Value}“, {op?.Label} „{node.Version}“";
            case FieldKind.Used: return node.Cmp == "used" ? $"„{node.Value}“ in den letzten {node.Version} Tagen benutzt" : $"„{node.Value}“ seit {node.Version} Tagen nicht benutzt";
            case FieldKind.Percent: return $"{label}: {(node.Cmp == "neq" ? "nicht bei" : "bei")} {node.Value} % der Geräte";
            case FieldKind.Script: return $"Skript „{NameOf(node.Value)}“ {op?.Label}";
            case FieldKind.Bool when field.Lazy: return $"{label}: {(node.Value == "false" ? "Nein" : "Ja")}{wait}";
        }
        if (op is { NeedsValue: false }) return field.Kind == FieldKind.Version ? $"„{node.Value}“ {op.Label}" : $"{label} {op.Label}{wait}";
        var values = field.Kind switch
        {
            FieldKind.Pick => AssignmentFilter.SplitValues(node.Value).Select(NameOf).ToList(),
            FieldKind.Rule => string.IsNullOrEmpty(node.Value) ? [] : [NameOf(node.Value)],
            FieldKind.Bool => [node.Value == "false" ? "Nein" : "Ja"],
            FieldKind.Time => [TimeWindow.Parse(node.Value)?.Text ?? "?"],
            FieldKind.Version => [node.Version ?? ""],
            _ when field.Choices is { } choices => [choices.FirstOrDefault(c => c.Key == node.Value).Value ?? ""],
            _ when field.Key == "category" => [NetworkDeviceKinds.Find(node.Value).Label],
            // Eine Geräte-ID sagt für sich nichts (ab 0.71.0).
            _ when field.Key == "id" => [.. (op?.MultiValue == true ? AssignmentFilter.SplitValues(node.Value) : [node.Value ?? ""]).Select(v => Guid.TryParse(v, out var g) && names.TryGetValue(g, out var name) ? name : v)],
            _ when op?.MultiValue == true => [.. AssignmentFilter.SplitValues(node.Value)],
            _ => [node.Value is "true" ? "Ja" : node.Value is "false" ? "Nein" : node.Value ?? ""],
        };
        var text = values.Count == 0 ? "(nichts gewählt)" : string.Join(", ", values.Take(5).Select(v => $"„{v}“")) + (values.Count > 5 ? $" und {values.Count - 5} weitere" : "");
        return field.Kind == FieldKind.Version ? $"„{node.Value}“, {op?.Label} {text}" : $"{label} {op?.Label} {text}{(field.Unit is null ? "" : $" {field.Unit}")}{wait}";
    }

    /// <summary>Was am Gerät zu einer Bedingung aus <see cref="MoreConditions"/> bekannt ist.</summary>
    public string? Actual(FilterNode node, FilterField field, DeviceFacts d)
    {
        if (field.Kind == FieldKind.Percent) return $"Stelle {MoreConditions.Share(d.Id):0.##} von 100";
        if (d.More?.GetValueOrDefault(MoreConditions.KeyOf(node)) is not { } fact) return "unbekannt";
        if (field.Kind == FieldKind.Level) return fact.Number is null or 0 ? "keine offen" : $"schlimmste: {field.Choices?.FirstOrDefault(c => c.Key == $"{fact.Number:0}").Value}";
        if (field.Kind == FieldKind.Registry && fact.Texts is { Count: > 0 } value) return value[0];
        if (field.Kind is FieldKind.Path or FieldKind.Registry) return fact.Yes switch { true => "vorhanden", false => "fehlt", _ => "unbekannt" };
        if (field.Kind == FieldKind.Used)
            return (fact.Pairs ?? []).Where(p => (node.Value ?? "").Length > 0 && p.Key.Contains(node.Value!, StringComparison.OrdinalIgnoreCase)).Take(3).Select(p => $"{p.Key}: {(p.Value is { } days ? $"vor {days:0} Tagen" : "unbekannt")}").ToList() is { Count: > 0 } used ? string.Join(", ", used) : "nicht installiert";
        if (fact.Yes is { } yes) return yes ? "Ja" : "Nein";
        if (fact.Number is { } number) return $"{number:0.##}{(field.Unit is null ? "" : $" {field.Unit}")}";
        if (fact.Texts is not { Count: > 0 } texts) return "gibt es dort nicht";
        if (field.Choices is { } choices) return choices.FirstOrDefault(c => c.Key == texts[0]).Value ?? texts[0];
        return string.Join(", ", texts.Take(3)) + (texts.Count > 3 ? $" und {texts.Count - 3} weitere" : "");
    }

    /// <summary>Der passende Wert vom Gerät, kurz.</summary>
    public string? Actual(FilterNode node, DeviceFacts d, DateTime now)
    {
        static string List(IEnumerable<string> items, int total) => total == 0 ? "nichts" : string.Join(", ", items.Take(3)) + (total > 3 ? $" und {total - 3} weitere" : "");
        static string Text(string? value) => string.IsNullOrWhiteSpace(value) ? "leer" : value;
        var wanted = node.Value ?? "";
        return node.Field switch
        {
            "devicePick" => d.Name, "customerPick" or "customer" => d.Customer ?? "keinem Kunden zugeordnet", "sitePick" or "site" => d.Site ?? "keinem Standort zugeordnet",
            "name" => d.ComputerName ?? d.Name, "class" => List(d.Classes, d.Classes.Count), "category" => d.Category is null ? "keine (Gerät mit Agent)" : NetworkDeviceKinds.Find(d.Category).Label,
            "os" => Text(d.Os), "manufacturer" => Text(d.Manufacturer), "model" => Text(d.Model), "domain" => Text(d.Domain), "id" => d.Id.ToString(), "ou" => Text(d.AdOu),
            "customerNumber" => Text(d.CustomerNumber), "tags" => List(d.Tags, d.Tags.Count), "customerTags" => List(d.CustomerTags ?? [], d.CustomerTags?.Count ?? 0),
            "armed" => d.Armed ? "Ja" : "Nein",
            "vm" => d.IsVirtual ? "Ja" : "Nein", "container" => d.IsContainer ? "Ja" : "Nein", "laptop" => d.IsLaptop switch { true => "Ja", false => "Nein", _ => "unbekannt" },
            "time" => $"jetzt {now:ddd HH:mm} Uhr",
            "software" => Hits(d.Software.Select(s => s.Name).ToList(), wanted), "service" => Hits(d.Services, wanted), "role" => Hits(d.Roles ?? [], wanted),
            "softwareVersion" => d.Software.Where(s => wanted.Length > 0 && s.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)).Select(s => $"{s.Name} {s.Version}".Trim()).ToList() is { Count: > 0 } found ? List(found, found.Count) : "nicht installiert",
            "custom" when Guid.TryParse(node.Key, out var id) => d.Custom?.GetValueOrDefault(id) switch { null or "" => "leer", "true" => "Ja", "false" => "Nein", var v => v.Replace("\n", ", ") },
            _ => null,
        };
        static string Hits(IReadOnlyList<string> items, string value)
        {
            var hits = items.Where(i => AssignmentFilter.SplitValues(value).Any(v => i.Contains(v, StringComparison.OrdinalIgnoreCase))).ToList();
            return hits.Count > 0 ? List(hits, hits.Count) : $"nicht dabei ({items.Count} geprüft)";
        }
    }
}
