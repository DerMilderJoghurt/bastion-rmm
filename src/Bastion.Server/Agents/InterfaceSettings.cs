using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Regel für das Agent-Fenster (ab 0.54.0). Es gilt die genaueste: Gerät, Zuweisung, Standort, Kunde, global. Ohne Regel ist es aus.</summary>
public sealed record InterfaceRule
{
    public bool Enabled { get; init; }
    /// <summary>Auch auf Windows Servern anzeigen, die keine Terminalserver sind.</summary>
    public bool Servers { get; init; }
    /// <summary>Auf Terminalservern anzeigen, dort in jeder angemeldeten Sitzung (ab 0.55.0).</summary>
    public bool Terminals { get; init; }
    /// <summary>Benutzer dürfen Windows-Updates installieren, nie auf Servern.</summary>
    public bool UserUpdates { get; init; }
    /// <summary>Das Symbol steht unter Windows 11 immer in der Taskleiste, nicht hinter dem Pfeil (ab 0.70.2).</summary>
    public bool Pinned { get; init; }
    /// <summary>Verknüpfung zum Agent-Fenster auf dem Desktop aller Benutzer (ab 0.70.3).</summary>
    public bool Desktop { get; init; }
    /// <summary>Verknüpfung im Startmenü von Windows. Unter Linux steht das Fenster dort immer (ab 0.70.3).</summary>
    public bool StartMenu { get; init; }
    public IReadOnlyList<string> Sections { get; init; } = InterfaceSections.All;
    /// <summary>Teile der „Übersicht“ (ab 0.113.0), siehe <see cref="WindowParts"/>. null = alle.</summary>
    public IReadOnlyList<string>? Home { get; init; }
    public bool Shows(string part) => Sections.Contains(InterfaceSections.Home) && (Home ?? WindowParts.All).Contains(part);
    /// <summary>Reihenfolge aller Bereiche, auch der ausgeblendeten (ab 0.68.6). null = Standard.</summary>
    public IReadOnlyList<string>? Order { get; init; }

    public static InterfaceRule? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<InterfaceRule>(json, JsonSerializerOptions.Web)?.Clean(); }
        catch (JsonException) { return null; }
    }

    /// <summary>Nur bekannte Bereiche, in der eingestellten Reihenfolge. Was es beim Speichern noch nicht gab, kommt ans Ende.</summary>
    public InterfaceRule Clean()
    {
        List<string> order = [.. (Order ?? []).Where(InterfaceSections.All.Contains).Distinct()];
        // Die Übersicht steht oben, bis sie jemand verschiebt.
        if (!order.Contains(InterfaceSections.Home)) order.Insert(0, InterfaceSections.Home);
        order.AddRange(InterfaceSections.All.Except(order).ToList());
        return this with { Order = order, Sections = order.Where(s => Sections?.Contains(s) == true).ToList(), Home = WindowParts.All.Where((Home ?? WindowParts.All).Contains).ToList() };
    }
    public string ToJson() => JsonSerializer.Serialize(Clean(), JsonSerializerOptions.Web);

    public bool AppliesTo(AgentEntity agent) => Enabled && Sections.Count > 0 && (IsTerminal(agent) ? Terminals && AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.InterfaceTerminalMinVersion) : Servers || !agent.ServerLike);
    public bool AllowsUpdates(AgentEntity agent) => UserUpdates && Sections.Contains(InterfaceSections.Updates) && !agent.ServerLike && !IsTerminal(agent);
    private static bool IsTerminal(AgentEntity agent) => HealthStore.Parse(agent.HealthJson)?.TerminalServer == true;
}

/// <summary>Teile des Bereichs „Übersicht“ im Agent-Fenster.</summary>
public static class WindowParts
{
    public const string Lights = "lights", Notes = "notes", Links = "links", Report = "report", Photo = "photo", Restart = "restart", Quiet = "quiet";
    public static readonly IReadOnlyList<string> All = [Lights, Notes, Links, Report, Photo, Restart, Quiet];
}

/// <summary>Regel für alle Geräte, die eine Zuweisung auswählt (ab 0.64.0).</summary>
public sealed record InterfaceAssignment(Guid RuleId, InterfaceRule Rule);

/// <summary>Die geltende Regel und woher sie kommt, für die Oberfläche in Worten.</summary>
public sealed record InterfaceSource(InterfaceRule Rule, string From);

public sealed class InterfaceSettings(AgentToolCatalog tools, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub, RebootRules reboots, Bastion.Server.Branding.BrandSettings brand, Packages.PackageService packages, Workflows.WorkflowButtons buttons)
{
    private const string Key = "agent.interface", AssignmentsKey = "agent.interface.assignments";
    private volatile InterfaceRule _global = new();
    public InterfaceRule Global => _global;
    private volatile IReadOnlyList<InterfaceAssignment> _assignments = [];
    public IReadOnlyList<InterfaceAssignment> Assignments => _assignments;
    /// <summary>Welche Zuweisung zuletzt für welches Gerät galt. Ändert sich das, bekommt das Gerät seine neue Regel.</summary>
    private Dictionary<Guid, Guid> _assigned = [];

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var rows = await db.Settings.AsNoTracking().Where(s => s.Key == Key || s.Key == AssignmentsKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        _global = InterfaceRule.Parse(rows.GetValueOrDefault(Key)) ?? new();
        // Neue Installation (ab 0.70.3): Das Symbol neben der Uhr ist an, alles andere aus. Wer Bastion schon hat, behält „aus“.
        if (!rows.ContainsKey(Key) && !await db.Users.AnyAsync(ct) && !await db.Agents.AnyAsync(ct)) await SaveAsync(db, new() { Enabled = true }, ct);
        _assignments = ParseAssignments(rows.GetValueOrDefault(AssignmentsKey));
        _assigned = await AssignedAsync(db, db.Agents, ct);
    }

    internal static IReadOnlyList<InterfaceAssignment> ParseAssignments(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return (JsonSerializer.Deserialize<List<InterfaceAssignment>>(json, JsonSerializerOptions.Web) ?? []).Where(a => a?.Rule is not null).Select(a => a with { Rule = a.Rule.Clean() }).ToList(); }
        catch (JsonException) { return []; }
    }

    public async Task SaveAsync(BastionDbContext db, InterfaceRule rule, CancellationToken ct)
    {
        rule = rule.Clean();
        await StoreAsync(db, Key, rule.ToJson(), ct);
        _global = rule;
    }

    /// <summary>Setzt oder entfernt (null) die Regel einer Zuweisung und gibt sie an die Geräte weiter.</summary>
    public async Task SaveAssignmentAsync(BastionDbContext db, Guid ruleId, InterfaceRule? rule, CancellationToken ct)
    {
        List<InterfaceAssignment> list = [.. _assignments.Where(a => a.RuleId != ruleId)];
        if (rule is not null) list.Add(new(ruleId, rule.Clean()));
        await StoreAsync(db, AssignmentsKey, JsonSerializer.Serialize(list, JsonSerializerOptions.Web), ct);
        _assignments = list;
        await RefreshAssignedAsync(db, ct, ruleId);
    }

    private static async Task StoreAsync(BastionDbContext db, string key, string value, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
        row.Value = value;
        await db.SaveChangesAsync(ct);
    }

    // ---- Zuweisungen ----
    /// <summary>Geltende Zuweisung je Gerät. Treffen mehrere zu, gewinnt die höhere Priorität, bei gleicher die, die das Fenster ausschaltet.</summary>
    internal Task<Dictionary<Guid, Guid>> AssignedAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
        => AssignmentPick.EvaluateAsync(db, agents, Pairs(_assignments), r => r.Enabled, ct);

    internal static Dictionary<Guid, Guid> Assign(IEnumerable<DeviceFacts> devices, IEnumerable<AssignmentRuleEntity> rules, IReadOnlyList<InterfaceAssignment> assignments, AssignmentEvaluator evaluator)
        => AssignmentPick.Pick(devices, rules, Pairs(assignments), r => r.Enabled, evaluator);

    private static List<(Guid, InterfaceRule)> Pairs(IReadOnlyList<InterfaceAssignment> assignments) => assignments.Select(a => (a.RuleId, a.Rule)).ToList();

    /// <summary>Wertet die Zuweisungen neu aus und benachrichtigt nur Geräte, für die sich etwas ändert.</summary>
    /// <param name="changed">Zuweisung, deren Regel selbst geändert wurde.</param>
    public async Task RefreshAssignedAsync(BastionDbContext db, CancellationToken ct, Guid? changed = null)
    {
        if (_assignments.Count == 0 && _assigned.Count == 0) return;
        var before = _assigned;
        var now = await AssignedAsync(db, db.Agents, ct);
        _assigned = now;
        static Guid? Of(Dictionary<Guid, Guid> map, Guid id) => map.TryGetValue(id, out var rule) ? rule : null;
        var affected = before.Keys.Union(now.Keys).Where(id => Of(before, id) != Of(now, id) || changed is not null && Of(now, id) == changed).ToList();
        if (affected.Count > 0) await PushAsync(db, db.Agents.Where(a => affected.Contains(a.Id)), ct);
    }

    /// <summary>Die geltende Regel. Das Gerät braucht dafür Standort und Kunde.</summary>
    /// <param name="inherited">Ohne die eigene Regel des Geräts, also was es sonst erben würde.</param>
    public async Task<InterfaceSource> ResolveAsync(BastionDbContext db, AgentEntity agent, CancellationToken ct, bool inherited = false)
    {
        if (!inherited && InterfaceRule.Parse(agent.AgentInterfaceJson) is { } own) return new(own, "eigene Regel");
        if ((await AssignedAsync(db, db.Agents.Where(a => a.Id == agent.Id), ct)).TryGetValue(agent.Id, out var id) && _assignments.FirstOrDefault(a => a.RuleId == id) is { } hit)
            return new(hit.Rule, $"Zuweisung „{(await AssignmentTargets.FindAsync(db, id, ct))?.Name}“");
        return agent.Site is { } site ? ForSite(site) : new(Global, "globaler Standard");
    }

    public InterfaceSource ForSite(SiteEntity site, bool inherited = false)
        => !inherited && InterfaceRule.Parse(site.AgentInterfaceJson) is { } own ? new(own, $"Standort „{site.Name}“")
            : InterfaceRule.Parse(site.Customer?.AgentInterfaceJson) is { } customer ? new(customer, $"Kunde „{site.Customer!.Name}“") : new(Global, "globaler Standard");

    public static bool CanShow(AgentEntity a)
        => a.OsPlatform == "windows" ? a.Architecture == "x64" && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.InterfaceMinVersion)
            : a.OsPlatform == "macos" ? AgentFeatures.Supports(a.AgentVersion, AgentFeatures.InterfaceMacMinVersion)
            : a.OsPlatform == "linux" && a.SmallJson is null && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.InterfaceLinuxMinVersion) && AgentFeatures.HasDesktop(a);

    /// <summary>Was für dieses Gerät gilt; null, wenn sein Agent das Fenster nicht kann.</summary>
    public async Task<AgentInterfaceDto?> ForAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null || !CanShow(agent)) return null;
        var rule = (await ResolveAsync(db, agent, ct)).Rule;
        var on = rule.AppliesTo(agent);
        var (company, color, logo) = await brand.ForCustomerAsync(db, agent.Site?.Customer, on, ct);
        // Auch ohne Agent-Fenster: Das Chat-Fenster zeigt sie ebenfalls.
        var icons = AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.BrandingMinVersion);
        // Ältere Agents kennen die Dateisuche nicht und zeigten einen leeren Bereich.
        IReadOnlyList<string> sections = AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.StorageMinVersion) ? rule.Sections : [.. rule.Sections.Where(s => s != InterfaceSections.Search)];
        if (!AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.WindowHomeMinVersion) || rule.Home is { Count: 0 }) sections = [.. sections.Where(s => s != InterfaceSections.Home)];
        // Der Kiosk ist kein Schalter: Er erscheint, sobald eine Konfiguration hier etwas anbietet.
        if (AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.PackagesMinVersion) && packages.Book.Active(agent.Id).Any(h => h.Config.Kiosk)) sections = [.. sections, InterfaceSections.Kiosk];
        // Ebenso die Knöpfe: Sie erscheinen, sobald ein eingeschalteter Workflow hier einen hat.
        if (AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.UserActionsMinVersion) && buttons.Offers(agent.Id)) sections = [.. sections, InterfaceSections.Actions];
        return new AgentInterfaceDto(on, sections, rule.AllowsUpdates(agent), company, color, logo,
            DeviceOverview.PublicIpOf(agent.LastRemoteIp) ?? agent.PublicIp, [.. reboots.Ignored], rule.Pinned, rule.Desktop, rule.StartMenu,
            brand.Texts.AgentTitle, brand.Texts.AgentSubtitle, icons ? brand.Tray(dark: true) : null, icons ? brand.Tray(dark: false) : null);
    }

    /// <summary>Gibt eine geänderte Regel gleich an die verbundenen Agents weiter, alle anderen bekommen sie beim nächsten Verbinden.</summary>
    public async Task PushAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        var devices = await agents.Select(a => new { a.Id, a.OsPlatform, a.Architecture, a.AgentRid }).ToListAsync(ct);
        foreach (var device in devices.Where(d => tracker.IsConnected(d.Id)))
        {
            var id = device.Id;
            if (await ForAsync(db, id, ct) is not { } config) continue;
            var client = hub.Clients.Group(AgentHub.GroupFor(id));
            await client.ConfigureInterface(config);
            if (config.Enabled && AgentPackageCatalog.RidOf(device.OsPlatform, device.Architecture, device.AgentRid) is { } rid && tools.Offer(AgentToolCatalog.Connect, rid) is { } offer) await client.OfferTools([offer]);
        }
    }
}

/// <summary>Zuweisungen können sich ändern, ohne dass sie jemand anfasst, zum Beispiel weil ein Gerät ein neues Programm hat.</summary>
public sealed class InterfaceAssignmentService(IServiceScopeFactory scopes, InterfaceSettings interfaces, TimeProvider time, ILogger<InterfaceAssignmentService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10), time);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await interfaces.RefreshAssignedAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Zuweisungen der Agent-Oberfläche nicht ausgewertet"); }
        }
    }
}
