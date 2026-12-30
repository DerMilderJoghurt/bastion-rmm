using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Packages;

/// <summary>Konfiguration, die über eine Zuweisung für ein Gerät gilt.</summary>
/// <param name="Assignment">Name der Zuweisung samt Regel.</param>
public sealed record PackageHit(PackageConfigEntity Config, string Assignment, string Href);

/// <summary>Angaben zu einem Gerät, die über seine Pakete entscheiden.</summary>
public sealed record PackageDevice(Guid Id, string Name, string Platform, string Type, string? Os, Guid? Site, Guid? Customer, string CustomerName, TimeZoneInfo Zone, string Agent, DateTimeOffset? LastSeen, DateTimeOffset? Boot, DateTimeOffset Created)
{
    public bool Fits(PackageSource source) => source.Platform == Platform;
}

/// <summary>Konfigurationen und Ausnahmen zu einem Zeitpunkt, und für welche Geräte sie gelten.</summary>
public sealed class PackageBook
{
    public IReadOnlyList<PackageConfigEntity> Configs { get; init; } = [];
    public IReadOnlyList<SoftwareSetEntity> Sets { get; init; } = [];
    public IReadOnlyList<PackageExceptionEntity> Exceptions { get; init; } = [];
    /// <summary>Alle zutreffenden Konfigurationen je Gerät, auch ausgeschaltete. Es gelten alle eingeschalteten zusammen.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<PackageHit>> Hits { get; init; } = new Dictionary<Guid, IReadOnlyList<PackageHit>>();
    /// <summary>Geräte je Ausnahme, die nur für eine Zuweisung gilt.</summary>
    public IReadOnlyDictionary<Guid, HashSet<Guid>> ExceptionDevices { get; init; } = new Dictionary<Guid, HashSet<Guid>>();

    public IEnumerable<PackageHit> Active(Guid agent) => Hits.GetValueOrDefault(agent)?.Where(h => h.Config.Enabled) ?? [];

    public IEnumerable<PackageExceptionEntity> ExceptionsFor(Guid agent, Guid? customer)
        => Exceptions.Where(e => e.CustomerId is { } c ? c == customer : e.RuleId is null || ExceptionDevices.GetValueOrDefault(e.Id)?.Contains(agent) == true);

    public HashSet<string> Excepted(PackageDevice d) => Exceptions.Count == 0 ? [] : ExceptionsFor(d.Id, d.Customer).Select(e => e.PackageId).ToHashSet(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Gesperrte Pakete je Gerät. Hier sieht jeder Auftrag nach, der Pakete installiert, egal von welcher Seite er kommt.</summary>
public sealed class PackageGuard
{
    public const string Refusal = "Dieses Paket steht im Patchmanagement auf der Liste der Ausnahmen. Bastion installiert und aktualisiert es nicht.";
    private volatile IReadOnlyDictionary<Guid, IReadOnlySet<string>> _excepted = new Dictionary<Guid, IReadOnlySet<string>>();
    private static readonly IReadOnlySet<string> Nothing = new HashSet<string>();
    public void Set(IReadOnlyDictionary<Guid, IReadOnlySet<string>> excepted) => _excepted = excepted;
    public IReadOnlySet<string> Of(Guid agent) => _excepted.GetValueOrDefault(agent) ?? Nothing;

    /// <summary>Unter Linux heißen die Updates des Systems nur nach dem Paket, ohne die Verwaltung davor.</summary>
    private static bool Hits(IReadOnlySet<string> excepted, string id) => excepted.Contains(id) || !id.Contains(':') && (excepted.Contains("apt:" + id) || excepted.Contains("dnf:" + id));

    /// <summary>Der Zustand ohne ausgenommene Pakete, für alles, was ausstehende Updates zählt oder auflistet.</summary>
    public AgentHealthDto? Open(Guid agent, AgentHealthDto? health)
    {
        if (health is null || Of(agent) is not { Count: > 0 } excepted) return health;
        if (health.AppUpdateList is { Count: > 0 } apps && apps.Where(a => !excepted.Contains($"{a.Source}:{a.Id}")).ToList() is var left && left.Count < apps.Count)
            health = health with { AppUpdateList = left, AppUpdates = health.AppUpdates is { } n ? Math.Max(0, n - (apps.Count - left.Count)) : null };
        if (health.OsUpdateList is { Count: > 0 } system && system.Where(u => !Hits(excepted, u.Id)).ToList() is var rest && rest.Count < system.Count)
            health = health with { OsUpdateList = rest, OsUpdates = health.OsUpdates is { } m ? Math.Max(0, m - (system.Count - rest.Count)) : null };
        return health;
    }

    /// <summary>Nimmt ausgenommene Pakete aus dem Auftrag. null = es bleibt nichts übrig.</summary>
    public IReadOnlyDictionary<string, string>? Filter(Guid agent, string kind, IReadOnlyDictionary<string, string> args)
    {
        if (kind == AgentActions.OwnPackage) return args.GetValueOrDefault("op") != PackageRules.Uninstall && Of(agent).Contains(args.GetValueOrDefault("id") ?? "") ? null : args;
        if (kind != AgentActions.UpdateAction || Of(agent) is not { Count: > 0 } excepted) return args;
        switch (args.GetValueOrDefault("op"))
        {
            case "appinstall" or "appupgrade" or Reinstall.Op: return excepted.Contains(args.GetValueOrDefault("id") ?? "") ? null : args;
            case "install" when args.GetValueOrDefault("ids") is { Length: > 0 } ids:
                var all = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var left = all.Where(id => !Hits(excepted, id)).ToList();
                return left.Count == all.Length ? args : left.Count == 0 ? null : new Dictionary<string, string>(args) { ["ids"] = string.Join(',', left) };
            default: return args;
        }
    }
}
