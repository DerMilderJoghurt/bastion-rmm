using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Bastion.Agent.Actions.Autostart;

/// <summary>Beschreibung einer Windows-Aufgabe: liest daraus, was sie wann startet, legt neue an und ändert vorhandene.</summary>
internal static partial class TaskXml
{
    internal sealed record Info(string? Command, string? Schedule, string? User, string? Description);

    private static readonly (string En, string De)[] Days = [("Monday", "Mo"), ("Tuesday", "Di"), ("Wednesday", "Mi"), ("Thursday", "Do"), ("Friday", "Fr"), ("Saturday", "Sa"), ("Sunday", "So")];
    private static readonly string[] Months = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    public static Info Parse(string xml)
    {
        XElement? root;
        try { root = XDocument.Parse(xml).Root; }
        catch (XmlException) { return new(null, null, null, null); }
        if (root is null) return new(null, null, null, null);
        var actions = Child(root, "Actions")?.Elements().Select(a => a.Name.LocalName switch
        {
            "Exec" => $"{Value(a, "Command")} {Value(a, "Arguments")}".Trim(),
            "ComHandler" => "COM-Objekt " + Value(a, "ClassId"),
            "SendEmail" => "E-Mail senden", "ShowMessage" => "Meldung anzeigen", _ => a.Name.LocalName,
        }).Where(t => t.Length > 0).ToList() ?? [];
        var triggers = Child(root, "Triggers")?.Elements().Where(t => Value(t, "Enabled") != "false").Select(Trigger).Distinct().ToList() ?? [];
        var principal = Child(root, "Principals")?.Elements().FirstOrDefault();
        return new(AutostartActions.Text(string.Join(" · ", actions)), AutostartActions.Text(triggers.Count > 4 ? string.Join("; ", triggers.Take(4)) + $"; {triggers.Count - 4} weitere" : string.Join("; ", triggers)),
            AutostartActions.Text(principal is null ? null : Value(principal, "UserId") ?? Value(principal, "GroupId"), 128), AutostartActions.Text(Child(root, "RegistrationInfo") is { } r ? Value(r, "Description") : null));
    }

    private static XElement? Child(XElement e, string name) => e.Elements().FirstOrDefault(c => c.Name.LocalName == name);
    private static string? Value(XElement e, string name) => Child(e, name)?.Value.Trim() is { Length: > 0 } v ? v : null;

    private static string Trigger(XElement t)
    {
        var start = DateTimeOffset.TryParse(Value(t, "StartBoundary"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at) ? at.ToLocalTime() : (DateTimeOffset?)null;
        var time = start is { } s ? $" um {s:HH:mm}" : "";
        var text = t.Name.LocalName switch
        {
            "TimeTrigger" => start is { } once ? $"Einmalig am {once:dd.MM.yyyy}{time}" : "Einmalig",
            "CalendarTrigger" => Calendar(t) + time,
            "BootTrigger" => "Beim Start des Geräts",
            "LogonTrigger" => Value(t, "UserId") is { } user ? $"Bei Anmeldung von {user}" : "Bei jeder Anmeldung",
            "IdleTrigger" => "Im Leerlauf",
            "RegistrationTrigger" => "Beim Anlegen der Aufgabe",
            "EventTrigger" => "Bei einem Ereignis",
            "SessionStateChangeTrigger" => Value(t, "StateChange") switch
            {
                "SessionLock" => "Beim Sperren", "SessionUnlock" => "Beim Entsperren", "ConsoleConnect" or "RemoteConnect" => "Beim Verbinden einer Sitzung",
                "ConsoleDisconnect" or "RemoteDisconnect" => "Beim Trennen einer Sitzung", _ => "Beim Wechsel einer Sitzung",
            },
            _ => "Durch Windows ausgelöst",
        };
        var repeat = Child(t, "Repetition") is { } r && Value(r, "Interval") is { } interval ? Duration(interval) : null;
        if (repeat is null) return text;
        // „Einmalig, danach alle 5 Minuten“ liest sich falsch, gemeint ist ein fester Abstand.
        return t.Name.LocalName == "TimeTrigger" && start < DateTimeOffset.Now ? $"Alle {repeat}" : $"{text}, dann alle {repeat}";
    }

    private static string Calendar(XElement t)
    {
        if (Child(t, "ScheduleByDay") is { } day)
            return int.TryParse(Value(day, "DaysInterval"), out var n) && n > 1 ? $"Alle {n} Tage" : "Täglich";
        if (Child(t, "ScheduleByWeek") is { } week)
        {
            var on = Child(week, "DaysOfWeek")?.Elements().Select(e => e.Name.LocalName).ToHashSet() ?? [];
            var days = on.Count is 0 or 7 ? "" : on.Count == 5 && !on.Contains("Saturday") && !on.Contains("Sunday") ? "Mo–Fr" : string.Join(", ", Days.Where(d => on.Contains(d.En)).Select(d => d.De));
            var weeks = int.TryParse(Value(week, "WeeksInterval"), out var n) && n > 1 ? $"Alle {n} Wochen" : "Wöchentlich";
            return days.Length == 0 ? n > 1 ? weeks : "Täglich" : $"{weeks}: {days}";
        }
        if (Child(t, "ScheduleByMonth") is { } month)
        {
            var days = string.Join(", ", Child(month, "DaysOfMonth")?.Elements().Select(e => e.Value == "Last" ? "letzten Tag" : e.Value + ".") ?? []);
            return (EveryMonth(month) ? "Monatlich" : "Jährlich in einzelnen Monaten") + (days.Length > 0 ? $" am {days}" : "");
        }
        return Child(t, "ScheduleByMonthDayOfWeek") is { } weekday ? EveryMonth(weekday) ? "Monatlich an einem Wochentag" : "In einzelnen Monaten an einem Wochentag" : "Nach Kalender";

        static bool EveryMonth(XElement e) => Child(e, "Months") is not { } m || Months.All(x => m.Elements().Any(c => c.Name.LocalName == x));
    }

    internal static string? Duration(string iso)
    {
        try
        {
            var t = XmlConvert.ToTimeSpan(iso);
            if (t <= TimeSpan.Zero) return null;
            return t.TotalMinutes < 1 ? $"{t.TotalSeconds:0} Sekunden" : t.TotalHours < 1 || t.TotalMinutes % 60 != 0 ? t.TotalMinutes == 1 ? "Minute" : $"{t.TotalMinutes:0} Minuten"
                : t.TotalDays < 1 || t.TotalHours % 24 != 0 ? t.TotalHours == 1 ? "Stunde" : $"{t.TotalHours:0} Stunden" : t.TotalDays == 1 ? "24 Stunden" : $"{t.TotalDays:0} Tage";
        }
        catch (Exception ex) when (ex is FormatException or OverflowException) { return null; }
    }
}
