using System.Globalization;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Patching;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Patching;

/// <summary>Richtlinien und Sperr-Regeln.</summary>
public sealed partial class IndexModel
{
    private const string NoPolicy = "Diese Richtlinie gibt es nicht mehr.", NoBlock = "Diese Sperr-Regel gibt es nicht mehr.";

    /// <summary>Was sich als Patch-Zuweisung eignet. Andere Typen gehören zu anderen Bereichen.</summary>
    private static bool Fits(AssignmentTarget t) => t.Type is "patch" or "all";

    // ---------- Richtlinien ----------

    /// <summary>Alle Richtlinien mit ihren Zuweisungen.</summary>
    public async Task<IActionResult> OnGetPoliciesAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var names = access.HasAny(Permissions.AssignmentsView);
        var targets = await AssignmentTargets.LoadAsync(db, ct);
        var visible = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.UpdatesViewRules).Select(a => a.Id).ToListAsync(ct);
        var book = patching.Book;
        var policies = await db.PatchPolicies.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        return new JsonResult(new
        {
            ok = true, manage = access.HasGlobal(Permissions.PatchingManagePolicies),
            rows = policies.Select(p =>
            {
                var approvals = PatchRules.Approvals(p);
                return new
                {
                    p.Id, name = new Raw(p.Name), p.Enabled, p.Priority, p.Mode, pausedUntil = Ms(p.PausedUntilUtc), p.Office, p.Schedule, times = p.Times.Order().Select(MaintenanceWindows.TimeText), p.Missed, p.AtBoot, p.Every, p.FromBoot, p.Repeat, p.Days, day = p.MonthDay, week = p.MonthWeek, p.Restart, p.Postpone, p.Asks, p.AskEvery, warnings = p.Warnings.OrderDescending(),
                    approvals = PatchRules.Severities.Select(s => new { severity = s.Key, action = approvals[s.Key].Action, days = approvals[s.Key].Days }),
                    assignments = p.Rules.Select(r => targets.Find(t => t.Id == r)).Select((t, i) => new { id = p.Rules[i], name = new Raw(!names ? "" : t?.Name ?? Texts.Say("Gelöschte Zuweisung")), href = names ? t?.Href : null, active = t?.Active == true }),
                    devices = visible.Count(d => book.Winner(d)?.Policy.Id == p.Id), beaten = visible.Count(d => book.Hits.GetValueOrDefault(d)?.Any(h => h.Policy.Id == p.Id) == true && book.Winner(d)?.Policy.Id != p.Id),
                    text = PatchRules.Text(p), extras = Extras(p), updated = Ms(p.UpdatedUtc), updatedBy = new Raw(p.UpdatedBy),
                };
            }),
            targets = names ? targets.Where(Fits).Select(t => new { t.Id, name = new Raw(t.Name), t.Href, t.Active, used = policies.Find(p => p.Rules.Contains(t.Id))?.Id }) : [],
        });
    }

    /// <summary>Uhrzeiten wie „02:00, 14:30“ als Minuten. null = eine davon ist keine Uhrzeit.</summary>
    private static List<int>? Clock(string times)
    {
        var list = Split(times).Select(t => FixedTime.Parse(t)).ToList();
        return list.Contains(null) ? null : [.. list.OfType<int>().Distinct().Order()];
    }

    /// <summary>Leere Angaben lassen beim Ändern alles, wie es ist, und nehmen beim Anlegen die Vorgabe.</summary>
    /// <param name="policy">Leer = neu anlegen.</param>
    /// <param name="assignments">Kennungen der Zuweisungen, mit Komma getrennt. „none“ = keine.</param>
    /// <param name="mode">patch, pause oder windows.</param>
    /// <param name="pausedUntil">Nur mit pause: Zeitpunkt mit Zeitzone, ab dem die Richtlinie von selbst wieder installiert. „none“ = ohne Ende.</param>
    /// <param name="critical">Was mit Updates dieses Schweregrads passiert: allow, manual oder ignore.</param>
    /// <param name="criticalDays">Verzögerung in Tagen. -1 = so wie in der Kategorie.</param>
    /// <param name="schedule">now, timed oder every.</param>
    /// <param name="every">Nur mit every: Abstand in Minuten, ab 15.</param>
    /// <param name="fromBoot">Nur mit every: Der Abstand zählt ab dem Start des Geräts.</param>
    /// <param name="times">Bis zu vier Uhrzeiten in Ortszeit des Geräts, mit Komma getrennt.</param>
    /// <param name="missed">War das Gerät zur Uhrzeit aus: skip = nicht nachholen, day = am selben Tag, next = bis zum nächsten Termin.</param>
    /// <param name="atBoot">Installiert zusätzlich nach jedem Neustart des Geräts.</param>
    /// <param name="days">Wochentage als Summe, Montag = 1.</param>
    /// <param name="day">Monatlich: Tag im Monat.</param>
    /// <param name="warnings">Nur mit ask: Minuten vor dem erzwungenen Neustart, zu denen der Benutzer gewarnt wird, mit Komma getrennt.</param>
    /// <param name="week">Monatlich an einem Wochentag: 1 bis 4 = der wievielte, 5 = der letzte, 0 = am <paramref name="day"/>.</param>
    public async Task<IActionResult> OnPostSavePolicyAsync(Guid? policy, string? name, bool? enabled, string? assignments, int? priority, string? mode, string? pausedUntil, string? critical, int? criticalDays, string? important, int? importantDays, string? moderate, int? moderateDays,
        string? low, int? lowDays, string? other, int? otherDays, bool? office, string? schedule, string? times, int? every, bool? fromBoot, string? missed, bool? atBoot, string? repeat, int? days, int? day, int? week, string? restart, bool? postpone, int? asks, int? askEvery, string? warnings, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManagePolicies, ct)) return Denied(Permissions.PatchingManagePolicies);
        PatchPolicyEntity? p;
        if (policy is null) p = PatchRules.Fresh();
        else if ((p = await db.PatchPolicies.FirstOrDefaultAsync(x => x.Id == policy, ct)) is null) return Answer(false, NoPolicy);
        if (times is not null && Clock(times) is null) return Answer(false, "Bitte Uhrzeiten wie 18:00 angeben.");
        if (warnings is not null)
        {
            if (Split(warnings).Any(w => !int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out _))) return Answer(false, "Bitte die Vorwarnungen als Minuten angeben, zum Beispiel 30,15,5,1.");
            p.Warnings = [.. Split(warnings).Select(w => int.Parse(w, CultureInfo.InvariantCulture)).Distinct().OrderDescending()];
        }
        p.Name = name?.Trim() ?? p.Name;
        (p.Enabled, p.Priority, p.Mode, p.Office) = (enabled ?? p.Enabled, priority ?? p.Priority, mode ?? p.Mode, office ?? p.Office);
        if (p.Mode != PatchRules.Pause || pausedUntil == "none") p.PausedUntilUtc = null;
        else if (pausedUntil is not null)
        {
            if (!DateTimeOffset.TryParse(pausedUntil, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var until)) return Answer(false, "Diesen Zeitpunkt gibt es nicht.");
            p.PausedUntilUtc = until.ToUniversalTime();
        }
        if (p.PausedUntilUtc <= time.GetUtcNow()) return Answer(false, "Das Ende der Pause muss in der Zukunft liegen.");
        (p.Schedule, p.Times, p.Missed, p.AtBoot, p.Repeat, p.Days, p.MonthDay, p.MonthWeek) = (schedule ?? p.Schedule, times is null ? p.Times : Clock(times)!, missed ?? p.Missed, atBoot ?? p.AtBoot, repeat ?? p.Repeat, days ?? p.Days, day ?? p.MonthDay, week ?? p.MonthWeek);
        (p.Every, p.FromBoot) = (every ?? p.Every, fromBoot ?? p.FromBoot);
        (p.Restart, p.Postpone, p.Asks, p.AskEvery) = (restart ?? p.Restart, postpone ?? p.Postpone, asks ?? p.Asks, askEvery ?? p.AskEvery);
        var approvals = PatchRules.Approvals(p);
        foreach (var (key, action, delay) in new[] { (PatchRules.Critical, critical, criticalDays), ("important", important, importantDays), ("moderate", moderate, moderateDays), ("low", low, lowDays), (PatchRules.Other, other, otherDays) })
            approvals[key] = new(action ?? approvals[key].Action, delay switch { null => approvals[key].Days, -1 => null, _ => delay });
        p.ApprovalsJson = PatchRules.ToJson(approvals);
        if (PatchRules.Problem(p) is { } why) return Answer(false, why);
        if (await db.PatchPolicies.AnyAsync(x => x.Id != p.Id && x.Name.ToLower() == p.Name.ToLower(), ct)) return Answer(false, "Eine Richtlinie mit diesem Namen gibt es schon.");
        if (assignments is not null)
        {
            var targets = (await AssignmentTargets.LoadAsync(db, ct)).ToDictionary(t => t.Id);
            var ids = assignments == "none" ? [] : Split(assignments).Select(x => Guid.TryParse(x, out var g) ? g : default).Distinct().ToList();
            // Eine Zuweisung, die es nicht mehr gibt, fällt beim nächsten Speichern heraus.
            ids.RemoveAll(id => !targets.ContainsKey(id) && p.Rules.Contains(id));
            if (ids.Exists(id => !targets.TryGetValue(id, out var t) || !Fits(t))) return Answer(false, "Diese Zuweisung gibt es nicht, oder sie gehört nicht zum Patchmanagement.");
            foreach (var taken in await db.PatchPolicies.AsNoTracking().Where(x => x.Id != p.Id).ToListAsync(ct))
                if (ids.Find(taken.Rules.Contains) is var clash && clash != default) return Answer(false, $"Die Zuweisung „{targets[clash].Name}“ gehört schon zur Richtlinie „{taken.Name}“.");
            p.Rules = ids;
        }
        var now = time.GetUtcNow();
        if (policy is null)
        {
            (p.Id, p.CreatedUtc, p.CreatedBy) = (Guid.CreateVersion7(), now, By);
            db.PatchPolicies.Add(p);
        }
        (p.UpdatedUtc, p.UpdatedBy) = (now, By);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("patch.policy.save", p.Name, $"{(p.Enabled ? "aktiv" : "ausgeschaltet")}, {string.Join(", ", [p.PausedUntilUtc is { } end ? $"Pausiert bis {TimeZoneInfo.ConvertTime(end, TimeZoneInfo.Local):dd.MM.yyyy HH:mm}" : PatchRules.Text(p), .. PatchRules.Extras(p)])}, {PatchRules.ApprovalText(p)}, {PatchRules.RestartText(p)}, Priorität {p.Priority}, {(p.Rules.Count == 1 ? "1 Zuweisung" : $"{p.Rules.Count} Zuweisungen")}", ct);
        await patching.ChangedAsync(db);
        return Answer(true, "Richtlinie gespeichert.", p.Id);
    }

    public async Task<IActionResult> OnPostTogglePolicyAsync(Guid policy, bool? on, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManagePolicies, ct)) return Denied(Permissions.PatchingManagePolicies);
        if (await db.PatchPolicies.FirstOrDefaultAsync(x => x.Id == policy, ct) is not { } p) return Answer(false, NoPolicy);
        (p.Enabled, p.UpdatedUtc, p.UpdatedBy) = (on ?? !p.Enabled, time.GetUtcNow(), By);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("patch.policy.toggle", p.Name, p.Enabled ? "eingeschaltet" : "ausgeschaltet", ct);
        await patching.ChangedAsync(db);
        return Answer(true, p.Enabled ? "Richtlinie eingeschaltet." : "Richtlinie ausgeschaltet.", p.Id);
    }

    public async Task<IActionResult> OnPostDeletePolicyAsync(Guid policy, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManagePolicies, ct)) return Denied(Permissions.PatchingManagePolicies);
        if (await db.PatchPolicies.FirstOrDefaultAsync(x => x.Id == policy, ct) is not { } p) return Answer(false, NoPolicy);
        db.PatchPolicies.Remove(p);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("patch.policy.delete", p.Name, "", ct);
        await patching.ChangedAsync(db);
        return Answer(true, "Richtlinie gelöscht.");
    }

    // ---------- Sperr-Regeln ----------

    private static string CriterionText(PatchBlockEntity b) => b.Criterion switch { "kb" => $"KB-Nummer: {b.Value}", "id" => $"Update-ID: {b.Value}", "title" => $"Titel enthält: {b.Value}", _ => $"Kategorie: {b.Value}" };

    /// <summary>In der Sprache der Oberfläche, für die Kategorien, die Bastion selbst anlegt.</summary>
    private static string SaidCategory(string name) => PatchRules.Standing.Any(s => s.Name == name) ? Texts.Say(name) : name;

    /// <summary>Alle Sperr-Regeln, die der Benutzer sehen darf, dazu was in einer neuen zur Auswahl steht.</summary>
    public async Task<IActionResult> OnGetBlocksAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var (names, manage) = (access.HasAny(Permissions.AssignmentsView), access.HasGlobal(Permissions.PatchingManageBlocks));
        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var targets = await AssignmentTargets.LoadAsync(db, ct);
        var devices = await VisibleAsync(access, null, ct);
        var book = patching.Book;
        var hits = devices.SelectMany(d => d.Updates.Select(u => book.Decide(d, u).Block?.Id)).OfType<Guid>().CountBy(b => b).ToDictionary();
        return new JsonResult(new
        {
            ok = true, manage,
            rows = (await db.PatchBlocks.AsNoTracking().OrderBy(b => b.Name).ToListAsync(ct)).Where(b => b.CustomerId is null || access.Has(Permissions.UpdatesViewRules, b.CustomerId)).Select(b => new
            {
                b.Id, name = new Raw(b.Name), b.Criterion, value = new Raw(b.Value), text = b.Criterion == "category" ? $"Kategorie: {SaidCategory(b.Value)}" : CriterionText(b), b.Effect, effectText = PatchRules.Label(PatchRules.Effects, b.Effect), customerId = b.CustomerId, assignmentId = b.RuleId,
                scope = b.CustomerId is not null ? "customer" : b.RuleId is not null ? "assignment" : "global", scopeText = b.CustomerId is not null ? "Kunde" : b.RuleId is not null ? "Zuweisung" : "Global",
                @for = new Raw(b.CustomerId is { } c ? customers.Find(x => x.Id == c)?.Name ?? "" : b.RuleId is { } r && names ? targets.Find(t => t.Id == r)?.Name ?? Texts.Say("Gelöschte Zuweisung") : ""),
                b.Active, comment = new Raw(b.Comment), updates = hits.GetValueOrDefault(b.Id), created = Ms(b.CreatedUtc), createdBy = new Raw(b.CreatedBy),
            }),
            customers = manage ? customers.Select(c => new { c.Id, name = new Raw(c.Name) }) : [],
            targets = manage ? targets.Where(Fits).Select(t => new { t.Id, name = new Raw(t.Name), t.Active }) : [],
            categories = book.Categories.Select(c => c.Name).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).Select(n => new { name = new Raw(n), text = new Raw(SaidCategory(n)) }),
        });
    }

    /// <param name="block">Leer = neu anlegen. Beim Ändern bleibt, was leer ist.</param>
    /// <param name="criterion">kb, id, title oder category.</param>
    /// <param name="scope">global, customer oder assignment.</param>
    /// <param name="target">Kennung des Kunden oder der Zuweisung.</param>
    /// <param name="effect">block = sperren, manual = nur von Hand, allow = sofort erlauben.</param>
    public async Task<IActionResult> OnPostSaveBlockAsync(Guid? block, string? name, string? criterion, string? value, string? scope, Guid? target, string? effect, string? comment, bool? active, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageBlocks, ct)) return Denied(Permissions.PatchingManageBlocks);
        PatchBlockEntity? b;
        if (block is null) b = new() { Id = Guid.CreateVersion7(), CreatedUtc = time.GetUtcNow(), CreatedBy = By };
        else if ((b = await db.PatchBlocks.FirstOrDefaultAsync(x => x.Id == block, ct)) is null) return Answer(false, NoBlock);
        (b.Name, b.Criterion, b.Value, b.Effect, b.Comment, b.Active) = (name?.Trim() ?? b.Name, criterion ?? b.Criterion, value?.Trim() ?? b.Value, effect ?? b.Effect, comment?.Trim() ?? b.Comment, active ?? b.Active);
        if (PatchRules.Problem(b) is { } why) return Answer(false, why);
        if (b.Value.Length > 300) return Answer(false, "Der Wert darf höchstens 300 Zeichen haben.");
        if (b.Comment.Length > PatchRules.MaxComment) return Answer(false, $"Der Kommentar darf höchstens {PatchRules.MaxComment} Zeichen haben.");
        if (b.Criterion == "kb") b.Value = PatchRules.Kb(b.Value)!;
        // Gespeichert wird der deutsche Name, auch wenn die Regel auf Englisch angelegt wird.
        if (b.Criterion == "category" && PatchRules.Standing.FirstOrDefault(s => Texts.Say(s.Name).Equals(b.Value, StringComparison.OrdinalIgnoreCase)) is { } own) b.Value = own.Name;
        switch (scope)
        {
            case null: break;
            case "global": (b.CustomerId, b.RuleId) = (null, null); break;
            case "customer":
                if (target is null || !await db.Customers.AnyAsync(c => c.Id == target, ct)) return Answer(false, "Bitte einen Kunden wählen.");
                (b.CustomerId, b.RuleId) = (target, null);
                break;
            case "assignment":
                if (await AssignmentTargets.FindAsync(db, target, ct) is not { } t || !Fits(t)) return Answer(false, "Bitte eine Zuweisung wählen.");
                (b.CustomerId, b.RuleId) = (null, target);
                break;
            default: return Answer(false, "Diesen Geltungsbereich gibt es nicht.");
        }
        if (block is null) db.PatchBlocks.Add(b);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("patch.block.save", b.Name, $"{CriterionText(b)}, {PatchRules.Label(PatchRules.Effects, b.Effect)}{(b.Active ? "" : ", ausgeschaltet")}", ct);
        await patching.ChangedAsync(db);
        return Answer(true, "Sperr-Regel gespeichert.", b.Id);
    }

    public async Task<IActionResult> OnPostToggleBlockAsync(Guid block, bool? on, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageBlocks, ct)) return Denied(Permissions.PatchingManageBlocks);
        if (await db.PatchBlocks.FirstOrDefaultAsync(x => x.Id == block, ct) is not { } b) return Answer(false, NoBlock);
        b.Active = on ?? !b.Active;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("patch.block.toggle", b.Name, b.Active ? "eingeschaltet" : "ausgeschaltet", ct);
        await patching.ChangedAsync(db);
        return Answer(true, b.Active ? "Sperr-Regel eingeschaltet." : "Sperr-Regel ausgeschaltet.", b.Id);
    }

    public async Task<IActionResult> OnPostDeleteBlockAsync(Guid block, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageBlocks, ct)) return Denied(Permissions.PatchingManageBlocks);
        if (await db.PatchBlocks.FirstOrDefaultAsync(x => x.Id == block, ct) is not { } b) return Answer(false, NoBlock);
        db.PatchBlocks.Remove(b);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("patch.block.delete", b.Name, CriterionText(b), ct);
        await patching.ChangedAsync(db);
        return Answer(true, "Sperr-Regel gelöscht.");
    }
}
