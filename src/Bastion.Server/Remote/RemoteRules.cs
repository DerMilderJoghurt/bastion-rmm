using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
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
    /// <summary>Alles darüber kommt von der nächsten Ebene (ab 0.70.3). Ältere Regeln kennen das nicht und legen es selbst fest.</summary>
    public bool InheritAccess { get; init; }
    /// <summary>Entschlacken erlauben. Bei diesen dreien heißt null: erben.</summary>
    public bool? Declutter { get; init; }
    /// <summary>Server nach der letzten Sitzung sperren.</summary>
    public bool? LockServer { get; init; }
    /// <summary>Dem Benutzer zeigen, wie lange die Fernwartung gedauert hat.</summary>
    public bool? ShowDuration { get; init; }
    /// <summary>Erlaubt oder gesperrt je Schlüssel aus <see cref="RemoteFunctions.Keys"/>. Was fehlt, wird geerbt, ganz oben ist es erlaubt.</summary>
    public IReadOnlyDictionary<string, bool>? Allow { get; init; }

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
        Allow = Allow?.Where(a => RemoteFunctions.IsKnown(a.Key)).OrderBy(a => a.Key, StringComparer.Ordinal).ToDictionary(a => a.Key, a => a.Value) is { Count: > 0 } allow ? allow : null,
    };

    /// <summary>Ganz oben gibt es nichts zu erben, dort stehen nur die Sperren.</summary>
    public RemoteRule AsGlobal() => (this with { InheritAccess = false, Declutter = Declutter ?? true, LockServer = LockServer ?? false, ShowDuration = ShowDuration ?? false, Allow = Allow?.Where(a => !a.Value).ToDictionary() }).Clean();

    /// <summary>Ausgangswerte für eine neue eigene Regel: Sie legt noch nichts fest, die Felder zeigen aber schon, was gerade gilt.</summary>
    public RemoteRule AsNew(bool inheritAccess = true) => this with { InheritAccess = inheritAccess, Declutter = null, LockServer = null, ShowDuration = null, Allow = null };

    /// <summary>Legt nichts fest, ist also dasselbe wie keine Regel.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SaysNothing => InheritAccess && Allow is null && Declutter is null && LockServer is null && ShowDuration is null;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    public string ToJson() => JsonSerializer.Serialize(Clean(), Json);

    public string AccessFor(AgentEntity agent) => agent.EffectiveDeviceType == "Server" ? ServerAccess : Access;

    /// <summary>Kurz für Listen: „Workstations mit Abfrage, Server unbeaufsichtigt“.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => Access == ServerAccess ? RustDeskRule.Label(Access) : $"Workstations: {RustDeskRule.Label(Access)}, Server: {RustDeskRule.Label(ServerAccess)}";

    /// <summary>Wie <see cref="Summary"/>, aber nur das, was diese Regel selbst festlegt.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string OwnSummary
    {
        get
        {
            var (off, on) = (Allow?.Count(a => !a.Value) ?? 0, Allow?.Count(a => a.Value) ?? 0);
            string?[] parts = [InheritAccess ? null : Summary, off > 0 ? $"{off} gesperrt" : null, on > 0 ? $"{on} erlaubt" : null, Declutter is null ? null : "Entschlacken " + (Declutter == true ? "erlaubt" : "gesperrt"),
                LockServer is null ? null : LockServer == true ? "Server sperren" : "Server nicht sperren", ShowDuration is null ? null : ShowDuration == true ? "Dauer zeigen" : "Dauer nicht zeigen"];
            return parts.OfType<string>().ToList() is { Count: > 0 } said ? string.Join(", ", said) : "Erbt alles";
        }
    }

    /// <summary>Für den Activity Feed.</summary>
    public string Describe()
    {
        string?[] parts = [InheritAccess ? null : $"Workstations: {RustDeskRule.Label(Access)}, Server: {RustDeskRule.Label(ServerAccess)}, ohne Antwort nach {Seconds} Sekunden {(Timeout == Connect ? "verbinden" : "ablehnen")}, "
            + $"niemand angemeldet: {(Nobody ? "verbinden" : "ablehnen")}, Meldung am Gerät: {(Notice ? "an" : "aus")}",
            Said("Entschlacken", Declutter, "erlaubt", "gesperrt"), Said("Server nach der Sitzung sperren", LockServer, "an", "aus"), Said("Dauer zeigen", ShowDuration, "an", "aus"), Listed("gesperrt", false), Listed("erlaubt", true)];
        return parts.OfType<string>().ToList() is { Count: > 0 } said ? string.Join(", ", said) : "erbt alles";
    }

    private static string? Said(string what, bool? value, string yes, string no) => value is null ? null : $"{what}: {(value.Value ? yes : no)}";

    private string? Listed(string label, bool value)
    {
        var groups = RemoteFunctions.Groups.Select(g => (g.Label, Names: RemoteFunctions.All.Where(f => Allow?.TryGetValue(RemoteFunctions.Of(g.Key, f.Key), out var v) == true && v == value).Select(f => f.Label).ToList())).Where(g => g.Names.Count > 0).ToList();
        return groups.Count == 0 ? null : $"{label}: " + string.Join("; ", groups.Select(g => $"{g.Label} ({string.Join(", ", g.Names)})"));
    }
}

public sealed record RemoteAssignment(Guid RuleId, RemoteRule Rule);

/// <summary>Die geltende Regel und woher sie kommt, für die Oberfläche in Worten.</summary>
/// <param name="Rule">Fertig zusammengesetzt, hier steht nichts mehr auf „erben“.</param>
/// <param name="From">Woher Abfrage und Meldung kommen.</param>
/// <param name="Locks">Gesperrte Schlüssel und wer sie sperrt.</param>
public sealed record RemoteSource(RemoteRule Rule, string From, IReadOnlyDictionary<string, string>? Locks = null)
{
    /// <summary>Warum die Funktion gesperrt ist, null = erlaubt.</summary>
    public string? Lock(char group, string function) => Locks?.TryGetValue(RemoteFunctions.Of(group, function), out var from) == true ? $"Gesperrt ({from})" : null;

    /// <summary>Gesperrte Funktionen fürs Rechtsklickmenü als „shell=Gesperrt (Kunde …)“ (js/device-menu.js).</summary>
    public IEnumerable<string> Acts(char group) => Locks?.Where(l => l.Key[0] == group).Select(l => $"{l.Key[2..]}=Gesperrt ({l.Value})") ?? [];

    /// <summary>Für Listen: „Alles erlaubt“, „2 gesperrt“, „Nur Fernwartung“.</summary>
    public string Allowed(char group)
    {
        var all = RemoteFunctions.All.Where(f => f.Groups.Contains(group)).ToList();
        var open = all.Where(f => Lock(group, f.Key) is null).ToList();
        return open.Count == all.Count ? "Alles erlaubt" : open.Count == 0 ? "Alles gesperrt" : open.Count == 1 ? $"Nur {open[0].Label}" : all.Count - open.Count == 1 ? $"{all.Except(open).First().Label} gesperrt" : $"{all.Count - open.Count} gesperrt";
    }

    public IEnumerable<string> LockedNames(char group) => RemoteFunctions.All.Where(f => f.Groups.Contains(group) && Lock(group, f.Key) is not null).Select(f => f.Label);
}

/// <summary>Sperren eines Netzwerkgeräts und des Geräts, über das der Weg dorthin führt.</summary>
public sealed record NetworkLocks(RemoteSource Own, RemoteSource? Via, char ViaGroup)
{
    /// <summary>SSH und RDP führen durch das Netz des überwachenden Geräts und brauchen deshalb auch „VPN ins Netz“.</summary>
    public string? For(string function) => Why(function) ?? (function is RemoteFunctions.Ssh or RemoteFunctions.Rdp ? Why(RemoteFunctions.Network) : null);
    private string? Why(string function) => Own.Lock(RemoteFunctions.NetworkDevice, function) ?? (Via?.Lock(ViaGroup, function) is { } why ? $"Am überwachenden Gerät gesperrt{why["Gesperrt".Length..]}" : null);
    public IEnumerable<string> Acts => new[] { RemoteFunctions.Web, RemoteFunctions.Network, RemoteFunctions.Ssh, RemoteFunctions.Rdp }.Select(f => (f, Why: For(f))).Where(x => x.Why is not null).Select(x => $"{x.f}={x.Why}");
}

/// <summary>Was für eine Verbindung gilt. <paramref name="Ask"/> berücksichtigt auch den Abgleich mit RustDesk.</summary>
public sealed record RemoteAccess(bool Ask, RemoteRule Rule, string From);

public sealed class RemoteRules(RustDeskService rustDesk, Bastion.Server.Branding.BrandSettings brand)
{
    private const string Key = "remote.access", AssignmentsKey = "remote.access.assignments", SyncKey = "remote.access.rustdesk";
    private volatile RemoteRule _global = new RemoteRule().AsGlobal();
    private volatile IReadOnlyList<RemoteAssignment> _assignments = [];
    private volatile bool _sync;
    public RemoteRule Global => _global;
    public IReadOnlyList<RemoteAssignment> Assignments => _assignments;
    /// <summary>„Mit Abfrage“ oder „Unbeaufsichtigt“ kommt von RustDesk, alles andere bleibt eigen.</summary>
    public bool SameAsRustDesk => _sync;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var rows = await db.Settings.AsNoTracking().Where(s => s.Key == Key || s.Key == AssignmentsKey || s.Key == SyncKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        _global = (RemoteRule.Parse(rows.GetValueOrDefault(Key)) ?? new()).AsGlobal();
        _sync = rows.GetValueOrDefault(SyncKey) == "1";
        try { _assignments = (JsonSerializer.Deserialize<List<RemoteAssignment>>(rows.GetValueOrDefault(AssignmentsKey) ?? "[]", JsonSerializerOptions.Web) ?? []).Where(a => a?.Rule is not null).Select(a => a with { Rule = a.Rule.Clean() }).ToList(); }
        catch (JsonException) { _assignments = []; }
    }

    public async Task SaveAsync(BastionDbContext db, RemoteRule rule, bool sameAsRustDesk, CancellationToken ct)
    {
        rule = rule.AsGlobal();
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

    // ---- Was gilt ----

    /// <param name="Priority">Zuweisungen gleicher Priorität stehen nebeneinander, dort gewinnt die Sperre.</param>
    internal sealed record Layer(RemoteRule Rule, string From, int? Priority = null);

    /// <summary>Setzt die Ebenen zusammen, die genaueste zuerst. Jede Funktion kommt von der ersten Ebene, die etwas dazu sagt.</summary>
    internal static RemoteSource Merge(IReadOnlyList<Layer> layers)
    {
        var steps = new List<List<Layer>>();
        foreach (var layer in layers)
            if (layer.Priority is not null && steps.LastOrDefault() is { } last && last[0].Priority == layer.Priority) last.Add(layer);
            else steps.Add([layer]);
        // strict = der Wert, der bei gleicher Priorität gewinnt
        (bool Value, string From)? Pick(Func<RemoteRule, bool?> read, bool strict)
        {
            foreach (var step in steps)
                if (step.Where(l => read(l.Rule) is not null).OrderBy(l => read(l.Rule) == strict ? 0 : 1).FirstOrDefault() is { } hit) return (read(hit.Rule)!.Value, hit.From);
            return null;
        }
        Dictionary<string, bool> allow = [];
        Dictionary<string, string> locks = [];
        foreach (var key in layers.SelectMany(l => l.Rule.Allow?.Keys ?? []).Distinct())
            if (Pick(r => r.Allow?.TryGetValue(key, out var v) == true ? v : null, false) is { Value: false } locked) (allow[key], locks[key]) = (false, locked.From);
        var access = layers.FirstOrDefault(l => !l.Rule.InheritAccess) ?? new(new(), "globaler Standard");
        return new((access.Rule with
        {
            Declutter = Pick(r => r.Declutter, false)?.Value ?? true, LockServer = Pick(r => r.LockServer, true)?.Value ?? false, ShowDuration = Pick(r => r.ShowDuration, true)?.Value ?? false,
            Allow = allow.Count > 0 ? allow : null,
        }).AsGlobal(), access.From, locks);
    }

    private List<Layer> SiteLayers(SiteEntity? site, bool withSite = true)
    {
        List<Layer> list = [];
        if (withSite && RemoteRule.Parse(site?.RemoteRuleJson) is { } own) list.Add(new(own, $"Standort „{site!.Name}“"));
        return [.. list, .. CustomerLayers(site?.Customer)];
    }

    private List<Layer> CustomerLayers(CustomerEntity? customer)
        => RemoteRule.Parse(customer?.RemoteRuleJson) is { } own ? [new(own, $"Kunde „{customer!.Name}“"), new(Global, "globaler Standard")] : [new(Global, "globaler Standard")];

    /// <summary>Alle Zuweisungen je Gerät, die genaueste zuerst.</summary>
    private Dictionary<Guid, List<Layer>> Assigned((List<AssignmentRuleEntity> Entities, AssignmentEvaluator Evaluator, List<DeviceFacts> Devices) loaded)
        => AssignmentPick.Hits(loaded.Devices, loaded.Entities, _assignments.Select(a => (a.RuleId, a.Rule)).ToList(), r => Loose(r) ? 1 : 0, loaded.Evaluator)
            .ToDictionary(x => x.Key, x => x.Value.Select(h => new Layer(h.Rule, $"Zuweisung „{h.Target.Name}“", h.Target.Priority)).ToList());

    /// <summary>Was für diese Geräte gilt.</summary>
    /// <param name="inherited">Ohne die eigene Regel des Geräts, also was es sonst erben würde.</param>
    public async Task<Dictionary<Guid, RemoteSource>> ResolveAsync(BastionDbContext db, IReadOnlyCollection<AgentEntity> agents, CancellationToken ct, bool inherited = false)
    {
        if (agents.Count == 0) return [];
        var ids = agents.Select(a => a.Id).ToList();
        var assigned = _assignments.Count == 0 ? [] : Assigned(await AssignmentPick.LoadAsync(db, db.Agents.Where(a => ids.Contains(a.Id)), ct));
        var places = await PlacesAsync(db, agents.Select(a => a.SiteId), ct);
        return agents.ToDictionary(a => a.Id, a => Merge([.. Own(a.RemoteRuleJson, inherited), .. assigned.GetValueOrDefault(a.Id) ?? [], .. a.SiteId is { } site && places.TryGetValue(site, out var layers) ? layers : CustomerLayers(null)]));
    }

    /// <summary>Dasselbe für Netzwerkgeräte.</summary>
    public async Task<Dictionary<Guid, RemoteSource>> ResolveAsync(BastionDbContext db, IReadOnlyCollection<NetworkDeviceEntity> devices, CancellationToken ct, bool inherited = false)
    {
        if (devices.Count == 0) return [];
        var ids = devices.Select(d => d.Id).ToList();
        Dictionary<Guid, List<Layer>> assigned = [];
        if (_assignments.Count > 0)
        {
            var (entities, evaluator, _) = await AssignmentPick.LoadAsync(db, db.Agents.Where(a => false), ct);
            assigned = Assigned((entities, evaluator, await AssignmentLoader.NetworkAsync(db, db.NetworkDevices.Where(d => ids.Contains(d.Id)), AssignmentLoader.UsedFields(entities), ct)));
        }
        var places = await PlacesAsync(db, devices.Select(d => d.SiteId), ct);
        var customers = devices.Select(d => d.CustomerId).Distinct().ToList();
        var above = (await db.Customers.AsNoTracking().Where(c => customers.Contains(c.Id)).Select(c => new { c.Id, c.Name, c.RemoteRuleJson }).ToListAsync(ct)).ToDictionary(c => c.Id, c => CustomerLayers(new() { Name = c.Name, RemoteRuleJson = c.RemoteRuleJson }));
        return devices.ToDictionary(d => d.Id, d => Merge([.. Own(d.RemoteRuleJson, inherited), .. assigned.GetValueOrDefault(d.Id) ?? [], .. d.SiteId is { } site && places.TryGetValue(site, out var layers) ? layers : above.GetValueOrDefault(d.CustomerId) ?? CustomerLayers(null)]));
    }

    /// <summary>Netzwerkgeräte erreicht nur, wer auch über das überwachende Gerät darf.</summary>
    /// <param name="devices">Mit geladenem Monitor.</param>
    public async Task<Dictionary<Guid, NetworkLocks>> NetworkLocksAsync(BastionDbContext db, IReadOnlyCollection<NetworkDeviceEntity> devices, CancellationToken ct)
    {
        var own = await ResolveAsync(db, devices, ct);
        var via = await ResolveAsync(db, devices.Select(d => d.Monitor).OfType<AgentEntity>().DistinctBy(a => a.Id).ToList(), ct);
        return devices.ToDictionary(d => d.Id, d => new NetworkLocks(own[d.Id], d.Monitor is { } m ? via[m.Id] : null, d.Monitor is { } a ? RemoteFunctions.GroupOf(a) : RemoteFunctions.Server));
    }

    private static Layer[] Own(string? json, bool skip) => !skip && RemoteRule.Parse(json) is { } rule ? [new(rule, "eigene Regel")] : [];

    private async Task<Dictionary<Guid, List<Layer>>> PlacesAsync(BastionDbContext db, IEnumerable<Guid?> sites, CancellationToken ct)
    {
        var ids = sites.OfType<Guid>().Distinct().ToList();
        return (await db.Sites.AsNoTracking().Include(s => s.Customer).Where(s => ids.Contains(s.Id)).ToListAsync(ct)).ToDictionary(s => s.Id, s => SiteLayers(s));
    }

    public async Task<RemoteSource> ResolveAsync(BastionDbContext db, AgentEntity agent, CancellationToken ct, bool inherited = false) => (await ResolveAsync(db, [agent], ct, inherited))[agent.Id];

    /// <param name="inherited">Ohne die eigene Regel des Standorts.</param>
    public RemoteSource ForSite(SiteEntity site, bool inherited = false) => Merge(SiteLayers(site, !inherited));
    public RemoteSource ForCustomer(CustomerEntity customer) => Merge(CustomerLayers(customer));
    public RemoteSource ForGlobal => Merge(CustomerLayers(null));

    /// <summary>Wann ein abgelehnter Versuch zuletzt im Activity Feed landete. Offene Reiter fragen sonst alle paar Sekunden nach.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid? User, Guid Device, string Function), DateTimeOffset> _refused = new();

    /// <summary>true = diesen abgelehnten Versuch protokollieren.</summary>
    internal bool Remember(Guid? user, Guid device, string function, DateTimeOffset now)
    {
        if (_refused.TryGetValue((user, device, function), out var last) && now - last < TimeSpan.FromMinutes(1)) return false;
        if (_refused.Count > 5000) _refused.Clear();
        _refused[(user, device, function)] = now;
        return true;
    }

    public async Task<RemoteAccess> AccessAsync(BastionDbContext db, AgentEntity agent, CancellationToken ct)
    {
        var (rule, from, _) = await ResolveAsync(db, agent, ct);
        if (!SameAsRustDesk) return new(rule.AccessFor(agent) == RemoteRule.Ask, rule, from);
        var own = await db.RustDeskDevices.AsNoTracking().Where(r => r.AgentId == agent.Id).Select(r => r.Access).FirstOrDefaultAsync(ct);
        return new(RustDeskAccess(rustDesk.RuleFor(agent), agent, own) == RemoteRule.Ask, rule, "RustDesk");
    }

    /// <summary>Die Einstellung von RustDesk, auch wenn RustDesk selbst ausgeschaltet ist.</summary>
    internal static string RustDeskAccess(RustDeskRule rule, AgentEntity agent, string? own)
        => (rule with { Enabled = true }).AccessFor(agent, own == RustDeskRule.Off ? null : own);

    /// <summary>Kann der Agent selbst fragen und die Meldung zeigen? Ältere verbinden immer gleich.</summary>
    public static bool Supports(AgentEntity agent) => AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.RemoteUnixMinVersion);

    /// <summary>Angaben für Frage und Meldung am Gerät. Name, Farbe und Logo kommen aus den Firmendaten des Kunden, sonst aus dem Branding.</summary>
    public async Task<RemoteUserDto> ForUserAsync(BastionDbContext db, AgentEntity agent, RemoteAccess access, CancellationToken ct)
    {
        var (company, color, logo) = await brand.ForCustomerAsync(db, agent.Site?.Customer, access.Ask || access.Rule.Notice, ct);
        return new(access.Ask, access.Rule.Seconds, access.Rule.Timeout == RemoteRule.Connect, access.Rule.Nobody, access.Rule.Notice, company, color, logo,
            access.Rule.LockServer == true && RemoteFunctions.GroupOf(agent) == RemoteFunctions.Server, access.Rule.ShowDuration == true);
    }
}
