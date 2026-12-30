using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Patching;
using Bastion.Server.Updates;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Packages;

/// <summary>Regeln für Softwarepakete (ab 0.113.0). Wer eins benutzt, merkt sich nur die Kennung, eine Änderung gilt damit überall.</summary>
public static class SoftwareSets
{
    /// <summary>Womit die Kennung anfängt und wie der Reiter in der Auswahl heißt. Eine eigene Paketquelle ist es nicht.</summary>
    public const string Key = "set";
    public const int MaxItems = 100, MaxDescription = 500;

    public static string IdOf(Guid set) => $"{Key}:{set}";
    public static Guid? Of(string? id) => id?.StartsWith(Key + ":", StringComparison.OrdinalIgnoreCase) == true && Guid.TryParse(id[(Key.Length + 1)..], out var set) ? set : null;
    public static bool Is(string? id) => Of(id) is not null;

    public static IReadOnlyList<ConfigPackage> Items(SoftwareSetEntity set)
    {
        try { return JsonSerializer.Deserialize<List<ConfigPackage>>(set.ItemsJson, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Was die Softwarepakete einer Konfiguration aus deren Quelle mitbringen, jedes Programm einmal.</summary>
    public static IReadOnlyList<ConfigPackage> For(PackageConfigEntity config, PackageSource source, IReadOnlyList<SoftwareSetEntity> sets)
        => [.. PackageRules.Lines(config).Select(l => Of(l.Id)).OfType<Guid>().SelectMany(id => sets.FirstOrDefault(s => s.Id == id) is { } set ? Items(set) : []).Where(p => source.Has(p.Id)).DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)];

    public static string? Problem(SoftwareSetEntity set, IReadOnlyList<PackageSource> sources)
    {
        if (set.Name.Length is 0 or > PackageRules.MaxName) return $"Der Name braucht 1 bis {PackageRules.MaxName} Zeichen.";
        if (set.Description.Length > MaxDescription) return $"Die Beschreibung darf höchstens {MaxDescription} Zeichen haben.";
        var items = Items(set);
        if (items.Count == 0) return "Bitte mindestens ein Programm hinzufügen.";
        if (items.Count > MaxItems) return $"Ein Softwarepaket fasst höchstens {MaxItems} Programme.";
        return items.FirstOrDefault(p => !PackageRules.ValidId(p.Id) || p.Name.Length > 300 || !sources.Any(s => s.Has(p.Id))) is { } wrong ? $"„{wrong.Name}“ gibt es in keiner eingerichteten Paketquelle." : null;
    }

    /// <summary>Wer das Softwarepaket benutzt.</summary>
    public static async Task<(List<PackageConfigEntity> Configs, List<string> Jobs, List<string> Workflows)> UsedAsync(BastionDbContext db, Guid set, CancellationToken ct)
    {
        var id = IdOf(set);
        // Die Kennung ist eindeutig, deshalb reicht die Suche im Text. In jsonb braucht sie eine Umwandlung.
        var configs = (await db.PackageConfigs.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct)).Where(c => c.PackagesJson.Contains(id, StringComparison.OrdinalIgnoreCase)).ToList();
        var jobs = (await db.Jobs.AsNoTracking().Where(j => j.Kind == Jobs.JobKinds.Install).OrderBy(j => j.Name).ToListAsync(ct)).Where(j => j.OptionsJson.Contains(id, StringComparison.OrdinalIgnoreCase)).Select(j => j.Name).ToList();
        var flows = (await db.Workflows.AsNoTracking().OrderBy(w => w.Name).Select(w => new { w.Name, w.DefinitionJson }).ToListAsync(ct)).Where(w => w.DefinitionJson.Contains(id, StringComparison.OrdinalIgnoreCase)).Select(w => w.Name).ToList();
        return (configs, jobs, flows);
    }

    /// <summary>
    /// Verteilt ein Softwarepaket über eine Zuweisung. Dafür legt Bastion je Paketquelle eine gewöhnliche Konfiguration an, die im Patchmanagement steht und dort auch ihren Zeitplan hat.
    /// </summary>
    public static async Task AssignAsync(BastionDbContext db, ExtensionCatalog extensions, Guid rule, IReadOnlyCollection<Guid> sets, string by, DateTimeOffset now, CancellationToken ct)
    {
        var configs = await db.PackageConfigs.Where(c => c.SetId != null).ToListAsync(ct);
        foreach (var c in configs.Where(c => c.Rules.Contains(rule) && !sets.Contains(c.SetId!.Value))) (c.Rules, c.UpdatedUtc) = ([.. c.Rules.Where(r => r != rule)], now);
        foreach (var set in await db.SoftwareSets.AsNoTracking().Where(s => sets.Contains(s.Id)).ToListAsync(ct)) await SpreadAsync(db, extensions, set, configs, [rule], by, now, ct);
    }

    /// <summary>Kam in ein verteiltes Softwarepaket ein Programm aus einer neuen Quelle dazu, braucht es dort auch eine Konfiguration.</summary>
    public static async Task GrownAsync(BastionDbContext db, ExtensionCatalog extensions, SoftwareSetEntity set, string by, DateTimeOffset now, CancellationToken ct)
    {
        var configs = await db.PackageConfigs.Where(c => c.SetId == set.Id).ToListAsync(ct);
        var rules = configs.SelectMany(c => c.Rules).Distinct().ToList();
        if (rules.Count > 0) await SpreadAsync(db, extensions, set, configs, rules, by, now, ct, onlyNew: true);
    }

    private static async Task SpreadAsync(BastionDbContext db, ExtensionCatalog extensions, SoftwareSetEntity set, List<PackageConfigEntity> configs, IReadOnlyList<Guid> rules, string by, DateTimeOffset now, CancellationToken ct, bool onlyNew = false)
    {
        var items = Items(set);
        foreach (var source in PackageRules.Sources(extensions).Where(s => items.Any(i => s.Has(i.Id))))
        {
            var config = configs.Find(c => c.SetId == set.Id && c.Source == source.Key);
            if (config is not null && onlyNew) continue;
            if (config is null)
            {
                config = PackageRules.Fresh(source.Key);
                var (name, n) = (set.Name, 1);
                while (await db.PackageConfigs.AnyAsync(c => c.Source == source.Key && c.Name.ToLower() == name.ToLower(), ct)) name = $"{(set.Name.Length > 90 ? set.Name[..90] : set.Name)} ({++n})";
                (config.Id, config.Name, config.SetId, config.Enabled, config.PackagesJson, config.CreatedUtc, config.CreatedBy, config.UpdatedUtc, config.UpdatedBy) = (Guid.CreateVersion7(), name, set.Id, true, PackageRules.ToJson([new(IdOf(set.Id), set.Name)]), now, by, now, by);
                db.PackageConfigs.Add(config);
                configs.Add(config);
            }
            if (rules.Except(config.Rules).ToList() is { Count: > 0 } more) (config.Rules, config.UpdatedUtc) = ([.. config.Rules, .. more], now);
        }
    }
}
