using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.CustomFields;

/// <summary>Kunde, Standort oder Gerät, an dem Werte eigener Felder stehen.</summary>
/// <param name="Kind">Geräteart, „site“ oder „customer“, siehe <see cref="CustomFieldRules.Targets"/>.</param>
/// <param name="Keys">Seriennummer oder Kundennummer, zum Wiederfinden beim Import.</param>
public sealed record FieldTarget(Guid Id, string Scope, string Kind, string Name, string Customer, string Site, Guid? CustomerId, Guid? SiteId, bool CanEdit, IReadOnlyList<string> Keys)
{
    public AuditTarget Audit => Kind == "network" ? new("network", Name) { Id = Id, CustomerId = CustomerId, SiteId = SiteId }
        : Scope == "device" ? AuditTarget.Device(Id, Name, SiteId) : new(Scope, Name) { Id = Id, CustomerId = CustomerId, SiteId = SiteId };

    /// <summary>
    /// Was der Benutzer sehen darf. <paramref name="ids"/> grenzt ein, null = alles dieser Ebene.
    /// </summary>
    public static async Task<List<FieldTarget>> LoadAsync(BastionDbContext db, EffectiveAccess access, string? scope, IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        switch (scope)
        {
            case "device":
                var agents = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
                var net = NetworkDevices.NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access);
                if (ids is not null) (agents, net) = (agents.Where(a => ids.Contains(a.Id)), net.Where(d => ids.Contains(d.Id)));
                var list = (await agents.Select(a => new { a.Id, a.Hostname, a.SystemHostname, a.SerialNumber, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.SiteId, Site = a.Site!.Name, CustomerId = (Guid?)a.Site.CustomerId, Customer = a.Site.Customer!.Name }).ToListAsync(ct))
                    .Select(a => new FieldTarget(a.Id, "device", CustomFieldRules.KindOf(new AgentEntity { OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride }), a.Hostname,
                        a.Customer ?? "", a.Site ?? "", a.CustomerId, a.SiteId, access.Has(Permissions.DevicesEditFields, a.CustomerId), Words(a.SystemHostname, a.SerialNumber))).ToList();
                list.AddRange((await net.Select(d => new { d.Id, d.Name, d.Host, d.SiteId, Site = d.Site!.Name, d.CustomerId, Customer = d.Customer!.Name }).ToListAsync(ct))
                    .Select(d => new FieldTarget(d.Id, "device", "network", d.Name, d.Customer, d.Site ?? "", d.CustomerId, d.SiteId, access.Has(Permissions.DevicesEditFields, d.CustomerId), Words(d.Host))));
                return list;
            case "site":
                var allowed = access.CustomerIds(Permissions.CustomersViewSites)?.ToList();
                return (await db.Sites.AsNoTracking().Where(s => (allowed == null || allowed.Contains(s.CustomerId)) && (ids == null || ids.Contains(s.Id)))
                        .Select(s => new { s.Id, s.Name, s.CustomerId, Customer = s.Customer!.Name }).ToListAsync(ct))
                    .Select(s => new FieldTarget(s.Id, "site", "site", s.Name, s.Customer, s.Name, s.CustomerId, s.Id, access.Has(Permissions.CustomersEditFields, s.CustomerId), [])).ToList();
            case "customer":
                return (await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView).Where(c => ids == null || ids.Contains(c.Id))
                        .Select(c => new { c.Id, c.Name, c.Number, c.Matchcode }).ToListAsync(ct))
                    .Select(c => new FieldTarget(c.Id, "customer", "customer", c.Name, c.Name, "", c.Id, null, access.Has(Permissions.CustomersEditFields, c.Id), Words(c.Number, c.Matchcode))).ToList();
            default:
                return [];
        }
    }

    private static List<string> Words(params string?[] words) => [.. words.Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w!.Trim())];
}

/// <param name="Key">Name, Seriennummer, Kundennummer oder ID aus der Datei.</param>
/// <param name="Customer">Grenzt gleiche Namen ein, optional.</param>
/// <param name="Values">Zellen in der Reihenfolge der gewählten Felder. Leere Zellen ändern nichts.</param>
public sealed record ImportLine(int Line, string? Key, string? Customer, IReadOnlyList<string?>? Values);

public sealed record ImportRequest(string? Scope, IReadOnlyList<Guid>? Fields, IReadOnlyList<ImportLine>? Lines);

public sealed record ImportCell(Guid FieldId, string Field, string Before, string After, string? Error);

/// <param name="Problem">Warum die ganze Zeile nicht geht: nicht gefunden, mehrfach vorhanden, kein Recht.</param>
public sealed record ImportResult(int Line, string Key, FieldTarget? Target, string? Problem, IReadOnlyList<ImportCell> Cells);

/// <summary>Werte aus einer CSV-Datei (ab 0.70.2). Vorschau und Übernahme laufen durch dieselbe Prüfung.</summary>
public sealed class FieldImport(BastionDbContext db, CustomFieldService fields)
{
    public const int MaxLines = 5000, MaxFields = 50;

    public async Task<List<ImportResult>> CheckAsync(ImportRequest request, EffectiveAccess access, CancellationToken ct)
    {
        var ids = (request.Fields ?? []).ToList();
        var lines = request.Lines ?? [];
        if (request.Scope is not ("device" or "site" or "customer") || ids.Count == 0) throw new ArgumentException("Bitte mindestens eine Spalte einem Feld zuordnen.");
        if (ids.Distinct().Count() != ids.Count) throw new ArgumentException("Ein Feld ist zwei Spalten zugeordnet.");
        if (ids.Count > MaxFields || lines.Count > MaxLines) throw new ArgumentException($"Höchstens {Numbers.De(MaxLines)} Zeilen und {MaxFields} Felder auf einmal.");
        // Passwörter kommen nicht per Datei: Sie lägen dort im Klartext.
        var known = await db.CustomFields.AsNoTracking().Where(f => ids.Contains(f.Id) && f.Type != "password").ToDictionaryAsync(f => f.Id, ct);
        if (known.Count != ids.Count) throw new ArgumentException("Eines der Felder gibt es nicht mehr.");
        var targets = await FieldTarget.LoadAsync(db, access, request.Scope, null, ct);
        var byKey = targets.SelectMany(t => t.Keys.Append(t.Name).Append(t.Id.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).Select(k => (k, t))).ToLookup(x => x.k, x => x.t, StringComparer.OrdinalIgnoreCase);
        var found = lines.Select(l => (Line: l, Hits: Hits(byKey, l))).ToList();
        var hitIds = found.Where(f => f.Hits.Count == 1).Select(f => f.Hits[0].Id).ToHashSet();
        var values = (await db.CustomFieldValues.AsNoTracking().Where(v => ids.Contains(v.FieldId) && hitIds.Contains(v.TargetId)).ToListAsync(ct)).ToDictionary(v => (v.TargetId, v.FieldId), v => v.Value);
        var users = known.Values.Any(f => f.Type == "user") ? await CustomFieldService.UsersAsync(db, ct) : new Dictionary<Guid, string>();
        var reach = await FieldReach.LoadAsync(db, known.Values, request.Scope, hitIds, ct);
        var normalized = new Dictionary<(Guid, string), (string Value, string? Error)>();
        var seen = new HashSet<Guid>();
        var results = new List<ImportResult>();
        foreach (var (line, hits) in found)
        {
            var key = Clip((line.Key ?? "").Replace("\0", "").Trim(), 200);
            var target = hits.Count == 1 ? hits[0] : null;
            var problem = key.Length == 0 ? "Kein Name in dieser Zeile"
                : hits.Count == 0 ? "Nicht gefunden"
                : hits.Count > 1 ? $"{hits.Count}-mal vorhanden, bitte die Spalte „Kunde“ zuordnen"
                : !target!.CanEdit ? "Dafür fehlt dir das Recht"
                : !seen.Add(target.Id) ? "Steht schon weiter oben in der Datei" : null;
            var cells = new List<ImportCell>();
            if (problem is null)
                for (var i = 0; i < ids.Count; i++)
                {
                    var raw = line.Values is { } row && i < row.Count ? row[i]?.Replace("\0", "").Trim() : null;
                    if (string.IsNullOrEmpty(raw)) continue;
                    var field = known[ids[i]];
                    var before = values.GetValueOrDefault((target!.Id, field.Id), "");
                    if (!CustomFieldRules.SettableAt(field, target.Kind))
                    {
                        cells.Add(new(field.Id, field.Name, Show(field, before), Clip(raw, 200), $"Bei „{CustomFieldRules.Targets.First(t => t.Key == target.Kind).Label}“ nicht vorgesehen"));
                        continue;
                    }
                    if (!reach.Covers(field, target.Id))
                    {
                        cells.Add(new(field.Id, field.Name, Show(field, before), Clip(raw, 200), "Das Feld gibt es dort nicht („Nur bei“)"));
                        continue;
                    }
                    if (!normalized.TryGetValue((field.Id, raw), out var after))
                    {
                        try { after = (await fields.NormalizeAsync(field, raw, ct), null); }
                        catch (ArgumentException e) { after = (raw, e.Message); }
                        normalized[(field.Id, raw)] = after;
                    }
                    cells.Add(new(field.Id, field.Name, Show(field, before), after.Error is null ? Show(field, after.Value) : Clip(raw, 200), after.Error));
                }
            results.Add(new(line.Line, key, target, problem, cells));
        }
        return results;

        string Show(CustomFieldEntity field, string value) => value.Length == 0 ? "" : CustomFieldRules.Display(field, value, users);
    }

    /// <summary>Übernimmt, was die Prüfung zulässt, und nennt je Ziel die geänderten Felder.</summary>
    public async Task<List<(FieldTarget Target, List<string> Fields)>> ApplyAsync(ImportRequest request, EffectiveAccess access, string by, CancellationToken ct)
    {
        var results = await CheckAsync(request, access, ct);
        var known = await db.CustomFields.AsNoTracking().Where(f => request.Fields!.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        var done = new List<(FieldTarget, List<string>)>();
        for (var n = 0; n < results.Count; n++)
        {
            var (result, line) = (results[n], request.Lines![n]);
            if (result.Problem is not null) continue;
            var changed = new List<string>();
            foreach (var cell in result.Cells.Where(c => c.Error is null && c.Before != c.After))
            {
                await fields.SetAsync(known[cell.FieldId], result.Target!.Scope, result.Target.Id, line.Values![request.Fields!.ToList().IndexOf(cell.FieldId)], by, ct);
                changed.Add(cell.Field);
            }
            if (changed.Count > 0) done.Add((result.Target!, changed));
        }
        return done;
    }

    private static List<FieldTarget> Hits(ILookup<string, FieldTarget> byKey, ImportLine line)
    {
        if (string.IsNullOrWhiteSpace(line.Key)) return [];
        var hits = byKey[line.Key.Replace("\0", "").Trim()].DistinctBy(t => t.Id).ToList();
        var customer = line.Customer?.Trim();
        return string.IsNullOrEmpty(customer) ? hits : [.. hits.Where(t => t.Customer.Equals(customer, StringComparison.OrdinalIgnoreCase))];
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}
