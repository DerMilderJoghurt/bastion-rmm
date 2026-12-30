using System.Text.Json;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Raw = Bastion.Server.Pages.Jobs.IndexModel.Raw;

namespace Bastion.Server.Pages.Settings;

/// <summary>Regeln und Verlauf (ab 0.112.0). Gezeichnet wird beides in notify.js.</summary>
public sealed partial class NotificationsModel
{
    private const int MostRules = 500, MostRows = 5000;

    private static JsonResult Answer(bool ok, string message, object? extra = null) => new(new { ok, message = Texts.Say(message), extra });
    private static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();
    private static Raw Say(string text) => new(text);
    private static AuditTarget Target(Guid id, string name) => new("Benachrichtigungsregel", name) { Id = id };

    public async Task<IActionResult> OnGetListAsync(CancellationToken ct)
    {
        var rules = await db.NotifyRules.AsNoTracking().OrderBy(r => r.Order).ToListAsync(ct);
        var customers = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return new JsonResult(new
        {
            ok = true, open = await db.NotifyDeliveries.CountAsync(d => d.State == NotifyDeliveryEntity.Waiting || d.State == NotifyDeliveryEntity.Held || d.State == NotifyDeliveryEntity.Failed, ct),
            rules = rules.Select((r, i) => (Entity: r, Rule: NotifyRule.Parse(r.SettingsJson), Order: i + 1)).Select(x => new
            {
                x.Entity.Id, name = Say(x.Entity.Name), description = Say(x.Entity.Description), x.Entity.Enabled, x.Order, rule = Plain(x.Rule), customers = x.Rule.Customers.Select(c => Say(customers.GetValueOrDefault(c) ?? Texts.Say("Gelöschter Kunde"))), scripts = x.Rule.Scripts.Select(id => Say(scripts.Find(id)?.Name ?? Texts.Say("Gelöschtes Skript"))),
                problem = x.Rule.Problem(notifier.Settings), updated = Ms(x.Entity.UpdatedUtc), by = Say(x.Entity.UpdatedBy),
            }),
        });
    }

    /// <summary>Unübersetzt: Darin stehen Tags, Empfänger und eigene Texte.</summary>
    private static JsonElement Plain(NotifyRule rule) => JsonSerializer.SerializeToElement(rule, JsonSerializerOptions.Web);

    /// <summary>Was in einer Regel zur Wahl steht.</summary>
    public async Task<IActionResult> OnGetChoicesAsync(CancellationToken ct)
    {
        var (s, timing) = (notifier.Settings, await NotifyTiming.LoadAsync(db, ct));
        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name, Contact = db.CustomerContacts.Any(k => k.CustomerId == c.Id && k.IsPrimary && k.Email != "") }).ToListAsync(ct);
        var places = await db.Customers.AsNoTracking().Select(c => new { c.Tags, c.InheritedTags }).ToListAsync(ct);
        var sites = await db.Sites.AsNoTracking().Select(x => x.InheritedTags).ToListAsync(ct);
        var own = (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => a.Tags).ToListAsync(ct)).Concat(await db.NetworkDevices.AsNoTracking().Select(d => d.Tags).ToListAsync(ct));
        // Wer hier etwas einstellt, sieht ohnehin alle Kunden.
        var offered = await db.Tags.AsNoTracking().Select(t => t.Name).ToListAsync(ct);
        static List<Raw> Sorted(IEnumerable<string> tags) => [.. tags.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).Select(Say)];
        return new JsonResult(new
        {
            ok = true, customers = customers.Select(c => new { c.Id, name = Say(c.Name), contact = c.Contact }),
            events = NotifyEvents.All.Select(e => new { e.Key, label = e.Label }), sensors = sensors.Active.Select(v => v.Package.Manifest).Select(m => new { m.Id, label = m.Name, category = m.Category }),
            scripts = scripts.All.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Select(x => new { x.Id, name = Say(x.Name), check = x.ForChecks }),
            customerTags = Sorted(places.SelectMany(p => TagInheritance.Join(p.Tags, p.InheritedTags)).Concat(offered)), deviceTags = Sorted([.. own.SelectMany(t => t), .. sites.SelectMany(t => t), .. places.SelectMany(p => p.InheritedTags), .. offered]),
            channels = NotifyChannels.All.Select(c => new { c.Key, label = c.Key == NotifyChannels.Mail ? "E-Mail (SMTP)" : c.Name, on = s.On(c.Key), hint = c.To }),
            tokens = NotifyText.Tokens, fallback = s.Fallback, remind = timing.Remind ? timing.RemindHours : 0,
        });
    }

    private static (NotifyRule? Rule, string? Error) Read(string? json)
    {
        try { return JsonSerializer.Deserialize<NotifyRule>(json ?? "", JsonSerializerOptions.Web) is { } rule ? (rule.Clean(), null) : (null, "Die Regel fehlt."); }
        catch (JsonException) { return (null, "Die Regel ist unvollständig oder hat ein unbekanntes Format."); }
    }

    /// <param name="id">Leer = neue Regel. Sie kommt ans Ende.</param>
    /// <param name="rule">Die Regel als JSON, siehe <see cref="NotifyRule"/>.</param>
    public async Task<IActionResult> OnPostSaveAsync(Guid? id, string? name, string? description, bool? enabled, string? rule, CancellationToken ct)
    {
        var (next, error) = Read(rule);
        var label = Validation.Clean(name, 200).Trim();
        if (label.Length == 0) return Answer(false, "Bitte einen Namen eintragen.");
        if ((error ?? next!.Problem(notifier.Settings)) is { } problem) return Answer(false, problem);
        var now = time.GetUtcNow();
        var entity = id is { } known ? await db.NotifyRules.FirstOrDefaultAsync(r => r.Id == known, ct) : null;
        if (id is not null && entity is null) return Answer(false, "Diese Regel gibt es nicht mehr.");
        if (entity is null)
        {
            if (await db.NotifyRules.CountAsync(ct) >= MostRules) return Answer(false, $"Mehr als {MostRules} Regeln gehen nicht.");
            db.NotifyRules.Add(entity = new() { Id = Guid.CreateVersion7(), CreatedUtc = now, CreatedBy = users.UserName, Order = (await db.NotifyRules.MaxAsync(r => (int?)r.Order, ct) ?? 0) + 1 });
        }
        var (on, json) = (enabled ?? (id is null || entity.Enabled), next!.Json());
        // Trifft die Regel jetzt etwas anderes, meldet sie nur, was ab jetzt passiert. Sonst käme gleich ein ganzer Schwung alter Alarme.
        if (on && (!entity.Enabled || NotifyRule.Parse(entity.SettingsJson).Scope() != next.Scope())) entity.SinceUtc = now;
        (entity.Name, entity.Description, entity.Enabled, entity.SettingsJson, entity.UpdatedUtc, entity.UpdatedBy) = (label, Validation.Clean(description, 500).Trim(), on, json, now, users.UserName);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(id is null ? "notify.rule.created" : "notify.rule.changed", Target(entity.Id, label), next.Send ? $"Senden über {NotifyChannels.NameOf(next.Channel)}{(on ? "" : ", ausgeschaltet")}" : "Nichts senden", ct);
        return Answer(true, id is null ? $"„{label}“ ist angelegt." : "Gespeichert.", new { entity.Id });
    }

    public async Task<IActionResult> OnPostSwitchAsync(string? ids, bool on, CancellationToken ct)
    {
        var list = Workflows.IndexModel.Ids(ids);
        var rules = await db.NotifyRules.Where(r => list.Contains(r.Id) && r.Enabled != on).ToListAsync(ct);
        if (on && rules.Select(r => (r.Name, Problem: NotifyRule.Parse(r.SettingsJson).Problem(notifier.Settings))).FirstOrDefault(r => r.Problem is not null) is { Problem: { } problem } bad) return Answer(false, $"„{bad.Name}“ geht so nicht: {Texts.Say(problem)}");
        foreach (var r in rules) { (r.Enabled, r.UpdatedUtc, r.UpdatedBy) = (on, time.GetUtcNow(), users.UserName); if (on) r.SinceUtc = r.UpdatedUtc; }
        await db.SaveChangesAsync(ct);
        foreach (var r in rules) await audit.WriteAsync(on ? "notify.rule.on" : "notify.rule.off", Target(r.Id, r.Name), ct: ct);
        return Answer(true, rules is [var one] ? on ? $"„{one.Name}“ ist an." : $"„{one.Name}“ ist aus." : on ? $"{rules.Count} Regeln eingeschaltet." : $"{rules.Count} Regeln ausgeschaltet.");
    }

    /// <param name="to">Neuer Platz, 1 = ganz oben.</param>
    public async Task<IActionResult> OnPostMoveAsync(Guid id, int to, CancellationToken ct)
    {
        var rules = await db.NotifyRules.OrderBy(r => r.Order).ToListAsync(ct);
        if (rules.Find(r => r.Id == id) is not { } rule) return Answer(false, "Diese Regel gibt es nicht mehr.");
        rules.Remove(rule);
        rules.Insert(Math.Clamp(to - 1, 0, rules.Count), rule);
        for (var i = 0; i < rules.Count; i++) rules[i].Order = i + 1;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("notify.rule.moved", Target(rule.Id, rule.Name), $"Platz {rule.Order}", ct);
        return Answer(true, $"„{rule.Name}“ steht jetzt an Platz {rule.Order}.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? ids, CancellationToken ct)
    {
        var list = Workflows.IndexModel.Ids(ids);
        var rules = await db.NotifyRules.Where(r => list.Contains(r.Id)).ToListAsync(ct);
        var now = time.GetUtcNow();
        await db.NotifyDeliveries.Where(d => d.RuleId != null && list.Contains(d.RuleId.Value) && (d.State == NotifyDeliveryEntity.Waiting || d.State == NotifyDeliveryEntity.Held)).ExecuteUpdateAsync(s => s.SetProperty(d => d.State, NotifyDeliveryEntity.Dropped).SetProperty(d => d.Error, "Die Regel ist gelöscht."), ct);
        await db.NotifyDeliveries.Where(d => d.RuleId != null && list.Contains(d.RuleId.Value) && d.ClosedUtc == null).ExecuteUpdateAsync(s => s.SetProperty(d => d.ClosedUtc, now), ct);
        db.NotifyRules.RemoveRange(rules);
        await db.SaveChangesAsync(ct);
        foreach (var r in rules) await audit.WriteAsync("notify.rule.deleted", Target(r.Id, r.Name), ct: ct);
        return Answer(true, rules.Count == 1 ? "Gelöscht." : $"{rules.Count} gelöscht.");
    }

    /// <summary>Schickt eine erfundene Meldung so, wie die Regel es tun würde.</summary>
    public async Task<IActionResult> OnPostTestRuleAsync(string? rule, CancellationToken ct)
    {
        var (next, error) = Read(rule);
        if ((error ?? next!.Problem(notifier.Settings)) is { } problem) return Answer(false, problem);
        if (!next!.Send) return Answer(false, "Diese Regel sendet nichts.");
        // Der Hauptkontakt eines Kunden soll keine Probe bekommen.
        var now = time.GetUtcNow();
        var sample = new NotifyDeliveryEntity { Event = NotifyEvents.Offline, Level = 2, Title = "Gerät offline", Detail = "Das ist eine Probe. Es ist nichts passiert.", Device = "SRV-BEISPIEL", Site = "Zentrale", Customer = "Musterfirma", AtUtc = now.AddMinutes(-5), CreatedUtc = now };
        var text = notifier.InDefault(() => NotifyText.Of(new([sample], false), next.Channel, next, options.Value.PublicUrl, now, notifier.Settings)) with { Event = "test" };
        List<string> bad = [];
        foreach (var to in NotifyChannels.Targets(next.Channel, next.To)) if ((await notifier.DeliverAsync(next.Channel, to, text, ct)).Error is { } failed) bad.Add(failed);
        await audit.WriteAsync("settings.notifications.test", null, $"{NotifyChannels.NameOf(next.Channel)}: {bad.FirstOrDefault() ?? "zugestellt"}", ct);
        return Answer(bad.Count == 0, bad.Count > 0 ? bad[0] : next.Contact ? "Probe verschickt, aber nicht an den Kunden, sondern an die Empfänger in dieser Regel oder im Kanal." : "Probe verschickt.");
    }

    // ---- Verlauf ----

    /// <param name="open">Nur, was wartet oder gescheitert ist.</param>
    public async Task<IActionResult> OnGetLogAsync(int? days, bool open, CancellationToken ct)
    {
        var from = time.GetUtcNow().AddDays(-Math.Clamp(days ?? 7, 1, NotifyWatch.KeepDays));
        var query = db.NotifyDeliveries.AsNoTracking();
        query = open ? query.Where(d => d.State == NotifyDeliveryEntity.Waiting || d.State == NotifyDeliveryEntity.Held || d.State == NotifyDeliveryEntity.Failed) : query.Where(d => d.CreatedUtc > from);
        var rows = await query.OrderByDescending(d => d.Id).Take(MostRows).Select(d => new
        {
            d.Id, d.BatchId, d.Rule, d.Event, d.Kind, d.Level, d.Channel, d.Recipient, d.Via, d.Device, d.DeviceId, d.Network, d.Cloud, d.Site, d.Customer, d.CustomerId, d.Title, d.State, d.CreatedUtc, d.SentUtc, d.DueUtc, d.Attempts, d.Error, d.Subject, d.Reference,
        }).ToListAsync(ct);
        // Was zusammen rausging, steht auch zusammen da.
        return new JsonResult(new
        {
            ok = true, more = rows.Count == MostRows, rows = rows.GroupBy(d => d.BatchId?.ToString() ?? $"#{d.Id}").Select(g => (List: g.ToList(), First: g.First())).OrderByDescending(x => x.First.SentUtc ?? x.First.CreatedUtc).Select(x => new
            {
                x.First.Id, ids = x.List.Select(d => d.Id), count = x.List.Count, at = Ms(x.First.SentUtc ?? x.First.CreatedUtc), rules = x.List.Select(d => d.Rule).Distinct().Select(Say), kind = x.List.Count > 1 ? "many" : x.First.Kind, level = x.List.Max(d => d.Level),
                title = Texts.Say(x.List.Count > 1 ? $"{x.List.Count} Meldungen in einer Nachricht" : x.First.Title), device = Say(x.List.Count == 1 ? x.First.Device : ""), link = x.List.Count == 1 && x.First.DeviceId is { } device ? $"{(x.First.Cloud ? "/m365" : x.First.Network ? "/network-devices" : "/devices")}/{device}" : null,
                site = Say(x.List.Count == 1 ? x.First.Site : ""), customers = x.List.Select(d => d.Customer).Where(c => c.Length > 0).Distinct().Select(Say), x.First.Channel, to = Say(NotifyChannels.Shown(x.First.Channel, x.First.Recipient)), x.First.Via, x.First.State, due = Ms(x.First.DueUtc), x.First.Attempts, x.First.Error, reply = x.First.Kind == NotifyDeliveryEntity.End && x.First.Reference != null && x.First.Channel != NotifyChannels.Webhook,
                text = x.First.Subject != null,
            }),
        });
    }

    /// <summary>Wortlaut einer Nachricht.</summary>
    public async Task<IActionResult> OnGetTextAsync(long id, CancellationToken ct)
        => await db.NotifyDeliveries.AsNoTracking().Where(d => d.Id == id).Select(d => new { d.Subject, d.Body, d.Detail, d.Title }).FirstOrDefaultAsync(ct) is { } d
            ? new JsonResult(new { ok = true, subject = Say(d.Subject ?? Texts.Say(d.Title)), body = Say(d.Body ?? Texts.Say(d.Detail)), planned = d.Subject is null }) : Answer(false, "Diese Nachricht gibt es nicht mehr.");

    private static List<long> Numbers(string? ids) => [.. (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => long.TryParse(x, out var id) ? id : 0).Where(id => id > 0).Distinct()];

    /// <summary>Sendet gleich, was wartet, zurückgehalten ist oder gescheitert ist.</summary>
    public async Task<IActionResult> OnPostRetryAsync(string? ids, CancellationToken ct)
    {
        var (list, now) = (Numbers(ids), time.GetUtcNow());
        var n = await db.NotifyDeliveries.Where(d => list.Contains(d.Id) && (d.State == NotifyDeliveryEntity.Waiting || d.State == NotifyDeliveryEntity.Held || d.State == NotifyDeliveryEntity.Failed))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.State, NotifyDeliveryEntity.Waiting).SetProperty(d => d.DueUtc, now).SetProperty(d => d.Attempts, 0), ct);
        await audit.WriteAsync("notify.retry", null, $"{n} Meldungen", ct);
        return Answer(true, n == 0 ? "Da ist nichts mehr offen." : "Bastion sendet in den nächsten Sekunden.");
    }

    public async Task<IActionResult> OnPostDropAsync(string? ids, CancellationToken ct)
    {
        var list = Numbers(ids);
        var by = $"Verworfen von {users.UserName}";
        var n = await db.NotifyDeliveries.Where(d => list.Contains(d.Id) && (d.State == NotifyDeliveryEntity.Waiting || d.State == NotifyDeliveryEntity.Held || d.State == NotifyDeliveryEntity.Failed))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.State, NotifyDeliveryEntity.Dropped).SetProperty(d => d.Error, by), ct);
        await audit.WriteAsync("notify.drop", null, $"{n} Meldungen", ct);
        return Answer(true, n == 0 ? "Da ist nichts mehr offen." : n == 1 ? "Verworfen." : $"{n} verworfen.");
    }

    // ---- Ruhe und Sammeln ----

    public async Task<IActionResult> OnPostTimingAsync(bool collect, int? collectFrom, int? collectSeconds, bool quiet, TimeOnly? quietFrom, TimeOnly? quietTo, List<int>? quietDays, bool quietSolved, bool site, int? siteFrom, bool maintenance, bool remind, int? remindHours, CancellationToken ct)
    {
        var old = await NotifyTiming.LoadAsync(db, ct);
        var next = new NotifyTiming
        {
            Collect = collect, CollectFrom = collectFrom ?? old.CollectFrom, CollectSeconds = collectSeconds ?? old.CollectSeconds, Quiet = quiet, QuietFrom = quietFrom ?? old.QuietFrom, QuietTo = quietTo ?? old.QuietTo, QuietDays = [.. (quietDays ?? []).Distinct()], QuietSolved = quietSolved,
            Site = site, SiteFrom = siteFrom ?? old.SiteFrom, Maintenance = maintenance, Remind = remind, RemindHours = remindHours ?? old.RemindHours,
        };
        if (next.Problem() is { } problem) { Failed = problem; return Redirect("/settings/notifications?tab=ruhe"); }
        await next.SaveAsync(db, ct);
        await audit.WriteAsync("notify.timing", null, $"{old.Summary()} → {next.Summary()}", ct);
        Message = "Gespeichert.";
        return Redirect("/settings/notifications?tab=ruhe");
    }
}
