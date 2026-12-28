using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.LocalGroups;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Infrastructure;

/// <summary>Lokale Gruppen (ab 0.70.1): Stand aller Geräte, Regeln je Ebene und die Vorschau, bevor Bastion etwas ändert.</summary>
public sealed class GroupsModel(BastionDbContext db, UserAccess userAccess, GroupRules rules, LocalGroupService service, AgentConnectionTracker tracker, Queue.ActionQueue queue, AuditLog audit) : PageModel
{
    private const string Right = Permissions.LocalGroupsManageView, Members = Permissions.LocalGroupsManageMembers, RuleRight = Permissions.LocalGroupsManageRules;
    private static readonly Dictionary<string, string> Scopes = new() { ["all"] = GroupRules.GlobalScope, ["customer"] = GroupRules.Customer, ["site"] = GroupRules.Site, ["device"] = GroupRules.Device, ["rule"] = GroupRules.Assignment };

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) => (await userAccess.GetAsync(ct)).HasAny(Right) ? Page() : Forbid();

    private IQueryable<AgentEntity> Devices(EffectiveAccess access, string right) => Readable(access, right).Where(a => a.OsPlatform == "windows");
    /// <summary>Lesen lassen sich die Gruppen auch unter Linux und Mac (ab 0.70.2), Regeln gibt es nur für Windows.</summary>
    private IQueryable<AgentEntity> Readable(EffectiveAccess access, string right = Right) => UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, right).Where(a => (a.OsPlatform == "windows" || a.OsPlatform == "linux" || a.OsPlatform == "macos") && a.SmallJson == null && a.RemovalRequestedUtc == null);

    private sealed record DeviceState(Guid Id, string Name, string? Platform, string? Site, string? Customer, bool Online, ScopedRule<GroupRule> Rule, string? Old, LocalGroupStateEntity? State, IReadOnlyList<LocalGroupDto> Groups, IReadOnlyList<GroupStep> Steps)
    {
        // Der Stand stammt noch aus der Zeit vor dieser Regel.
        public bool Waits => Rule.Rule.Enabled && State?.RuleKey != Rule.Rule.Key;
        public IEnumerable<GroupStep> Drift => Steps.Where(s => GroupVerdicts.IsDrift(s.Verdict));
        public int DriftIn(string sid) => Drift.Count(s => s.Group == sid);
    }

    private async Task<List<DeviceState>> StatesAsync(IQueryable<AgentEntity> query, CancellationToken ct)
    {
        var devices = await query.Select(a => new { a.Id, a.Hostname, a.OsPlatform, a.AgentVersion, Site = a.Site!.Name, Customer = a.Site.Customer!.Name }).OrderBy(a => a.Hostname).ToListAsync(ct);
        var effective = await rules.ResolveAsync(db, query, ct);
        var states = await db.LocalGroupStates.AsNoTracking().Where(s => query.Any(a => a.Id == s.AgentId)).ToDictionaryAsync(s => s.AgentId, ct);
        return devices.Select(d =>
        {
            var state = states.GetValueOrDefault(d.Id);
            var (rule, from) = effective.GetValueOrDefault(d.Id) ?? new(rules.Global, "globaler Standard");
            rule = LocalGroupService.For(d.OsPlatform, rule);
            var old = LocalGroupService.CanRead(d.OsPlatform, d.AgentVersion) ? null : $"Braucht Agent {LocalGroupService.MinVersion(d.OsPlatform)} oder neuer";
            return new DeviceState(d.Id, d.Hostname, d.OsPlatform, d.Site, d.Customer, tracker.IsConnected(d.Id), new(rule, from), old, state, LocalGroupService.Groups(state), rule.Enabled ? LocalGroupService.Steps(state) : []);
        }).ToList();
    }

    private static object Group(DeviceState d, LocalGroupDto g) => new
    {
        g.Sid, title = LocalGroupService.Title(g), g.Name, g.Comment, own = GroupPolicy.BuiltIn(d.Platform ?? "", g.Sid, g.Name) is null, check = d.Rule.Rule.Wishes().Any(w => d.Rule.Rule.Enabled && w.Group == g.Sid), drift = d.DriftIn(g.Sid),
        members = g.Members.Select(m => (Member: m, Step: d.Steps.FirstOrDefault(s => s.Group == g.Sid && s.Sid == m.Sid))).Select(x => new
        {
            sid = (string?)x.Member.Sid, name = x.Member.Name ?? x.Member.Sid, x.Member.Source, x.Member.Kind, x.Member.Enabled, verdict = x.Step?.Verdict, text = x.Step is null ? null : LocalGroupService.VerdictText(x.Step.Verdict), x.Step?.Why, x.Step?.Error,
        }).Concat(d.Steps.Where(s => s.Group == g.Sid && (s.Verdict is GroupVerdicts.Missing or GroupVerdicts.Absent))
            .Select(s => new { sid = (string?)null, name = s.Name, Source = "", Kind = "", Enabled = true, verdict = (string?)s.Verdict, text = (string?)LocalGroupService.VerdictText(s.Verdict), s.Why, s.Error })),
    };

    /// <summary>Alle Gruppen eines Geräts, für seinen Reiter und das Fenster hinter „Anzeigen“.</summary>
    public async Task<IActionResult> OnGetDataAsync(Guid device, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Right)) return Forbid();
        if ((await StatesAsync(Readable(access).Where(a => a.Id == device), ct)).FirstOrDefault() is not { } d) return NotFound();
        var rule = d.Rule.Rule;
        return new JsonResult(new
        {
            d.Id, d.Name, d.Platform, d.Online, d.Old, d.Waits, mode = rule.ModeText, on = rule.Enabled, aligns = rule.Aligns, d.Rule.From, state = d.State?.State ?? "", d.State?.Message, at = d.State?.CheckedUtc,
            drift = d.Drift.Count(), groups = d.Groups.Select(g => Group(d, g)),
        });
    }

    /// <summary>Eine Zeile je Gruppe über alle Geräte (ab 0.70.2).</summary>
    public async Task<IActionResult> OnGetGroupsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Right)) return Forbid();
        var devices = await StatesAsync(Readable(access), ct);
        var groups = devices.SelectMany(d => d.Groups.Select(g => (Device: d, Group: g, Key: LocalGroupService.Key(d.Platform, g)))).GroupBy(x => x.Key).Select(x =>
        {
            // Auf Geräten in verschiedenen Sprachen heißt sie verschieden, dann gilt der häufigste Name.
            string? Most(Func<LocalGroupDto, string?> text) => x.Select(y => text(y.Group)).Where(t => t is not null).GroupBy(t => t).OrderByDescending(t => t.Count()).ThenBy(t => t.Key, StringComparer.Ordinal).FirstOrDefault()?.Key;
            return new { x.Key, title = Most(LocalGroupService.Title), comment = Most(g => g.Comment), x.First().Device.Platform, devices = x.Count(), members = x.SelectMany(y => y.Group.Members).Select(m => m.Source == GroupSources.Local ? m.Name![(m.Name!.IndexOf('\\') + 1)..].ToLowerInvariant() : m.Sid).Distinct().Count(), drift = x.Sum(y => y.Device.DriftIn(y.Group.Sid)) };
        }).OrderByDescending(g => g.Key is GroupPolicy.Admins).ThenByDescending(g => g.Key is GroupPolicy.Users).ThenBy(g => g.title, StringComparer.CurrentCultureIgnoreCase);
        // Geräte, von denen in der Liste nichts oder noch der alte Stand steht.
        string[] Names(Func<DeviceState, bool> which) => devices.Where(which).Select(d => d.Name).ToArray();
        return new JsonResult(new
        {
            groups, devices = devices.Count,
            old = Names(d => d.Old is not null), dc = Names(d => d.State?.State == GroupStates.DomainController), failed = Names(d => d.State?.State == GroupStates.Failed),
            waits = Names(d => d.Old is null && (d.State?.CheckedUtc is null || d.Waits)), soon = devices.Any(d => d.Online && d.Old is null && (d.State?.CheckedUtc is null || d.Waits)),
        });
    }

    /// <summary>Die Geräte mit dieser Gruppe und wer jeweils darin steht.</summary>
    public async Task<IActionResult> OnGetMembersAsync(string? key, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Right)) return Forbid();
        return new JsonResult((await StatesAsync(Readable(access), ct)).SelectMany(d => d.Groups.Where(g => LocalGroupService.Key(d.Platform, g) == key).Take(1).Select(g => new
        {
            d.Id, d.Name, d.Customer, d.Site, d.Online, at = d.State?.CheckedUtc, d.Waits, mode = d.Rule.Rule.ModeText, group = Group(d, g),
        })));
    }

    /// <summary>Darf der Benutzer die Regel dieser Ebene sehen und ändern? null: Die Ebene gibt es nicht.</summary>
    private async Task<bool?> MayAsync(EffectiveAccess access, string? level, Guid? target, CancellationToken ct)
    {
        if (level is null || !Scopes.ContainsKey(level) || level != "all" && target is null) return null;
        if (level == "all") return access.HasGlobal(RuleRight);
        if (level == "rule") return await Bastion.Server.Assignments.AssignmentTargets.FindAsync(db, target, ct) is not null ? access.HasGlobal(RuleRight) && access.HasGlobal(Permissions.AssignmentsView) : null;
        if (level == "device") return await Devices(access, RuleRight).AnyAsync(a => a.Id == target, ct) ? true : null;
        var customer = level == "customer" ? await db.Customers.Where(c => c.Id == target).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct) : await db.Sites.Where(s => s.Id == target).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct);
        return customer is null ? null : access.Has(RuleRight, customer);
    }

    public async Task<IActionResult> OnGetTargetsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(RuleRight)) return Forbid();
        var customers = UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, RuleRight);
        var sites = await db.Sites.AsNoTracking().Where(s => customers.Any(c => c.Id == s.CustomerId)).OrderBy(s => s.Name).Select(s => new { s.Id, s.Name, s.CustomerId }).ToListAsync(ct);
        var global = access.HasGlobal(RuleRight);
        var assignments = global && access.HasGlobal(Permissions.AssignmentsView) ? await Bastion.Server.Assignments.AssignmentTargets.LoadAsync(db, ct) : [];
        var devices = await Devices(access, RuleRight).OrderBy(a => a.Hostname).Select(a => new { a.Id, Name = a.Hostname }).ToListAsync(ct);
        // Gibt es auf der Ebene schon etwas Eigenes, steht das in der Auswahl dabei.
        string? Mode(string scope, Guid id) => rules.Own(scope, id)?.ModeText;
        return new JsonResult(new
        {
            all = global, allMode = rules.Global.ModeText,
            customers = (await customers.OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).Select(c => new { c.Id, c.Name, mode = Mode(GroupRules.Customer, c.Id), sites = sites.Where(s => s.CustomerId == c.Id).Select(s => new { s.Id, s.Name, mode = Mode(GroupRules.Site, s.Id) }) }),
            rules = assignments.Select(r => new { r.Id, r.Name, mode = Mode(GroupRules.Assignment, r.Id) }),
            devices = devices.Select(d => new { d.Id, d.Name, mode = Mode(GroupRules.Device, d.Id) }),
        });
    }

    public async Task<IActionResult> OnGetRuleAsync(string? level, Guid? target, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await MayAsync(access, level, target, ct) is not { } may) return NotFound();
        if (!may) return Forbid();
        var id = target ?? Guid.Empty;
        ScopedRule<GroupRule>? inherited = level switch
        {
            "device" => await rules.ForAsync(db, id, ct, inherited: true),
            "site" when await db.Sites.Where(s => s.Id == id).Select(s => new { s.Name, s.CustomerId, Customer = s.Customer!.Name }).FirstAsync(ct) is { } s => rules.ForSite(id, s.Name, s.CustomerId, s.Customer, inherited: true),
            "customer" => new(rules.Global, "globaler Standard"), _ => null,
        };
        // Was auf den Geräten dieser Ebene gefunden wurde, zum Auswählen.
        var own = rules.Own(Scopes[level!], id);
        var devices = Devices(access, RuleRight);
        devices = level switch { "device" => devices.Where(a => a.Id == id), "site" => devices.Where(a => a.SiteId == id), "customer" => devices.Where(a => a.Site!.CustomerId == id), _ => devices };
        var states = await db.LocalGroupStates.AsNoTracking().Where(s => s.GroupsJson != null && devices.Any(a => a.Id == s.AgentId)).ToListAsync(ct);
        var found = states.SelectMany(s => LocalGroupService.Groups(s)).Where(g => g.Sid is GroupPolicy.Admins or GroupPolicy.Users).SelectMany(g => g.Members.Where(m => m.Name is not null && GroupPolicy.Reason(g.Sid, m, null, null) is null).Select(m => (g.Sid, Entry: Entry(m), m.Source)))
            .GroupBy(x => (x.Sid, Key: x.Entry.Sid ?? x.Entry.Name.ToUpperInvariant())).OrderByDescending(g => g.Count()).ThenBy(g => g.First().Entry.Name, StringComparer.CurrentCultureIgnoreCase).Take(500)
            .Select(g => new { group = g.Key.Sid, name = g.First().Entry.Name, sid = g.First().Entry.Sid, source = g.First().Source, devices = g.Count() });
        return new JsonResult(new { rule = own ?? (level == "all" ? rules.Global : null), inherited = inherited is null ? null : new { text = inherited.Rule.ModeText, inherited.From, rule = inherited.Rule }, found, read = states.Count });
    }

    private static GroupEntry Entry(GroupMemberDto m) => m.Source == GroupSources.Local ? new($@".\{m.Name![(m.Name!.IndexOf('\\') + 1)..]}") : new(m.Name!, m.Sid);

    /// <param name="rule">Leer: wie die Ebene darüber.</param>
    /// <param name="seen">Kennung der Vorschau, die der Benutzer bestätigt hat.</param>
    public async Task<IActionResult> OnPostSaveAsync(string? level, Guid? target, string? rule, string? seen, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await MayAsync(access, level, target, ct) is not { } may) return NotFound();
        if (!may) return Forbid();
        GroupRule? next = null;
        if (!string.IsNullOrEmpty(rule))
        {
            try { next = JsonSerializer.Deserialize<GroupRule>(rule, JsonSerializerOptions.Web); }
            catch (JsonException) { }
            if (next?.AdminList is null || next.UserList is null || next.Mode is not (GroupRule.Off or GroupRule.Report or GroupRule.Align)) return BadRequest();
            if (next.AdminList.Concat(next.UserList).FirstOrDefault(e => GroupRule.Read(e) is null) is { } bad) return Answer($"„{bad?.Name}“ ist kein gültiger Kontoname.");
            if (next.AdminList.Count > GroupPolicy.MaxEntries || next.UserList.Count > GroupPolicy.MaxEntries) return Answer($"Mehr als {GroupPolicy.MaxEntries} Einträge gehen je Gruppe nicht.");
            next = next.Clean();
            if (next.Admins && next.AdminList.FirstOrDefault(e => e.Sid is { } sid && GroupPolicy.IsEveryone(sid)) is { } all) return Answer($"„{all.Name}“ enthält alle Benutzer. Damit wäre jeder Administrator.");
            if (next.Mode != GroupRule.Off && !next.Enabled) return Answer("Wähle mindestens eine Gruppe, die Bastion prüfen soll.");
        }
        else if (level is "all") return BadRequest();
        var (scope, id) = (Scopes[level!], target ?? Guid.Empty);
        var preview = await PreviewAsync(access, scope, id, next, ct);
        // Der Stand der Geräte gehört dazu: Hat sich seit der Vorschau etwas geändert, zeigt Bastion sie noch einmal.
        var token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope + id + next?.Key + JsonSerializer.Serialize(preview))))[..32];
        if ((preview.Count > 0 || next is { Aligns: true } && next != rules.Own(scope, id)) && seen != token) return new JsonResult(new { ok = false, seen = token, preview });
        if (await rules.SaveAsync(db, scope, id, next, ct))
        {
            AuditTarget? where = level switch
            {
                "device" when await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is { } a => a,
                "site" when await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is { } s => s,
                "customer" when await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } c => c,
                "rule" when await Bastion.Server.Assignments.AssignmentTargets.FindAsync(db, id, ct) is { } r => r.Entity, _ => null,
            };
            await audit.WriteAsync("localgroup.rule", where, (level == "all" ? "Alle Kunden: " : "") + (next?.Describe() ?? "wie die Ebene darüber"), ct);
            service.Wake();
        }
        return new JsonResult(new { ok = true, message = "Gespeichert." });

        JsonResult Answer(string message) => new(new { ok = false, message });
    }

    private sealed record PreviewRow(Guid Id, string Name, string? Customer, IReadOnlyList<string> Remove, IReadOnlyList<string> Add, IReadOnlyList<string> Stay, string? Note);

    /// <summary>Geräte, auf denen Bastion nach dem Speichern etwas ändern würde oder deren Stand noch fehlt.</summary>
    private async Task<IReadOnlyList<PreviewRow>> PreviewAsync(EffectiveAccess access, string scope, Guid id, GroupRule? next, CancellationToken ct)
    {
        var query = db.Agents.AsNoTracking().Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null);
        var before = await rules.ResolveAsync(db, query, ct);
        var after = await rules.With(scope, id, next).ResolveAsync(db, query, ct);
        var changed = after.Where(a => a.Value.Rule.Aligns && a.Value.Rule != before.GetValueOrDefault(a.Key)?.Rule).ToDictionary(a => a.Key, a => a.Value.Rule);
        if (changed.Count == 0) return [];
        var ids = changed.Keys.ToList();
        var devices = await query.Where(a => ids.Contains(a.Id)).OrderBy(a => a.Hostname).ThenBy(a => a.Id).Select(a => new { a.Id, a.Hostname, a.AgentVersion, Customer = a.Site!.Customer!.Name, CustomerId = (Guid?)a.Site.CustomerId }).ToListAsync(ct);
        var states = await db.LocalGroupStates.AsNoTracking().Where(s => ids.Contains(s.AgentId)).ToDictionaryAsync(s => s.AgentId, ct);
        var managed = await db.AdminAccounts.AsNoTracking().Where(a => ids.Contains(a.AgentId) && a.State != AdminPasswords.AccountStates.Off).ToDictionaryAsync(a => a.AgentId, a => (a.Account, a.Identity), ct);
        List<PreviewRow> rows = [];
        foreach (var d in devices)
        {
            var state = states.GetValueOrDefault(d.Id);
            if (state?.State is GroupStates.DomainController) continue;
            var account = managed.GetValueOrDefault(d.Id);
            var groups = LocalGroupService.Groups(state);
            var steps = changed[d.Id].Wishes().SelectMany(w => groups.FirstOrDefault(g => g.Sid == w.Group) is { } g ? GroupPolicy.Plan(g, w.Allowed, account.Account, account.Identity) : []).ToList();
            string[] Of(string verdict) => steps.Where(s => s.Verdict == verdict).Select(s => $"{LocalGroupService.GroupName(s.Group)}: {s.Name}").ToArray();
            var note = groups.Count > 0 ? null : AgentFeatures.Supports(d.AgentVersion, AgentFeatures.LocalGroupsMinVersion) ? "Stand noch nicht gelesen" : $"Erst ab Agent {AgentFeatures.LocalGroupsMinVersion}";
            var row = new PreviewRow(d.Id, d.Hostname, d.Customer, Of(GroupVerdicts.Extra), Of(GroupVerdicts.Missing), Of(GroupVerdicts.Last), note);
            if (note is not null || row.Remove.Count + row.Add.Count + row.Stay.Count > 0) rows.Add(row);
        }
        return rows;
    }

    /// <summary>Alle Konten, die es auf dem Gerät gibt, aus dem letzten Inventar.</summary>
    public async Task<IActionResult> OnGetAccountsAsync(Guid device, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await Readable(access, RuleRight).Where(a => a.Id == device).Select(a => new { a.UsersJson, a.UsersUtc }).FirstOrDefaultAsync(ct) is not { } d) return NotFound();
        LocalUsersDto? users = null;
        try { users = d.UsersJson is null ? null : JsonSerializer.Deserialize<LocalUsersDto>(d.UsersJson, JsonSerializerOptions.Web); } catch (JsonException) { }
        return new JsonResult(new { at = d.UsersUtc, users = (users?.Users ?? []).Where(u => u.Source is null).OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).Select(u => new { u.Name, u.FullName, u.Enabled, u.Description }) });
    }

    /// <summary>Konten in eine Gruppe aufnehmen oder eines daraus entfernen (ab 0.70.3).</summary>
    /// <param name="names">Neue Mitglieder. Ein Name ohne Domäne meint das lokale Konto.</param>
    /// <param name="sid">Mitglied, das gehen soll.</param>
    /// <param name="sure">Der Benutzer weiß, dass die Regel es wieder rückgängig macht.</param>
    public async Task<IActionResult> OnPostMemberAsync(Guid device, string? group, string[]? names, string? sid, bool sure, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await Readable(access, Members).FirstOrDefaultAsync(a => a.Id == device, ct) is not { } agent) return NotFound();
        var state = await db.LocalGroupStates.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == device, ct);
        if (LocalGroupService.Groups(state).FirstOrDefault(g => g.Sid == group) is not { } known) return NotFound();
        var list = (names ?? []).Select(n => n?.Trim() ?? "").Where(n => n.Length is > 0 and <= 256).Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();
        var leaves = known.Members.FirstOrDefault(m => m.Sid == sid);
        if (list.Count == 0 == leaves is null) return BadRequest();
        var windows = agent.OsPlatform == "windows";
        var entries = leaves is not null ? [new GroupEntry(leaves.Name ?? leaves.Sid, leaves.Sid)] : list.Select(n => new GroupEntry(windows && !n.Contains('\\') && !n.Contains('@') ? @".\" + n : n)).ToList();

        var (rule, from) = await rules.ForAsync(db, device, ct);
        rule = LocalGroupService.For(agent.OsPlatform, rule);
        if (!sure && rule.Aligns && rule.Wishes().FirstOrDefault(w => w.Group == group) is { } wish)
        {
            var against = entries.Where(e => wish.Allowed.Any(a => leaves is not null ? GroupPolicy.Matches(a, leaves) : a.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase) || a.IsLocal && e.IsLocal && a.Short.Equals(e.Short, StringComparison.OrdinalIgnoreCase)) == leaves is not null).ToList();
            if (against.Count > 0) return new JsonResult(new { ok = false, warning = $"Hier gilt die Regel „{rule.ModeText}“ ({from}). {(leaves is null ? "Sie erlaubt das Konto nicht und entfernt es" : "Sie sieht das Konto vor und nimmt es")} beim nächsten Abgleich wieder{(leaves is null ? "" : " auf")}. Dauerhaft geht es nur über „Regel …“." });
        }
        var (title, failed, done) = (LocalGroupService.Title(known), new List<string>(), 0);
        string? later = null;
        foreach (var entry in entries)
        {
            var name = entry.Name.StartsWith(@".\", StringComparison.Ordinal) ? entry.Short : entry.Name;
            if (!tracker.IsConnected(device))
            {
                var args = new Dictionary<string, string> { ["op"] = "member", ["group"] = known.Sid, ["sid"] = entry.Sid ?? "", ["name"] = entry.Name, ["add"] = leaves is null ? "1" : "0" };
                var answer = await queue.AddAsync(db, audit, agent, Members, AgentActions.LocalGroups, args, leaves is null ? "localgroup.add" : "localgroup.remove", $"{title}: {name}", userAccess, ct);
                if (answer.Ok) later = answer.Message; else failed.Add(answer.Message);
                continue;
            }
            var error = await service.ChangeAsync(db, agent, known.Sid, entry, leaves is null, User.Identity?.Name ?? "?", ct);
            await audit.WriteAsync(leaves is null ? "localgroup.add" : "localgroup.remove", agent, $"{title}: {name}", CancellationToken.None, error);
            if (error is null) done++; else failed.Add(entries.Count == 1 ? error : $"{name}: {error}");
        }
        if (later is not null && failed.Count == 0) return new JsonResult(new { ok = true, message = later });
        service.Wake();
        var what = leaves is null ? "aufgenommen" : "entfernt";
        return new JsonResult(new { ok = failed.Count == 0, message = failed.Count > 0 ? string.Join(" ", failed) : done == 1 ? $"„{(entries[0].Name.StartsWith(@".\", StringComparison.Ordinal) ? entries[0].Short : entries[0].Name)}“ {what}." : $"{done} Konten {what}." });
    }

    /// <summary>Eine Gruppe anlegen, umbenennen oder löschen (ab 0.71.0).</summary>
    /// <param name="members">Nur beim Anlegen: wer gleich hineinkommt.</param>
    public async Task<IActionResult> OnPostGroupAsync(Guid device, string? op, string? group, string? name, string? comment, string[]? members, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await Readable(access, Members).FirstOrDefaultAsync(a => a.Id == device, ct) is not { } agent) return NotFound();
        if (op is not ("create" or "edit" or "delete")) return BadRequest();
        (name, comment) = (name?.Trim() ?? "", comment?.Trim() ?? "");
        LocalGroupDto? known = null;
        if (op != "create")
        {
            known = LocalGroupService.Groups(await db.LocalGroupStates.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == device, ct)).FirstOrDefault(g => g.Sid == group);
            if (known is null) return NotFound();
            if (GroupPolicy.BuiltIn(agent.OsPlatform, known.Sid, known.Name) is { } fix) return No(fix);
        }
        if (op != "delete" && GroupPolicy.NameError(agent.OsPlatform, name) is { } bad) return No(bad);
        if (comment.Length > GroupPolicy.MaxComment) return No("Die Beschreibung ist zu lang.");
        var windows = agent.OsPlatform == "windows";
        var list = op != "create" ? [] : (members ?? []).Select(n => n?.Trim() ?? "").Where(n => n.Length is > 0 and <= 256 && !n.Any(char.IsControl)).Distinct(StringComparer.OrdinalIgnoreCase).Take(GroupPolicy.MaxEntries).ToList();
        var args = new Dictionary<string, string> { ["op"] = op, ["group"] = known?.Sid ?? "", ["name"] = name, ["comment"] = comment,
            ["members"] = string.Join('\n', list.Select(n => windows && !n.Contains('\\') && !n.Contains('@') ? @".\" + n : n)) };
        var detail = op switch { "create" => name + (list.Count > 0 ? $", Mitglieder: {string.Join(", ", list)}" : ""), "delete" => known!.Name, _ => known!.Name == name ? $"{name}: Beschreibung" : $"{known.Name} → {name}" };
        if (!tracker.IsConnected(device))
        {
            var answer = await queue.AddAsync(db, audit, agent, Members, AgentActions.LocalGroups, args, "localgroup." + op, detail, userAccess, ct);
            return new JsonResult(new { ok = answer.Ok, message = answer.Message });
        }
        var (ok, message) = await service.SendAsync(db, agent, args, User.Identity?.Name ?? "?", ct);
        await audit.WriteAsync("localgroup." + op, agent, detail, CancellationToken.None, message);
        return new JsonResult(new { ok, warn = ok && message is not null, message = message ?? op switch { "create" => $"Gruppe „{name}“ angelegt.", "edit" => $"Gruppe „{name}“ gespeichert.", _ => $"Gruppe „{known!.Name}“ gelöscht." } });

        JsonResult No(string text) => new(new { ok = false, message = text });
    }

    public async Task<IActionResult> OnPostCheckAsync(Guid device, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await Readable(access).FirstOrDefaultAsync(a => a.Id == device, ct) is not { } agent) return NotFound();
        var error = await service.RunAsync(device, ct);
        await audit.WriteAsync("localgroup.check", agent, "", CancellationToken.None, error);
        return new JsonResult(new { ok = error is null, message = error ?? "Geprüft." });
    }
}
