using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.RustDesk;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Remote;

/// <summary>
/// Was der Benutzer am Gerät von der Fernwartung mitbekommt (ab 0.65.0): ob er gefragt wird und ob er sieht, dass jemand
/// verbunden ist. Es gilt die genaueste Regel: Gerät, Zuweisung, Standort, Kunde, global. Ohne Regel wie bisher ohne Frage.
/// </summary>
public sealed record RemoteRule
{
    public const string Ask = RustDeskRule.Ask, Unattended = RustDeskRule.Unattended, Deny = "deny", Connect = "connect";
    public const int MinSeconds = 10, MaxSeconds = 300;

    /// <summary>Zugriff auf Workstations und Macs.</summary>
    public string Access { get; init; } = Unattended;
    public string ServerAccess { get; init; } = Unattended;
    /// <summary>So lange wartet die Frage auf eine Antwort.</summary>
    public int Seconds { get; init; } = 30;
    /// <summary>Was ohne Antwort geschieht: deny oder connect.</summary>
    public string Timeout { get; init; } = Deny;
    /// <summary>Ist niemand angemeldet, ohne Frage verbinden.</summary>
    public bool Nobody { get; init; } = true;
    /// <summary>Meldung am Gerät, solange jemand verbunden ist.</summary>
    public bool Notice { get; init; } = true;

    public static RemoteRule? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<RemoteRule>(json, JsonSerializerOptions.Web)?.Clean(); }
        catch (JsonException) { return null; }
    }

    public RemoteRule Clean() => this with
    {
        Access = Access == Ask ? Ask : Unattended, ServerAccess = ServerAccess == Ask ? Ask : Unattended,
        Seconds = Math.Clamp(Seconds, MinSeconds, MaxSeconds), Timeout = Timeout == Connect ? Connect : Deny,
    };

    public string ToJson() => JsonSerializer.Serialize(Clean(), JsonSerializerOptions.Web);

    public string AccessFor(AgentEntity agent) => agent.EffectiveDeviceType == "Server" ? ServerAccess : Access;

    /// <summary>Kurz für Listen: „Workstations mit Abfrage, Server unbeaufsichtigt“.</summary>
    public string Summary => Access == ServerAccess ? RustDeskRule.Label(Access) : $"Workstations: {RustDeskRule.Label(Access)}, Server: {RustDeskRule.Label(ServerAccess)}";

    public string Describe() => $"Workstations: {RustDeskRule.Label(Access)}, Server: {RustDeskRule.Label(ServerAccess)}, ohne Antwort nach {Seconds} Sekunden {(Timeout == Connect ? "verbinden" : "ablehnen")}, "
        + $"niemand angemeldet: {(Nobody ? "verbinden" : "ablehnen")}, Meldung am Gerät: {(Notice ? "an" : "aus")}";
}

public sealed record RemoteAssignment(Guid RuleId, RemoteRule Rule);

/// <summary>Die geltende Regel und woher sie kommt, für die Oberfläche in Worten.</summary>
public sealed record RemoteSource(RemoteRule Rule, string From);

/// <summary>Was für eine Verbindung gilt. <paramref name="Ask"/> berücksichtigt auch den Abgleich mit RustDesk.</summary>
public sealed record RemoteAccess(bool Ask, RemoteRule Rule, string From);

public sealed class RemoteRules(RustDeskService rustDesk)
{
    private const string Key = "remote.access", AssignmentsKey = "remote.access.assignments", SyncKey = "remote.access.rustdesk";
    private const int MaxLogo = 300 * 1024;
    private volatile RemoteRule _global = new();
    private volatile IReadOnlyList<RemoteAssignment> _assignments = [];
    private volatile bool _sync;
    public RemoteRule Global => _global;
    public IReadOnlyList<RemoteAssignment> Assignments => _assignments;
    /// <summary>„Mit Abfrage“ oder „Unbeaufsichtigt“ kommt von RustDesk, alles andere bleibt eigen.</summary>
    public bool SameAsRustDesk => _sync;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var rows = await db.Settings.AsNoTracking().Where(s => s.Key == Key || s.Key == AssignmentsKey || s.Key == SyncKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        _global = RemoteRule.Parse(rows.GetValueOrDefault(Key)) ?? new();
        _sync = rows.GetValueOrDefault(SyncKey) == "1";
        try { _assignments = (JsonSerializer.Deserialize<List<RemoteAssignment>>(rows.GetValueOrDefault(AssignmentsKey) ?? "[]", JsonSerializerOptions.Web) ?? []).Where(a => a?.Rule is not null).Select(a => a with { Rule = a.Rule.Clean() }).ToList(); }
        catch (JsonException) { _assignments = []; }
    }

    public async Task SaveAsync(BastionDbContext db, RemoteRule rule, bool sameAsRustDesk, CancellationToken ct)
    {
        rule = rule.Clean();
        await StoreAsync(db, Key, rule.ToJson(), ct);
        await StoreAsync(db, SyncKey, sameAsRustDesk ? "1" : "0", ct);
        (_global, _sync) = (rule, sameAsRustDesk);
    }

    /// <summary>Setzt oder entfernt (null) die Regel einer Zuweisung.</summary>
    public async Task SaveAssignmentAsync(BastionDbContext db, Guid ruleId, RemoteRule? rule, CancellationToken ct)
    {
        List<RemoteAssignment> list = [.. _assignments.Where(a => a.RuleId != ruleId)];
        if (rule is not null) list.Add(new(ruleId, rule.Clean()));
        await StoreAsync(db, AssignmentsKey, JsonSerializer.Serialize(list, JsonSerializerOptions.Web), ct);
        _assignments = list;
    }

    private static async Task StoreAsync(BastionDbContext db, string key, string value, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
        row.Value = value;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Geltende Zuweisung je Gerät. Treffen mehrere zu, gewinnt die höhere Priorität, bei gleicher die mit Abfrage.</summary>
    internal async Task<Dictionary<Guid, Guid>> AssignedAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
        => await AssignmentPick.EvaluateAsync(db, agents, _assignments.Select(a => (a.RuleId, a.Rule)).ToList(), Loose, ct);

    internal static bool Loose(RemoteRule rule) => rule.Access != RemoteRule.Ask && rule.ServerAccess != RemoteRule.Ask;

    /// <summary>Die geltende Regel. Das Gerät braucht dafür Standort und Kunde.</summary>
    /// <param name="inherited">Ohne die eigene Regel des Geräts, also was es sonst erben würde.</param>
    public async Task<RemoteSource> ResolveAsync(BastionDbContext db, AgentEntity agent, CancellationToken ct, bool inherited = false)
    {
        if (!inherited && RemoteRule.Parse(agent.RemoteRuleJson) is { } own) return new(own, "eigene Regel");
        if ((await AssignedAsync(db, db.Agents.Where(a => a.Id == agent.Id), ct)).TryGetValue(agent.Id, out var id) && _assignments.FirstOrDefault(a => a.RuleId == id) is { } hit)
            return new(hit.Rule, $"Zuweisung „{await db.AssignmentRules.Where(r => r.Id == id).Select(r => r.Name).FirstOrDefaultAsync(ct)}“");
        return agent.Site is { } site ? ForSite(site) : new(Global, "globaler Standard");
    }

    public RemoteSource ForSite(SiteEntity site, bool inherited = false)
        => !inherited && RemoteRule.Parse(site.RemoteRuleJson) is { } own ? new(own, $"Standort „{site.Name}“")
            : RemoteRule.Parse(site.Customer?.RemoteRuleJson) is { } customer ? new(customer, $"Kunde „{site.Customer!.Name}“") : new(Global, "globaler Standard");

    public async Task<RemoteAccess> AccessAsync(BastionDbContext db, AgentEntity agent, CancellationToken ct)
    {
        var (rule, from) = await ResolveAsync(db, agent, ct);
        if (!SameAsRustDesk) return new(rule.AccessFor(agent) == RemoteRule.Ask, rule, from);
        var own = await db.RustDeskDevices.AsNoTracking().Where(r => r.AgentId == agent.Id).Select(r => r.Access).FirstOrDefaultAsync(ct);
        return new(RustDeskAccess(rustDesk.RuleFor(agent), agent, own) == RemoteRule.Ask, rule, "RustDesk");
    }

    /// <summary>Die Einstellung von RustDesk, auch wenn RustDesk selbst ausgeschaltet ist.</summary>
    internal static string RustDeskAccess(RustDeskRule rule, AgentEntity agent, string? own)
        => (rule with { Enabled = true }).AccessFor(agent, own == RustDeskRule.Off ? null : own);

    /// <summary>Kann der Agent selbst fragen und die Meldung zeigen? Ältere verbinden immer gleich.</summary>
    public static bool Supports(AgentEntity agent) => AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.RemoteUnixMinVersion);

    /// <summary>Angaben für Frage und Meldung am Gerät. Name, Farbe und Logo kommen aus den Firmendaten des Kunden.</summary>
    public static async Task<RemoteUserDto> ForUserAsync(BastionDbContext db, AgentEntity agent, RemoteAccess access, CancellationToken ct)
    {
        var customer = agent.Site?.Customer;
        string? logo = null;
        if (customer is not null && (access.Ask || access.Rule.Notice))
        {
            var image = await db.CustomerLogos.AsNoTracking().Where(l => l.CustomerId == customer.Id && l.Data.Length <= MaxLogo && (l.ContentType == "image/png" || l.ContentType == "image/jpeg"))
                .Select(l => l.Data).FirstOrDefaultAsync(ct);
            if (image is not null) logo = Convert.ToBase64String(image);
        }
        var company = CompanyData.Parse(customer?.CompanyJson);
        return new(access.Ask, access.Rule.Seconds, access.Rule.Timeout == RemoteRule.Connect, access.Rule.Nobody, access.Rule.Notice,
            company.LegalName is { Length: > 0 } legal ? legal : customer?.Name ?? "", company.BrandColor, logo);
    }
}
