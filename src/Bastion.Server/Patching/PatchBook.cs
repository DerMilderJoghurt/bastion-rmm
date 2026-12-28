using System.Collections.Concurrent;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Patching;

/// <summary>Gesperrte Updates je Gerät. Hier sieht jeder Auftrag nach, der Updates installiert, egal von welcher Seite er kommt.</summary>
public sealed class PatchGuard(Packages.PackageGuard? packages = null)
{
    /// <summary>Ausgenommene Programmpakete, auf jedem Betriebssystem.</summary>
    public Packages.PackageGuard Packages { get; } = packages ?? new();
    public const string Refusal = "Diese Updates sind im Patchmanagement gesperrt.";
    private volatile IReadOnlyDictionary<Guid, IReadOnlySet<string>> _blocked = new Dictionary<Guid, IReadOnlySet<string>>();
    public void Set(IReadOnlyDictionary<Guid, IReadOnlySet<string>> blocked) => _blocked = blocked;
    public IReadOnlySet<string> Of(Guid agent) => _blocked.GetValueOrDefault(agent) ?? Nothing;
    private static readonly IReadOnlySet<string> Nothing = new HashSet<string>();

    /// <summary>Der Zustand ohne gesperrte Updates, für alles, was ausstehende Updates zählt oder auflistet.</summary>
    public AgentHealthDto? Open(Guid agent, AgentHealthDto? health)
    {
        health = Packages.Open(agent, health);
        if (health?.OsUpdateList is not { Count: > 0 } list || Of(agent) is not { Count: > 0 } blocked) return health;
        var left = list.Where(u => !blocked.Contains(u.Id)).ToList();
        return health with { OsUpdateList = left, OsUpdates = health.OsUpdates is { } n ? Math.Max(0, n - (list.Count - left.Count)) : null };
    }

    /// <summary>Nimmt gesperrte Updates aus dem Auftrag. null = es bleibt nichts übrig.</summary>
    public IReadOnlyDictionary<string, string>? Filter(Guid agent, string kind, IReadOnlyDictionary<string, string> args)
    {
        if (kind != AgentActions.UpdateAction || args.GetValueOrDefault("op") != "install" || args.GetValueOrDefault("ids") is not { Length: > 0 } ids || Of(agent) is not { Count: > 0 } blocked) return args;
        var all = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var left = all.Where(id => !blocked.Contains(id)).ToList();
        return left.Count == all.Length ? args : left.Count == 0 ? null : new Dictionary<string, string>(args) { ["ids"] = string.Join(',', left) };
    }
}

/// <summary>Richtlinie, die über eine Zuweisung für ein Gerät gilt.</summary>
/// <param name="Assignment">Name der Zuweisung samt Regel.</param>
public sealed record PatchHit(PatchPolicyEntity Policy, string Assignment, string Href, int Priority);

/// <summary>Angaben zu einem Gerät, die über seine Updates entscheiden.</summary>
/// <param name="Held">Siehe <see cref="AgentHealthDto.UpdatesHeld"/>.</param>
/// <param name="Boot">Letzter Start des Geräts, siehe <see cref="AgentEntity.StartedUtc"/>.</param>
public sealed record PatchDevice(Guid Id, string Name, string Type, Guid? Site, Guid? Customer, string CustomerName, TimeZoneInfo Zone, string Agent, DateTimeOffset? LastSeen, AgentHealthDto? Health, string? Sent, DateTimeOffset? Boot = null)
{
    public bool Capable => AgentFeatures.Supports(Agent, PatchRules.AgentMinVersion);
    /// <summary>Alles, was sich installieren lässt, auch Optionales.</summary>
    public IReadOnlyList<UpdateDto> Updates { get; } = Health?.OptionalUpdates is { Count: > 0 } optional ? [.. Health.OsUpdateList ?? [], .. optional.Select(u => u with { Optional = true })] : Health?.OsUpdateList ?? [];
    /// <summary>Für Microsoft 365 und Office gibt es eine neuere Version.</summary>
    public AppVersionDto? Office => Health?.AppUpdateList?.FirstOrDefault(a => a.Source == "office");
}

/// <summary>Kategorien, Richtlinien und Sperr-Regeln zu einem Zeitpunkt, und für welche Geräte sie gelten.</summary>
public sealed class PatchBook
{
    /// <summary>So heißt Office in der Warteschlange des Agents.</summary>
    public const string OfficeId = "office:c2r";
    public IReadOnlyList<PatchCategoryEntity> Categories { get; init; } = [];
    public IReadOnlyList<PatchPolicyEntity> Policies { get; init; } = [];
    public IReadOnlyList<PatchBlockEntity> Blocks { get; init; } = [];
    /// <summary>Alle zutreffenden je Gerät, auch ausgeschaltete. Vorne steht, wer gewinnt.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<PatchHit>> Hits { get; init; } = new Dictionary<Guid, IReadOnlyList<PatchHit>>();
    /// <summary>Geräte je Sperr-Regel, die nur für eine Zuweisung gilt.</summary>
    public IReadOnlyDictionary<Guid, HashSet<Guid>> BlockDevices { get; init; } = new Dictionary<Guid, HashSet<Guid>>();

    private readonly Lazy<(Dictionary<string, PatchCategoryEntity> ById, ILookup<string, PatchCategoryEntity> ByName)> _names;
    public PatchBook() => _names = new(() => (Categories.Where(c => c.CategoryId is not null).ToDictionary(c => c.CategoryId!, StringComparer.OrdinalIgnoreCase), Categories.ToLookup(c => c.Name, StringComparer.OrdinalIgnoreCase)));

    public PatchHit? Winner(Guid agent) => Hits.GetValueOrDefault(agent)?.FirstOrDefault(h => h.Policy.Enabled);

    public List<PatchCategoryEntity> CategoriesOf(UpdateDto u)
    {
        var (byId, byName) = _names.Value;
        var ids = (u.Categories ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(id => byId.GetValueOrDefault(id)).OfType<PatchCategoryEntity>().ToList();
        // Agents vor 0.94.0 nennen nur einen Namen.
        if (ids.Count == 0 && !string.IsNullOrEmpty(u.Category)) ids = [.. byName[u.Category].Take(1)];
        // Firmware, Treiber, Funktionsupdates und Optionales gehören immer zu ihrer Kategorie, auch wenn Windows sie nicht nennt.
        if (PatchRules.KindOf(u, ids) is { } kind && byId.GetValueOrDefault(kind) is { } own && !ids.Contains(own)) ids.Add(own);
        // Für Windows ist Firmware auch ein Treiber. Eine Sperre für Treiber soll sie nicht treffen.
        if (ids.Exists(c => c.CategoryId == PatchRules.FirmwareId)) ids.RemoveAll(c => c.CategoryId == PatchRules.DriverId);
        return ids;
    }

    public IEnumerable<PatchBlockEntity> BlocksFor(Guid agent, Guid? customer)
        => Blocks.Where(b => b.Active && (b.CustomerId is { } c ? c == customer : b.RuleId is null || BlockDevices.GetValueOrDefault(b.Id)?.Contains(agent) == true));

    public PatchVerdict Decide(PatchDevice d, UpdateDto u) => PatchRules.Decide(u, CategoriesOf(u), BlocksFor(d.Id, d.Customer), Winner(d.Id)?.Policy);

    public HashSet<string> Blocked(PatchDevice d)
        => Blocks.Count == 0 ? [] : d.Updates.Where(u => Decide(d, u).Effect == PatchRules.Blocked).Select(u => u.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Schaltet Bastion an diesem Gerät die automatischen Updates von Windows aus?</summary>
    public bool Holds(PatchDevice d) => PatchRules.Hold(Winner(d.Id)?.Policy, BlocksFor(d.Id, d.Customer).Any(b => b.Effect == PatchRules.Allow));

    /// <summary>Was der Agent wissen muss, als Text: Schalter und gesperrte Updates.</summary>
    public string StateFor(PatchDevice d) => $"{(Holds(d) ? 1 : 0)}|{string.Join(',', Blocked(d).Order(StringComparer.Ordinal))}";
}
