using System.Text.Json;
using Bastion.Server.Checks;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Snmp;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Scripts;

// SNMP-Vorlagen: Liste, Stammdaten, Werte, Übernehmen aus einer MIB und Ausprobieren an gespeicherten Werten.
public sealed partial class IndexModel
{
    private const string NoTemplate = "Diese SNMP-Vorlage gibt es nicht mehr.";
    private SnmpTemplates Templates => HttpContext.RequestServices.GetRequiredService<SnmpTemplates>();
    private MibLibrary Mibs => HttpContext.RequestServices.GetRequiredService<MibLibrary>();

    /// <summary>Stand einer Vorlage. Die Datenbank kennt nur Mikrosekunden.</summary>
    private static string Stamp(SnmpTemplateEntity t) => (t.UpdatedUtc.UtcTicks / 10).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Welche Checks welche Vorlage benutzen.</summary>
    private async Task<ILookup<Guid, string>> SnmpPlacesAsync(CancellationToken ct)
    {
        var checks = await db.Checks.AsNoTracking().Where(c => c.Sensor == SnmpTemplateSensor.SensorId).ToListAsync(ct);
        var packages = checks.Any(c => c.PackageId != null) ? await db.CheckPackages.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct) : [];
        return checks.ToLookup(c => Guid.TryParse(c.Settings.GetValueOrDefault(SnmpTemplateSensor.TemplateField), out var id) ? id : default, c => c.PackageId is { } p && packages.TryGetValue(p, out var name) ? $"{name}: {c.Name}" : c.Name);
    }

    /// <summary>Alle Vorlagen mit ihren Werten, ohne Zugangsdaten.</summary>
    public async Task<IActionResult> OnGetSnmpAsync(CancellationToken ct)
    {
        var places = await SnmpPlacesAsync(ct);
        return new JsonResult(new
        {
            ok = true,
            templates = (await db.SnmpTemplates.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct)).Select(t =>
            {
                var items = SnmpTemplateItem.Parse(t.ItemsJson);
                return new { t.Id, t.Name, category = Say(t.Category), maker = Say(t.Maker), deviceClass = Say(t.DeviceClass), description = Say(t.Description), t.Version, values = items.Count, words = Say(string.Join(' ', items.Select(i => $"{i.Name} {i.Group} {i.Oid} {i.Start}"))),
                    used = places[t.Id].Select(Say), updated = Ms(t.UpdatedUtc), by = t.UpdatedBy };
            }),
        });
    }

    /// <summary>Eine Vorlage. Von Community und Kennwörtern steht hier nur, ob es sie gibt.</summary>
    public async Task<IActionResult> OnGetSnmpTemplateAsync(Guid id, CancellationToken ct)
    {
        if (await db.SnmpTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) is not { } t) return Answer(false, NoTemplate);
        var secrets = Templates.Secrets(t);
        return new JsonResult(new
        {
            ok = true, t.Id, t.Name, category = Say(t.Category), maker = Say(t.Maker), deviceClass = Say(t.DeviceClass), description = Say(t.Description), t.Version, t.Port, timeout = t.TimeoutMs, t.Retries, user = Say(t.User), t.Level, t.Auth, t.Privacy,
            hasCommunity = secrets.Community is { Length: > 0 }, hasAuthPassword = secrets.AuthPassword is { Length: > 0 }, hasPrivacyPassword = secrets.PrivacyPassword is { Length: > 0 }, updated = Ms(t.UpdatedUtc), by = t.UpdatedBy, stamp = Stamp(t),
            items = Items(t), used = (await SnmpPlacesAsync(ct))[id].Select(Say),
        });
    }

    private List<object> Items(SnmpTemplateEntity t) => [.. SnmpTemplateItem.Parse(t.ItemsJson).Select(i => (object)new { item = i, symbol = Say(Symbol(i.Oid.Length > 0 ? i.Oid : i.Start.Length > 0 ? i.Start : i.Columns.Count > 0 ? i.Columns[0] : i.Depends.Count > 0 ? i.Depends[0] : "")) })];
    /// <summary>Name aus den MIBs, zum Beispiel upsBatteryStatus.0.</summary>
    private string Symbol(string oid) => oid.Length > 0 && Mibs.Index.Find(oid) is ({ Kind: MibKind.Scalar or MibKind.Column } node, var tail) ? node.Name + tail : "";

    /// <param name="Community">null = so lassen, leer = entfernen. Dasselbe gilt für die Kennwörter.</param>
    public sealed record SnmpBase(Guid? Id, string? Name, string? Category, string? Maker, string? DeviceClass, string? Description, string? Version, int? Port, int? Timeout, int? Retries, string? User, string? Level, string? Auth, string? Privacy,
        string? Community, string? AuthPassword, string? PrivacyPassword);

    /// <summary>Stammdaten anlegen oder ändern.</summary>
    public async Task<IActionResult> OnPostSnmpAsync([FromBody] SnmpBase? input, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibrarySnmp, ct)) return Denied(Permissions.LibrarySnmp);
        if (input is null) return Answer(false, "Die Angaben sind nicht angekommen.");
        var t = input.Id is { } id ? await db.SnmpTemplates.FirstOrDefaultAsync(x => x.Id == id, ct) : new() { Id = Guid.NewGuid() };
        if (t is null) return Answer(false, NoTemplate);
        var name = Validation.Clean(input.Name ?? t.Name, 100);
        if (name.Length == 0) return Answer(false, "Bitte einen Namen angeben.");
        if (await db.SnmpTemplates.AnyAsync(x => x.Id != t.Id && x.Name.ToLower() == name.ToLower(), ct)) return Answer(false, $"Eine SNMP-Vorlage „{name}“ gibt es schon.");
        var (port, timeout, retries) = (input.Port ?? t.Port, input.Timeout ?? t.TimeoutMs, input.Retries ?? t.Retries);
        if (port is < 1 or > 65535) return Answer(false, "Der Port liegt zwischen 1 und 65535.");
        if (timeout is < 100 or > 60_000) return Answer(false, "Der Timeout liegt zwischen 100 und 60.000 Millisekunden.");
        if (retries is < 0 or > 10) return Answer(false, "Möglich sind 0 bis 10 Wiederholungen.");
        static string Pick(string? wanted, string now, IReadOnlyList<string> from) => from.FirstOrDefault(x => x.Equals(wanted, StringComparison.OrdinalIgnoreCase)) ?? now;
        (t.Name, t.Category, t.Maker, t.DeviceClass, t.Description) = (name, Validation.Clean(input.Category ?? t.Category, 100), Validation.Clean(input.Maker ?? t.Maker, 100), Validation.Clean(input.DeviceClass ?? t.DeviceClass, 100), (CleanText.Of(input.Description ?? t.Description) ?? "").Trim());
        if (t.Description.Length > 2000) return Answer(false, "Die Beschreibung darf höchstens 2.000 Zeichen haben.");
        // Dieselbe Kategorie in anderer Schreibweise wäre eine zweite.
        if (t.Category.Length > 0) t.Category = (await db.SnmpTemplates.Where(x => x.Id != t.Id && x.Category.ToLower() == t.Category.ToLower()).Select(x => x.Category).FirstOrDefaultAsync(ct)) ?? t.Category;
        (t.Version, t.Port, t.TimeoutMs, t.Retries) = (Pick(input.Version, t.Version, SnmpOptions.Versions), port, timeout, retries);
        (t.User, t.Level, t.Auth, t.Privacy) = (Validation.Clean(input.User ?? t.User, 64), Pick(input.Level, t.Level, SnmpOptions.Levels), Pick(input.Auth, t.Auth, SnmpOptions.AuthMethods), Pick(input.Privacy, t.Privacy, SnmpOptions.PrivacyMethods));
        var (before, secrets) = (Templates.Secrets(t), Templates.Secrets(t));
        static string? Secret(string? wanted, string? now) => wanted is null ? now : wanted.Length == 0 ? null : wanted;
        if (new[] { input.Community, input.AuthPassword, input.PrivacyPassword }.Any(x => x?.Length > 200)) return Answer(false, "Community und Kennwörter dürfen höchstens 200 Zeichen haben.");
        secrets = secrets with { Community = Secret(input.Community, secrets.Community), AuthPassword = Secret(input.AuthPassword, secrets.AuthPassword), PrivacyPassword = Secret(input.PrivacyPassword, secrets.PrivacyPassword) };
        if (t.Version == SnmpOptions.V3 && t.User.Length > 0)
        {
            if (t.Level != SnmpOptions.NoAuth && secrets.AuthPassword is not { Length: >= 8 }) return Answer(false, "Das Kennwort für die Anmeldung braucht bei SNMP v3 mindestens 8 Zeichen.");
            if (t.Level == SnmpOptions.AuthPriv && secrets.PrivacyPassword is not { Length: >= 8 }) return Answer(false, "Das Kennwort für die Verschlüsselung braucht bei SNMP v3 mindestens 8 Zeichen.");
        }
        Templates.Seal(t, secrets);
        if (input.Id is null) db.SnmpTemplates.Add(t);
        await StoreAsync(t, input.Id is null ? "Angelegt" : secrets == before ? "Stammdaten geändert" : "Stammdaten und Zugang geändert", ct);
        return Answer(true, input.Id is null ? "Vorlage angelegt." : "Gespeichert.", new { id = t.Id });
    }

    private async Task StoreAsync(SnmpTemplateEntity t, string what, CancellationToken ct)
    {
        (t.UpdatedUtc, t.UpdatedBy) = (time.GetUtcNow(), User.Identity?.Name ?? "");
        await db.SaveChangesAsync(ct);
        await Templates.LoadAsync(db, ct);
        await audit.WriteAsync("snmptemplate.change", t.Name, what, ct);
    }

    /// <param name="Stamp">Stand, auf dem die Änderung beruht. Ist er älter, ändert sich nichts.</param>
    public sealed record SnmpItems(Guid Id, string? Stamp, List<SnmpTemplateItem>? Items);

    /// <summary>Ersetzt alle Werte einer Vorlage, in dieser Reihenfolge.</summary>
    public async Task<IActionResult> OnPostSnmpItemsAsync([FromBody] SnmpItems? input, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibrarySnmp, ct)) return Denied(Permissions.LibrarySnmp);
        if (input?.Items is not { } items) return Answer(false, "Die Angaben sind nicht angekommen.");
        if (await db.SnmpTemplates.FirstOrDefaultAsync(t => t.Id == input.Id, ct) is not { } t) return Answer(false, NoTemplate);
        if (input.Stamp is { Length: > 0 } stamp && stamp != Stamp(t)) return Answer(false, "Die Vorlage wurde inzwischen an anderer Stelle geändert. Lade die Seite neu und versuche es noch einmal.");
        if (items.Count > SnmpTemplateRules.MaxItems) return Answer(false, $"Eine Vorlage kann höchstens {SnmpTemplateRules.MaxItems} Werte haben.");
        List<SnmpTemplateItem> clean = [];
        foreach (var raw in items)
        {
            var (item, problem) = SnmpTemplateRules.Clean(raw);
            if (item is null) return Answer(false, items.Count > 1 && raw?.Name is { Length: > 0 } name ? $"{name}: {problem}" : problem!);
            clean.Add(clean.Exists(c => c.Id == item.Id) ? item with { Id = Guid.NewGuid() } : item);
        }
        // Alternativen stehen beieinander, dort wo die erste steht.
        clean = [.. clean.GroupBy(i => i.Group.Length > 0 ? i.Group.ToLowerInvariant() : i.Id.ToString()).SelectMany(g => g)];
        var before = SnmpTemplateItem.Parse(t.ItemsJson);
        t.ItemsJson = SnmpTemplateItem.Write(clean);
        var (added, gone) = (clean.Where(c => !before.Any(b => b.Id == c.Id)).Select(c => c.Name).ToList(), before.Where(b => !clean.Exists(c => c.Id == b.Id)).Select(b => b.Name).ToList());
        await StoreAsync(t, added.Count + gone.Count == 0 ? "Werte geändert" : string.Join(", ", new[] { added.Count > 0 ? $"Neu: {Few(added)}" : null, gone.Count > 0 ? $"Entfernt: {Few(gone)}" : null }.OfType<string>()), ct);
        return Answer(true, "Gespeichert.", new { stamp = Stamp(t), items = Items(t) });
        static string Few(List<string> names) => string.Join(", ", names.Take(5)) + (names.Count > 5 ? $" und {names.Count - 5} weitere" : "");
    }

    public async Task<IActionResult> OnPostSnmpDeleteAsync(string? ids, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibrarySnmp, ct)) return Denied(Permissions.LibrarySnmp);
        var wanted = Ids(ids);
        var rows = await db.SnmpTemplates.Where(t => wanted.Contains(t.Id)).ToListAsync(ct);
        if (rows.Count == 0) return Answer(false, NoTemplate);
        var places = await SnmpPlacesAsync(ct);
        if (rows.Find(r => places[r.Id].Any()) is { } used) return Answer(false, $"„{used.Name}“ wird noch benutzt: {string.Join(", ", places[used.Id].Take(5))}. Lösche zuerst diese Checks oder wähle dort eine andere Vorlage.");
        db.SnmpTemplates.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        await Templates.LoadAsync(db, ct);
        foreach (var r in rows) await audit.WriteAsync("snmptemplate.delete", r.Name, "", ct);
        return Answer(true, rows.Count == 1 ? "Vorlage gelöscht." : $"{rows.Count} Vorlagen gelöscht.");
    }

    public async Task<IActionResult> OnPostSnmpCopyAsync(Guid id, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibrarySnmp, ct)) return Denied(Permissions.LibrarySnmp);
        if (await db.SnmpTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) is not { } t) return Answer(false, NoTemplate);
        var (secrets, source) = (Templates.Secrets(t), t.Name);
        var names = await db.SnmpTemplates.Select(x => x.Name.ToLower()).ToListAsync(ct);
        var end = " (Kopie)";
        for (var n = 2; names.Contains((source[..Math.Min(source.Length, 100 - end.Length)] + end).ToLowerInvariant()); n++) end = $" (Kopie {n})";
        (t.Id, t.Name) = (Guid.NewGuid(), source[..Math.Min(source.Length, 100 - end.Length)] + end);
        Templates.Seal(t, secrets);
        t.ItemsJson = SnmpTemplateItem.Write([.. SnmpTemplateItem.Parse(t.ItemsJson).Select(i => i with { Id = Guid.NewGuid() })]);
        db.SnmpTemplates.Add(t);
        await StoreAsync(t, $"Kopie von {source}", ct);
        return Answer(true, "Kopiert.", new { id = t.Id });
    }

    /// <summary>Legt ein Check-Paket mit einem Check nach dieser Vorlage an.</summary>
    public async Task<IActionResult> OnPostSnmpPackageAsync(Guid id, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.ChecksEditPackages, ct)) return Denied(Permissions.ChecksEditPackages);
        if (Templates.Find(id.ToString()) is not { } t) return Answer(false, NoTemplate);
        if (Templates.ProblemOf(id.ToString()) is { } empty) return Answer(false, empty);
        var checks = new CheckPackageState(t.Name, "", Checks: [new(null, SnmpTemplateSensor.SensorId, t.Name, 300, new() { [SnmpTemplateSensor.TemplateField] = t.Id.ToString() }, [])]);
        var store = HttpContext.RequestServices.GetRequiredService<CheckPackageStore>();
        var name = t.Name;
        for (var n = 2; await db.CheckPackages.AnyAsync(p => p.Name.ToLower() == name.ToLower(), ct); n++) { var end = $" ({n})"; name = t.Name[..Math.Min(t.Name.Length, 100 - end.Length)] + end; }
        var (package, problem) = await store.CreateAsync(name, $"SNMP-Vorlage „{t.Name}“", User.Identity?.Name ?? "", ct, checks);
        return package is null ? Answer(false, problem!) : Answer(true, "Check-Paket angelegt. Es gilt für kein Gerät, bis du es zuweist.", new { id = package.Id });
    }

    // ---------- Aus einer MIB ----------

    private static bool Readable(MibNode n) => n is { Kind: MibKind.Scalar or MibKind.Column, Type: not null } && n.Access is not ("not-accessible" or "accessible-for-notify" or "write-only");
    /// <summary>Art des Werts, wie sie unter „Rückgabewerte“ steht.</summary>
    internal static string Returns(MibType? type) => type?.Base switch
    {
        "INTEGER" => "Integer", "Integer32" => "Integer32", "Unsigned32" or "UInteger32" => "UInteger32", "Gauge32" or "Gauge" => "Gauge32", "Counter32" or "Counter" => "Counter32", "Counter64" => "Counter64", "TimeTicks" => "TimeTicks",
        "OCTET STRING" => "OctetString", "OBJECT IDENTIFIER" => "ObjectIdentifier", "BITS" or "BIT STRING" => "BitString", "IpAddress" or "NetworkAddress" => "IpAddress", "Opaque" => "Opaque", "NsapAddress" => "NsapAddress", _ => "",
    };
    private object Node(MibNode n) => new
    {
        n.Name, column = n.Kind == MibKind.Column, oid = n.Kind == MibKind.Scalar ? n.Oid + ".0" : n.Oid, returns = Returns(n.Type), unit = Say(n.Units ?? ""), about = Say(About(n.Description)),
        label = n.Kind == MibKind.Column && MibIndex.Parent(n.Oid) is { } row && Mibs.Index.LabelColumn(row) is { } column && column != n.Oid ? column : null,
        map = n.Type?.Names?.OrderBy(x => x.Key).Select(x => new { value = x.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), text = Say(x.Value) }),
    };
    private static string About(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is var line && line.Length > 300 ? line[..300] + "…" : line;

    /// <summary>Hochgeladene MIBs mit lesbaren Werten.</summary>
    public IActionResult OnGetSnmpMibs() => new JsonResult(new
    {
        ok = true, mibs = Mibs.Index.Modules.Keys.Select(m => new { module = Say(m), values = Mibs.Index.Of(m).Count(Readable) }).Where(m => m.values > 0).OrderBy(m => m.module.Text, StringComparer.OrdinalIgnoreCase),
    });

    /// <summary>Werte einer MIB, sortiert nach Gruppe und Tabelle.</summary>
    public IActionResult OnGetSnmpMib(string? module)
    {
        var groups = Mibs.Index.Of(module ?? "").Where(Readable).GroupBy(n => MibIndex.Parent(n.Oid) is { } above ? n.Kind == MibKind.Column ? MibIndex.Parent(above) ?? above : above : "").Select(g => new
        {
            oid = g.Key, title = Say(Mibs.Index.ByOid.GetValueOrDefault(g.Key)?.Name ?? g.Key), table = g.First().Kind == MibKind.Column, nodes = g.Select(Node),
        });
        return new JsonResult(new { ok = true, groups });
    }

    /// <summary>Vorschläge beim Tippen einer OID oder eines Namens.</summary>
    public IActionResult OnGetSnmpNames(string? q)
    {
        var word = (q ?? "").Trim().TrimStart('.');
        if (word.Length < 2) return new JsonResult(new { ok = true, nodes = Array.Empty<object>() });
        var byNumber = char.IsAsciiDigit(word[0]);
        var hits = Mibs.Index.ByOid.Values.Where(n => Readable(n) && (byNumber ? n.Oid.StartsWith(word, StringComparison.Ordinal) : n.Name.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(n => !byNumber && n.Name.StartsWith(word, StringComparison.OrdinalIgnoreCase)).ThenBy(n => n.Name.Length).ThenBy(n => n.Name, StringComparer.Ordinal).Take(20);
        return new JsonResult(new { ok = true, nodes = hits.Select(Node) });
    }

    // ---------- Ausprobieren ----------

    private async Task<IQueryable<NetworkDeviceEntity>> SnmpDevicesAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var customers = await db.Customers.Select(c => c.Id).ToListAsync(ct);
        var mine = customers.Where(c => access.Has(Permissions.DevicesViewSnmp, c)).ToList();
        return db.NetworkDevices.AsNoTracking().Where(d => mine.Contains(d.CustomerId) && db.SnmpWalks.Any(w => w.DeviceId == d.Id));
    }

    /// <summary>Netzwerkgeräte, von denen SNMP-Werte gespeichert sind.</summary>
    public async Task<IActionResult> OnGetSnmpDevicesAsync(CancellationToken ct)
    {
        var rows = await (await SnmpDevicesAsync(ct)).OrderBy(d => d.Name).Select(d => new { d.Id, d.Name, d.Host, Customer = d.Customer!.Name, At = db.SnmpWalks.Where(w => w.DeviceId == d.Id).Select(w => w.AtUtc).First() }).ToListAsync(ct);
        return new JsonResult(new { ok = true, devices = rows.Select(d => new { d.Id, d.Name, host = Say(d.Host), customer = Say(d.Customer), at = Ms(d.At) }) });
    }

    /// <summary>Wertet die Vorlage mit den zuletzt gespeicherten Werten eines Netzwerkgeräts aus. Gelesen wird dafür nichts.</summary>
    public async Task<IActionResult> OnGetSnmpTryAsync(Guid id, Guid device, CancellationToken ct)
    {
        if (Templates.Find(id.ToString()) is not { } t) return Answer(false, NoTemplate);
        if (!await (await SnmpDevicesAsync(ct)).AnyAsync(d => d.Id == device, ct)) return Answer(false, "Von diesem Gerät sind keine SNMP-Werte gespeichert, oder dir fehlt das Recht, sie zu sehen.");
        if (await HttpContext.RequestServices.GetRequiredService<SnmpWalks>().ReadingAsync(db, device, Mibs.Index, ct) is not { } values) return Answer(false, "Von diesem Gerät sind keine SNMP-Werte gespeichert.");
        var lines = SnmpTemplateRules.Evaluate(t.Items, values);
        var (reading, _) = SnmpTemplateRules.Result(lines);
        return new JsonResult(new
        {
            ok = true, status = CheckViews.Status((short)reading.Status), message = Texts.Say(reading.Message),
            lines = lines.Select(l => new { title = Say(l.Name), source = Say(l.Used is { } u && u.Name != l.Name ? u.Name : ""), l.Rated, l.More, rows = l.Rows.Select(r => new { title = Say(r.Label ?? ""), text = Say(r.Text), r.Status }) }),
        });
    }

    /// <summary>Vorlagen für das Formular eines Checks.</summary>
    public IActionResult OnGetSnmpPick() => new JsonResult(new
    {
        ok = true, templates = Templates.All.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(t => new { t.Id, t.Name, about = Say(string.Join(" · ", new[] { t.Maker, t.DeviceClass }.Where(x => x.Length > 0))), access = t.Access is not null,
            lines = t.Items.GroupBy(i => i.Group.Length > 0 ? i.Group.ToLowerInvariant() : i.Id.ToString()).Select(g => new { title = Say(g.First().Line), ids = g.Select(i => SnmpTemplateSensor.Short(i.Id)) }) }),
    });
}
