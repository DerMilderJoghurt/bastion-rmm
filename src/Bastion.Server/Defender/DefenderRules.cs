using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Defender;

/// <summary>Eine Ausnahme in einer Vorgabe.</summary>
public sealed record RuleExclusion(string Kind, string Value, string? Note = null)
{
    /// <summary>So nennt sie auch der Agent.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Key => $"{Kind}|{Value}";
}

/// <summary>Vorgaben für Microsoft Defender auf einer Ebene (ab 0.100.0). Was hier nicht steht, erbt sie.</summary>
public sealed record DefenderRule
{
    public const int MaxExclusions = 300, MaxNote = 200;
    public static readonly DefenderRule Empty = new();

    /// <summary>Schlüssel aus <see cref="DefenderSettings"/> → Wert.</summary>
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<RuleExclusion> Exclusions { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore] public bool SaysNothing => Values.Count == 0 && Exclusions.Count == 0;

    public static DefenderRule Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        try { return JsonSerializer.Deserialize<DefenderRule>(json, JsonSerializerOptions.Web)?.Clean() ?? Empty; }
        catch (JsonException) { return Empty; }
    }

    /// <summary>Lässt weg, was Bastion nicht (mehr) kennt oder was Windows nicht annimmt.</summary>
    public DefenderRule Clean() => new()
    {
        Values = (Values ?? Empty.Values).Select(v => (Setting: DefenderSettings.Find(v.Key), v.Value)).Where(v => v.Setting is not null && v.Value is not null).Select(v => (v.Setting!.Key, Setting: v.Setting!, Value: DefenderSettings.Clean(v.Setting!, v.Value)))
            .Where(v => DefenderSettings.Error(v.Setting, v.Value) is null).OrderBy(v => v.Key, StringComparer.Ordinal).ToDictionary(v => v.Key, v => v.Value),
        Exclusions = (Exclusions ?? []).Where(x => x?.Value is not null).Select(x => x with { Value = DefenderExclusions.Clean(x.Kind, x.Value), Note = string.IsNullOrWhiteSpace(x.Note) ? null : CleanText.Of(x.Note)!.Trim() is var n && n.Length > MaxNote ? n[..MaxNote] : CleanText.Of(x.Note)!.Trim() })
            .Where(x => DefenderExclusions.Error(x.Kind, x.Value) is null).DistinctBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Take(MaxExclusions).ToList(),
    };

    /// <summary>null = legt nichts fest.</summary>
    public string? ToJson() => Clean() is { SaysNothing: false } rule ? JsonSerializer.Serialize(rule, JsonSerializerOptions.Web) : null;

    /// <summary>Für den Activity Feed.</summary>
    public string Describe()
    {
        var parts = DefenderSettings.All.Where(s => Values.ContainsKey(s.Key)).Select(s => $"{s.Title}: {s.Say(Values[s.Key])}").ToList();
        if (Exclusions.Count > 0) parts.Add($"Ausnahmen: {string.Join(", ", Exclusions.Select(x => x.Value))}");
        return parts.Count == 0 ? "nichts vorgegeben" : string.Join(", ", parts);
    }
}

/// <summary>Von welcher Ebene etwas kommt.</summary>
/// <param name="Level">all, customer, site oder device.</param>
public sealed record DefenderOrigin(string Level, Guid? Id, string? Name)
{
    public const string All = "all", Customer = "customer", Site = "site", Device = "device";
    public static readonly DefenderOrigin Global = new(All, null, null);
    public string Text => Level switch { All => "Global", Customer => $"Kunde „{Name}“", Site => $"Standort „{Name}“", _ => "Eigener Wert" };
}

public sealed record PlannedValue(string Value, DefenderOrigin From);
public sealed record PlannedExclusion(RuleExclusion Entry, DefenderOrigin From);

/// <summary>Was für ein Gerät gilt, aus allen Ebenen zusammengesetzt.</summary>
public sealed record DefenderPlan(IReadOnlyDictionary<string, PlannedValue> Values, IReadOnlyList<PlannedExclusion> Exclusions)
{
    public static readonly DefenderPlan Nothing = new(new Dictionary<string, PlannedValue>(), []);
    public bool SaysNothing => Values.Count == 0 && Exclusions.Count == 0;

    /// <summary>Ändert sich, sobald ein Wert oder eine Ausnahme anders ist.</summary>
    public string Key => SaysNothing ? "" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value.Value}").Concat(Exclusions.Select(x => x.Entry.Key.ToLowerInvariant()).Order(StringComparer.Ordinal))))))[..32];

    /// <summary>Die genaueste Ebene zuerst. Ausnahmen aller Ebenen gelten zusammen.</summary>
    public static DefenderPlan Merge(IEnumerable<(DefenderRule Rule, DefenderOrigin From)> layers)
    {
        var values = new Dictionary<string, PlannedValue>();
        var exclusions = new Dictionary<string, PlannedExclusion>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rule, from) in layers)
        {
            foreach (var (key, value) in rule.Values) values.TryAdd(key, new(value, from));
            foreach (var entry in rule.Exclusions) exclusions.TryAdd(entry.Key, new(entry, from));
        }
        return values.Count + exclusions.Count == 0 ? Nothing : new(values, [.. exclusions.Values]);
    }
}

/// <summary>Speichert die Vorgaben je Ebene und setzt sie für ein Gerät zusammen. Global steht in den Einstellungen, der Rest am Kunden, Standort oder Gerät.</summary>
public sealed class DefenderRules
{
    internal const string Key = "defender.rule";
    private volatile DefenderRule _global = DefenderRule.Empty;
    public DefenderRule Global => _global;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _global = DefenderRule.Parse(await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct));

    public async Task SaveGlobalAsync(BastionDbContext db, DefenderRule rule, CancellationToken ct)
    {
        rule = rule.Clean();
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = rule.ToJson() ?? "";
        await db.SaveChangesAsync(ct);
        _global = rule;
    }

    /// <summary>Eine Ebene anders als gespeichert, um vor dem Speichern zu sehen, was das bewirkt.</summary>
    public sealed record Instead(string Level, Guid? Id, DefenderRule Rule);

    public async Task<Dictionary<Guid, DefenderPlan>> ResolveAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct, Instead? instead = null)
    {
        var devices = await agents.AsNoTracking().Select(a => new { a.Id, a.DefenderRuleJson, a.SiteId }).ToListAsync(ct);
        var ids = devices.Select(d => d.SiteId).OfType<Guid>().Distinct().ToList();
        var sites = await db.Sites.AsNoTracking().Where(s => ids.Contains(s.Id)).Select(s => new { s.Id, s.Name, s.DefenderRuleJson, s.CustomerId, Customer = s.Customer!.Name, Above = s.Customer.DefenderRuleJson }).ToListAsync(ct);
        DefenderRule Of(string level, Guid? id, string? json) => instead is not null && instead.Level == level && instead.Id == id ? instead.Rule : DefenderRule.Parse(json);
        var global = (Rule: instead?.Level == DefenderOrigin.All ? instead.Rule : Global, DefenderOrigin.Global);
        var layers = sites.ToDictionary(s => s.Id, s => new (DefenderRule, DefenderOrigin)[]
        {
            (Of(DefenderOrigin.Site, s.Id, s.DefenderRuleJson), new(DefenderOrigin.Site, s.Id, s.Name)), (Of(DefenderOrigin.Customer, s.CustomerId, s.Above), new(DefenderOrigin.Customer, s.CustomerId, s.Customer)), global,
        });
        return devices.ToDictionary(d => d.Id, d => DefenderPlan.Merge([(Of(DefenderOrigin.Device, d.Id, d.DefenderRuleJson), new(DefenderOrigin.Device, d.Id, null)), .. d.SiteId is { } site && layers.TryGetValue(site, out var above) ? above : [global]]));
    }

    /// <summary>Was die Ebenen darüber vorgeben, für „Erbt: …“.</summary>
    public async Task<DefenderPlan> AboveAsync(BastionDbContext db, string level, Guid? id, CancellationToken ct)
    {
        if (level == DefenderOrigin.All) return DefenderPlan.Nothing;
        List<(DefenderRule, DefenderOrigin)> layers = [];
        var site = level == DefenderOrigin.Device ? await db.Agents.Where(a => a.Id == id).Select(a => a.SiteId).FirstOrDefaultAsync(ct) : null;
        if (site is { } own && await db.Sites.AsNoTracking().Where(s => s.Id == own).Select(s => new { s.Id, s.Name, s.DefenderRuleJson }).FirstOrDefaultAsync(ct) is { } s) layers.Add((DefenderRule.Parse(s.DefenderRuleJson), new(DefenderOrigin.Site, s.Id, s.Name)));
        var below = level == DefenderOrigin.Site ? id : site;
        if (level != DefenderOrigin.Customer && below is not null && await db.Sites.AsNoTracking().Where(x => x.Id == below).Select(x => new { x.CustomerId, x.Customer!.Name, x.Customer.DefenderRuleJson }).FirstOrDefaultAsync(ct) is { } c)
            layers.Add((DefenderRule.Parse(c.DefenderRuleJson), new(DefenderOrigin.Customer, c.CustomerId, c.Name)));
        layers.Add((Global, DefenderOrigin.Global));
        return DefenderPlan.Merge(layers);
    }
}
