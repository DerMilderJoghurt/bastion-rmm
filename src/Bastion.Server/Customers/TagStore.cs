using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Bastion.Server.Customers;

/// <summary>Wer ein Tag hat.</summary>
/// <param name="Kind">customer, site, device oder rule.</param>
/// <param name="Mode">here, both und pass wie in <see cref="TagBox"/>, inherited = von woanders.</param>
/// <param name="From">Nur bei inherited: „Vererbt von Kunde „…““.</param>
public sealed record TagUse(string Tag, string Kind, Guid Id, string Name, string? Sub, string Mode, string? From = null)
{
    public string Href { get; init; } = Kind switch { "customer" => $"/customers/{Id}", "site" => $"/sites/{Id}", "rule" => $"/assignments/{Id}", _ => $"/devices/{Id}" };
}

/// <summary>Eine Stelle, die nach dem Tag entscheidet. Solange es sie gibt, lässt sich das Tag nicht löschen, sonst träfe sie auf einmal andere Geräte.</summary>
public sealed record TagLock(string Tag, string Name, string Note, string? Href);

/// <summary>Alle Tags mit Farbe und Verwendung (ab 0.71.0), für „Felder &amp; Tags“ in den Einstellungen.</summary>
public sealed partial class TagStore(BastionDbContext db, AssignmentActions actions, TimeProvider time)
{
    public const int MaxName = 40;

    // ---- Farben ----
    public static readonly IReadOnlyList<(string Color, string Label)> Palette =
    [
        ("#f05252", "Rot"), ("#f97316", "Orange"), ("#eab308", "Gelb"), ("#84cc16", "Limette"), ("#3fbf6a", "Grün"), ("#14b8a6", "Petrol"), ("#22b8cf", "Cyan"),
        ("#2f9bff", "Hellblau"), ("#4c7dff", "Blau"), ("#8b5cf6", "Violett"), ("#c94fe0", "Magenta"), ("#ec4899", "Pink"),
    ];
    [GeneratedRegex("^#[0-9a-f]{6}$")] private static partial Regex Hex();
    /// <summary>null = ungültig, leer = ohne Farbe.</summary>
    public static string? CleanColor(string? color) => (color ?? "").Trim().ToLowerInvariant() is var c && (c.Length == 0 || Hex().IsMatch(c)) ? c : null;

    /// <summary>Wer irgendwo Tags vergeben darf, darf ihnen auch eine Farbe geben. Sie gilt überall.</summary>
    public static bool MayColor(EffectiveAccess access) => access.HasGlobal(Permissions.TagsManageEdit) || access.HasAny(Permissions.DevicesEditTags) || access.HasAny(Permissions.CustomersEditNotes) || access.HasGlobal(Permissions.AssignmentsEditChange);

    /// <summary>
    /// Regeln für alle Tags mit Farbe. Jedes Schild trägt nur seinen Namen in data-tag-name, die Farbe kommt von hier. So stimmt sie überall,
    /// auch in Listen, die erst im Browser entstehen.
    /// </summary>
    public static string Css(IEnumerable<(string Name, string Color)> tags)
    {
        var list = tags.ToList();
        if (list.Count == 0) return "";
        var css = new StringBuilder();
        foreach (var (name, color) in list) css.Append("[data-tag-name=\"").Append(Escape(name)).Append("\" i]{--tag:").Append(color).Append("}\n");
        // Doppelt :root, damit die Farbe auch gegen .tag.inherited und .tag.tag-chip gewinnt.
        css.Append(":root:root :is(").AppendJoin(',', list.Select(t => $"[data-tag-name=\"{Escape(t.Name)}\" i]")).Append("){background:color-mix(in srgb,var(--tag) 20%,transparent);border-color:color-mix(in srgb,var(--tag) 55%,transparent);color:color-mix(in srgb,var(--tag) 45%,var(--ink))}\n");
        return css.ToString();
    }

    /// <summary>Alles außer Buchstaben und Ziffern als Nummer: So kann kein Name aus der Zeichenkette ausbrechen.</summary>
    private static string Escape(string name)
    {
        var text = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
            if (Rune.IsLetterOrDigit(rune)) text.Append(rune.ToString()); else text.Append('\\').Append(rune.Value.ToString("x", CultureInfo.InvariantCulture)).Append(' ');
        return text.ToString();
    }

    // ---- Bekannte Tags ----
    /// <summary>Tags aus allem, was gerade gespeichert wird.</summary>
    internal static List<string> Collect(ChangeTracker tracker)
    {
        List<string> names = [];
        foreach (var e in tracker.Entries())
        {
            if (e.State is not (EntityState.Added or EntityState.Modified) || e.Entity is not (AgentEntity or NetworkDeviceEntity or CustomerEntity or SiteEntity or AssignmentRuleEntity)) continue;
            foreach (var p in e.Properties)
                if (p.Metadata.Name is "Tags" or "InheritedTags" && (e.State == EntityState.Added || p.IsModified) && p.CurrentValue is IEnumerable<string> tags) names.AddRange(tags);
        }
        return names;
    }

    internal static async Task RememberAsync(BastionDbContext db, IEnumerable<string> names, CancellationToken ct)
    {
        var list = names.Select(n => n.Trim()).Where(n => n.Length > 0).DistinctBy(TagEntity.KeyOf).ToArray();
        if (list.Length == 0) return;
        var keys = list.Select(TagEntity.KeyOf).ToArray();
        await db.Database.ExecuteSqlAsync($"INSERT INTO tags (key, name, created_utc) SELECT k, n, now() FROM unnest({keys}, {list}) AS t(k, n) ON CONFLICT (key) DO NOTHING", ct);
    }

    // ---- Verwendung ----
    private sealed record Holder(string Kind, Guid Id, string Name, string? Sub, IReadOnlyList<string> Tags, IReadOnlyList<string> Passing, string? Href = null);

    /// <summary>Alle Stellen, an denen Tags stehen, eigene und geerbte.</summary>
    public async Task<List<TagUse>> UsesAsync(CancellationToken ct)
    {
        List<Holder> holders =
        [
            .. (await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Name, c.Tags, c.InheritedTags }).ToListAsync(ct)).Select(c => new Holder("customer", c.Id, c.Name, null, c.Tags, c.InheritedTags)),
            .. (await db.Sites.AsNoTracking().Select(s => new { s.Id, s.Name, Customer = s.Customer!.Name, s.Tags, s.InheritedTags }).ToListAsync(ct)).Select(s => new Holder("site", s.Id, s.Name, s.Customer, s.Tags, s.InheritedTags)),
            .. (await db.Agents.AsNoTracking().Select(a => new { a.Id, a.Hostname, Site = a.Site!.Name, Customer = a.Site.Customer!.Name, a.Tags }).ToListAsync(ct)).Select(a => new Holder("device", a.Id, a.Hostname, Join(a.Customer, a.Site), a.Tags, [])),
            .. (await db.NetworkDevices.AsNoTracking().Select(d => new { d.Id, d.Name, Site = d.Site!.Name, Customer = d.Customer!.Name, d.Tags }).ToListAsync(ct)).Select(d => new Holder("device", d.Id, d.Name, Join(d.Customer, d.Site), d.Tags, [], $"/network-devices/{d.Id}")),
            .. (await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null).Select(r => new { r.Id, r.Name, r.Active, r.Tags, r.InheritedTags }).ToListAsync(ct)).Select(r => new Holder("rule", r.Id, r.Name, r.Active ? null : "Inaktiv", r.Tags, r.InheritedTags)),
        ];
        var (sites, devices) = (await TagInheritance.LoadAsync(db, "site", null, ct), await TagInheritance.LoadAsync(db, "device", null, ct));
        List<TagUse> uses = [];
        foreach (var h in holders)
        {
            foreach (var t in TagInheritance.Join(h.Tags, h.Passing)) uses.Add(Use(t, h, !Has(h.Passing, t) ? "here" : Has(h.Tags, t) ? "both" : "pass"));
            foreach (var t in h.Kind == "site" ? sites[h.Id] : h.Kind == "device" ? devices[h.Id] : []) uses.Add(Use(t.Name, h, "inherited", t.Text));
        }
        return [.. uses.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase)];

        static string? Join(string? customer, string? site) => customer is null ? null : site is null ? customer : $"{customer} · {site}";
        static bool Has(IReadOnlyList<string> list, string tag) => list.Contains(tag, StringComparer.OrdinalIgnoreCase);
        static TagUse Use(string tag, Holder h, string mode, string? from = null) => new TagUse(tag, h.Kind, h.Id, h.Name, h.Sub, mode, from) is var use && h.Href is { } href ? use with { Href = href } : use;
    }

    private static readonly HashSet<string> TagFields = ["tags", "customerTags"];
    /// <summary>„in“ und „nicht in“ nehmen mehrere Werte mit Komma, die übrigen genau einen.</summary>
    internal static IEnumerable<string> TagsOf(FilterNode node) => !TagFields.Contains(node.Field ?? "") || string.IsNullOrWhiteSpace(node.Value) ? []
        : node.Cmp is "in" or "notin" ? node.Value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [node.Value.Trim()];

    /// <summary>Bedingungen und Ausnahmen, die nach Tags fragen. Was später dazukommt, etwa Workflows, gehört mit in diese Liste.</summary>
    public async Task<List<TagLock>> LocksAsync(CancellationToken ct)
    {
        List<TagLock> locks = [];
        foreach (var r in (await db.AssignmentRules.AsNoTracking().ToListAsync(ct)).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var (name, href) = ($"Zuweisung „{r.Name}“" + (r.PilotOf is null ? "" : " (Testphase)"), $"/assignments/{r.PilotOf ?? r.Id}");
            foreach (var t in AssignmentBranches.Of(r).Nodes.SelectMany(TagsOf).Distinct(StringComparer.OrdinalIgnoreCase)) locks.Add(new(t, name, "in einer Bedingung", href));
            foreach (var e in AssignmentException.Parse(r.ExceptionsJson).Where(e => e.Kind == "tag" && e.Tag is not null)) locks.Add(new(e.Tag!.Trim(), name, "als Ausnahme", href));
        }
        foreach (var e in (await GlobalExceptions.LoadAsync(db, ct)).Where(e => e.Kind == "tag" && e.Tag is not null)) locks.Add(new(e.Tag!.Trim(), "Globale Ausnahmen", GlobalExceptions.Reach(e), "/assignments/exceptions"));
        foreach (var f in await db.CustomFields.AsNoTracking().Where(f => f.OnlyJson != null).OrderBy(f => f.Name).ToListAsync(ct))
            foreach (var e in CustomFields.FieldReach.Of(f).Where(e => e.Kind == "tag" && e.Tag is not null)) locks.Add(new(e.Tag!.Trim(), $"Eigenes Feld „{f.Name}“", "unter „Nur bei“", "/settings/fields"));
        return locks;
    }

    // ---- Ändern ----
    /// <summary>Was am Namen nicht stimmt, null = er geht.</summary>
    public static string? NameError(string name) => name.Length is 0 or > MaxName ? $"Der Name fehlt oder ist länger als {MaxName} Zeichen."
        : name.Any(c => char.IsControl(c) || c is ',' or ';') ? "Komma und Semikolon trennen Tags und können nicht im Namen stehen." : null;

    private static readonly (string Table, string Column)[] Columns =
        [("agents", "tags"), ("network_devices", "tags"), ("customers", "tags"), ("customers", "inherited_tags"), ("sites", "tags"), ("sites", "inherited_tags"), ("assignment_rules", "tags"), ("assignment_rules", "inherited_tags")];

    /// <summary>Benennt ein Tag überall um: an allen Stellen, in Bedingungen, Ausnahmen, „Nur bei“ und in früheren Fassungen der Zuweisungen.</summary>
    public async Task RenameAsync(string old, string name, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
#pragma warning disable EF1002 // Tabellen und Spalten stehen fest in Columns, die Namen gehen als Parameter hinein.
        foreach (var (table, column) in Columns)
            await db.Database.ExecuteSqlRawAsync($"UPDATE {table} SET {column} = ARRAY(SELECT CASE WHEN lower(t) = lower({{0}}) THEN {{1}} ELSE t END FROM unnest({column}) WITH ORDINALITY AS u(t, n) ORDER BY n) WHERE EXISTS (SELECT 1 FROM unnest({column}) AS t WHERE lower(t) = lower({{0}}))", [old, name], ct);
#pragma warning restore EF1002
        foreach (var r in await db.AssignmentRules.ToListAsync(ct))
        {
            var branches = AssignmentBranches.Of(r);
            if (branches.Nodes.Count(n => Rename(n, old, name)) > 0) branches.Store(r);
            if (Rename(AssignmentException.Parse(r.ExceptionsJson), old, name) is { } next) r.ExceptionsJson = AssignmentException.Serialize(next);
        }
        foreach (var f in await db.CustomFields.Where(f => f.OnlyJson != null).ToListAsync(ct))
            if (Rename(AssignmentException.Parse(f.OnlyJson), old, name) is { } next) f.OnlyJson = AssignmentException.Serialize(next);
        // Sonst brächte „Zurückholen“ einen Namen zurück, den es nicht mehr gibt.
        foreach (var v in await db.AssignmentVersions.Where(v => EF.Functions.ILike(v.Json, "%tag%")).ToListAsync(ct))
            if (AssignmentState.Parse(v.Json) is { } state && Rename(state, old, name) is { } next) v.Json = next.ToJson();
        if (Rename([.. await GlobalExceptions.LoadAsync(db, ct)], old, name) is { } globals) await GlobalExceptions.SaveAsync(db, globals, ct);
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Key == TagEntity.KeyOf(old), ct);
        if (tag?.Key == TagEntity.KeyOf(name)) tag.Name = name;
        else
        {
            if (tag is not null) db.Tags.Remove(tag);
            db.Tags.Add(new() { Key = TagEntity.KeyOf(name), Name = name, Color = tag?.Color, Shared = tag?.Shared == true, CreatedUtc = tag?.CreatedUtc ?? time.GetUtcNow() });
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await actions.RefreshAsync(db, ct);
    }

    internal static bool Rename(FilterNode node, string old, string name)
    {
        if (!TagsOf(node).Contains(old, StringComparer.OrdinalIgnoreCase)) return false;
        node.Value = string.Join(", ", TagsOf(node).Select(t => t.Equals(old, StringComparison.OrdinalIgnoreCase) ? name : t));
        return true;
    }
    private static List<AssignmentException>? Rename(List<AssignmentException> list, string old, string name)
    {
        bool Is(AssignmentException e) => e.Kind == "tag" && e.Tag?.Trim().Equals(old, StringComparison.OrdinalIgnoreCase) == true;
        return list.Any(Is) ? [.. list.Select(e => Is(e) ? e with { Tag = name } : e)] : null;
    }
    internal static AssignmentState? Rename(AssignmentState state, string old, string name)
    {
        List<string>? Names(List<string>? list) => list?.Select(t => t.Equals(old, StringComparison.OrdinalIgnoreCase) ? name : t).ToList();
        var nodes = (state.Rules ?? []).SelectMany(r => r.Filter?.Descendants() ?? []).ToList().Count(n => Rename(n, old, name));
        var exceptions = Rename(state.Exceptions ?? [], old, name);
        var own = (state.Tags ?? []).Concat(state.InheritedTags ?? []).Contains(old, StringComparer.OrdinalIgnoreCase);
        return nodes == 0 && exceptions is null && !own ? null : state with { Tags = Names(state.Tags), InheritedTags = Names(state.InheritedTags), Exceptions = exceptions ?? state.Exceptions };
    }

    /// <summary>Nimmt ein Tag überall weg. Ob eine Bedingung daran hängt, hat der Aufrufer geprüft.</summary>
    public async Task DeleteAsync(string name, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
#pragma warning disable EF1002 // Tabellen und Spalten stehen fest in Columns, die Namen gehen als Parameter hinein.
        foreach (var (table, column) in Columns)
            await db.Database.ExecuteSqlRawAsync($"UPDATE {table} SET {column} = ARRAY(SELECT t FROM unnest({column}) WITH ORDINALITY AS u(t, n) WHERE lower(t) <> lower({{0}}) ORDER BY n) WHERE EXISTS (SELECT 1 FROM unnest({column}) AS t WHERE lower(t) = lower({{0}}))", [name], ct);
#pragma warning restore EF1002
        await db.Tags.Where(t => t.Key == TagEntity.KeyOf(name)).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        await actions.RefreshAsync(db, ct);
    }

    /// <returns>false = die Farbe war schon so.</returns>
    public async Task<bool> ColorAsync(string name, string color, CancellationToken ct)
    {
        await RememberAsync(db, [name], ct);
        var value = color.Length == 0 ? null : color;
        return await db.Tags.Where(t => t.Key == TagEntity.KeyOf(name) && t.Color != value).ExecuteUpdateAsync(s => s.SetProperty(t => t.Color, value), ct) > 0;
    }

    /// <summary>Gibt eigenen und vererbten Tags eines Kunden, Standorts oder einer Zuweisung dieses Tag in der gewünschten Stufe.</summary>
    internal static (List<string> Tags, List<string> Passing) With(IEnumerable<string> tags, IEnumerable<string> passing, string name, string mode)
    {
        static List<string> Put(IEnumerable<string> list, string name, bool on) => [.. list.Where(t => !t.Equals(name, StringComparison.OrdinalIgnoreCase)), .. on ? new[] { name } : []];
        return (Put(tags, name, mode != "pass"), Put(passing, name, mode != "here"));
    }
}
