using System.Security.Cryptography;
using System.Text;
using Bastion.Server.Data;

namespace Bastion.Server.Notifications;

/// <param name="Contacts">E-Mail-Adresse des Hauptkontakts je Kunde.</param>
/// <param name="QuietUntil">Ende der Ruhezeit, null = gerade ist keine.</param>
public sealed record NotifyNow(DateTimeOffset At, NotifyTiming Timing, DateTimeOffset? QuietUntil, IReadOnlyDictionary<Guid, string> Contacts);

/// <summary>Vergleicht, was gerade los ist, mit dem, was schon gemeldet wurde (ab 0.112.0). Rührt keine Datenbank an.</summary>
public static class NotifyPlan
{
    /// <summary>Ein zu langer Schlüssel endet auf eine Prüfsumme.</summary>
    public static string Key(string key) => key.Length <= 200 ? key : $"{key[..150]}:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..40]}";

    /// <param name="rules">Eingeschaltete Regeln in ihrer Reihenfolge.</param>
    /// <param name="incidents">Alles, was gerade los ist, und einmalige Ereignisse seit dem letzten Mal.</param>
    /// <param name="open">Meldungen zu Vorfällen, die noch laufen (<see cref="NotifyDeliveryEntity.ClosedUtc"/> ist leer). Ändert sie.</param>
    /// <param name="last">Wann eine Regel dasselbe Problem zuletzt gemeldet hat und wie schlimm es war.</param>
    /// <param name="over">Wie ein Vorfall zu Ende ging, der in der Liste fehlt. null = noch nicht zu sagen.</param>
    /// <returns>Neue Meldungen.</returns>
    public static List<NotifyDeliveryEntity> Next(NotifyNow now, IReadOnlyList<(NotifyRuleEntity Entity, NotifyRule Rule)> rules, IReadOnlyList<NotifyIncident> incidents, IReadOnlyCollection<NotifyDeliveryEntity> open,
        IReadOnlyDictionary<(Guid Rule, string Source), (DateTimeOffset At, short Level)> last, Func<NotifyDeliveryEntity, NotifyOver?> over)
    {
        List<NotifyDeliveryEntity> made = [];
        var all = rules.ToDictionary(r => r.Entity.Id);
        var tracks = open.Where(d => d.RuleId is not null).GroupBy(d => (Rule: d.RuleId!.Value, d.Incident)).ToDictionary(g => g.Key, g => g.ToList());
        var behind = incidents.Where(i => i.Behind is not null).ToLookup(i => i.Behind!);

        foreach (var i in incidents)
        {
            if (i.Maintained && now.Timing.Maintenance && i.Event != NotifyEvents.Report || i.Behind is not null || i.Handled) continue;
            var walk = NotifyRule.Walk(rules, i).ToList();
            // Wer sonst jedes Gerät einzeln gemeldet bekäme, bekommt stattdessen den Standort, außer eine Regel verschweigt ihn.
            if (i.Event == NotifyEvents.Site && behind.Contains(i.Key) && !rules.Any(r => !r.Rule.Send && r.Rule.Matches(i))) walk = [.. walk.Union(behind[i.Key].SelectMany(b => NotifyRule.Walk(rules, b))).OrderBy(r => r.Order)];
            foreach (var entity in walk)
            {
                var rule = all[entity.Id].Rule;
                if (!i.Lasting) { if (i.At >= entity.SinceUtc) Add(entity, rule, i, NotifyDeliveryEntity.Once); continue; }
                if (!tracks.TryGetValue((entity.Id, i.Key), out var track))
                {
                    if (i.At < entity.SinceUtc || last.TryGetValue((entity.Id, i.Source), out var before) && now.At - before.At < TimeSpan.FromMinutes(rule.Wait) && i.Level <= before.Level) continue;
                    Add(entity, rule, i, NotifyDeliveryEntity.Open);
                }
                else if (i.Level > track.Max(t => t.Level))
                {
                    // Was noch niemand gelesen hat, geht gleich im neuen Zustand raus.
                    var unread = track.Where(t => t.State is NotifyDeliveryEntity.Waiting or NotifyDeliveryEntity.Held && t.Attempts == 0).ToList();
                    foreach (var t in unread)
                    {
                        (t.Level, t.Title, t.Detail) = (i.Level, i.Title, i.Detail);
                        if (t.State == NotifyDeliveryEntity.Held && i.Level >= 2) (t.State, t.DueUtc) = (NotifyDeliveryEntity.Waiting, now.At + Window(now));
                    }
                    if (unread.Count == 0) Add(entity, rule, i, NotifyDeliveryEntity.Worse);
                }
                else if (i.Level >= 2 && i.RemindFrom > 0 && (rule.Remind ?? (now.Timing.Remind ? now.Timing.RemindHours : 0)) is > 0 and var hours && track.TrueForAll(t => t.SentUtc is not null || t.State == NotifyDeliveryEntity.Failed)
                    && track.Max(t => t.SentUtc) is { } sent && now.At - sent >= TimeSpan.FromHours(Math.Max(hours, i.RemindFrom)))
                    Add(entity, rule, i with { Title = $"Erinnerung: {i.Title} seit {NotifyText.Span(now.At - i.At)}" }, NotifyDeliveryEntity.Remind);
            }
        }

        var still = incidents.Where(i => i.Lasting).Select(i => i.Key).ToHashSet();
        foreach (var (key, track) in tracks.Where(t => !still.Contains(t.Key.Incident)))
        {
            if (over(track[0]) is not { } end || end.Maintained && now.Timing.Maintenance) continue;
            // Der jüngste Stand je Empfänger zählt.
            foreach (var to in track.GroupBy(t => (t.Channel, t.Recipient)))
            {
                var known = to.OrderBy(t => t.CreatedUtc).ToList();
                var told = known.FindLast(t => t.State == NotifyDeliveryEntity.Sent);
                if (told is null || end.Silent || !all.TryGetValue(key.Rule, out var r) || r.Rule.Recovery == NotifyRule.Never) continue;
                var quiet = r.Rule.Quiet && known.Max(t => t.Level) < 2 ? now.QuietUntil : null;
                made.Add(new()
                {
                    RuleId = key.Rule, Rule = r.Entity.Name, Event = told.Event, Kind = NotifyDeliveryEntity.End, Incident = told.Incident, Source = told.Source, Level = known.Max(t => t.Level), Channel = told.Channel, Recipient = told.Recipient,
                    DeviceId = told.DeviceId, Network = told.Network, Cloud = told.Cloud, SiteId = told.SiteId, CustomerId = told.CustomerId, Device = told.Device, Site = told.Site, Customer = told.Customer, Check = told.Check, Title = NotifyText.Solved(told.Event, told.Check), Detail = end.Detail,
                    AtUtc = told.AtUtc, State = quiet is null ? NotifyDeliveryEntity.Waiting : NotifyDeliveryEntity.Held, CreatedUtc = now.At, DueUtc = quiet ?? now.At + Window(now), ClosedUtc = now.At, Reference = r.Rule.Recovery == NotifyRule.Reply && told.Via is null ? told.Reference : null,
                });
            }
            foreach (var t in track)
            {
                t.ClosedUtc = now.At;
                // Zurückgehaltenes steht am Ende der Ruhezeit noch kurz in der Sammelnachricht.
                if (t.State == NotifyDeliveryEntity.Waiting || t.State == NotifyDeliveryEntity.Held && (end.Silent || !now.Timing.QuietSolved)) (t.State, t.Error) = (NotifyDeliveryEntity.Dropped, "Schon wieder in Ordnung, bevor die Nachricht raus war.");
            }
        }
        return made;

        void Add(NotifyRuleEntity entity, NotifyRule rule, NotifyIncident i, string kind)
        {
            var quiet = rule.Quiet && i.Level < 2 ? now.QuietUntil : null;
            var to = rule.Contact && i.CustomerId is { } customer && now.Contacts.GetValueOrDefault(customer) is { Length: > 0 } contact ? contact : rule.To;
            foreach (var target in NotifyChannels.Targets(rule.Channel, to))
                made.Add(new()
                {
                    RuleId = entity.Id, Rule = entity.Name, Event = i.Event, Kind = kind, Incident = Key(i.Key), Source = Key(i.Source), Level = i.Level, Channel = rule.Channel, Recipient = target, DeviceId = i.DeviceId, Network = i.Network, Cloud = i.Cloud, SiteId = i.SiteId, CustomerId = i.CustomerId,
                    Device = i.Device, Site = i.Site, Customer = i.Customer, Check = i.Check, Title = i.Title, Detail = i.Detail, AtUtc = i.At, State = quiet is null ? NotifyDeliveryEntity.Waiting : NotifyDeliveryEntity.Held, CreatedUtc = now.At, DueUtc = quiet ?? (i.Event == NotifyEvents.Report ? now.At : now.At + Window(now)),
                    ClosedUtc = kind == NotifyDeliveryEntity.Once ? now.At : null,
                });
        }
    }

    private static TimeSpan Window(NotifyNow now) => now.Timing.Collect ? TimeSpan.FromSeconds(now.Timing.CollectSeconds) : TimeSpan.Zero;

    /// <summary>Was jetzt rausgeht: je Eintrag eine Nachricht.</summary>
    /// <param name="waiting">Alles Wartende und Zurückgehaltene.</param>
    public static List<NotifyMessage> Due(NotifyNow now, IReadOnlyCollection<NotifyDeliveryEntity> waiting)
    {
        List<NotifyMessage> messages = [];
        // Wer ein Problem meldet, wartet. Das geht einzeln und sofort raus.
        // Ein neuer Versuch bleibt, wie er war.
        foreach (var again in waiting.Where(d => d.State == NotifyDeliveryEntity.Waiting && d.Attempts > 0 && d.DueUtc <= now.At).GroupBy(d => d.BatchId?.ToString() ?? $"#{d.Id}")) messages.Add(new([.. again.OrderBy(d => d.AtUtc)], false));
        foreach (var group in waiting.Where(d => d.State == NotifyDeliveryEntity.Waiting && d.Attempts == 0).GroupBy(d => (d.RuleId, d.Channel, d.Recipient, Kind: d.Event == NotifyEvents.Report ? NotifyEvents.Report : d.Kind is NotifyDeliveryEntity.End or NotifyDeliveryEntity.Remind ? d.Kind : "")))
        {
            if (group.Min(d => d.DueUtc) > now.At) continue;
            var list = group.OrderBy(d => d.AtUtc).ToList();
            if (now.Timing.Collect && group.Key.Kind != NotifyEvents.Report && list.Count >= now.Timing.CollectFrom) messages.Add(new(list, false)); else messages.AddRange(list.Select(d => new NotifyMessage([d], false)));
        }
        // Nach der Ruhezeit eine Nachricht je Empfänger, egal aus welcher Regel.
        foreach (var group in waiting.Where(d => d.State == NotifyDeliveryEntity.Held && (d.DueUtc <= now.At || now.QuietUntil is null)).GroupBy(d => (d.Channel, d.Recipient)))
            messages.Add(new([.. group.OrderByDescending(d => d.Level).ThenBy(d => d.AtUtc)], true));
        return messages;
    }
}

/// <param name="Morning">Sammelnachricht aus der Ruhezeit.</param>
public sealed record NotifyMessage(List<NotifyDeliveryEntity> Rows, bool Morning);

/// <summary>Wie ein Vorfall endete.</summary>
/// <param name="Silent">Nicht von selbst vorbei: Kunde stillgelegt, Gerät gelöscht oder Folge eines anderen Ausfalls. Dann kommt keine Entwarnung.</param>
public sealed record NotifyOver(bool Silent, bool Maintained, string Detail);
