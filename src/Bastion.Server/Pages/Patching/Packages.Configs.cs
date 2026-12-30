using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Packages;
using Bastion.Server.Patching;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages.Patching;

/// <summary>Konfigurationen und Ausnahmen.</summary>
public sealed partial class PackagesModel
{
    private const string NoConfig = "Diese Konfiguration gibt es nicht mehr.", NoException = "Diese Ausnahme gibt es nicht mehr.";
    /// <summary>Steht statt der Parameter, wenn sie der Benutzer nicht sehen darf. Kommt es zurück, bleibt der gespeicherte Wert.</summary>
    private const string Kept = "•••";

    // ---------- Konfigurationen ----------

    /// <summary>Alle Konfigurationen einer Quelle mit Zuweisungen, Zeitplan und Paketen.</summary>
    public async Task<IActionResult> OnGetConfigsAsync(string? source, CancellationToken ct)
    {
        if (Of(source) is not { } from) return Answer(false, NoSource);
        var access = await userAccess.GetAsync(ct);
        var (names, manage) = (access.HasAny(Permissions.AssignmentsView), access.HasGlobal(Permissions.PatchingManageConfigs));
        // In Parametern steckt manchmal ein Lizenzschlüssel. Zu sehen bekommt sie nur, wer sie auch setzen darf.
        var open = manage && access.HasGlobal(Permissions.RemoteShell);
        var targets = await AssignmentTargets.LoadAsync(db, ct);
        var visible = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.UpdatesViewCatalog).Select(a => a.Id).ToListAsync(ct);
        var configs = await db.PackageConfigs.AsNoTracking().Where(c => c.Source == from.Key).OrderBy(c => c.Name).ToListAsync(ct);
        var counts = visible.SelectMany(d => packages.Book.Hits.GetValueOrDefault(d)?.Select(h => h.Config.Id) ?? []).CountBy(id => id).ToDictionary();
        return new JsonResult(new
        {
            ok = true, manage, parameters = open,
            rows = configs.Select(c => new
            {
                c.Id, name = new Raw(c.Name), c.Enabled, c.Auto, c.Kiosk, c.KioskRemove, c.RunAs, c.What, tags = c.Tags.Select(t => new Raw(t)), c.Schedule, times = c.Times.Order().Select(MaintenanceWindows.TimeText), c.Missed, c.AtBoot, c.Every, c.FromBoot, once = c.OnceAt?.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
                c.Repeat, c.Days, day = c.MonthDay, week = c.MonthWeek,
                packages = PackageRules.Lines(c).Select(p => (p, Set: SoftwareSets.Of(p.Id) is { } id ? packages.Book.Sets.FirstOrDefault(s => s.Id == id) : null)).Select(x => new { id = new Raw(x.p.Id), package = new Raw(x.Set is { } set ? SetText(set, from) : from.Own ? KindOf(x.p) : PackageRules.Bare(x.p.Id)), name = new Raw(x.Set?.Name ?? x.p.Name), version = new Raw(x.p.Version ?? ""), parameters = new Raw(x.p.Parameters is null ? "" : open ? x.p.Parameters : Kept), installedAs = new Raw(x.p.InstalledAs ?? "") }),
                assignments = c.Rules.Select(r => (Id: r, Target: targets.Find(t => t.Id == r))).Select(t => new { id = t.Id, name = new Raw(!names ? "" : t.Target?.Name ?? Texts.Say("Gelöschte Zuweisung")), href = names ? t.Target?.Href : null, active = t.Target?.Active == true }),
                devices = counts.GetValueOrDefault(c.Id), text = PackageRules.Text(c), extras = PackageRules.Extras(c).Select(x => new Extra(x)), updated = Ms(c.UpdatedUtc), updatedBy = new Raw(c.UpdatedBy),
            }),
            sets = packages.Book.Sets.Select(s => new { id = SoftwareSets.IdOf(s.Id), name = new Raw(s.Name), package = new Raw(SetText(s, from)) }),
            targets = names ? targets.Where(Fits).Select(t => new { t.Id, name = new Raw(t.Name), t.Href, t.Active }) : [],
        });
    }

    /// <summary>„3 von 4 Programmen aus dieser Quelle“.</summary>
    private static string SetText(SoftwareSetEntity set, PackageSource from)
    {
        var items = SoftwareSets.Items(set);
        return Texts.Say($"Softwarepaket, {items.Count(i => from.Has(i.Id))} von {items.Count} Programmen aus dieser Quelle");
    }

    /// <summary>Bei eigenen Paketen steht statt der Kennung der Installer-Typ.</summary>
    private string KindOf(ConfigPackage p) => ownOrders.Book.Find(p.Id) is { } item ? Texts.Say(OwnPackages.InstallerKinds.Label((item.Find(p.Version) ?? item.Newest ?? item.Versions[0]).Kind)) : Texts.Say("Gibt es nicht mehr");

    /// <summary>Leere Angaben lassen beim Ändern alles, wie es ist, und nehmen beim Anlegen die Vorgabe.</summary>
    /// <param name="config">Leer = neu anlegen.</param>
    /// <param name="source">Nur beim Anlegen: winget, brew, apt, dnf, flatpak, snap oder die Kennung einer weiteren Paketquelle.</param>
    /// <param name="assignments">Kennungen der Zuweisungen, mit Komma getrennt. „none“ = keine.</param>
    /// <param name="auto">Nach dem Zeitplan verteilen.</param>
    /// <param name="kiosk">Im Agent-Fenster zum Selbstinstallieren anbieten.</param>
    /// <param name="kioskRemove">Benutzer dürfen die Pakete dort auch deinstallieren.</param>
    /// <param name="runAs">system oder user.</param>
    /// <param name="what">keep, update oder all.</param>
    /// <param name="packages">JSON-Liste aus id, name, version, parameters und installedAs.</param>
    /// <param name="tags">Tags zum Ordnen und Suchen, mit Komma getrennt. „none“ = keine.</param>
    /// <param name="schedule">timed, every, once oder none.</param>
    /// <param name="once">Nur mit once: Zeitpunkt in der Ortszeit des Geräts.</param>
    public async Task<IActionResult> OnPostSaveConfigAsync(Guid? config, string? source, string? name, bool? enabled, string? assignments, bool? auto, bool? kiosk, bool? kioskRemove, string? runAs, string? what, [FromForm(Name = "packages")] string? list,
        string? tags, string? schedule, string? times, int? every, bool? fromBoot, DateTime? once, string? missed, bool? atBoot, string? repeat, int? days, int? day, int? week, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageConfigs, ct)) return Denied(Permissions.PatchingManageConfigs);
        PackageConfigEntity? c;
        if (config is not null)
        {
            if ((c = await db.PackageConfigs.FirstOrDefaultAsync(x => x.Id == config, ct)) is null) return Answer(false, NoConfig);
        }
        else if (Of(source) is null) return Answer(false, NoSource);
        else c = PackageRules.Fresh(Of(source)!.Key);
        if (Of(c.Source) is not { } from) return Answer(false, NoSource);
        var clock = times is null ? null : Split(times).Select(t => FixedTime.Parse(t)).ToList();
        if (clock?.Contains(null) == true) return Answer(false, "Bitte Uhrzeiten wie 18:00 angeben.");
        (c.Name, c.Enabled, c.Auto, c.Kiosk, c.KioskRemove, c.RunAs, c.What) = (name?.Trim() ?? c.Name, enabled ?? c.Enabled, auto ?? c.Auto, kiosk ?? c.Kiosk, kioskRemove ?? c.KioskRemove, runAs ?? c.RunAs, what ?? c.What);
        if (!c.Kiosk) c.KioskRemove = false;
        if (tags is not null) c.Tags = tags == "none" ? [] : Split(tags);
        (c.Schedule, c.Times, c.Every, c.FromBoot, c.OnceAt, c.Missed, c.AtBoot) = (schedule ?? c.Schedule, clock is null ? c.Times : [.. clock.OfType<int>().Distinct().Order()], every ?? c.Every, fromBoot ?? c.FromBoot, once is { } o ? DateTime.SpecifyKind(o, DateTimeKind.Unspecified) : c.OnceAt, missed ?? c.Missed, atBoot ?? c.AtBoot);
        (c.Repeat, c.Days, c.MonthDay, c.MonthWeek) = (repeat ?? c.Repeat, days ?? c.Days, day ?? c.MonthDay, week ?? c.MonthWeek);
        if (list is not null)
        {
            List<ConfigPackage> wanted;
            try { wanted = [.. (JsonSerializer.Deserialize<List<ConfigPackage>>(list, JsonSerializerOptions.Web) ?? []).OfType<ConfigPackage>().Select(PackageRules.Clean)]; }
            catch (JsonException) { return Answer(false, "Die Liste der Pakete ist nicht lesbar."); }
            var before = PackageRules.Lines(c).ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
            wanted = [.. wanted.Select(p => p.Parameters == Kept ? p with { Parameters = before.GetValueOrDefault(p.Id)?.Parameters } : p)];
            // Über die Parameter lässt sich jedes Programm mit allen Rechten starten.
            if (wanted.Exists(p => p.Parameters is not null && p.Parameters != before.GetValueOrDefault(p.Id)?.Parameters) && !(await userAccess.GetAsync(ct)).HasGlobal(Permissions.RemoteShell)) return Denied(Permissions.RemoteShell);
            if (wanted.Find(p => SoftwareSets.Of(p.Id) is { } set && !packages.Book.Sets.Any(s => s.Id == set) && !before.ContainsKey(p.Id)) is { } lost) return Answer(false, $"Das Softwarepaket „{lost.Name}“ gibt es nicht mehr.");
            c.PackagesJson = PackageRules.ToJson(wanted);
        }
        if (PackageRules.Problem(c, from) is { } why) return Answer(false, why);
        if (await db.PackageConfigs.AnyAsync(x => x.Id != c.Id && x.Source == c.Source && x.Name.ToLower() == c.Name.ToLower(), ct)) return Answer(false, "Eine Konfiguration mit diesem Namen gibt es schon.");
        if (assignments is not null)
        {
            var targets = (await AssignmentTargets.LoadAsync(db, ct)).ToDictionary(t => t.Id);
            var ids = assignments == "none" ? [] : Split(assignments).Select(x => Guid.TryParse(x, out var g) ? g : default).Distinct().ToList();
            // Eine Zuweisung, die es nicht mehr gibt, fällt beim nächsten Speichern heraus.
            ids.RemoveAll(id => !targets.ContainsKey(id) && c.Rules.Contains(id));
            if (ids.Exists(id => !targets.TryGetValue(id, out var t) || !Fits(t))) return Answer(false, "Diese Zuweisung gibt es nicht, oder sie gehört nicht zum Patchmanagement.");
            c.Rules = ids;
        }
        var now = time.GetUtcNow();
        if (c is { Auto: true, Schedule: Timetable.Once, OnceAt: { } at } && (config is null || once is not null && db.Entry(c).Property(x => x.OnceAt).IsModified) && at < now.UtcDateTime.AddDays(-1)) return Answer(false, "Der einmalige Termin liegt in der Vergangenheit.");
        if (config is null)
        {
            (c.Id, c.CreatedUtc, c.CreatedBy) = (Guid.CreateVersion7(), now, By);
            db.PackageConfigs.Add(c);
        }
        (c.UpdatedUtc, c.UpdatedBy) = (now, By);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("package.config.save", c.Name, $"{from.Label}, {(c.Enabled ? "aktiv" : "ausgeschaltet")}, {PackageRules.Details(c)}, {(c.Rules.Count == 1 ? "1 Zuweisung" : $"{c.Rules.Count} Zuweisungen")}", ct);
        await packages.ChangedAsync(db);
        return Answer(true, "Konfiguration gespeichert.", c.Id);
    }

    public async Task<IActionResult> OnPostToggleConfigAsync(Guid config, bool? on, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageConfigs, ct)) return Denied(Permissions.PatchingManageConfigs);
        if (await db.PackageConfigs.FirstOrDefaultAsync(x => x.Id == config, ct) is not { } c) return Answer(false, NoConfig);
        (c.Enabled, c.UpdatedUtc, c.UpdatedBy) = (on ?? !c.Enabled, time.GetUtcNow(), By);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("package.config.toggle", c.Name, c.Enabled ? "eingeschaltet" : "ausgeschaltet", ct);
        await packages.ChangedAsync(db);
        return Answer(true, c.Enabled ? "Konfiguration eingeschaltet." : "Konfiguration ausgeschaltet.", c.Id);
    }

    public async Task<IActionResult> OnPostDeleteConfigAsync(Guid config, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageConfigs, ct)) return Denied(Permissions.PatchingManageConfigs);
        if (await db.PackageConfigs.FirstOrDefaultAsync(x => x.Id == config, ct) is not { } c) return Answer(false, NoConfig);
        db.PackageConfigs.Remove(c);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("package.config.delete", c.Name, Of(c.Source)?.Label ?? c.Source, ct);
        await packages.ChangedAsync(db);
        return Answer(true, "Konfiguration gelöscht. Installierte Programme bleiben auf den Geräten.");
    }

    // ---------- Ausnahmen ----------

    /// <summary>Alle Ausnahmen einer Quelle, die der Benutzer sehen darf, dazu was in einer neuen zur Auswahl steht.</summary>
    public async Task<IActionResult> OnGetExceptionsAsync(string? source, CancellationToken ct)
    {
        if (Of(source) is not { } from) return Answer(false, NoSource);
        var access = await userAccess.GetAsync(ct);
        var (names, manage) = (access.HasAny(Permissions.AssignmentsView), access.HasGlobal(Permissions.PatchingManageExceptions));
        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var targets = await AssignmentTargets.LoadAsync(db, ct);
        return new JsonResult(new
        {
            ok = true, manage,
            rows = (await db.PackageExceptions.AsNoTracking().Where(e => e.Source == from.Key).OrderBy(e => e.Name).ToListAsync(ct)).Where(e => e.CustomerId is null || access.Has(Permissions.UpdatesViewCatalog, e.CustomerId)).Select(e => new
            {
                e.Id, package = new Raw(e.PackageId), bare = new Raw(PackageRules.Bare(e.PackageId)), name = new Raw(e.Name), reason = new Raw(e.Reason), customerId = e.CustomerId, assignmentId = e.RuleId,
                scope = e.CustomerId is not null ? "customer" : e.RuleId is not null ? "assignment" : "global", scopeText = e.CustomerId is not null ? "Bestimmter Kunde" : e.RuleId is not null ? "Bestimmte Zuweisung" : "Global (alle Geräte)",
                @for = new Raw(e.CustomerId is { } c ? customers.Find(x => x.Id == c)?.Name ?? "" : e.RuleId is { } r && names ? targets.Find(t => t.Id == r)?.Name ?? Texts.Say("Gelöschte Zuweisung") : ""), created = Ms(e.CreatedUtc), createdBy = new Raw(e.CreatedBy),
            }),
            customers = manage ? customers.Select(c => new { c.Id, name = new Raw(c.Name) }) : [],
            targets = manage ? targets.Where(Fits).Select(t => new { t.Id, name = new Raw(t.Name), t.Active }) : [],
        });
    }

    /// <param name="exception">Leer = neu anlegen. Beim Ändern bleibt, was leer ist.</param>
    /// <param name="items">Nur beim Anlegen: JSON-Liste aus id und name. Je Paket entsteht eine Ausnahme.</param>
    /// <param name="scope">global, customer oder assignment.</param>
    /// <param name="target">Kennung des Kunden oder der Zuweisung.</param>
    public async Task<IActionResult> OnPostSaveExceptionAsync(Guid? exception, string? items, string? reason, string? scope, Guid? target, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageExceptions, ct)) return Denied(Permissions.PatchingManageExceptions);
        reason = reason?.Trim();
        if (reason?.Length > PackageRules.MaxReason) return Answer(false, $"Der Grund darf höchstens {PackageRules.MaxReason} Zeichen haben.");
        PackageExceptionEntity? old = null;
        if (exception is not null && (old = await db.PackageExceptions.FirstOrDefaultAsync(e => e.Id == exception, ct)) is null) return Answer(false, NoException);
        Guid? customer = old?.CustomerId, rule = old?.RuleId;
        switch (scope)
        {
            case null when old is not null: break;
            case null or "global": (customer, rule) = (null, null); break;
            case "customer":
                if (target is null || !await db.Customers.AnyAsync(c => c.Id == target, ct)) return Answer(false, "Bitte einen Kunden wählen.");
                (customer, rule) = (target, null);
                break;
            case "assignment":
                if (await AssignmentTargets.FindAsync(db, target, ct) is not { } t || !Fits(t)) return Answer(false, "Bitte eine Zuweisung wählen.");
                (customer, rule) = (null, target);
                break;
            default: return Answer(false, "Diesen Geltungsbereich gibt es nicht.");
        }
        List<ConfigPackage> wanted = [];
        if (old is not null) wanted.Add(new(old.PackageId, old.Name));
        else
        {
            try { wanted = [.. (JsonSerializer.Deserialize<List<ConfigPackage>>(items ?? "[]", JsonSerializerOptions.Web) ?? []).OfType<ConfigPackage>().Select(PackageRules.Clean).DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)]; }
            catch (JsonException) { return Answer(false, "Die Liste der Pakete ist nicht lesbar."); }
            if (wanted.Count == 0) return Answer(false, "Bitte mindestens ein Paket auswählen.");
            if (wanted.Count > PackageRules.MaxPackages) return Answer(false, $"Auf einmal gehen höchstens {PackageRules.MaxPackages} Pakete.");
            if (wanted.Find(p => !PackageRules.ValidId(p.Id) || p.Name.Length > 300 || PackageRules.SourceOf(extensions, p.Id) is null) is { } bad) return Answer(false, $"„{bad.Name}“ ist kein Paket dieser Quelle.");
        }
        var ids = wanted.Select(p => p.Id.ToLowerInvariant()).ToList();
        var there = (await db.PackageExceptions.AsNoTracking().Where(e => e.Id != exception && e.CustomerId == customer && e.RuleId == rule && ids.Contains(e.PackageId.ToLower())).Select(e => e.PackageId).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (wanted.TrueForAll(p => there.Contains(p.Id))) return Answer(false, wanted.Count == 1 ? $"„{wanted[0].Name}“ hat dort schon eine Ausnahme." : "Diese Pakete haben dort schon eine Ausnahme.");
        var now = time.GetUtcNow();
        if (old is not null) (old.Reason, old.CustomerId, old.RuleId) = (reason ?? old.Reason, customer, rule);
        else foreach (var p in wanted.Where(p => !there.Contains(p.Id)))
            db.PackageExceptions.Add(new() { Id = Guid.CreateVersion7(), Source = PackageRules.SourceOf(extensions, p.Id)!.Key, PackageId = p.Id, Name = p.Name, Reason = reason ?? "", CustomerId = customer, RuleId = rule, CreatedUtc = now, CreatedBy = By });
        await db.SaveChangesAsync(ct);
        foreach (var p in wanted.Where(p => !there.Contains(p.Id))) await audit.WriteAsync("package.exception.save", p.Name, $"{p.Id}, {(customer is not null ? "für einen Kunden" : rule is not null ? "für eine Zuweisung" : "für alle Geräte")}{(string.IsNullOrEmpty(reason) ? "" : $", Grund: {reason}")}", ct);
        await packages.ChangedAsync(db);
        return Answer(true, wanted.Count - there.Count > 1 ? $"{wanted.Count - there.Count} Ausnahmen gespeichert." : "Ausnahme gespeichert.");
    }

    public async Task<IActionResult> OnPostDeleteExceptionAsync(Guid exception, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageExceptions, ct)) return Denied(Permissions.PatchingManageExceptions);
        if (await db.PackageExceptions.FirstOrDefaultAsync(e => e.Id == exception, ct) is not { } e) return Answer(false, NoException);
        db.PackageExceptions.Remove(e);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("package.exception.delete", e.Name, e.PackageId, ct);
        await packages.ChangedAsync(db);
        return Answer(true, "Ausnahme gelöscht.");
    }

    /// <summary>Pakete, für die Geräte gerade ein Update melden, auch wenn sie nicht im Katalog stehen.</summary>
    public async Task<IActionResult> OnGetReportedAsync(string? source, CancellationToken ct)
    {
        if (Of(source) is not { } from) return Answer(false, NoSource);
        var devices = await VisibleAsync(await userAccess.GetAsync(ct), from, ct);
        var stands = await packages.StandsAsync(db, [.. devices.Select(d => d.Id)], ct);
        return new JsonResult(new
        {
            ok = true,
            rows = stands.Values.SelectMany(s => s.Packages.Values.Where(p => p.Available is not null && from.Has(p.Id))).GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.First().Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => new { id = new Raw(g.First().Id), package = new Raw(PackageRules.Bare(g.First().Id)), name = new Raw(g.First().Name), devices = g.Count() }),
        });
    }
}
