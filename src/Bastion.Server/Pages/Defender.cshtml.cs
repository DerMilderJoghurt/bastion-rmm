using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Defender;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>
/// „Sicherheit“ → „Windows Defender“ (ab 0.100.0): Stand je Gerät, Vorgaben für alle, einen Kunden, einen Standort oder ein Gerät, Ausnahmen und Funde.
/// Der Reiter „Virenscanner“ am Gerät speichert ebenfalls hier, als eigener Wert des Geräts.
/// </summary>
public sealed class DefenderModel(BastionDbContext db, UserAccess userAccess, AgentConnectionTracker tracker, DefenderRules rules, DefenderEnforcer enforcer, AuditLog audit) : PageModel
{
    /// <summary>Wer Dienste sehen darf, sieht auch den Virenschutz, wie im Reiter „System“.</summary>
    private const string View = Permissions.ServicesViewDefender;
    public bool CanScan { get; private set; }
    public bool CanConfigure { get; private set; }
    public bool CanExclude { get; private set; }
    public bool CanVulnerabilities { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(View)) return Forbid();
        (CanScan, CanConfigure, CanExclude, CanVulnerabilities) = (access.HasAny(Permissions.Any.AntivirusScan), access.HasAny(Permissions.DefenderConfigure), access.HasAny(Permissions.DefenderManage), access.HasAny(Permissions.VulnerabilitiesView));
        return Page();
    }

    private IQueryable<AgentEntity> Devices(EffectiveAccess access, string permission = View) => UserAccess.FilterDevices(DefenderEnforcer.Devices(db).AsNoTracking(), access, permission);

    private sealed record Device(Guid Id, string Name, string Version, Guid? CustomerId, string? Customer, Guid? SiteId, string? Site, bool Online, DefenderPlan Plan, AntivirusStateDto? State, DateTimeOffset? At, DefenderStateEntity? Last)
    {
        public DefenderVerdict Verdict { get; } = DefenderCheck.Judge(Plan, State, Last, Version);
    }

    private async Task<List<Device>> LoadAsync(IQueryable<AgentEntity> query, CancellationToken ct)
    {
        var list = await query.Select(a => new { a.Id, a.Hostname, a.AgentVersion, a.SiteId, Site = a.Site!.Name, CustomerId = (Guid?)a.Site.CustomerId, Customer = a.Site.Customer!.Name }).ToListAsync(ct);
        var plans = await rules.ResolveAsync(db, query, ct);
        var saved = await db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == AvArea.Area && query.Any(a => a.Id == s.AgentId)).Select(s => new { s.AgentId, s.DataJson, s.AtUtc }).ToDictionaryAsync(s => s.AgentId, ct);
        var states = await db.DefenderStates.AsNoTracking().Where(s => query.Any(a => a.Id == s.AgentId)).ToDictionaryAsync(s => s.AgentId, ct);
        return [.. list.OrderBy(a => a.Hostname, StringComparer.OrdinalIgnoreCase).Select(a => new Device(a.Id, a.Hostname, a.AgentVersion, a.CustomerId, a.Customer, a.SiteId, a.Site, tracker.IsConnected(a.Id),
            plans.GetValueOrDefault(a.Id) ?? DefenderPlan.Nothing, DefenderCheck.Read(saved.GetValueOrDefault(a.Id)?.DataJson), saved.GetValueOrDefault(a.Id)?.AtUtc, states.GetValueOrDefault(a.Id)))];
    }

    // ---- Stand je Gerät ----

    /// <summary>Wie gut das Gerät geschützt ist, für Schild und Filter.</summary>
    internal static (string Key, string Text, string Tone) Protection(AntivirusStateDto? state, string version)
    {
        if (state is null) return AgentFeatures.Supports(version, AgentFeatures.AntivirusMinVersion) ? ("unknown", "Noch kein Stand", "outline") : ("old", "Agent zu alt", "outline");
        if (state.Threats?.Any(t => t.State == "open") == true) return ("threat", "Offener Fund", "bad");
        if (state.Defender is not { Enabled: true } d)
            return state.Products.FirstOrDefault(p => p.Id != AvArea.Defender && p.State is "active" or "running") is { } other ? ("other", $"{other.Name} schützt", "outline") : ("off", "Kein Schutz erkannt", "bad");
        if (d.PausedUntil is not null) return ("off", "Auf Zeit aus", "warn");
        if (d.Values.GetValueOrDefault(DefenderSettings.Realtime) == "0") return ("off", "Echtzeitschutz aus", "bad");
        return state.Products.FirstOrDefault(p => p.Id == AvArea.Defender)?.Outdated == true ? ("outdated", "Definitionen alt", "warn") : ("ok", "Geschützt", "ok");
    }

    private static string? Why(DefenderVerdict v, bool online) => v.State switch
    {
        DefenderVerdict.Skipped or DefenderVerdict.Old => v.Reason,
        DefenderVerdict.Wait when !online => "Gerät ist offline, wird beim nächsten Verbinden gesetzt",
        DefenderVerdict.None => null,
        _ => v.Gaps.Where(g => g.Why != DefenderGap.Wait).Select(g => g.Say()).ToList() is { Count: > 0 } said ? string.Join(" · ", said.Take(3)) + (said.Count > 3 ? $" · {said.Count - 3} weitere" : "") : null,
    };

    public async Task<IActionResult> OnGetDevicesAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(View)) return Forbid();
        var devices = await LoadAsync(Devices(access), ct);
        return new JsonResult(new
        {
            devices = devices.Select(d =>
            {
                var (defender, protection) = (d.State?.Products.FirstOrDefault(p => p.Id == AvArea.Defender), Protection(d.State, d.Version));
                return new
                {
                    d.Id, d.Name, d.Customer, d.CustomerId, d.Site, d.SiteId, d.Online, d.At, protection = new { protection.Key, protection.Text, protection.Tone }, definitions = defender?.DefinitionsUtc, quick = d.State?.Defender?.QuickUtc, full = d.State?.Defender?.FullUtc,
                    open = d.State?.Threats?.Count(t => t.State == "open") ?? 0, rule = new { d.Verdict.State, d.Verdict.Done, d.Verdict.Total, own = d.Plan.Values.Count(v => v.Value.From.Level == DefenderOrigin.Device), why = Why(d.Verdict, d.Online) }, running = d.State?.Scan is { EndedUtc: null },
                    active = d.State?.Defender is { Enabled: true }, scan = access.Has(Permissions.Any.AntivirusScan, d.CustomerId),
                };
            }),
        });
    }

    // ---- Ebenen ----

    private static bool Known(string? level) => level is DefenderOrigin.All or DefenderOrigin.Customer or DefenderOrigin.Site or DefenderOrigin.Device;

    /// <summary>Kunde und Name der Ebene, null = gibt es nicht oder darf der Benutzer nicht sehen.</summary>
    private async Task<(Guid? Customer, string Name)?> TargetAsync(EffectiveAccess access, string? level, Guid? target, CancellationToken ct)
    {
        if (!Known(level) || level != DefenderOrigin.All && target is null) return null;
        (Guid? Customer, string Name)? found = level switch
        {
            DefenderOrigin.All => (null, "Global"),
            DefenderOrigin.Customer => await db.Customers.Where(c => c.Id == target).Select(c => new { c.Id, c.Name }).FirstOrDefaultAsync(ct) is { } c ? (c.Id, c.Name) : null,
            DefenderOrigin.Site => await db.Sites.Where(s => s.Id == target).Select(s => new { s.CustomerId, s.Name }).FirstOrDefaultAsync(ct) is { } s ? (s.CustomerId, s.Name) : null,
            _ => await DefenderEnforcer.Devices(db).Where(a => a.Id == target).Select(a => new { CustomerId = (Guid?)a.Site!.CustomerId, a.Hostname }).FirstOrDefaultAsync(ct) is { } d ? (d.CustomerId, d.Hostname) : null,
        };
        return found is { } f && (level == DefenderOrigin.All ? access.HasAny(View) : access.Has(View, f.Customer)) ? found : null;
    }

    private static bool May(EffectiveAccess access, string permission, string? level, Guid? customer) => level == DefenderOrigin.All ? access.HasGlobal(permission) : access.Has(permission, customer);

    /// <summary>Alle Windows-Geräte unter einer Ebene. Wer dort speichern darf, dem gehören sie alle.</summary>
    private IQueryable<AgentEntity> Under(string level, Guid? target) => DefenderEnforcer.Devices(db).AsNoTracking().Where(a => level == DefenderOrigin.All || level == DefenderOrigin.Customer && a.Site!.CustomerId == target || level == DefenderOrigin.Site && a.SiteId == target || level == DefenderOrigin.Device && a.Id == target);

    private async Task<DefenderRule> OwnAsync(string level, Guid? target, CancellationToken ct) => level switch
    {
        DefenderOrigin.All => rules.Global,
        DefenderOrigin.Customer => DefenderRule.Parse(await db.Customers.Where(c => c.Id == target).Select(c => c.DefenderRuleJson).FirstOrDefaultAsync(ct)),
        DefenderOrigin.Site => DefenderRule.Parse(await db.Sites.Where(s => s.Id == target).Select(s => s.DefenderRuleJson).FirstOrDefaultAsync(ct)),
        _ => DefenderRule.Parse(await db.Agents.Where(a => a.Id == target).Select(a => a.DefenderRuleJson).FirstOrDefaultAsync(ct)),
    };

    private async Task StoreAsync(string level, Guid? target, DefenderRule rule, string details, CancellationToken ct)
    {
        if (level == DefenderOrigin.All)
        {
            var before = rules.Global.Describe();
            await rules.SaveGlobalAsync(db, rule, ct);
            await audit.Compare("Windows Defender", before, rule.Describe()).WriteAsync("defender.rule", null, $"Global: {details}", ct);
            return;
        }
        AuditTarget entity;
        switch (level)
        {
            case DefenderOrigin.Customer: var c = await db.Customers.FirstAsync(x => x.Id == target, ct); c.DefenderRuleJson = rule.ToJson(); entity = c!; break;
            case DefenderOrigin.Site: var s = await db.Sites.Include(x => x.Customer).FirstAsync(x => x.Id == target, ct); s.DefenderRuleJson = rule.ToJson(); entity = s!; break;
            default: var a = await db.Agents.FirstAsync(x => x.Id == target, ct); a.DefenderRuleJson = rule.ToJson(); entity = a!; break;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("defender.rule", entity, details, ct);
    }

    /// <summary>Kunden, Standorte und Geräte für die Auswahl der Ebene, mit der Zahl eigener Werte.</summary>
    public async Task<IActionResult> OnGetTargetsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(View)) return Forbid();
        static int Own(string? json) => DefenderRule.Parse(json).Values.Count;
        var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, View).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name, c.DefenderRuleJson }).ToListAsync(ct);
        var sites = await db.Sites.AsNoTracking().Where(s => UserAccess.FilterCustomers(db.Customers, access, View).Any(c => c.Id == s.CustomerId)).OrderBy(s => s.Name).Select(s => new { s.Id, s.Name, s.CustomerId, s.DefenderRuleJson }).ToListAsync(ct);
        var devices = await Devices(access).OrderBy(a => a.Hostname).Select(a => new { a.Id, Name = a.Hostname, a.SiteId, a.DefenderRuleJson, Customer = a.Site!.Customer!.Name }).ToListAsync(ct);
        return new JsonResult(new
        {
            own = rules.Global.Values.Count, customers = customers.Select(c => new { c.Id, c.Name, own = Own(c.DefenderRuleJson) }), sites = sites.Select(s => new { s.Id, s.Name, s.CustomerId, own = Own(s.DefenderRuleJson) }),
            devices = devices.Select(d => new { d.Id, d.Name, d.SiteId, d.Customer, own = Own(d.DefenderRuleJson) }),
        });
    }

    private static object? Shown(PlannedValue? v) => v is null ? null : new { v.Value, v.From.Level, v.From.Id, from = v.From.Text };

    /// <summary>Eigene Werte einer Ebene und was sie erbt.</summary>
    public async Task<IActionResult> OnGetRuleAsync(string? level, Guid? target, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await TargetAsync(access, level, target, ct) is not { } t) return NotFound();
        var (own, above) = (await OwnAsync(level!, target, ct), await rules.AboveAsync(db, level!, target, ct));
        var place = level switch
        {
            DefenderOrigin.Device => await db.Agents.Where(a => a.Id == target && a.Site != null).Select(a => new { Site = (Guid?)a.SiteId, SiteName = (string?)a.Site!.Name, Customer = (Guid?)a.Site.CustomerId, CustomerName = (string?)a.Site.Customer!.Name }).FirstOrDefaultAsync(ct),
            DefenderOrigin.Site => await db.Sites.Where(s => s.Id == target).Select(s => new { Site = (Guid?)null, SiteName = (string?)null, Customer = (Guid?)s.CustomerId, CustomerName = (string?)s.Customer!.Name }).FirstOrDefaultAsync(ct),
            _ => null,
        };
        return new JsonResult(new
        {
            level, target, t.Name, own = own.Values, above = above.Values.ToDictionary(v => v.Key, v => Shown(v.Value)), devices = await Under(level!, target).CountAsync(ct), place,
            change = May(access, Permissions.DefenderConfigure, level, t.Customer), weaken = May(access, Permissions.DefenderWeakenRules, level, t.Customer),
        });
    }

    /// <summary>Werte einer Ebene setzen oder zurücksetzen. Was den Schutz schwächt, braucht ein eigenes Recht und einen Grund.</summary>
    /// <param name="values">Schlüssel → Wert, null = zurücksetzen. Was fehlt, bleibt, wie es ist.</param>
    public async Task<IActionResult> OnPostRuleAsync(string? level, Guid? target, string? values, string? reason, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await TargetAsync(access, level, target, ct) is not { } t) return NotFound();
        if (!May(access, Permissions.DefenderConfigure, level, t.Customer)) return Forbid();
        Dictionary<string, string?>? wanted;
        try { wanted = values is { Length: <= 200_000 } ? JsonSerializer.Deserialize<Dictionary<string, string?>>(values, JsonSerializerOptions.Web) : null; } catch (JsonException) { wanted = null; }
        if (wanted is not { Count: > 0 }) return Problem_("Es gibt nichts zu speichern.");
        var old = await OwnAsync(level!, target, ct);
        var now = old.Values.ToDictionary();
        foreach (var (key, value) in wanted)
        {
            if (DefenderSettings.Find(key) is not { } s) return Problem_($"Die Einstellung „{key}“ gibt es nicht.");
            if (value is null) { now.Remove(s.Key); continue; }
            var clean = DefenderSettings.Clean(s, CleanText.Of(value));
            if (DefenderSettings.Error(s, clean) is { } error) return Problem_(error);
            now[s.Key] = clean;
        }
        var rule = (old with { Values = now }).Clean();
        if (rule.ToJson() == old.ToJson()) return new JsonResult(new { ok = true, message = "Es hat sich nichts geändert." });

        var above = await rules.AboveAsync(db, level!, target, ct);
        var origin = new DefenderOrigin(level!, target, t.Name);
        DefenderPlan With(DefenderRule r) => DefenderPlan.Merge([(r, origin), (new() { Values = above.Values.ToDictionary(v => v.Key, v => v.Value.Value) }, DefenderOrigin.Global)]);
        var devices = await LoadAsync(Under(level!, target), ct);
        var after = await rules.ResolveAsync(db, Under(level!, target), ct, new(level!, target, rule));
        var impact = DefenderImpact.Of(With(old), With(rule), devices.Select(d => (d.Id, d.Plan, after[d.Id], d.State)));
        reason = CleanText.Of(reason)?.Trim();
        if (impact.Any)
        {
            if (!May(access, Permissions.DefenderWeakenRules, level, t.Customer)) return Problem_($"Das schwächt den Schutz ({string.Join(", ", impact.Settings)}). Dafür fehlt dir das Recht „{Permissions.LabelOf(Permissions.DefenderWeakenRules)}“.");
            if (string.IsNullOrEmpty(reason))
            {
                var weaker = impact.Weaker.ToHashSet();
                var hit = devices.Where(d => weaker.Contains(d.Id)).ToList();
                return new JsonResult(new
                {
                    ok = false, message = $"Das schwächt den Schutz auf {hit.Count} {(hit.Count == 1 ? "Gerät" : "Geräten")}. Bitte einen Grund angeben.",
                    impact = new { impact.Settings, weaker = hit.Count, customers = hit.Select(d => d.CustomerId).Distinct().Count(), impact.Kept, impact.Skipped, impact.Unknown, devices = hit.Take(200).Select(d => new { d.Id, d.Name, d.Customer }) },
                });
            }
            if (reason.Length > 300) reason = reason[..300];
        }
        var changed = DefenderSettings.All.Where(s => old.Values.GetValueOrDefault(s.Key) != rule.Values.GetValueOrDefault(s.Key)).Select(s => rule.Values.TryGetValue(s.Key, out var v) ? $"{s.Title}: {s.Say(v)}" : $"{s.Title}: zurückgesetzt");
        await StoreAsync(level!, target, rule, string.Join(", ", changed) + (impact.Any ? $". Grund: {reason}" : ""), ct);
        // Zurückgesetzt und auch darüber nicht vorgegeben: Den früheren Wert kennt Bastion nicht, der am Gerät bleibt stehen.
        var known = above.Values.Keys.ToHashSet();
        var left = Left(old, rule, known);
        var more = DefenderSettings.All.Any(s => old.Values.GetValueOrDefault(s.Key) != rule.Values.GetValueOrDefault(s.Key) && (rule.Values.ContainsKey(s.Key) || known.Contains(s.Key)));
        if (level == DefenderOrigin.Device) return await AppliedAsync(target!.Value, [], ct, left, more);
        enforcer.Wake();
        if (!more) return new JsonResult(new { ok = true, message = $"Gespeichert. {left}" });
        // Wo ein anderer Virenscanner schützt, stellt Bastion nichts ein.
        devices = [.. devices.Where(d => d.State?.Defender is not { Enabled: false })];
        var (reached, away) = (devices.Count(d => d.Online), devices.Count(d => !d.Online));
        return new JsonResult(new { ok = true, message = devices.Count == 0 ? "Gespeichert. Dort gibt es gerade kein Gerät, auf dem Defender schützt." : $"Gespeichert. Bastion stellt {(reached == 1 ? "1 Gerät" : $"{reached} Geräte")} jetzt ein{(away == 0 ? "" : $", {away} beim nächsten Verbinden")}." + (left is null ? "" : $" {left}") });
    }

    /// <summary>Satz für Werte, die nach dem Speichern niemand mehr vorgibt, null = keine.</summary>
    internal static string? Left(DefenderRule old, DefenderRule now, IReadOnlySet<string> above)
    {
        var free = DefenderSettings.All.Where(s => old.Values.ContainsKey(s.Key) && !now.Values.ContainsKey(s.Key) && !above.Contains(s.Key)).Select(s => s.Title).ToList();
        return free.Count switch
        {
            0 => null,
            1 => $"„{free[0]}“ gibt Bastion nicht mehr vor. Am Gerät bleibt der letzte Wert stehen, bis ihn jemand ändert.",
            _ => $"{free.Count} Werte gibt Bastion nicht mehr vor. Am Gerät bleiben die letzten Werte stehen, bis sie jemand ändert.",
        };
    }

    private JsonResult Problem_(string message) => new(new { ok = false, message });

    /// <summary>Setzt ein Gerät sofort auf seine Vorgaben und sagt, was gegriffen hat.</summary>
    /// <param name="left">Satz zu Werten, die Bastion nicht mehr vorgibt, siehe <see cref="Left"/>.</param>
    /// <param name="more">Es gab auch etwas einzustellen, nicht nur solche Werte.</param>
    private async Task<IActionResult> AppliedAsync(Guid device, IReadOnlyList<DefenderOrder> drop, CancellationToken ct, string? left = null, bool more = true)
    {
        var plan = (await rules.ResolveAsync(db, db.Agents.Where(a => a.Id == device), ct)).GetValueOrDefault(device) ?? DefenderPlan.Nothing;
        var outcome = await enforcer.RunAsync(device, userAccess.UserName, drop, ct);
        return new JsonResult(new
        {
            ok = true, saved = true,
            message = (!more ? "Gespeichert." : outcome.Problem is not null ? $"Gespeichert. {outcome.Problem}" : outcome.Results.Any(r => !r.Ok) ? "Gespeichert, aber nicht alles hat gegriffen." : "Am Gerät eingestellt.") + (left is null ? "" : $" {left}"),
            results = outcome.Results.Select(r => (Result: r, Setting: DefenderSettings.Find(r.Key))).Select(r => new
            {
                r.Result.Key, title = r.Setting?.Title ?? r.Result.Key[(r.Result.Key.IndexOf('|') + 1)..], value = r.Setting?.Say(plan.Values.GetValueOrDefault(r.Result.Key)?.Value), r.Result.Ok, r.Result.Had, r.Result.Why,
            }),
        });
    }

    /// <summary>Ein Gerät noch einmal auf seine Vorgaben setzen, auch was beim letzten Mal scheiterte.</summary>
    public async Task<IActionResult> OnPostApplyAsync(Guid target, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await TargetAsync(access, DefenderOrigin.Device, target, ct) is not { } t) return NotFound();
        return May(access, Permissions.DefenderConfigure, DefenderOrigin.Device, t.Customer) ? await AppliedAsync(target, [], ct) : Forbid();
    }

    // ---- Ausnahmen ----

    public async Task<IActionResult> OnGetExclusionsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(View)) return Forbid();
        var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, View).Select(c => new { c.Id, c.Name, c.DefenderRuleJson }).ToListAsync(ct);
        var sites = await db.Sites.AsNoTracking().Where(s => s.DefenderRuleJson != null && UserAccess.FilterCustomers(db.Customers, access, View).Any(c => c.Id == s.CustomerId)).Select(s => new { s.Id, s.Name, s.CustomerId, s.DefenderRuleJson }).ToListAsync(ct);
        var devices = await Devices(access).Select(a => new { a.Id, a.Hostname, a.SiteId, CustomerId = (Guid?)a.Site!.CustomerId, a.DefenderRuleJson }).ToListAsync(ct);
        var names = customers.ToDictionary(c => c.Id, c => c.Name);
        var rows = new[] { (Level: DefenderOrigin.All, Id: (Guid?)null, Name: (string?)null, Place: (string?)null, Customer: (Guid?)null, Rule: rules.Global, Count: devices.Count) }
            .Concat(customers.Where(c => c.DefenderRuleJson != null).Select(c => (DefenderOrigin.Customer, (Guid?)c.Id, (string?)c.Name, (string?)null, (Guid?)c.Id, DefenderRule.Parse(c.DefenderRuleJson), devices.Count(d => d.CustomerId == c.Id))))
            .Concat(sites.Select(s => (DefenderOrigin.Site, (Guid?)s.Id, (string?)s.Name, names.GetValueOrDefault(s.CustomerId), (Guid?)s.CustomerId, DefenderRule.Parse(s.DefenderRuleJson), devices.Count(d => d.SiteId == s.Id))))
            .Concat(devices.Where(d => d.DefenderRuleJson != null).Select(d => (DefenderOrigin.Device, (Guid?)d.Id, (string?)d.Hostname, d.CustomerId is { } c ? names.GetValueOrDefault(c) : null, d.CustomerId, DefenderRule.Parse(d.DefenderRuleJson), 1)))
            .Select(r => (Level: r.Item1, Id: r.Item2, Name: r.Item3, Place: r.Item4, Customer: r.Item5, Rule: r.Item6, Count: r.Item7));
        return new JsonResult(new
        {
            rows = rows.SelectMany(r => r.Rule.Exclusions.Select(x => (Row: r, Entry: x, Rate: DefenderExclusions.Rate(x.Kind, x.Value)))).Select(x => new
            {
                x.Row.Level, target = x.Row.Id, name = x.Row.Name, x.Row.Place, devices = x.Row.Count, x.Entry.Kind, kindText = DefenderExclusions.Label(x.Entry.Kind), x.Entry.Value, x.Entry.Note, rate = x.Rate.Text, tone = x.Rate.Tone, change = May(access, Permissions.DefenderManage, x.Row.Level, x.Row.Customer),
            }),
            all = access.HasGlobal(Permissions.DefenderManage),
        });
    }

    /// <param name="oldKind">Mit <paramref name="oldValue"/>: der Eintrag, der dadurch ersetzt wird.</param>
    public async Task<IActionResult> OnPostExclusionAsync(string? level, Guid? target, string? kind, string? value, string? note, string? oldKind, string? oldValue, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await TargetAsync(access, level, target, ct) is not { } t) return NotFound();
        if (!May(access, Permissions.DefenderManage, level, t.Customer)) return Forbid();
        var clean = DefenderExclusions.Clean(kind, CleanText.Of(value));
        if (DefenderExclusions.Error(kind, clean) is { } error) return Problem_(error);
        var (entry, old) = (new RuleExclusion(kind!, clean, note), await OwnAsync(level!, target, ct));
        var replaced = string.IsNullOrEmpty(oldValue) ? null : $"{oldKind}|{oldValue}";
        bool Is(RuleExclusion x, string? key) => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase);
        if (!Is(entry, replaced) && old.Exclusions.Any(x => Is(x, entry.Key))) return Problem_("Diese Ausnahme gibt es hier schon.");
        if (replaced is null && old.Exclusions.Count >= DefenderRule.MaxExclusions) return Problem_($"Auf einer Ebene gehen höchstens {DefenderRule.MaxExclusions} Ausnahmen.");
        await StoreAsync(level!, target, old with { Exclusions = [.. old.Exclusions.Where(x => !Is(x, replaced)), entry] }, $"Ausnahme: {DefenderExclusions.Label(kind)} {clean}", ct);
        if (level == DefenderOrigin.Device) return await AppliedAsync(target!.Value, [], ct);
        enforcer.Wake();
        return new JsonResult(new { ok = true, message = "Ausnahme gespeichert." });
    }

    /// <summary>Entfernt eine Ausnahme. Am Gerät geht das auch mit solchen, die nicht von Bastion sind.</summary>
    public async Task<IActionResult> OnPostUnexcludeAsync(string? level, Guid? target, string? kind, string? value, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await TargetAsync(access, level, target, ct) is not { } t) return NotFound();
        if (!May(access, Permissions.DefenderManage, level, t.Customer)) return Forbid();
        if (DefenderExclusions.Label(kind) is null || string.IsNullOrWhiteSpace(value) || value.Length > DefenderExclusions.MaxLength) return BadRequest();
        var (key, old) = ($"{kind}|{value}", await OwnAsync(level!, target, ct));
        var kept = old.Exclusions.Where(x => !string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (kept.Count < old.Exclusions.Count) await StoreAsync(level!, target, old with { Exclusions = kept }, $"Ausnahme entfernt: {DefenderExclusions.Label(kind)} {value}", ct);
        else if (level != DefenderOrigin.Device) return Problem_("Diese Ausnahme gibt es hier nicht mehr.");
        if (level != DefenderOrigin.Device) { enforcer.Wake(); return new JsonResult(new { ok = true, message = "Ausnahme entfernt." }); }
        if ((await rules.AboveAsync(db, level, target, ct)).Exclusions.FirstOrDefault(x => string.Equals(x.Entry.Key, key, StringComparison.OrdinalIgnoreCase)) is { } above) return Problem_($"Diese Ausnahme gilt weiter, sie kommt von {above.From.Text}.");
        if (kept.Count == old.Exclusions.Count && !tracker.IsConnected(target!.Value)) return Problem_("Das Gerät ist offline. Diese Ausnahme ist nicht von Bastion, entfernen lässt sie sich nur, solange das Gerät online ist.");
        return await AppliedAsync(target!.Value, [new(kind!, value)], ct);
    }

    // ---- Funde ----

    public async Task<IActionResult> OnGetThreatsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(View)) return Forbid();
        return new JsonResult(new
        {
            rows = (await LoadAsync(Devices(access), ct)).SelectMany(d => (d.State?.Threats ?? []).Select(t => new { device = d.Id, deviceName = d.Name, d.Customer, d.CustomerId, d.Online, threat = t, scan = access.Has(Permissions.Any.AntivirusScan, d.CustomerId), weaken = access.Has(Permissions.DefenderWeakenAllow, d.CustomerId) }))
                .OrderByDescending(r => r.threat.State == "open").ThenByDescending(r => r.threat.FoundUtc),
        });
    }
}
