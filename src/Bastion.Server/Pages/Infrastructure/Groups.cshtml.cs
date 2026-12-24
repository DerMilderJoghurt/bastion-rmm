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

/// <summary>Lokale Gruppen (ab 0.70.1): Stand aller Windows-Geräte, Regeln je Ebene und die Vorschau, bevor Bastion etwas ändert.</summary>
public sealed class GroupsModel(BastionDbContext db, UserAccess userAccess, GroupRules rules, LocalGroupService service, AgentConnectionTracker tracker, AuditLog audit) : PageModel
{
    private const string Right = Permissions.LocalGroupsManage;
    private static readonly Dictionary<string, string> Scopes = new() { ["all"] = GroupRules.GlobalScope, ["customer"] = GroupRules.Customer, ["site"] = GroupRules.Site, ["device"] = GroupRules.Device, ["rule"] = GroupRules.Assignment };

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) => (await userAccess.GetAsync(ct)).HasAny(Right) ? Page() : Forbid();

    private IQueryable<AgentEntity> Devices(EffectiveAccess access) => UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Right).Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null);

    public async Task<IActionResult> OnGetDataAsync(Guid? device, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Right)) return Forbid();
        var query = Devices(access).Where(a => device == null || a.Id == device);
        var devices = await query.Select(a => new { a.Id, a.Hostname, a.AgentVersion, Site = a.Site!.Name, Customer = a.Site.Customer!.Name }).OrderBy(a => a.Hostname).ToListAsync(ct);
        if (device is not null && devices.Count == 0) return NotFound();
        var effective = await rules.ResolveAsync(db, query, ct);
        var ids = devices.Select(d => d.Id).ToList();
        var states = await db.LocalGroupStates.AsNoTracking().Where(s => ids.Contains(s.AgentId)).ToDictionaryAsync(s => s.AgentId, ct);
        return new JsonResult(new
        {
            global = access.HasGlobal(Right),
            devices = devices.Select(d =>
            {
                var state = states.GetValueOrDefault(d.Id);
                var rule = effective.GetValueOrDefault(d.Id) ?? new(rules.Global, "globaler Standard");
                var steps = rule.Rule.Enabled ? LocalGroupService.Steps(state) : [];
                var checks = rule.Rule.Wishes().Select(w => w.Group).ToHashSet();
                return new
                {
                    d.Id, name = d.Hostname, d.Site, d.Customer, online = tracker.IsConnected(d.Id), mode = rule.Rule.ModeText, on = rule.Rule.Enabled, aligns = rule.Rule.Aligns, from = rule.From,
                    old = AgentFeatures.Supports(d.AgentVersion, AgentFeatures.LocalGroupsMinVersion) ? null : $"Braucht Agent {AgentFeatures.LocalGroupsMinVersion} oder neuer",
                    state = state?.State ?? "", state?.Message, at = state?.CheckedUtc,
                    // Der Stand stammt noch aus der Zeit vor dieser Regel.
                    waits = rule.Rule.Enabled && state?.RuleKey != rule.Rule.Key,
                    drift = steps.Where(s => GroupVerdicts.IsDrift(s.Verdict)).Select(s => new { group = LocalGroupService.GroupName(s.Group), s.Name, text = LocalGroupService.VerdictText(s.Verdict), s.Verdict, s.Error }),
                    groups = LocalGroupService.Groups(state).Select(g => new
                    {
                        g.Sid, title = LocalGroupService.GroupName(g.Sid), check = rule.Rule.Enabled && checks.Contains(g.Sid),
                        members = g.Members.Select(m => (Member: m, Step: steps.FirstOrDefault(s => s.Group == g.Sid && s.Sid == m.Sid))).Select(x => new
                        {
                            name = x.Member.Name ?? x.Member.Sid, x.Member.Source, x.Member.Kind, x.Member.Enabled, verdict = x.Step?.Verdict, text = x.Step is null ? null : LocalGroupService.VerdictText(x.Step.Verdict), x.Step?.Why, x.Step?.Error,
                        }).Concat(steps.Where(s => s.Group == g.Sid && (s.Verdict is GroupVerdicts.Missing or GroupVerdicts.Absent))
                            .Select(s => new { name = s.Name, Source = "", Kind = "", Enabled = true, verdict = (string?)s.Verdict, text = (string?)LocalGroupService.VerdictText(s.Verdict), s.Why, s.Error })),
                    }),
                };
            }),
        });
    }

    /// <summary>Darf der Benutzer die Regel dieser Ebene sehen und ändern? null: Die Ebene gibt es nicht.</summary>
    private async Task<bool?> MayAsync(EffectiveAccess access, string? level, Guid? target, CancellationToken ct)
    {
        if (level is null || !Scopes.ContainsKey(level) || level != "all" && target is null) return null;
        if (level == "all") return access.HasGlobal(Right);
        if (level == "rule") return await db.AssignmentRules.AnyAsync(r => r.Id == target, ct) ? access.HasGlobal(Right) && access.HasGlobal(Permissions.AssignmentsView) : null;
        if (level == "device") return await Devices(access).AnyAsync(a => a.Id == target, ct) ? true : null;
        var customer = level == "customer" ? await db.Customers.Where(c => c.Id == target).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct) : await db.Sites.Where(s => s.Id == target).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct);
        return customer is null ? null : access.Has(Right, customer);
    }

    public async Task<IActionResult> OnGetTargetsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Right)) return Forbid();
        var customers = UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Right);
        var sites = await db.Sites.AsNoTracking().Where(s => customers.Any(c => c.Id == s.CustomerId)).OrderBy(s => s.Name).Select(s => new { s.Id, s.Name, s.CustomerId }).ToListAsync(ct);
        var global = access.HasGlobal(Right);
        var assignments = global && access.HasGlobal(Permissions.AssignmentsView) ? await db.AssignmentRules.AsNoTracking().OrderBy(r => r.Name).Select(r => new { r.Id, r.Name }).ToListAsync(ct) : [];
        var devices = await Devices(access).OrderBy(a => a.Hostname).Select(a => new { a.Id, Name = a.Hostname }).ToListAsync(ct);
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
        var devices = Devices(access);
        devices = level switch { "device" => devices.Where(a => a.Id == id), "site" => devices.Where(a => a.SiteId == id), "customer" => devices.Where(a => a.Site!.CustomerId == id), _ => devices };
        var states = await db.LocalGroupStates.AsNoTracking().Where(s => s.GroupsJson != null && devices.Any(a => a.Id == s.AgentId)).ToListAsync(ct);
        var found = states.SelectMany(s => LocalGroupService.Groups(s)).SelectMany(g => g.Members.Where(m => m.Name is not null && GroupPolicy.Reason(g.Sid, m, null, null) is null).Select(m => (g.Sid, Entry: Entry(m), m.Source)))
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
                "rule" when await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) is { } r => r, _ => null,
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

    public async Task<IActionResult> OnPostCheckAsync(Guid device, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!await Devices(access).AnyAsync(a => a.Id == device, ct)) return NotFound();
        var error = await service.RunAsync(device, ct);
        return new JsonResult(new { ok = error is null, message = error ?? "Geprüft." });
    }
}
