using System.Text;
using Bastion.Server.Data;
using Bastion.Server.Languages;

namespace Bastion.Server.Notifications;

/// <summary>Wortlaut der Nachrichten (ab 0.112.0). Alles läuft in der Sprache, die gerade gilt, siehe <see cref="Notifier.InDefault"/>.</summary>
public static class NotifyText
{
    /// <summary>So viele Zeilen hat eine gemeinsame Nachricht höchstens.</summary>
    private const int Lines = 40;
    public static readonly IReadOnlyList<string> Tokens = ["Kunde", "Standort", "Gerät", "Check", "Meldung", "Einzelheiten", "Status", "Seit", "Dauer", "Link"];
    /// <summary>Der Standardtext als Vorlage, damit man ihn nur anpassen muss (ab 0.113.0).</summary>
    public const string MailSubject = "{Status}: {Meldung}, {Gerät} ({Kunde})", MailBody = "{Kunde} · {Standort}\n{Gerät}\n{Einzelheiten}\nSeit {Seit}\n\nIn Bastion öffnen: {Link}", EndBody = "{Kunde} · {Standort}\n{Gerät}\n{Einzelheiten}\nDauer: {Dauer}\n\nIn Bastion öffnen: {Link}";

    /// <summary>„23 Minuten“, „4 Stunden“, „2 Tagen“: der Dativ passt nach „seit“ und „nach“.</summary>
    public static string Span(TimeSpan t) => t.TotalMinutes < 1.5 ? "1 Minute" : t.TotalMinutes < 90 ? $"{t.TotalMinutes:0} Minuten" : t.TotalHours < 1.5 ? "1 Stunde" : t.TotalHours < 36 ? $"{t.TotalHours:0} Stunden" : t.TotalDays < 1.5 ? "1 Tag" : $"{t.TotalDays:0} Tagen";

    /// <summary>Überschrift der Entwarnung.</summary>
    public static string Solved(string kind, string check) => kind switch
    {
        NotifyEvents.Offline => "Gerät wieder online", NotifyEvents.Site => "Standort wieder da", NotifyEvents.Backup => "Sicherung wieder in Ordnung", NotifyEvents.Certificate => "Zertifikat wieder in Ordnung", NotifyEvents.VmBackup => "VM wird wieder gesichert", NotifyEvents.Baseline => "Vorgabe stimmt wieder", NotifyEvents.Credential => "Zugang ist wieder gültig", NotifyEvents.Activity => "Abweichungen im Activity Feed bestätigt", _ => $"{check} wieder in Ordnung",
    };

    public static string Status(NotifyDeliveryEntity d) => d.Kind == NotifyDeliveryEntity.End ? "Entwarnung" : d.Level switch { 0 => "Hinweis", 1 => "Warnung", _ => "Kritisch" };
    private static string Mark(NotifyDeliveryEntity d) => d.Kind == NotifyDeliveryEntity.End ? "🟢" : d.Level switch { 0 => "🔵", 1 => "🟡", _ => "🔴" };

    private static string Clock(DateTimeOffset at, DateTimeOffset now)
    {
        var (local, today) = (TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local), TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local));
        return local.ToString(local.Date == today.Date ? "HH:mm" : "dd.MM.yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Join(string between, params string[] parts) => string.Join(between, parts.Where(p => p.Length > 0));

    /// <summary>Wo man die Meldung in Bastion ansieht.</summary>
    public static string Link(string address, IReadOnlyList<NotifyDeliveryEntity> rows)
    {
        if (address.Length == 0) return "";
        var root = address.TrimEnd('/');
        if (rows is [{ Event: NotifyEvents.Report } said] && said.Incident.Split(':') is [_, var chat, _] && Guid.TryParse(chat, out var talk)) return $"{root}/chat?id={talk}";
        if (rows is [{ DeviceId: { } device } one]) return $"{root}/{(one.Cloud ? "m365" : one.Network ? "network-devices" : "devices")}/{device}";
        if (rows.All(r => r.Event == NotifyEvents.Activity)) return $"{root}/audit";
        if (rows.All(r => r.Event == NotifyEvents.Credential)) return $"{root}/credentials";
        return rows.Select(r => r.CustomerId).Distinct().ToList() is [{ } customer] ? $"{root}/customers/{customer}" : $"{root}/alarms";
    }

    /// <param name="address">Adresse von Bastion, leer = ohne Link.</param>
    public static Notification Of(NotifyMessage message, string channel, NotifyRule? rule, string address, DateTimeOffset now, NotifySettings? own = null)
    {
        var rows = message.Rows;
        var link = Link(address, rows);
        var solved = rows.TrueForAll(r => r.Kind == NotifyDeliveryEntity.End);
        var (title, body) = rows.Count == 1 ? One(rows[0], channel, rule, link, now, own) : message.Morning ? Morning(rows, now) : Many(rows, channel, now);
        if (link.Length > 0 && (rows.Count > 1 || rule is not { Text.Length: > 0 } && Own(channel, rows[0], own).Text.Length == 0)) body = $"{body}\n\n{Texts.Say("In Bastion öffnen")}: {link}";
        return new(rows.Count == 1 ? rows[0].Event : "collection", title, body.Trim())
        {
            Level = rows.Max(r => r.Level), Solved = solved, ReplyTo = rows.Select(r => r.Reference).Distinct().ToList() is [{ } old] && solved ? old : null,
            Items = rows.Select(r => new { @event = r.Event, kind = r.Kind, level = r.Level switch { 0 => "info", 1 => "warning", _ => "critical" }, customer = r.Customer, customerId = r.CustomerId, site = r.Site, device = r.Device, deviceId = r.DeviceId, check = r.Check, title = Texts.Say(r.Title), detail = Say(r.Detail), since = r.AtUtc, link = Link(address, [r]) }).ToList(),
        };
    }

    /// <summary>Zeile für Zeile übersetzt, Bausteine bleiben, wie sie sind.</summary>
    public static string Say(string text) => string.Join('\n', text.Split('\n').Select(Texts.Say));

    private static (string Title, string Body) One(NotifyDeliveryEntity d, string channel, NotifyRule? rule, string link, DateTimeOffset now, NotifySettings? own)
    {
        var end = d.Kind == NotifyDeliveryEntity.End;
        var mail = Own(channel, d, own);
        var title = Texts.Say(d.Title);
        string Fill(string text)
        {
            var values = new Dictionary<string, string> { ["Kunde"] = d.Customer, ["Standort"] = d.Site, ["Gerät"] = d.Device, ["Check"] = Texts.Say(d.Check), ["Meldung"] = title, ["Einzelheiten"] = Say(d.Detail), ["Status"] = Texts.Say(Status(d)), ["Seit"] = Clock(d.AtUtc, now), ["Dauer"] = Texts.Say(Span((d.ClosedUtc ?? now) - d.AtUtc)), ["Link"] = link };
            return System.Text.RegularExpressions.Regex.Replace(text, @"\{(\w+)\}", m => values.GetValueOrDefault(m.Groups[1].Value, m.Value));
        }
        var place = d.Event == NotifyEvents.Site ? d.Site : d.Device;
        var head = rule is { Subject.Length: > 0 } ? Fill(rule.Subject)
            : mail.Subject.Length > 0 ? Tidy(mail.Subject, Fill)
            : Loud(channel) ? $"{Mark(d)} {title}"
            : $"{Texts.Say(Status(d))}: {title}{(place.Length > 0 ? $", {place}" : "")}{(d.Customer.Length > 0 ? $" ({d.Customer})" : "")}";
        if (rule is { Text.Length: > 0 }) return (head, Fill(rule.Text));
        if (mail.Text.Length > 0) return (head, string.Join('\n', mail.Text.Split('\n').Where(l => !l.Contains('{') || !AllEmpty(l, Fill)).Select(l => Tidy(l, Fill))));
        var body = new StringBuilder();
        void Line(string text) { if (text.Length > 0) body.Append(text).Append('\n'); }
        Line(Join(" · ", d.Customer, d.Site));
        if (d.Event != NotifyEvents.Site) Line(d.Device);
        Line(Say(d.Detail));
        if (end) Line(Texts.Say($"Dauer: {Texts.Say(Span((d.ClosedUtc ?? now) - d.AtUtc))}"));
        else if (d.Event != NotifyEvents.Site) Line(d.Kind == NotifyDeliveryEntity.Once ? Texts.Say($"Am {TimeZoneInfo.ConvertTime(d.AtUtc, TimeZoneInfo.Local):dd.MM.yyyy, HH\\:mm}") : Texts.Say($"Seit {Clock(d.AtUtc, now)}"));
        return (head, body.ToString());
    }

    /// <summary>Eigener Wortlaut für E-Mails aus den Einstellungen.</summary>
    private static (string Subject, string Text) Own(string channel, NotifyDeliveryEntity d, NotifySettings? own)
        => own is null || !NotifyChannels.IsMail(channel) ? ("", "") : d.Kind == NotifyDeliveryEntity.End ? (own.EndSubject, own.EndBody) : (own.TextSubject, own.TextBody);

    private static readonly System.Text.RegularExpressions.Regex Token = new(@"\{\w+\}");
    /// <summary>Eine Zeile, deren Bausteine alle leer sind, fällt weg, etwa der Standort bei einem Kunden ohne Standorte.</summary>
    private static bool AllEmpty(string line, Func<string, string> fill) => Token.Matches(line) is { Count: > 0 } all && all.All(m => fill(m.Value).Length == 0);
    /// <summary>Ist nur ein Baustein leer, bleiben keine Trennzeichen und leeren Klammern stehen.</summary>
    private static string Tidy(string line, Func<string, string> fill)
        => Token.Matches(line).Any(m => fill(m.Value).Length == 0) ? fill(line).Replace(" ()", "", StringComparison.Ordinal).Replace(" ,", ",", StringComparison.Ordinal).Replace(",  ", ", ", StringComparison.Ordinal).Trim(' ', '·', ',', ':') : fill(line);

    /// <summary>Hier fällt eine Farbe auf, im Betreff einer E-Mail stört sie.</summary>
    private static bool Loud(string channel) => channel is NotifyChannels.Telegram or NotifyChannels.Apprise;

    private static string Count(int n, string one, string many) => Texts.Say(n == 1 ? $"1 {one}" : $"{n} {many}");

    /// <summary>Viele auf einmal, nach Kunde und Standort geordnet.</summary>
    private static (string Title, string Body) Many(List<NotifyDeliveryEntity> rows, string channel, DateTimeOffset now)
    {
        var worst = rows.MaxBy(r => r.Level)!;
        var (same, end) = (rows.TrueForAll(r => r.Title == rows[0].Title), worst.Kind == NotifyDeliveryEntity.End);
        var what = rows.TrueForAll(r => r.Event == NotifyEvents.Offline) ? end ? $"{rows.Count} Geräte wieder online" : worst.Kind == NotifyDeliveryEntity.Remind ? $"{rows.Count} Geräte noch offline" : $"{rows.Count} Geräte offline" : end ? $"{rows.Count} Meldungen wieder in Ordnung" : $"{rows.Count} Meldungen";
        var customers = rows.Select(r => r.Customer).Where(c => c.Length > 0).Distinct().ToList();
        var where = customers.Count switch { 0 => "", 1 => $"{Texts.Say("bei")} {customers[0]}", var n => Texts.Say($"bei {n} Kunden") };
        var title = Join(" ", Loud(channel) ? Mark(worst) : $"{Texts.Say(Status(worst))}:", Texts.Say(what), where);
        var body = new StringBuilder();
        if (same && !rows.TrueForAll(r => r.Event == NotifyEvents.Offline)) body.Append(Texts.Say(rows[0].Title)).Append("\n\n");
        foreach (var group in rows.Take(Lines).GroupBy(r => Join(" · ", customers.Count > 1 ? r.Customer : "", r.Site)))
        {
            if (group.Key.Length > 0) body.Append(group.Key).Append('\n');
            foreach (var r in group)
            {
                var told = same ? "" : Texts.Say(r.Title);
                body.Append("• ").Append(Join(": ", r.Event == NotifyEvents.Site ? r.Site : r.Device, told)).Append(end ? "" : ", " + Texts.Say($"seit {Clock(r.AtUtc, now)}")).Append('\n');
            }
            body.Append('\n');
        }
        if (rows.Count > Lines) body.Append("• ").Append(Count(rows.Count - Lines, "weitere", "weitere"));
        return (title, body.ToString().TrimEnd());
    }

    /// <summary>Was in der Ruhezeit liegen blieb.</summary>
    private static (string Title, string Body) Morning(List<NotifyDeliveryEntity> rows, DateTimeOffset now)
    {
        var (solved, open) = (rows.Where(IsSolved).ToList(), rows.Where(r => !IsSolved(r)).ToList());
        var from = now - rows.Min(r => r.CreatedUtc) < TimeSpan.FromHours(16) ? "aus der Nacht" : "aus der Ruhezeit";
        var title = Texts.Say(open.Count == 0 ? $"{rows.Count} Meldungen {from}, alles wieder in Ordnung" : open.Count == rows.Count ? $"{rows.Count} Meldungen {from}" : $"{rows.Count} Meldungen {from}, {open.Count} noch offen");
        var body = new StringBuilder();
        if (open.Count > 0)
        {
            if (solved.Count > 0) body.Append(Texts.Say("Noch offen")).Append('\n');
            foreach (var r in open.Take(Lines)) body.Append("• ").Append(Join(": ", Join(", ", r.Customer, r.Event == NotifyEvents.Site ? r.Site : r.Device), Texts.Say(r.Title))).Append('\n');
            if (open.Count > Lines) body.Append("• ").Append(Count(open.Count - Lines, "weitere", "weitere")).Append('\n');
        }
        if (solved.Count > 0)
        {
            var customers = solved.Select(r => r.Customer).Where(c => c.Length > 0).Distinct().Count();
            if (open.Count > 0) body.Append('\n');
            body.Append(Texts.Say("Schon wieder in Ordnung")).Append("\n• ").Append(Count(solved.Count, "Meldung", "Meldungen")).Append(customers == 0 ? "" : " " + Texts.Say(customers == 1 ? "bei 1 Kunden" : $"bei {customers} Kunden"));
        }
        return (title, body.ToString());
    }

    public static bool IsSolved(NotifyDeliveryEntity d) => d.Kind == NotifyDeliveryEntity.End || d.ClosedUtc is not null && d.Kind != NotifyDeliveryEntity.Once;
}
