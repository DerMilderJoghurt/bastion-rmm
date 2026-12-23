using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions.Autostart;

/// <summary>Anlegen und Bearbeiten (ab 0.72.0). Beim Bearbeiten ändert Bastion nur Programm, Zeitplan und Benutzer, alle übrigen Einstellungen bleiben.</summary>
internal static partial class TaskXml
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private const string SystemSid = "S-1-5-18", UsersSid = "S-1-5-32-545";

    /// <summary>Werte für RegisterTask (TASK_LOGON_TYPE).</summary>
    private const int S4U = 2, InteractiveToken = 3, Group = 4, ServiceAccount = 5;

    // ---- Lesen ----
    public static TaskPlanDto ToPlan(string xml, string name)
    {
        var root = Load(xml);
        var exec = SingleExec(root);
        var triggers = Child(root, "Triggers")?.Elements().ToList() ?? [];
        var plan = triggers.Count == 0 ? new TaskPlanDto(name, TaskKinds.Manual, null) : triggers.Count == 1 ? FromTrigger(name, triggers[0]) : null;
        plan ??= new(name, TaskKinds.Keep, null, Text: Parse(xml).Schedule ?? "Zeitplan aus Windows");
        var principal = Child(root, "Principals")?.Elements().FirstOrDefault();
        var (user, group) = (principal is null ? null : Value(principal, "UserId"), principal is null ? null : Value(principal, "GroupId"));
        var known = user is SystemSid or "SYSTEM" ? TaskUsers.System : group is UsersSid ? TaskUsers.SignedIn : TaskUsers.Keep;
        return plan with
        {
            Command = exec is null ? null : Value(exec, "Command") ?? "", Arguments = exec is null ? null : Value(exec, "Arguments"), Folder = exec is null ? null : Value(exec, "WorkingDirectory"),
            User = known, UserText = known == TaskUsers.Keep ? user ?? group : null,
            Hint = NeedsPassword(principal) ? "Die Aufgabe hat ein gespeichertes Kennwort, ohne das Windows sie nicht ändert. Speichern geht nur, wenn sie künftig als System oder als angemeldeter Benutzer läuft." : null,
        };
    }

    private static XElement Load(string xml)
    {
        try { return XDocument.Parse(xml).Root ?? throw new InvalidOperationException("Die Beschreibung der Aufgabe ist leer."); }
        catch (XmlException) { throw new InvalidOperationException("Die Beschreibung der Aufgabe ist unlesbar."); }
    }

    /// <summary>Das Programm, wenn die Aufgabe genau eines startet.</summary>
    private static XElement? SingleExec(XElement root) => Child(root, "Actions")?.Elements().ToList() is [{ Name.LocalName: "Exec" } one] ? one : null;
    private static bool NeedsPassword(XElement? principal) => principal is not null && Value(principal, "LogonType") is "Password" or "InteractiveTokenOrPassword";

    /// <summary>null, wenn der Auslöser mehr enthält, als der Dialog zeigen kann. Dann bleibt er beim Speichern unverändert.</summary>
    private static TaskPlanDto? FromTrigger(string name, XElement t)
    {
        if (Value(t, "Enabled") == "false") return null;
        var only = (string[] allowed) => t.Elements().All(e => allowed.Contains(e.Name.LocalName) || e.Name.LocalName is "Enabled");
        var start = DateTimeOffset.TryParse(Value(t, "StartBoundary"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at) ? at.ToLocalTime() : (DateTimeOffset?)null;
        var time = start?.ToString("HH:mm", CultureInfo.InvariantCulture);
        switch (t.Name.LocalName)
        {
            case "BootTrigger" when only([]): return new(name, TaskKinds.Boot, null);
            case "LogonTrigger" when only([]): return new(name, TaskKinds.Logon, null);
            case "TimeTrigger" when only(["StartBoundary"]) && start is { } once: return new(name, TaskKinds.Once, null, Time: time, Date: once.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            case "TimeTrigger" when only(["StartBoundary", "Repetition"]) && start <= DateTimeOffset.Now && Child(t, "Repetition") is { } r && Value(r, "Duration") is null && Value(r, "Interval") is { } iso:
                try { return XmlConvert.ToTimeSpan(iso) is { TotalMinutes: >= 1 and <= 44640, Seconds: 0 } every ? new(name, TaskKinds.Interval, null, Minutes: (int)every.TotalMinutes) : null; }
                catch (Exception ex) when (ex is FormatException or OverflowException) { return null; }
            case "CalendarTrigger" when time is not null && only(["StartBoundary", "ScheduleByDay"]) && Child(t, "ScheduleByDay") is { } day && (Value(day, "DaysInterval") ?? "1") == "1": return new(name, TaskKinds.Daily, null, Time: time);
            case "CalendarTrigger" when time is not null && only(["StartBoundary", "ScheduleByWeek"]) && Child(t, "ScheduleByWeek") is { } week && (Value(week, "WeeksInterval") ?? "1") == "1":
                var on = Child(week, "DaysOfWeek")?.Elements().Select(e => Array.FindIndex(Days, d => d.En == e.Name.LocalName) + 1).Where(d => d > 0).Order().ToList() ?? [];
                return on.Count > 0 ? new(name, TaskKinds.Weekly, null, Time: time, Weekdays: on) : null;
            case "CalendarTrigger" when time is not null && only(["StartBoundary", "ScheduleByMonth"]) && Child(t, "ScheduleByMonth") is { } month && Months.All(m => Child(month, "Months")?.Elements().Any(e => e.Name.LocalName == m) == true):
                var days = Child(month, "DaysOfMonth")?.Elements().Select(e => int.TryParse(e.Value, out var n) ? n : 0).ToList() ?? [];
                return days.Count > 0 && !days.Contains(0) ? new(name, TaskKinds.Monthly, null, Time: time, Days: days) : null;
            default: return null;
        }
    }

    // ---- Schreiben ----
    /// <param name="plan">Der Benutzer ist schon eine Kennung (SID), „system“ oder „users“.</param>
    public static (string Xml, int Logon) Create(TaskPlanDto plan)
    {
        var root = new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            new XElement(Ns + "RegistrationInfo", new XElement(Ns + "Author", "Bastion RMM"), new XElement(Ns + "Description", "Angelegt mit Bastion RMM.")),
            new XElement(Ns + "Triggers"), new XElement(Ns + "Principals"),
            new XElement(Ns + "Settings", new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"), new XElement(Ns + "DisallowStartIfOnBatteries", "false"), new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                new XElement(Ns + "StartWhenAvailable", "true"), new XElement(Ns + "Enabled", "true"), new XElement(Ns + "ExecutionTimeLimit", "PT72H")),
            new XElement(Ns + "Actions", new XAttribute("Context", "Author"), new XElement(Ns + "Exec")));
        var logon = Apply(root, plan);
        return (root.ToString(SaveOptions.DisableFormatting), logon);
    }

    public static (string Xml, int Logon) Change(string xml, TaskPlanDto plan)
    {
        var root = Load(xml);
        if (plan.User == TaskUsers.Keep && NeedsPassword(Child(root, "Principals")?.Elements().FirstOrDefault()))
            throw new InvalidOperationException("Die Aufgabe hat ein gespeichertes Kennwort, ohne das Windows sie nicht ändert. Bitte einen anderen Benutzer wählen.");
        if (plan.Command is not null && SingleExec(root) is null) throw new InvalidOperationException("Diese Aufgabe startet mehr als ein Programm. Bastion kann nur ihren Zeitplan ändern.");
        var logon = Apply(root, plan);
        return (root.ToString(SaveOptions.DisableFormatting), logon);
    }

    private static int Apply(XElement root, TaskPlanDto plan)
    {
        if (plan.Command is { } command)
        {
            var exec = SingleExec(root)!;
            foreach (var name in new[] { "Command", "Arguments", "WorkingDirectory" }) Child(exec, name)?.Remove();
            exec.Add(new XElement(Ns + "Command", command));
            if (plan.Arguments is { } arguments) exec.Add(new XElement(Ns + "Arguments", arguments));
            if (plan.Folder is { } folder) exec.Add(new XElement(Ns + "WorkingDirectory", folder));
        }
        if (plan.Kind != TaskKinds.Keep)
        {
            var triggers = Child(root, "Triggers");
            if (triggers is null)
            {
                triggers = new XElement(Ns + "Triggers");
                if (Child(root, "RegistrationInfo") is { } info) info.AddAfterSelf(triggers); else root.AddFirst(triggers);
            }
            triggers.ReplaceNodes(ToTrigger(plan));
        }
        var principals = Child(root, "Principals");
        if (principals is null) (Child(root, "Triggers") ?? throw new InvalidOperationException("Die Beschreibung der Aufgabe ist unvollständig.")).AddAfterSelf(principals = new XElement(Ns + "Principals"));
        if (plan.User != TaskUsers.Keep)
        {
            var old = principals.Elements().FirstOrDefault();
            var next = new XElement(Ns + "Principal", new XAttribute("id", (string?)old?.Attribute("id") ?? "Author"));
            if (plan.User == TaskUsers.System) next.Add(new XElement(Ns + "UserId", SystemSid), new XElement(Ns + "RunLevel", "HighestAvailable"));
            else if (plan.User == TaskUsers.SignedIn) next.Add(new XElement(Ns + "GroupId", UsersSid), new XElement(Ns + "RunLevel", "LeastPrivilege"));
            else next.Add(new XElement(Ns + "UserId", plan.User), new XElement(Ns + "LogonType", "InteractiveToken"), new XElement(Ns + "RunLevel", "LeastPrivilege"));
            principals.ReplaceNodes(next);
        }
        var principal = principals.Elements().FirstOrDefault();
        return principal is null ? 0 : Value(principal, "GroupId") is not null ? Group : Value(principal, "UserId") is SystemSid or "S-1-5-19" or "S-1-5-20" or "SYSTEM" ? ServiceAccount
            : Value(principal, "LogonType") == "S4U" ? S4U : InteractiveToken;
    }

    private static XElement? ToTrigger(TaskPlanDto plan)
    {
        var enabled = new XElement(Ns + "Enabled", "true");
        // Ohne Zeitzone: Windows rechnet dann mit der Ortszeit, auch nach der Zeitumstellung.
        XElement Start(string date) => new(Ns + "StartBoundary", $"{date}T{plan.Time ?? "00:00"}:00");
        const string Past = "2026-01-01";
        XElement Calendar(params object[] schedule) => new(Ns + "CalendarTrigger", Start(Past), enabled, schedule);
        return plan.Kind switch
        {
            TaskKinds.Manual => null,
            TaskKinds.Boot => new(Ns + "BootTrigger", enabled),
            TaskKinds.Logon => new(Ns + "LogonTrigger", enabled),
            TaskKinds.Once => new(Ns + "TimeTrigger", Start(plan.Date!), enabled),
            TaskKinds.Interval => new(Ns + "TimeTrigger", new XElement(Ns + "Repetition", new XElement(Ns + "Interval", XmlConvert.ToString(TimeSpan.FromMinutes(plan.Minutes))), new XElement(Ns + "StopAtDurationEnd", "false")), Start(Past), enabled),
            TaskKinds.Daily => Calendar(new XElement(Ns + "ScheduleByDay", new XElement(Ns + "DaysInterval", 1))),
            TaskKinds.Weekly => Calendar(new XElement(Ns + "ScheduleByWeek", new XElement(Ns + "DaysOfWeek", plan.Weekdays!.Select(d => new XElement(Ns + Days[d - 1].En))), new XElement(Ns + "WeeksInterval", 1))),
            TaskKinds.Monthly => Calendar(new XElement(Ns + "ScheduleByMonth", new XElement(Ns + "DaysOfMonth", plan.Days!.Select(d => new XElement(Ns + "Day", d))), new XElement(Ns + "Months", Months.Select(m => new XElement(Ns + m))))),
            _ => throw new ArgumentException("Unbekannter Zeitplan."),
        };
    }
}
