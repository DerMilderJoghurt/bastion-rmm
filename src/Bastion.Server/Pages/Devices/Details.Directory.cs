using System.Text.Json;
using Bastion.Server.ActiveDirectory;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Microsoft365;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>„Active Directory“ und „Entra Connect“ im Reiter „Serverrollen“ und „Gruppenrichtlinien“ im Reiter „System“ (ab 0.103.0).</summary>
public sealed partial class DetailsModel
{
    private AdDesk Desk => HttpContext.RequestServices.GetRequiredService<AdDesk>();
    private AdRefresher Refresher => HttpContext.RequestServices.GetRequiredService<AdRefresher>();

    public bool CanAd { get; private set; }
    public bool CanAdPassword { get; private set; }
    public bool CanAdManage { get; private set; }
    public bool CanAdDelete { get; private set; }
    public bool CanAdAdmin { get; private set; }
    /// <summary>Beim Ausscheiden auch an allen Geräten abmelden.</summary>
    public bool CanAdLogoff { get; private set; }
    public bool CanEntra { get; private set; }
    public bool CanEntraControl { get; private set; }

    /// <summary>Der Agent meldet das Verzeichnis, die älteren Bereiche dazu zeigt Bastion dann nicht mehr doppelt.</summary>
    public bool HasDirectory { get; private set; }
    /// <summary>Der Agent meldet, welche Gruppenrichtlinien ankommen und welche nicht.</summary>
    public bool HasGpoResult { get; private set; }

    private void LoadDirectoryRights(EffectiveAccess access, Guid? customer)
    {
        (CanAd, CanAdPassword, CanAdManage) = (access.Has(Permissions.Any.AdView, customer), access.Has(Permissions.Any.AdPassword, customer), access.Has(Permissions.Any.AdManage, customer));
        (CanAdDelete, CanAdAdmin, CanAdLogoff) = (access.Has(Permissions.Any.AdDelete, customer), access.Has(Permissions.Any.AdAdmin, customer), access.Has(Permissions.TerminalLogoff, customer));
        (CanEntra, CanEntraControl) = (access.Has(Permissions.EntraView, customer), access.Has(Permissions.Any.EntraControl, customer));
    }

    /// <summary>Prüft das Recht, lädt den gespeicherten Stand und baut die Antwort. Fehlt der wichtigste Bereich, sagt sie warum.</summary>
    /// <param name="kinds">Der erste muss da sein.</param>
    private async Task<IActionResult> AdAsync(Guid id, string[] kinds, Func<AgentEntity, AdWorld, Task<object?>> build, CancellationToken ct, string permission = Permissions.AdView)
    {
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        var world = await Desk.LoadAsync(id, ct, kinds);
        var online = tracker.IsConnected(id);
        var known = kinds[0] switch { AdKinds.Base => world.Base is not null, AdKinds.Objects => world.Tree is not null, AdKinds.Replication => world.Replication is not null, AdKinds.Policies => world.Policies is not null, _ => world.Deleted is not null };
        var error = SnapshotStore.ParseErrors(agent.InventoryErrorsJson).GetValueOrDefault(kinds[0]);
        if (!known) return new JsonResult(new { ok = false, empty = true, online, message = Missing(agent, error) });
        var data = await build(agent, world);
        return data is null ? NotFound() : new JsonResult(new { ok = true, online, at = kinds.Where(world.At.ContainsKey).Select(k => world.At[k]).Min(), error, data });
    }

    private static string Missing(AgentEntity agent, string? error, string part = AdKinds.Base) => !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.AdMinVersion)
        ? $"Das braucht am Gerät mindestens Agent {AgentFeatures.AdMinVersion}, installiert ist {agent.AgentVersion}." : error ?? (part == AdKinds.GpoResult ? "Noch nichts gespeichert, kommt mit der nächsten Inventarisierung"
            : part == AdKinds.Entra ? "Auf diesem Gerät gibt es kein Entra Connect, oder es ist noch nicht inventarisiert." : "Dieses Gerät ist kein Domänencontroller, oder es ist noch nicht inventarisiert.");

    // ---- Lesen ----

    public Task<IActionResult> OnGetAdOverviewAsync(Guid id, CancellationToken ct) => AdAsync(id, [AdKinds.Base, AdKinds.Objects, AdKinds.Replication, AdKinds.Policies], async (agent, w) =>
    {
        var (b, now, devices) = (w.Base!, DateTimeOffset.UtcNow, await Desk.DevicesAsync(agent, ct));
        var items = w.Tree?.Items ?? [];
        int Count(string kind, Func<AdObjectDto, bool>? more = null) => items.Count(o => o.Kind == kind && more?.Invoke(o) != false);
        var issues = AdViews.Issues(w, devices, now);
        return new
        {
            domain = b.Domain, b.Netbios, b.Forest, server = AdViews.HostName(b.Server), place = b.Site, b.ReadOnly, pdc = b.IsPdc,
            state = issues.FirstOrDefault(i => i.Tone == "bad") is { } worst ? new AdMark("bad", worst.Go == "rep" ? "Replikation gestört" : "Braucht Hilfe", "bad") : issues.Exists(i => i.Tone == "warn") ? new AdMark("warn", "Hinweise", "warn") : new AdMark("ok", "Alles in Ordnung", "ok"),
            controllers = b.Controllers.Select(c => AdViews.HostName(c.Name)), level = AdViews.LevelName(b.Level), b.Bin, b.KeepDays,
            users = w.Tree is null ? (int?)null : Count(AdObjectKinds.User), usersOff = Count(AdObjectKinds.User, o => o.Is(AdFlags.Disabled)), computers = Count(AdObjectKinds.Computer), groups = Count(AdObjectKinds.Group),
            noAgent = w.Tree is { } t ? AdViews.Query(t, "noagent", devices, now).Count() : 0,
            servicesOk = b.Services.Count > 0 && b.Services.Values.All(s => s.Equals("Running", StringComparison.OrdinalIgnoreCase)), services = b.Services.Keys,
            entra = await EntraOfAsync(agent, b.Domain, ct), issues, tabs = Badges(w, devices, now),
        };
    }, ct);

    /// <summary>Zahlen an den Unterreitern.</summary>
    private static object Badges(AdWorld w, IReadOnlyDictionary<string, AdDevice> devices, DateTimeOffset now)
    {
        var accounts = w.Tree is { } t ? AdViews.Accounts(t, w.Base, devices, AdViews.StaleDays, now) : [];
        return new { accounts = accounts.Count(a => a.Why.Any(m => m.Tone is "bad" or "warn")), locked = accounts.Count(a => a.Why.Any(m => m.Key == "locked")), replication = AdViews.Broken(w.Replication).Count };
    }

    public Task<IActionResult> OnGetAdTreeAsync(Guid id, bool all, CancellationToken ct) => AdAsync(id, [AdKinds.Objects, AdKinds.Base], async (agent, w) =>
    {
        var (tree, now, devices) = (w.Tree!, DateTimeOffset.UtcNow, await Desk.DevicesAsync(agent, ct));
        return new { folders = AdViews.Nodes(tree, all), queries = new { locked = AdViews.Query(tree, "locked", devices, now).Count(), soon = AdViews.Query(tree, "soon", devices, now).Count(), noagent = AdViews.Query(tree, "noagent", devices, now).Count() },
            suffixes = w.Base?.Suffixes ?? [], domain = w.Base?.Domain, netbios = w.Base?.Netbios, objects = tree.Items.Count, tree.Total,
            bin = w.Base?.Bin, days = w.Base?.KeepDays, rule = w.Base?.Rules.FirstOrDefault(r => r.Id.Length == 0) is { } main ? main with { Name = Texts.Say(main.Name) } : null };
    }, ct);

    /// <param name="folder">Ordner, leer = die Domäne selbst.</param>
    /// <param name="scope">one = nur dieser Ordner, sub = mit Unterordnern, all = ganze Domäne.</param>
    /// <param name="query">Gespeicherte Abfrage: locked, soon oder noagent.</param>
    public Task<IActionResult> OnGetAdListAsync(Guid id, string? folder, string? scope, string? q, string? query, bool all, CancellationToken ct) => AdAsync(id, [AdKinds.Objects], async (agent, w) =>
    {
        var (tree, now, devices) = (w.Tree!, DateTimeOffset.UtcNow, await Desk.DevicesAsync(agent, ct));
        var at = string.IsNullOrEmpty(folder) ? 0 : tree.Find(folder);
        if (at < 0) return new { gone = true, path = Array.Empty<object>(), rows = Array.Empty<AdRow>(), total = 0 };
        // Jemand springt zu einem einzelnen Objekt: Gezeigt wird sein Ordner.
        var focus = AdObjectKinds.Folder(tree[at].Kind) ? null : tree[at].Id;
        if (focus is not null) at = tree[at].Parent;
        var words = AdViews.Words(q);
        IEnumerable<int> found = !string.IsNullOrEmpty(query) ? AdViews.Query(tree, query, devices, now) : words.Length > 0 || scope is "sub" ? (scope is "one" ? tree.Children(at) : scope is "sub" ? tree.Below(at) : Enumerable.Range(1, tree.Items.Count - 1)) : tree.Children(at);
        if (words.Length > 0) found = found.Where(i => AdViews.Matches(tree, i, words));
        if (!all) found = found.Where(i => !tree[i].Is(AdFlags.Hidden) || tree[i].Kind is not (AdObjectKinds.Container or AdObjectKinds.Foreign));
        var hits = found.ToList();
        // Wie bei Microsoft: erst die Ordner, dann alles nach Namen.
        var rows = hits.OrderBy(i => AdObjectKinds.Folder(tree[i].Kind) ? 0 : 1).ThenBy(i => tree[i].Name, StringComparer.CurrentCultureIgnoreCase).Take(AdViews.MaxRows).Select(i => AdViews.Row(tree, i, devices, now)).ToList();
        return new { path = tree.Above(at).Reverse().Append(at).Select(i => new { tree[i].Id, tree[i].Name }), kind = tree[at].Kind, system = tree[at].Is(AdFlags.System), focus, rows, total = hits.Count };
    }, ct);

    /// <param name="days">Ab so vielen Tagen ohne Anmeldung fällt ein Konto auf.</param>
    public Task<IActionResult> OnGetAdAccountsAsync(Guid id, int? days, CancellationToken ct) => AdAsync(id, [AdKinds.Objects, AdKinds.Base], async (agent, w) =>
        new { days = Math.Clamp(days ?? AdViews.StaleDays, 1, 3650), rows = AdViews.Accounts(w.Tree!, w.Base, await Desk.DevicesAsync(agent, ct), Math.Clamp(days ?? AdViews.StaleDays, 1, 3650), DateTimeOffset.UtcNow) }, ct);

    public Task<IActionResult> OnGetAdReplicationAsync(Guid id, CancellationToken ct) => AdAsync(id, [AdKinds.Base, AdKinds.Replication], async (agent, w) =>
    {
        var (b, devices, now) = (w.Base!, await Desk.DevicesAsync(agent, ct), DateTimeOffset.UtcNow);
        var broken = AdViews.Broken(w.Replication);
        AdLink? Device(string name) => devices.TryGetValue(name.Split('.')[0], out var d) ? new(d.Id, d.Name, d.Online) : null;
        return new
        {
            error = w.Replication?.Error, b.StaleDays,
            notices = broken.Select(x =>
            {
                var (what, help) = AdViews.ReplicationError(x.Link.Result, x.From, x.To);
                return new { server = x.From, since = x.Link.LastSuccess, what, help, left = x.Link.LastSuccess is { } s && b.StaleDays is { } max ? Math.Max(0, max - (int)(now - s).TotalDays) : (int?)null };
            }),
            controllers = b.Controllers.Select(c => new
            {
                name = AdViews.HostName(c.Name), full = c.Name, mine = c.Name.Equals(b.Server, StringComparison.OrdinalIgnoreCase), place = c.Site, c.Os, c.Catalog, c.ReadOnly, c.Address, device = Device(c.Name),
                roles = b.Roles.Where(r => r.Value.Equals(c.Name, StringComparison.OrdinalIgnoreCase)).Select(r => AdRoles.Title(r.Key)),
                mark = c.Reachable == false ? new AdMark("down", "Nicht erreichbar", "bad") : broken.Exists(x => x.From == AdViews.HostName(c.Name)) ? new("broken", "Gleicht nicht ab", "bad") : c.Reachable == true ? new("ok", "In Ordnung", "ok") : new("unknown", "Nicht geprüft", "outline"),
            }),
            links = (w.Replication?.Links ?? []).Select(l => new { from = AdViews.HostName(l.From), to = AdViews.HostName(l.To), partition = AdViews.Partition(l.Partition), l.LastSuccess, l.LastAttempt, code = l.Result, l.Failures }),
            roles = AdRoles.All.Where(b.Roles.ContainsKey).Select(r => new { key = r, title = AdRoles.Title(r), server = AdViews.HostName(b.Roles[r]), purpose = AdRoles.Purpose(r) }),
        };
    }, ct, Permissions.AdViewReplication);

    private async Task<AdPolicies?> PoliciesAsync(AgentEntity agent, AdWorld w, CancellationToken ct)
    {
        if (w.Tree is null || w.Policies is null) return null;
        var devices = await Desk.DevicesAsync(agent, ct);
        return new(w.Tree, w.Policies, devices, await Desk.ResultsAsync(devices.Values.Select(d => d.Id), ct));
    }

    public Task<IActionResult> OnGetAdPoliciesAsync(Guid id, CancellationToken ct) => AdAsync(id, [AdKinds.Policies, AdKinds.Objects, AdKinds.Base], async (agent, w) => new
    {
        folders = w.Tree is { } t ? AdViews.Nodes(t, all: true, policies: true) : [],
        rows = await PoliciesAsync(agent, w, ct) is { } p ? p.Rows() : [.. w.Policies!.Items.Select(x => new GpoRow(x.Id, x.Name, [.. x.Links.Select(l => l.Name)], 0, 0, false, "—", AdPolicies.Marks(x), x.Changed, x.Version))],
        names = w.Policies!.Items.ToDictionary(x => x.Id, x => x.Name), rules = (w.Base?.Rules ?? []).Select(r => r.Id.Length == 0 ? r with { Name = Texts.Say(r.Name) } : r),
    }, ct, Permissions.AdViewPolicies);

    public Task<IActionResult> OnGetAdPolicyAsync(Guid id, string? policy, CancellationToken ct) => AdAsync(id, [AdKinds.Policies, AdKinds.Objects], async (agent, w) =>
    {
        if (w.Policy(policy) is not { } p) return null;
        var all = await PoliciesAsync(agent, w, ct);
        return new
        {
            row = all?.Row(p), p.Id, p.Name, p.Changed, p.Created, version = p.Version, p.ComputerVersion, p.UserVersion, same = p.FilesVersion == p.Version, p.ComputerOn, p.UserOn, notes = p.Text, p.Reads,
            targets = all?.Targets(p) ?? [], only = GpoLogic.ForAll(p) ? null : p.For.Where(f => !f.Deny).Select(f => f.Name), denied = p.For.Where(f => f.Deny).Select(f => f.Name), filter = p.Wmi, wql = p.WmiQuery,
            behind = (p.Behind ?? []).Select(AdViews.HostName),
            places = p.Links.Select(l => new { l.Name, l.Path, l.Enabled, l.Enforced, l.Order, l.Of, l.Site, blocks = !l.Site && w.Tree?.FindFolder(DistinguishedName.Path(l.Path)) is >= 0 and var f && w.Tree[f].Is(AdFlags.BlocksPolicies) }),
        };
    }, ct, Permissions.AdViewPolicies);

    /// <summary>Was in einer Richtlinie steht, nur live: Der Bericht ist groß, und niemand braucht ihn für alle auf Vorrat.</summary>
    public async Task<IActionResult> OnGetAdPolicyContentAsync(Guid id, string? policy, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AdViewPolicies, track: false, ct);
        if (agent is null) return denied!;
        return !Guid.TryParse(policy, out var gpo) ? BadRequest() : await LiveAsync(id, AgentActions.AdRead, new() { ["op"] = "policy", ["id"] = gpo.ToString() }, ct);
    }

    /// <summary>Prüft Schritt für Schritt, warum eine Richtlinie an einem Computer oder bei einem Benutzer ankommt oder nicht.</summary>
    /// <param name="item">Kennung des Computers oder Benutzers im Verzeichnis.</param>
    public Task<IActionResult> OnGetAdWhyAsync(Guid id, string? policy, string? item, CancellationToken ct) => AdAsync(id, [AdKinds.Policies, AdKinds.Objects], async (agent, w) =>
    {
        if (w.Policy(policy) is not { } p || w.Tree is not { } tree || tree.Find(item) is not (>= 0 and var i)) return null;
        var user = tree[i].Kind == AdObjectKinds.User;
        var devices = await Desk.DevicesAsync(agent, ct);
        GpoResultDto? result = null;
        AdDevice? device = null;
        if (!user) device = devices.GetValueOrDefault(tree.SamOf(i).TrimEnd('$'));
        var results = await Desk.ResultsAsync(device is null ? devices.Values.Select(d => d.Id) : [device.Id], ct);
        if (device is not null) result = results.GetValueOrDefault(device.Id);
        else if (user && results.Where(r => r.Value.Items.Any(s => s.User is not null && tree.FindSam(s.User) == i)).OrderByDescending(r => r.Value.At).Select(r => (Guid?)r.Key).FirstOrDefault() is { } at) (result, device) = (results[at], devices.Values.FirstOrDefault(d => d.Id == at));
        var state = result?.Items.FirstOrDefault(s => s.Id == p.Id && (user ? s.User is not null && tree.FindSam(s.User) == i : s.User is null));
        return new { policy = p.Name, name = tree[i].Name, user, device = device is null ? null : new AdLink(device.Id, device.Name, device.Online), at = result?.At, ok = state?.State == GpoStates.Applied, why = GpoLogic.Why(tree, p, i, user, state, result) };
    }, ct, Permissions.AdViewPolicies);

    /// <summary>Ein Objekt mit Gruppen und Mitgliedern aus dem gespeicherten Stand. Alle Attribute kommen live aus „AdDetail“.</summary>
    public Task<IActionResult> OnGetAdObjectAsync(Guid id, string? item, CancellationToken ct) => AdAsync(id, [AdKinds.Objects, AdKinds.Base], async (agent, w) =>
    {
        var tree = w.Tree!;
        if (tree.Find(item) is not (>= 0 and var i)) return null;
        var (o, now, devices) = (tree[i], DateTimeOffset.UtcNow, await Desk.DevicesAsync(agent, ct));
        var direct = (o.Groups ?? []).ToHashSet();
        var primary = o.Kind is AdObjectKinds.User or AdObjectKinds.Computer && o.Groups is { Count: > 0 } g0 ? tree[g0[0]] is { Rid: 513 or 515 or 516 or 514 or 521 } ? g0[0] : -1 : -1;
        var members = o.Kind == AdObjectKinds.Group ? tree.Members(i).ToHashSet() : [];
        string? Via(int g) => direct.Contains(g) ? null : direct.Where(d => tree.GroupsOf(d).Contains(g)).Select(d => tree[d].Name).FirstOrDefault();
        string? Through(int m) => members.Contains(m) ? null : members.Where(x => tree[x].Kind == AdObjectKinds.Group && tree.MembersOf(x).Contains(m)).Select(x => tree[x].Name).FirstOrDefault();
        var sam = tree.SamOf(i);
        var locked = w.Base?.Locks.Where(l => l.Sam.Equals(sam, StringComparison.OrdinalIgnoreCase)).OrderByDescending(l => l.At).FirstOrDefault();
        var rule = o.Kind == AdObjectKinds.User ? w.RuleFor(i) : null;
        var cloud = o.Kind == AdObjectKinds.User && agent.Site?.CustomerId is { } owner && (await userAccess.GetAsync(ct)).Has(Permissions.M365View, owner) ? await M365Directory.CloudAsync(db, owner, w.Base, sam, ct) : null;
        return new
        {
            cloud = cloud is { } c ? new { tenant = c.Tenant.Id, id = c.User.Id, name = c.Tenant.Name, manage = c.Tenant.Manage } : null,
            row = AdViews.Row(tree, i, devices, now), dn = tree.Dn(i), path = tree.Path(i), o.Upn, display = o.Display ?? o.Name, email = o.Mail, departmentName = o.Department, o.Scope, distribution = o.Is(AdFlags.Distribution), host = o.Host, key = o.Is(AdFlags.BitLocker),
            disabled = o.Is(AdFlags.Disabled), locked = o.Is(AdFlags.Locked), mustChange = o.Is(AdFlags.MustChange), neverExpires = o.Is(AdFlags.NeverExpires), noAes = o.Is(AdFlags.NoAes),
            created = At(o.Created), passwordSet = At(o.PasswordSet), ends = At(o.Ends), lockedAt = At(o.LockedAt), adminName = tree.AdminBy(i),
            lockedBy = locked?.Device is { Length: > 0 } name ? devices.TryGetValue(name, out var d) ? new AdLink(d.Id, d.Name, d.Online) : new AdLink(Guid.Empty, name, false) : null,
            rule = rule is null ? null : new { rule.Id, name = rule.Id.Length == 0 ? Texts.Say(rule.Name) : rule.Name, rule.MinLength, rule.Complex, rule.History },
            groups = tree.GroupsOf(i).Union(direct).OrderBy(g => tree[g].Name, StringComparer.CurrentCultureIgnoreCase).Select(g => new { tree[g].Id, tree[g].Name, type = AdViews.Type(tree[g]), direct = direct.Contains(g), primary = g == primary, viaName = Via(g), admin = tree[g].Is(AdFlags.Admin) }),
            members = o.Kind == AdObjectKinds.Group ? tree.MembersOf(i).OrderBy(m => tree[m].Name, StringComparer.CurrentCultureIgnoreCase).Take(AdViews.MaxRows).Select(m => new { row = AdViews.Row(tree, m, devices, now), direct = members.Contains(m), viaName = Through(m) }) : null,
            online = o.Kind == AdObjectKinds.User ? devices.Values.Where(x => x.Users.Contains(sam, StringComparer.OrdinalIgnoreCase)).Select(x => new AdLink(x.Id, x.Name, x.Online)) : [],
            content = AdObjectKinds.Folder(o.Kind) ? tree.Below(i).GroupBy(x => tree[x].Kind).Select(x => new { kind = x.Key, count = x.Count() }) : null,
        };
        static DateTimeOffset? At(long s) => s > 0 ? DateTimeOffset.FromUnixTimeSeconds(s) : null;
    }, ct);

    /// <summary>Alle Attribute eines Objekts, live vom Domänencontroller. Kennwörter, LAPS- und BitLocker-Werte bleiben dort.</summary>
    public async Task<IActionResult> OnGetAdDetailAsync(Guid id, string? item, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AdView, track: false, ct);
        if (agent is null) return denied!;
        return !Guid.TryParse(item, out var guid) ? BadRequest() : await LiveAsync(id, AgentActions.AdRead, new() { ["op"] = "detail", ["id"] = guid.ToString() }, ct);
    }

    /// <summary>Objekte zum Auswählen, z. B. eine Gruppe oder einen neuen Vorgesetzten.</summary>
    /// <param name="kinds">Arten mit Komma, z. B. group,user. „global“ nimmt nur globale Sicherheitsgruppen, mehr erlaubt Windows bei Kennwortregeln nicht.</param>
    public Task<IActionResult> OnGetAdPickAsync(Guid id, string? q, string? kinds, CancellationToken ct) => AdAsync(id, [AdKinds.Objects], (_, w) =>
    {
        var (tree, words, wanted) = (w.Tree!, AdViews.Words(q), (kinds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries));
        var global = wanted.Contains("global");
        var hits = Enumerable.Range(1, tree.Items.Count - 1).Where(i => (wanted.Contains(tree[i].Kind) || global && tree[i].Kind == AdObjectKinds.Group && tree[i].Scope is null or "global" && !tree[i].Is(AdFlags.Distribution)) && !tree[i].Is(AdFlags.Hidden) && AdViews.Matches(tree, i, words));
        return Task.FromResult<object?>(hits.OrderBy(i => words.Length > 0 && tree[i].Name.StartsWith(words[0], StringComparison.CurrentCultureIgnoreCase) ? 0 : 1).ThenBy(i => tree[i].Name, StringComparer.CurrentCultureIgnoreCase).Take(60)
            .Select(i => new { tree[i].Id, tree[i].Kind, tree[i].Name, user = tree.SamOf(i), type = AdViews.Type(tree[i]), path = tree.Path(tree[i].Parent), admin = tree[i].Is(AdFlags.Admin) }));
    }, ct);

    /// <summary>Ist ein Anmeldename noch frei?</summary>
    public Task<IActionResult> OnGetAdFreeAsync(Guid id, string? sam, string? upn, CancellationToken ct) => AdAsync(id, [AdKinds.Objects], (_, w) =>
        Task.FromResult<object?>(new { sam = w.Tree!.FindSam(sam) < 0, upn = string.IsNullOrEmpty(upn) || !w.Tree.Items.Any(o => upn.Equals(o.Upn, StringComparison.OrdinalIgnoreCase)) }), ct);

    /// <summary>Welche Gruppenrichtlinien sich beim Verschieben ändern.</summary>
    public Task<IActionResult> OnGetAdMoveAsync(Guid id, string? ids, string? target, CancellationToken ct) => AdAsync(id, [AdKinds.Objects, AdKinds.Policies], (_, w) =>
    {
        var tree = w.Tree!;
        if (tree.Find(target) is not (>= 0 and var to)) return Task.FromResult<object?>(null);
        var (added, dropped) = GpoLogic.Moved(tree, (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(tree.Find).Where(i => i >= 0), to);
        List<string> Names(List<string> list) => [.. list.Select(x => w.Policy(x)?.Name).OfType<string>().Order(StringComparer.CurrentCultureIgnoreCase)];
        return Task.FromResult<object?>(new { added = Names(added), dropped = Names(dropped) });
    }, ct);

    public Task<IActionResult> OnGetAdBinAsync(Guid id, CancellationToken ct) => AdAsync(id, [AdKinds.Base, AdKinds.Deleted, AdKinds.Objects], (_, w) =>
    {
        var (b, now) = (w.Base!, DateTimeOffset.UtcNow);
        return Task.FromResult<object?>(new
        {
            on = b.Bin, days = b.KeepDays, total = w.Deleted?.Total ?? 0,
            rows = (w.Deleted?.Items ?? []).Select(x => new
            {
                x.Id, x.Kind, x.Name, user = x.Sam, type = AdObjectKinds.Title(x.Kind), x.At, left = x.At is { } at && b.KeepDays is { } keep ? Math.Max(0, keep - (int)(now - at).TotalDays) : (int?)null,
                path = x.From is null ? null : DistinguishedName.Path(x.From), folder = x.From is { } from && from.Length > 0 ? DistinguishedName.Value(DistinguishedName.Split(from)[0]) : null, gone = x.FromGone,
            }),
        });
    }, ct, Permissions.AdViewBin);

    // ---- Live ----

    /// <summary>Fragt einen Bereich neu ab und ersetzt den gespeicherten Stand.</summary>
    public async Task<IActionResult> OnPostAdLiveAsync(Guid id, string? kind, CancellationToken ct)
    {
        if (kind is null || !AdKinds.All.Contains(kind)) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, kind switch { AdKinds.Entra => Permissions.EntraView, AdKinds.GpoResult => Permissions.ServicesViewPolicies, AdKinds.Replication => Permissions.AdViewReplication,
            AdKinds.Policies => Permissions.AdViewPolicies, AdKinds.Deleted => Permissions.AdViewBin, AdKinds.Base => Permissions.Any.AdView, _ => Permissions.AdView }, track: false, ct);
        if (agent is null) return denied!;
        return Json(await AdRefresher.ReadAsync(HttpContext.RequestServices, id, CurrentUser, kind, ct), null);
    }

    /// <summary>Wartet nach einer Änderung, bis der neue Stand gespeichert ist.</summary>
    public async Task<IActionResult> OnGetAdWaitAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.Any.AdView, track: false, ct);
        return agent is null ? denied! : new JsonResult(new { ok = true, done = await Refresher.WaitAsync(id, TimeSpan.FromSeconds(40), ct) });
    }

    // ---- Ändern ----

    /// <param name="op">Auftrag aus <see cref="AdOps"/>.</param>
    /// <param name="ids">Kennungen der Objekte, mit Komma getrennt.</param>
    /// <param name="data">Was sich ändern soll, <see cref="AdChangeDto"/> als JSON.</param>
    /// <param name="logoff">Beim Ausscheiden: den Benutzer auch an allen Geräten abmelden.</param>
    public async Task<IActionResult> OnPostAdAsync(Guid id, string? op, string? ids, string? data, string? password, bool logoff, CancellationToken ct)
    {
        if (op is null || !AdOps.Need.ContainsKey(op) || data is { Length: > 30_000 } || ids is { Length: > 60_000 }) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, AdChanges.Permission(op), track: false, ct);
        if (agent is null) return denied!;
        if (AdChanges.Parse(data) is not { } change) return BadRequest();
        var list = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        if (list.Count > AdOps.MaxIds || list.Exists(i => !Guid.TryParse(i, out _)) || op == AdOps.Password && list.Count != 1) return BadRequest();
        if (AdChangeCheck.Wrong(op, change) is { } wrong) return new JsonResult(new { ok = false, message = wrong });

        var access = await userAccess.GetAsync(ct);
        var customer = agent.Site?.CustomerId;
        var admin = access.Has(Permissions.AdAdminAccounts, customer);
        var world = await Desk.LoadAsync(id, ct, AdKinds.Base, AdKinds.Objects);
        foreach (var right in AdChanges.Rights(op, change, world.Tree, list))
            if (!access.Has(right, customer)) return new JsonResult(new { ok = false, message = $"Dafür fehlt dir das Recht „{Permissions.LabelOf(right)}“." }) { StatusCode = StatusCodes.Status403Forbidden };
        var text = AdChanges.Describe(world.Tree, op, list, change, world.Base);
        if (!admin && world.Tree is { } tree && AdChanges.Guarded(tree, op, list, change) is { } refusal)
        {
            await audit.WriteAsync("ad." + op, agent, text, ct, refusal);
            return new JsonResult(new { ok = false, message = refusal, admin = true });
        }

        var args = new Dictionary<string, string> { ["op"] = op, ["ids"] = string.Join(',', list), ["data"] = JsonSerializer.Serialize(change, JsonSerializerOptions.Web), ["admin"] = admin ? "1" : "0" };
        if (op is AdOps.Password or AdOps.Create && !string.IsNullOrEmpty(password)) args["password"] = password;
        var result = await actions.RunAsync(id, AgentActions.AdAction, args, CurrentUser, ct);
        var items = AdDesk.Read<List<AdChangedDto>>(result.Output) ?? [];
        if (items.Select(i => i.Note).OfType<string>().Take(5).ToList() is { Count: > 0 } notes) text += ". " + string.Join("; ", notes);
        var failed = items.Count(i => i.Error is not null);
        logger.LogInformation("Active Directory auf {Host} ({AgentId}): {Op} für {Count} Objekte von {User}, {Failed} gescheitert. {Error}", agent.Hostname, id, AuditLog.OneLine(op), list.Count, CurrentUser, failed, result.Failure());
        // Teilweise geklappt zählt im Protokoll als gescheitert, sonst übersieht man es.
        await audit.WriteAsync("ad." + op, agent, text.Length > 1800 ? text[..1800] + " …" : text, CancellationToken.None, result.Failure() ?? (failed > 0 ? result.Message : null));
        if (result.Ok || failed < items.Count) _ = Refresher.Ask(id, CurrentUser, AdRefresher.Touched(op));
        var message = result.Message;
        if (op == AdOps.Leave && logoff && result.Ok && world.Tree is { } users) message += await LogoffAsync(agent, [.. list.Select(users.Find).Where(i => i >= 0).Select(users.SamOf)], access, ct);
        return new JsonResult(new { ok = result.Ok, message, items, failed });
    }

    /// <summary>Meldet Benutzer an allen Geräten des Kunden ab, die gerade online sind.</summary>
    private async Task<string> LogoffAsync(AgentEntity controller, IReadOnlyList<string> users, EffectiveAccess access, CancellationToken ct)
    {
        if (!access.Has(Permissions.TerminalLogoff, controller.Site?.CustomerId)) return $" Zum Abmelden an den Geräten fehlt dir das Recht „{Permissions.LabelOf(Permissions.TerminalLogoff)}“.";
        var devices = (await Desk.DevicesAsync(controller, ct)).Values.Where(d => d.Users.Intersect(users, StringComparer.OrdinalIgnoreCase).Any()).ToList();
        var (done, missed) = (0, new List<string>());
        foreach (var d in devices)
        {
            var target = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == d.Id, ct);
            if (target is null) continue;
            var sessions = await actions.RunAsync(d.Id, AgentActions.TerminalSessions, new Dictionary<string, string>(), CurrentUser, ct);
            var open = (AdDesk.Read<List<TerminalSessionDto>>(sessions.Output) ?? []).Where(s => users.Contains(s.User[(s.User.IndexOf('\\') + 1)..], StringComparer.OrdinalIgnoreCase)).ToList();
            if (!sessions.Ok || open.Count == 0) missed.Add(d.Name);
            foreach (var s in open)
            {
                var off = await actions.RunAsync(d.Id, AgentActions.TerminalLogoff, new Dictionary<string, string> { ["id"] = s.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ["user"] = s.User }, CurrentUser, ct);
                await audit.WriteAsync("terminal.logoff", target, $"{Short(s.User)} (Sitzung {s.Id})", CancellationToken.None, off.Failure());
                if (off.Ok) done++; else missed.Add(d.Name);
            }
        }
        return (done switch { 0 => "", 1 => " An 1 Gerät abgemeldet.", _ => $" An {done} Geräten abgemeldet." }) + (missed.Count > 0 ? $" Abmelden ging nicht an: {string.Join(", ", missed.Distinct())}." : "");
    }

    /// <summary>Gruppenrichtlinien auf Geräten der Domäne neu laden. Das läuft im Hintergrund weiter, auch wenn jemand die Seite schließt.</summary>
    /// <param name="devices">Kennungen der Geräte mit Komma, leer = alle, die gerade online sind.</param>
    public async Task<IActionResult> OnPostAdGpoRefreshAsync(Guid id, string? devices, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AdManagePolicies, track: false, ct);
        if (agent is null) return denied!;
        var all = (await Desk.DevicesAsync(agent, ct)).Values;
        var results = await Desk.ResultsAsync(all.Select(d => d.Id), ct);
        var wanted = (devices ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(d => Guid.TryParse(d, out var g) ? g : Guid.Empty).ToHashSet();
        var chosen = all.Where(d => d.Online && (wanted.Count > 0 ? wanted.Contains(d.Id) : results.ContainsKey(d.Id))).ToList();
        if (chosen.Count == 0) return new JsonResult(new { ok = false, message = "Keins dieser Geräte ist gerade online." });
        Refresher.Policies([.. chosen.Select(d => d.Id)], CurrentUser);
        await audit.WriteAsync("ad.gpo.refresh", agent, string.Join(", ", chosen.Take(20).Select(d => d.Name)) + (chosen.Count > 20 ? $" und {chosen.Count - 20} weitere" : ""), ct);
        return new JsonResult(new { ok = true, message = chosen.Count == 1 ? $"{chosen[0].Name} lädt seine Gruppenrichtlinien neu. Das dauert bis zu zwei Minuten." : $"{chosen.Count} Geräte laden ihre Gruppenrichtlinien neu. Das dauert bis zu zwei Minuten." });
    }

    // ---- Gruppenrichtlinien am Gerät ----

    /// <summary>Welche Gruppenrichtlinien an diesem Gerät ankommen, mit Grund. Kennt Bastion die Domäne, geht „Warum?“ noch genauer.</summary>
    public async Task<IActionResult> OnGetGpoAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesViewPolicies, track: false, ct);
        if (agent is null) return denied!;
        var online = tracker.IsConnected(id);
        var row = await db.AgentSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == id && s.Kind == AdKinds.GpoResult, ct);
        if (AdDesk.Read<GpoResultDto>(row?.DataJson) is not { } r) return new JsonResult(new { ok = false, empty = true, online, message = Missing(agent, part: AdKinds.GpoResult, error: SnapshotStore.ParseErrors(agent.InventoryErrorsJson).GetValueOrDefault(AdKinds.GpoResult)) });
        var access = await userAccess.GetAsync(ct);
        var (domain, world) = access.Has(Permissions.AdViewPolicies, agent.Site?.CustomerId) ? await DomainOfAsync(agent, r.Domain, ct) : (null, null);
        var tree = world?.Tree;
        var me = tree?.FindComputer(agent.ComputerName) ?? -1;
        return new JsonResult(new
        {
            ok = true, online, at = row!.AtUtc,
            data = new
            {
                r.Domain, server = r.Server is null ? null : AdViews.HostName(r.Server), path = r.Place, run = r.At, r.Problem, directory = domain,
                rows = r.Items.Select(s =>
                {
                    var (text, tone) = AdPolicies.State(s.State);
                    var policy = world?.Policy(s.Id);
                    var i = s.User is null ? me : tree?.FindSam(s.User) ?? -1;
                    return new { s.Id, s.Name, user = s.User is { } u ? u[(u.IndexOf('\\') + 1)..] : null, state = s.State, text, tone, why = GpoLogic.Reason(s, policy), path = s.Link is { } l ? l[(l.LastIndexOf('/') + 1)..] : null, full = s.Link, s.Order, item = policy is not null && i >= 0 ? tree![i].Id : null };
                }),
            },
        });
    }

    /// <summary>Der Domänencontroller mit Bastion-Agent, der die Domäne dieses Geräts kennt.</summary>
    private async Task<(Guid? Id, AdWorld? World)> DomainOfAsync(AgentEntity agent, string? domain, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(domain) || agent.Site?.CustomerId is not { } customer) return (null, null);
        var rows = await db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == AdKinds.Base && db.Agents.Any(a => a.Id == s.AgentId && a.Site!.CustomerId == customer)).ToListAsync(ct);
        var hit = rows.Where(r => AdDesk.Read<AdBaseDto>(r.DataJson) is { } b && (domain.Equals(b.Domain, StringComparison.OrdinalIgnoreCase) || domain.Equals(b.Netbios, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => tracker.IsConnected(r.AgentId)).ThenByDescending(r => r.AtUtc).FirstOrDefault();
        return hit is null ? (null, null) : (hit.AgentId, await Desk.LoadAsync(hit.AgentId, ct, AdKinds.Objects, AdKinds.Policies));
    }

    public async Task<IActionResult> OnPostGpoRefreshAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AdManagePolicies, track: false, ct);
        if (agent is null) return denied!;
        var result = await deviceActions.RunAsync(agent, Permissions.AdManagePolicies, AgentActions.GpoRefresh, new Dictionary<string, string>(), "ad.gpo.refresh", "", ct);
        if (result.Ok) await AdRefresher.ReadAsync(HttpContext.RequestServices, id, CurrentUser, AdKinds.GpoResult, ct);
        return Json(result, null);
    }

    // ---- Entra Connect ----

    public async Task<IActionResult> OnGetEntraAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.EntraView, track: false, ct);
        if (agent is null) return denied!;
        var online = tracker.IsConnected(id);
        var row = await db.AgentSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == id && s.Kind == AdKinds.Entra, ct);
        var error = SnapshotStore.ParseErrors(agent.InventoryErrorsJson).GetValueOrDefault(AdKinds.Entra);
        if (AdDesk.Read<EntraSyncDto>(row?.DataJson) is not { } s) return new JsonResult(new { ok = false, empty = true, online, message = Missing(agent, error, AdKinds.Entra) });
        var now = DateTimeOffset.UtcNow;
        // Objekte öffnet Bastion im Verzeichnis, wenn der Benutzer es sehen darf und ein Domänencontroller mit Agent da ist.
        Guid? directory = null;
        if ((await userAccess.GetAsync(ct)).Has(Permissions.AdView, agent.Site?.CustomerId))
            foreach (var name in (s.Domains ?? []).Append(agent.Domain).OfType<string>()) if ((await DomainOfAsync(agent, name, ct)).Id is { } dc) { directory = dc; break; }
        // „Von Hand durch …“ steht nur im Activity Feed, nicht in Entra Connect.
        var since = now.AddDays(-40);
        var manual = await db.AuditLog.AsNoTracking().Where(a => a.AgentId == id && a.Action == "entra.sync" && a.Success != false && a.TimeUtc > since).OrderByDescending(a => a.TimeUtc).Take(200).Select(a => new { a.TimeUtc, a.UserName }).ToListAsync(ct);
        var runs = (s.Runs ?? []).Select(r => new { r.Id, r.Start, r.End, r.Full, r.Added, r.Changed, r.Removed, mark = EntraViews.Result(r), r.Errors, code = r.Text, by = manual.FirstOrDefault(m => (r.Start - m.TimeUtc).TotalSeconds is > -20 and < 90)?.UserName,
            steps = (r.Steps ?? []).Select(p => new { p.Name, title = EntraViews.Step(p.Name), host = p.Connector, p.Start, p.End, code = p.Result, p.Added, p.Changed, p.Removed, ok = p.Result.Equals("success", StringComparison.OrdinalIgnoreCase) || p.Result.Contains("no-objects", StringComparison.OrdinalIgnoreCase) }) });
        return new JsonResult(new
        {
            ok = true, online, at = row!.AtUtc, error,
            data = new
            {
                kind = s.Kind, s.Version, s.Service, s.Since, s.Enabled, s.Staging, running = s.Running == true, s.EveryMinutes, next = s.NextUtc, tenant = s.Tenant, domains = s.Domains ?? [], s.AppSignIn, s.PasswordSync, s.PasswordUtc, s.Database, s.DatabaseMb, s.Objects, s.Cloud,
                state = EntraViews.State(s, now), old = EntraViews.TooOld(s), last = EntraViews.Last(s) is { } l ? new { l.Start, mark = EntraViews.Result(l) } : null, issues = EntraViews.Issues(s, now), errors = (s.Errors ?? []).Select(EntraViews.Row), runs, directory,
                control = s.Kind == "connect" && s.Service == "running" && s.Staging != true && s.Stopped is null,
            },
        });
    }

    public async Task<IActionResult> OnPostEntraAsync(Guid id, string? op, CancellationToken ct)
    {
        if (op is null || !EntraOps.All.Contains(op)) return BadRequest();
        var right = op is EntraOps.Delta or EntraOps.Full ? Permissions.EntraControlSync : Permissions.EntraControlSwitch;
        var (agent, denied) = await AuthorizeAsync(id, right, track: false, ct);
        if (agent is null) return denied!;
        var (action, text) = op switch
        {
            EntraOps.Delta => ("entra.sync", "Nur Änderungen"), EntraOps.Full => ("entra.sync", "Vollständig"), EntraOps.Stop => ("entra.stop", "Laufenden Abgleich abgebrochen"), EntraOps.On => ("entra.on", "Zeitplan eingeschaltet"), _ => ("entra.off", "Zeitplan angehalten"),
        };
        var result = await deviceActions.RunAsync(agent, right, AgentActions.EntraAction, new Dictionary<string, string> { ["op"] = op }, action, text, ct);
        if (result.Ok) _ = Refresher.Ask(id, CurrentUser, AdKinds.Entra);
        return Json(result, null);
    }

    /// <summary>Der Server mit Entra Connect zu einer Domäne, für die Übersicht des Domänencontrollers.</summary>
    private async Task<object?> EntraOfAsync(AgentEntity agent, string domain, CancellationToken ct)
    {
        if (agent.Site?.CustomerId is not { } customer || !(await userAccess.GetAsync(ct)).Has(Permissions.EntraView, customer)) return null;
        var rows = await db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == AdKinds.Entra).Join(db.Agents.AsNoTracking().Where(a => a.Site!.CustomerId == customer), s => s.AgentId, a => a.Id, (s, a) => new { a.Id, a.Hostname, a.Domain, s.DataJson }).ToListAsync(ct);
        return rows.Select(r => (r.Id, r.Hostname, r.Domain, State: AdDesk.Read<EntraSyncDto>(r.DataJson))).Where(r => r.State is not null && (r.State.Domains?.Contains(domain, StringComparer.OrdinalIgnoreCase) == true || domain.Equals(r.Domain, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => r.State!.Staging == true ? 1 : 0).ThenBy(r => r.State!.Kind == "connect" ? 0 : 1).Select(r => new { r.Id, name = r.Hostname, last = EntraViews.Last(r.State!)?.Start, mark = EntraViews.State(r.State!, DateTimeOffset.UtcNow) }).FirstOrDefault();
    }
}
