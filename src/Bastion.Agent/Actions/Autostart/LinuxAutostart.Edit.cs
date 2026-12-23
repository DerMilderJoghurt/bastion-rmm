using System.Globalization;
using System.Text;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions.Autostart;

/// <summary>
/// Anlegen, Bearbeiten und Löschen (ab 0.72.0). Neue Aufgaben werden Timer von systemd, weil es dort ein Ergebnis und den nächsten Lauf gibt,
/// ohne systemd eine Datei in /etc/cron.d. Bearbeiten lassen sich Zeilen aus cron und die Timer, die Bastion angelegt hat.
/// </summary>
internal static partial class LinuxAutostart
{
    private const string UnitFolder = "/etc/systemd/system", CronFolder = "/etc/cron.d", Prefix = "bastion-task-", CronHead = "# Angelegt mit Bastion RMM: ";
    private const UnixFileMode PlainFile = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    // ---- Beschreibung der Aufgabe in der Datei ----
    /// <summary>
    /// Bastion schreibt die Angaben des Dialogs in die erste Zeile. Beim Lesen gelten sie nur, wenn die Datei sonst genau so aussieht, wie
    /// Bastion sie schreiben würde. Wer sie von Hand ändert, behält seine Fassung.
    /// </summary>
    internal static string Encode(TaskPlanDto plan) => Convert.ToBase64String(Encoding.UTF8.GetBytes(plan.ToJson()));

    internal static TaskPlanDto? Decode(string text, string marker, Func<TaskPlanDto, string> write)
    {
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return null;
        start += marker.Length;
        var end = text.IndexOfAny([' ', '\n'], start);
        if (end < 0) return null;
        try { return TaskPlanDto.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(text[start..end]))) is { } plan && write(plan) == text ? plan : null; }
        catch (FormatException) { return null; }
    }

    private const string UnitMarker = "# Angelegt mit Bastion RMM ";

    internal static string TimerUnit(TaskPlanDto plan)
    {
        var rules = OnCalendar(plan);
        return $"{UnitMarker}{Encode(plan)}\n[Unit]\nDescription={UnitText(plan.Name)}\n\n[Timer]\n{rules}\n\n[Install]\nWantedBy=timers.target\n";
    }

    internal static string ServiceUnit(TaskPlanDto plan)
    {
        var user = plan.User == TaskUsers.System ? "" : $"User={plan.User}\n";
        // systemd ersetzt % und $ selbst, das soll erst die Shell tun.
        var command = plan.Command!.Replace(@"\", @"\\").Replace("\"", "\\\"").Replace("%", "%%").Replace("$", "$$");
        return $"# Angelegt mit Bastion RMM\n[Unit]\nDescription={UnitText(plan.Name)}\n\n[Service]\nType=oneshot\n{user}ExecStart=/bin/sh -c \"{command}\"\n";
    }

    private static string UnitText(string text) => text.Replace("%", "%%");
    private static readonly string[] UnitDays = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    internal static string OnCalendar(TaskPlanDto plan)
    {
        const string Catch = "\nPersistent=true";
        return plan.Kind switch
        {
            TaskKinds.Boot => "OnBootSec=1min",
            TaskKinds.Once => $"OnCalendar={plan.Date} {plan.Time}:00{Catch}",
            TaskKinds.Daily => $"OnCalendar=*-*-* {plan.Time}:00{Catch}",
            TaskKinds.Weekly => $"OnCalendar={string.Join(',', plan.Weekdays!.Select(d => UnitDays[d - 1]))} *-*-* {plan.Time}:00{Catch}",
            TaskKinds.Monthly => $"OnCalendar=*-*-{string.Join(',', plan.Days!.Select(d => d.ToString("00", CultureInfo.InvariantCulture)))} {plan.Time}:00{Catch}",
            TaskKinds.Interval when plan.Minutes < 60 && 60 % plan.Minutes == 0 => $"OnCalendar=*:0/{plan.Minutes}",
            TaskKinds.Interval when plan.Minutes % 60 == 0 && 1440 % plan.Minutes == 0 => $"OnCalendar=*-*-* 0/{plan.Minutes / 60}:00:00",
            TaskKinds.Interval => $"OnActiveSec={plan.Minutes}min\nOnUnitActiveSec={plan.Minutes}min",
            _ => throw new InvalidOperationException("Diesen Zeitplan gibt es unter Linux nicht."),
        };
    }

    // ---- Anlegen ----
    public static async Task CreateAsync(TaskPlanDto plan)
    {
        if (plan.User != TaskUsers.System && People().All(p => p.Name != plan.User)) throw new InvalidOperationException($"Den Benutzer „{plan.User}“ kennt das Gerät nicht.");
        var slug = AutostartActions.Slug(plan.Name);
        if (HasSystemd)
        {
            var unit = Prefix + slug;
            if (File.Exists($"{UnitFolder}/{unit}.timer") || File.Exists($"{UnitFolder}/{unit}.service")) throw new InvalidOperationException($"Eine Aufgabe mit dem Namen „{plan.Name}“ gibt es schon.");
            try { await WriteUnitsAsync(unit, plan); await SystemctlAsync("enable", "--now", "--", unit + ".timer"); }
            catch
            {
                File.Delete($"{UnitFolder}/{unit}.timer");
                File.Delete($"{UnitFolder}/{unit}.service");
                throw;
            }
            return;
        }
        if (!Directory.Exists(CronFolder)) throw new InvalidOperationException("Auf diesem Gerät gibt es weder systemd noch cron.");
        var file = $"{CronFolder}/{Prefix}{slug}";
        if (File.Exists(file)) throw new InvalidOperationException($"Eine Aufgabe mit dem Namen „{plan.Name}“ gibt es schon.");
        await ReplaceAsync(file, $"{CronHead}{plan.Name}\n{CronLine(plan, plan.User == TaskUsers.System ? "root" : plan.User)}\n");
    }

    private static async Task WriteUnitsAsync(string unit, TaskPlanDto plan)
    {
        await ReplaceAsync($"{UnitFolder}/{unit}.service", ServiceUnit(plan));
        await ReplaceAsync($"{UnitFolder}/{unit}.timer", TimerUnit(plan));
        await SystemctlAsync("daemon-reload");
    }

    /// <summary>Dateien mit Punkt am Anfang übergehen cron und systemd, die halbfertige Datei gilt also nie.</summary>
    private static async Task ReplaceAsync(string file, string text)
    {
        if (!OperatingSystem.IsLinux()) return;
        var next = Path.Combine(Path.GetDirectoryName(file)!, $".{Path.GetFileName(file)}.bastion");
        await File.WriteAllTextAsync(next, text);
        File.SetUnixFileMode(next, File.Exists(file) ? File.GetUnixFileMode(file) : PlainFile);
        File.Move(next, file, overwrite: true);
    }

    // ---- Timer ----
    /// <summary>Aufgabe eines Timers, den Bastion angelegt und seither niemand von Hand geändert hat.</summary>
    private static TaskPlanDto? ReadPlan(string unit, string? path)
    {
        var name = unit[..^".timer".Length];
        if (!name.StartsWith(Prefix, StringComparison.Ordinal) || path != $"{UnitFolder}/{unit}") return null;
        try { return Decode(File.ReadAllText(path), UnitMarker, TimerUnit) is { } plan && File.ReadAllText($"{UnitFolder}/{name}.service") == ServiceUnit(plan) ? plan : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static async Task EditTimerAsync(string unit, TaskPlanDto old, TaskPlanDto plan, bool enabled)
    {
        var next = plan with { Name = old.Name, Command = plan.Command ?? old.Command, User = plan.User == TaskUsers.Keep ? old.User : plan.User };
        if (next.Kind is TaskKinds.Keep or TaskKinds.Cron) next = next with { Kind = old.Kind, Time = old.Time, Date = old.Date, Minutes = old.Minutes, Weekdays = old.Weekdays, Days = old.Days, Cron = null };
        if (next.User != TaskUsers.System && People().All(p => p.Name != next.User)) throw new InvalidOperationException($"Den Benutzer „{next.User}“ kennt das Gerät nicht.");
        await WriteUnitsAsync(unit[..^".timer".Length], next);
        if (!enabled) return;
        // Sonst holt „Persistent“ einen Lauf nach, den es mit dem alten Zeitplan nie gab.
        var stamp = $"/var/lib/systemd/timers/stamp-{unit}";
        if (File.Exists(stamp)) File.SetLastWriteTimeUtc(stamp, DateTime.UtcNow);
        await SystemctlAsync("restart", "--", unit);
    }

    /// <summary>Nur Timer unter /etc. Was ein Paket mitbringt, käme mit dem nächsten Update zurück und lässt sich ausschalten.</summary>
    private static Func<Task>? DeleteTimer(string unit, string? path, bool own)
    {
        if (path != $"{UnitFolder}/{unit}" || new FileInfo(path).LinkTarget is not null) return null;
        return async () =>
        {
            await SystemctlAsync("disable", "--now", "--", unit);
            File.Delete(path);
            // Der Dienst dazu kann auch anders gebraucht werden, deshalb geht nur der eigene mit.
            if (own) File.Delete($"{UnitFolder}/{unit[..^".timer".Length]}.service");
            File.Delete($"/var/lib/systemd/timers/stamp-{unit}");
            await SystemctlAsync("daemon-reload");
        };
    }

    // ---- cron ----
    internal static string CronLine(TaskPlanDto plan, string? user) => $"{CronWhen(plan)} {(user is null ? "" : user + " ")}{plan.Command!.Replace("%", @"\%")}";

    internal static string CronWhen(TaskPlanDto plan)
    {
        var parts = plan.Time?.Split(':').Select(int.Parse).ToArray() ?? [0, 0];
        var at = $"{parts[1]} {parts[0]}";
        return plan.Kind switch
        {
            TaskKinds.Cron => plan.Cron!,
            TaskKinds.Boot => "@reboot",
            TaskKinds.Daily => $"{at} * * *",
            TaskKinds.Weekly => $"{at} * * {string.Join(',', plan.Weekdays!.Select(d => d % 7).Order())}",
            TaskKinds.Monthly => $"{at} {string.Join(',', plan.Days!)} * *",
            TaskKinds.Interval when plan.Minutes == 1 => "* * * * *",
            TaskKinds.Interval when plan.Minutes < 60 && 60 % plan.Minutes == 0 => $"*/{plan.Minutes} * * * *",
            TaskKinds.Interval when plan.Minutes == 60 => "0 * * * *",
            TaskKinds.Interval when plan.Minutes == 1440 => "0 0 * * *",
            TaskKinds.Interval when plan.Minutes % 60 == 0 && 1440 % plan.Minutes == 0 => $"0 */{plan.Minutes / 60} * * *",
            _ => throw new InvalidOperationException("Diesen Zeitplan kennt cron nicht."),
        };
    }

    internal static TaskPlanDto CronPlan(string name, string when, string command, string user)
    {
        var plan = new TaskPlanDto(name, TaskKinds.Cron, command, User: user == "root" ? TaskUsers.System : user, Cron: when);
        if (when is "@reboot") return plan with { Kind = TaskKinds.Boot, Cron = null };
        var f = when.Split(' ');
        if (f.Length != 5 || f[3] != "*") return plan;
        foreach (var minutes in new[] { 1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30, 60, 120, 180, 240, 360, 480, 720 })
            if (CronWhen(plan with { Kind = TaskKinds.Interval, Minutes = minutes }) == when) return plan with { Kind = TaskKinds.Interval, Minutes = minutes, Cron = null };
        if (!int.TryParse(f[0], out var m) || !int.TryParse(f[1], out var h) || m is < 0 or > 59 || h is < 0 or > 23) return plan;
        var timed = plan with { Time = $"{h:00}:{m:00}", Cron = null };
        if (f[2] == "*" && f[4] == "*") return timed with { Kind = TaskKinds.Daily };
        if (f[2] == "*" && (f[4] == "1-5" ? "1,2,3,4,5" : f[4]).Split(',').Select(d => int.TryParse(d, out var n) && n is >= 0 and <= 7 ? n == 0 ? 7 : n : -1).ToList() is var week && !week.Contains(-1)) return timed with { Kind = TaskKinds.Weekly, Weekdays = week.Distinct().Order().ToList() };
        return f[4] == "*" && f[2].Split(',').Select(d => int.TryParse(d, out var n) && n is >= 1 and <= 31 ? n : -1).ToList() is var days && !days.Contains(-1) ? timed with { Kind = TaskKinds.Monthly, Days = days.Distinct().Order().ToList() } : plan;
    }

    private static async Task EditCronAsync(string file, string? owner, CronTable.Job job, TaskPlanDto plan)
    {
        var user = owner is not null ? null : plan.User switch { TaskUsers.System => "root", TaskUsers.Keep => job.User, var u => u };
        if (user is not null && user != job.User && People().All(p => p.Name != user)) throw new InvalidOperationException($"Den Benutzer „{user}“ kennt das Gerät nicht.");
        if (plan.Kind == TaskKinds.Keep) plan = plan with { Kind = TaskKinds.Cron, Cron = job.When };
        var command = plan.Command ?? throw new InvalidOperationException("Bitte einen Befehl angeben.");
        var line = CronLine(plan with { Command = command }, user);
        await ChangeCronAsync(file, owner, text => CronTable.Replace(text, job.Line, job.Enabled, line));
    }

    /// <summary>Eine Datei, die nur diese von Bastion angelegte Aufgabe enthält, geht als Ganzes.</summary>
    private static async Task DeleteCronAsync(string file, string? owner, CronTable.Job job)
    {
        if (owner is null && Path.GetFileName(file).StartsWith(Prefix, StringComparison.Ordinal) && CronTable.Parse(await File.ReadAllTextAsync(file), withUser: true).Count == 1) { File.Delete(file); return; }
        await ChangeCronAsync(file, owner, text => CronTable.Replace(text, job.Line, job.Enabled, null));
    }

    /// <summary>Der Name, den die Aufgabe beim Anlegen bekam.</summary>
    internal static string? CronName(string file, string text)
        => Path.GetFileName(file).StartsWith(Prefix, StringComparison.Ordinal) && text.StartsWith(CronHead, StringComparison.Ordinal) ? text[CronHead.Length..].Split('\n')[0].Trim() is { Length: > 0 } name ? name : null : null;

    // ---- Autostart der Oberfläche ----
    /// <summary>Dateien eines Benutzers löscht er selbst, siehe <see cref="SetHiddenAsync"/>.</summary>
    private static async Task DeleteDesktopAsync(string file, string? user)
    {
        List<string> command = ["rm", "--", file];
        if (user is not null) command.InsertRange(0, ["runuser", "-u", user, "--"]);
        var psi = new System.Diagnostics.ProcessStartInfo(command[0]);
        foreach (var a in command.Skip(1)) psi.ArgumentList.Add(a);
        await RunAsync(psi);
    }
}
