using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions.Autostart;

/// <summary>
/// Linux: Timer von systemd, cron (System, Benutzer und die Ordner cron.daily und Verwandte) und der Autostart grafischer Oberflächen.
/// Dienste stehen im Reiter „Dienste“ und fehlen hier.
/// </summary>
internal static partial class LinuxAutostart
{
    [GeneratedRegex(@"^[a-z_][a-z0-9_.-]{0,63}\$?$", RegexOptions.IgnoreCase)] private static partial Regex UserName();
    [GeneratedRegex(@"[A-Z][a-z]{2} (\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}) UTC")] private static partial Regex Stamp();

    private static bool HasSystemd => Directory.Exists("/run/systemd/system");

    public static async Task<List<AutostartItem>> ReadAsync(List<string> notes)
    {
        var items = new List<AutostartItem>();
        if (HasSystemd) await AutostartActions.PartAsync("Timer von systemd", notes, async () => items.AddRange(await TimersAsync()));
        await AutostartActions.PartAsync("Cron", notes, () => { Cron(items, notes); return Task.CompletedTask; });
        await AutostartActions.PartAsync("Autostart der Oberfläche", notes, () => { Desktop(items); return Task.CompletedTask; });
        return items;
    }

    // ---- systemd ----
    internal sealed record Timer(string Unit, DateTimeOffset? Next, DateTimeOffset? Last, string Activates);

    /// <summary>„systemctl list-timers --all“ in UTC. Die Spalten LEFT und PASSED sind je nach Sprache und Version verschieden, deshalb zählen nur Zeitpunkte und die letzten beiden Spalten.</summary>
    internal static List<Timer> ParseTimers(string output)
    {
        var timers = new List<Timer>();
        foreach (var line in output.Split('\n').Select(l => l.Trim()))
        {
            var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length < 3 || !columns[^2].EndsWith(".timer", StringComparison.Ordinal)) continue;
            var times = Stamp().Matches(line).Select(m => DateTimeOffset.ParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)).ToList();
            var none = columns[0] is "-" or "n/a";
            timers.Add(new(columns[^2], none ? null : times.FirstOrDefault() is { Year: > 1 } n ? n : null, times.ElementAtOrDefault(none ? 0 : 1) is { Year: > 1 } l ? l : null, columns[^1]));
        }
        return timers;
    }

    /// <summary>Blöcke aus „systemctl show“ nach ihrer Id. Mehrfach genannte Eigenschaften werden aneinandergehängt.</summary>
    internal static Dictionary<string, Dictionary<string, string>> ParseShow(string output)
    {
        var units = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var block in output.Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in block.Split('\n'))
                if (line.IndexOf('=') is > 0 and var i)
                {
                    var (key, value) = (line[..i], line[(i + 1)..]);
                    values[key] = values.TryGetValue(key, out var before) ? before + "\n" + value : value;
                }
            if (values.TryGetValue("Id", out var id)) units[id] = values;
        }
        return units;
    }

    internal static async Task<List<AutostartItem>> TimersAsync()
    {
        var known = ParseTimers(await SystemctlAsync("list-timers", "--all", "--no-pager", "--no-legend")).ToDictionary(t => t.Unit, StringComparer.Ordinal);
        // Ausgeschaltete Timer sind nicht geladen und stehen nur unter den Dateien.
        var files = (await SystemctlAsync("list-unit-files", "--type=timer", "--no-pager", "--no-legend")).Split('\n').Select(l => l.Trim().Split(' ')[0]).Where(u => u.EndsWith(".timer", StringComparison.Ordinal) && !u.Contains("@.")).ToList();
        var units = known.Keys.Union(files).Where(u => u[0] != '-').ToArray();
        if (units.Length == 0) return [];
        var timers = ParseShow(await SystemctlAsync(["show", "--no-pager", "-p", "Id,Description,UnitFileState,ActiveState,FragmentPath,Unit,TimersCalendar,TimersMonotonic", "--", .. units]));
        var services = timers.Values.Select(t => t.GetValueOrDefault("Unit") ?? "").Where(u => u.Length > 0 && u[0] != '-').Distinct().ToArray();
        var states = services.Length == 0 ? [] : ParseShow(await SystemctlAsync(["show", "--no-pager", "-p", "Id,ActiveState,Result,ExecMainStatus,ExecStart,User", "--", .. services]));
        return timers.Select(t => ToTimer(t.Key, t.Value, known.GetValueOrDefault(t.Key), states)).ToList();
    }

    internal static AutostartItem ToTimer(string unit, Dictionary<string, string> timer, Timer? times, Dictionary<string, Dictionary<string, string>> services)
    {
        var target = timer.GetValueOrDefault("Unit") is { Length: > 0 } u ? u : times?.Activates ?? unit[..^".timer".Length] + ".service";
        var service = services.GetValueOrDefault(target);
        var file = timer.GetValueOrDefault("UnitFileState") ?? "";
        var active = timer.GetValueOrDefault("ActiveState") == "active";
        var result = service?.GetValueOrDefault("Result") ?? "";
        var failed = service is not null && times?.Last is not null && result.Length > 0 && result != "success";
        var path = timer.GetValueOrDefault("FragmentPath");
        var fixedState = file is not ("enabled" or "enabled-runtime" or "disabled");
        var plan = ReadPlan(unit, path);
        var entry = new AutostartEntryDto("timer|" + unit, true, "timer", plan?.Name ?? unit[..^".timer".Length], active || !fixedState && file != "disabled",
            AutostartActions.Text(plan?.Command ?? Argv(service?.GetValueOrDefault("ExecStart")) ?? target), AutostartActions.Text(service?.GetValueOrDefault("User"), 64) ?? "root", AutostartActions.Text(path), Schedule(timer),
            times?.Next, times?.Last, times?.Last is null ? null : failed ? $"Fehlgeschlagen ({result}{(service!.GetValueOrDefault("ExecMainStatus") is { Length: > 0 } c and not "0" ? $", Code {c}" : "")})" : result == "success" ? "Erfolgreich" : null, failed,
            service?.GetValueOrDefault("ActiveState") is "active" or "activating", System: path?.StartsWith("/etc/", StringComparison.Ordinal) != true,
            Note: file == "masked" ? "Dieser Timer ist gesperrt (masked)." : fixedState ? "Dieser Timer lässt sich nicht einzeln ein- oder ausschalten." : plan is null && path == $"{UnitFolder}/{unit}" ? "Bearbeiten geht nur bei Timern, die Bastion angelegt hat." : null, Description: AutostartActions.Text(timer.GetValueOrDefault("Description")));
        return new(entry, fixedState ? null : async on => await SystemctlAsync(on ? "enable" : "disable", "--now", "--", unit),
            file == "masked" ? null : async () => await SystemctlAsync("start", "--no-block", "--", target),
            DeleteTimer(unit, path, plan is not null), plan is null ? null : () => Task.FromResult(plan), plan is null ? null : next => EditTimerAsync(unit, plan, next, entry.Enabled));
    }

    [GeneratedRegex(@"argv\[\]=(.*?) ;")] private static partial Regex ArgvPattern();
    private static string? Argv(string? exec) => exec is not null && ArgvPattern().Match(exec) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"(On\w+)=(.*?) ;")] private static partial Regex Rule();

    internal static string Schedule(Dictionary<string, string> timer)
    {
        var rules = Rule().Matches((timer.GetValueOrDefault("TimersCalendar") ?? "") + "\n" + (timer.GetValueOrDefault("TimersMonotonic") ?? "")).Select(m => m.Groups[1].Value switch
        {
            "OnCalendar" => Calendar(m.Groups[2].Value),
            "OnBootUSec" or "OnStartupUSec" or "OnActiveUSec" => $"{Span(m.Groups[2].Value)} nach dem Start",
            "OnUnitActiveUSec" or "OnUnitInactiveUSec" => $"Alle {Span(m.Groups[2].Value)}",
            _ => m.Groups[2].Value,
        }).Distinct().ToList();
        return rules.Count == 0 ? "Zeitplan unbekannt" : AutostartActions.Clip(string.Join("; ", rules));
    }

    private static string Span(string text) => Regex.Replace(text, @"(\d+)([a-z]+)", m => $"{m.Groups[1].Value} {m.Groups[2].Value switch { "min" => "min", "s" => "s", "h" => "h", "d" => m.Groups[1].Value == "1" ? "Tag" : "Tage", "w" => m.Groups[1].Value == "1" ? "Woche" : "Wochen", var x => x }}");

    [GeneratedRegex(@"^(?:([A-Z][a-z]{2}(?:(?:,|\.\.)[A-Z][a-z]{2})*) )?\*-\*-(\*|\d{2}(?:,\d{2})*) (\*|\d{2}(?:,\d{2})*|00/\d+):(\d{2}(?:/\d+)?):00$")] private static partial Regex Simple();
    private static readonly Dictionary<string, string> Days = new() { ["Mon"] = "Mo", ["Tue"] = "Di", ["Wed"] = "Mi", ["Thu"] = "Do", ["Fri"] = "Fr", ["Sat"] = "Sa", ["Sun"] = "So" };

    internal static string Calendar(string text)
    {
        if (Simple().Match(text) is not { Success: true } m) return text;
        var (day, date, hour, minute) = (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value);
        var plain = day.Length == 0 && date == "*";
        if (minute.StartsWith("00/", StringComparison.Ordinal)) return hour == "*" && plain ? minute == "00/1" ? "Jede Minute" : $"Alle {minute[3..]} Minuten" : text;
        if (hour == "*") return !plain || minute.Contains('/') ? text : minute == "00" ? "Stündlich" : $"Stündlich, Minute {int.Parse(minute)}";
        if (hour.StartsWith("00/", StringComparison.Ordinal)) return !plain || minute.Contains('/') ? text : hour == "00/1" ? "Stündlich" : $"Alle {hour[3..]} Stunden" + (minute == "00" ? "" : $", Minute {int.Parse(minute)}");
        if (minute.Contains('/')) return text;
        var time = "um " + string.Join(", ", hour.Split(',').Select(h => $"{h}:{minute}"));
        if (day.Length > 0) return date != "*" ? text : day is "Mon..Fri" ? $"Mo–Fr {time}" : $"Wöchentlich: {string.Join(", ", day.Split(',').Select(d => string.Join("–", d.Split("..").Select(x => Days.GetValueOrDefault(x, x)))))} {time}";
        return date == "*" ? $"Täglich {time}" : $"Monatlich am {string.Join(", ", date.Split(',').Select(d => $"{int.Parse(d)}."))} {time}";
    }

    private static async Task<string> SystemctlAsync(params string[] args)
    {
        var psi = new ProcessStartInfo("systemctl") { Environment = { ["LC_ALL"] = "C", ["TZ"] = "UTC" } };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return await RunAsync(psi);
    }

    /// <summary>Startet ein Programm und wartet höchstens 30 Sekunden.</summary>
    private static async Task<string> RunAsync(ProcessStartInfo psi)
    {
        (psi.UseShellExecute, psi.RedirectStandardOutput, psi.RedirectStandardError) = (false, true, true);
        using var p = VerboseLog.Start(psi) ?? throw new InvalidOperationException($"{psi.FileName} ließ sich nicht starten.");
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { p.Kill(true); throw new TimeoutException($"{psi.FileName} hat nicht rechtzeitig geantwortet."); }
        if (p.ExitCode != 0) throw new InvalidOperationException(AutostartActions.Text(await error, 300) ?? $"{psi.FileName} meldet Fehler {p.ExitCode}.");
        return await output;
    }

    // ---- cron ----
    internal static readonly string[] Spools = ["/var/spool/cron/crontabs", "/var/spool/cron", "/var/spool/cron/tabs"];

    private static void Cron(List<AutostartItem> items, List<string> notes)
    {
        foreach (var file in new[] { "/etc/crontab" }.Concat(Files("/etc/cron.d")))
            Table(items, notes, file, owner: null);
        foreach (var file in Spools.SelectMany(Files).Where(f => UserName().IsMatch(Path.GetFileName(f))))
            Table(items, notes, file, Path.GetFileName(file));
        foreach (var (dir, when) in new[] { ("hourly", "Stündlich"), ("daily", "Täglich"), ("weekly", "Wöchentlich"), ("monthly", "Monatlich") })
            foreach (var file in Files($"/etc/cron.{dir}"))
            {
                if (!OperatingSystem.IsLinux()) continue;
                var name = Path.GetFileName(file);
                // Dateien mit Punkt im Namen übergeht run-parts.
                if (name.Contains('.')) continue;
                var on = (File.GetUnixFileMode(file) & UnixFileMode.UserExecute) != 0;
                items.Add(new(new AutostartEntryDto($"crondir|{file}", true, "crondir", name, on, file, "root", $"/etc/cron.{dir}", when, System: true),
                    value => { SetExecutable(file, value); return Task.CompletedTask; }, on ? () => StartAsync("root", [file], null) : null, () => { File.Delete(file); return Task.CompletedTask; }));
            }
    }

    internal static IEnumerable<string> Files(string dir)
    {
        if (!Directory.Exists(dir)) return [];
        try { return Directory.GetFiles(dir).Where(f => Path.GetFileName(f)[0] != '.' && !f.EndsWith(".placeholder", StringComparison.Ordinal)).Order(StringComparer.Ordinal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static void SetExecutable(string file, bool on)
    {
        if (!OperatingSystem.IsLinux()) return;
        const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        var mode = File.GetUnixFileMode(file);
        File.SetUnixFileMode(file, on ? mode | Execute : mode & ~Execute);
    }

    /// <param name="owner">Benutzer der Tabelle; null = Datei des Systems, dort steht er in jeder Zeile.</param>
    private static void Table(List<AutostartItem> items, List<string> notes, string file, string? owner)
    {
        string text;
        try
        {
            if (new FileInfo(file) is not { Exists: true, Length: < 1024 * 1024 }) return;
            text = File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Platform.Gaps.Note(); notes.Add($"{file}: {ex.Message}"); return; }
        var given = CronName(file, text);
        foreach (var job in CronTable.Parse(text, withUser: owner is null).DistinctBy(j => j.Line))
        {
            var user = owner ?? job.User!;
            var command = CronTable.ShellCommand(job.Command);
            var system = owner is null && !file.StartsWith("/etc/cron.d/", StringComparison.Ordinal) && job.Command.Contains("run-parts", StringComparison.Ordinal);
            items.Add(new(new AutostartEntryDto($"cron|{file}|{job.Line}", true, "cron", given ?? AutostartActions.Clip(Title(job.Command), 120), job.Enabled, AutostartActions.Text(job.Command), user, file, CronTable.Describe(job.When),
                    System: system, Note: command is null ? "Der Befehl bekommt seine Eingabe aus der Cron-Zeile (%), Bastion startet ihn deshalb nicht." : null),
                on => SwitchAsync(file, owner, job.Line, on), command is null || !UserName().IsMatch(user) ? null : () => StartAsync(user, ["/bin/sh", "-c", command], job.Environment),
                () => DeleteCronAsync(file, owner, job), command is null ? null : () => Task.FromResult(CronPlan(given ?? Title(job.Command), job.When, command, user)), command is null ? null : plan => EditCronAsync(file, owner, job, plan)));
        }
    }

    /// <summary>Kurzer Name aus dem Befehl: das erste Programm ohne Pfad und ohne vorangestellte Prüfung.</summary>
    internal static string Title(string command)
    {
        var part = command.Split(["&&", "||", ";"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => Regex.Replace(p, @"^((if|then|do|!)\s+)+", "")).FirstOrDefault(p => !p.StartsWith('[') && !p.StartsWith("test ", StringComparison.Ordinal) && !p.StartsWith("cd ", StringComparison.Ordinal)) ?? command;
        var words = part.Trim('(', ')', '{', '}', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries).SkipWhile(w => w is "root" or "nice" or "ionice" or "sudo" or "exec" or "command" or "-v" or "env" || w.Contains('=')).ToList();
        if (words.Count == 0) return command;
        var name = Path.GetFileName(words[0].Trim('"', '\''));
        return name is "sh" or "bash" or "python3" or "python" or "perl" or "php" or "node" && words.Skip(1).FirstOrDefault(w => w[0] != '-') is { } script ? $"{name} {Path.GetFileName(script)}" : name.Length > 0 ? name : command;
    }

    internal static Task SwitchAsync(string file, string? owner, string line, bool on) => ChangeCronAsync(file, owner, text => CronTable.Switch(text, line, on));

    /// <param name="change">Liefert den neuen Inhalt oder null, wenn die Zeile fehlt.</param>
    internal static async Task ChangeCronAsync(string file, string? owner, Func<string, string?> change)
    {
        // Auf dem Mac gibt es nur die Tabellen der Benutzer.
        if (OperatingSystem.IsWindows() || !OperatingSystem.IsLinux() && owner is null) return;
        if (new FileInfo(file).LinkTarget is not null) throw new InvalidOperationException($"{file} ist eine Verknüpfung, Bastion ändert sie nicht.");
        var text = change(File.Exists(file) ? await File.ReadAllTextAsync(file) : "") ?? throw new InvalidOperationException("Die Zeile hat sich inzwischen geändert. Bitte neu abfragen.");
        if (owner is null) { await ReplaceAsync(file, text); return; }
        // Tabellen von Benutzern nur über crontab: Es prüft den Inhalt, setzt die Rechte und sagt cron Bescheid.
        var folder = Directory.CreateTempSubdirectory("bastion-cron-");
        try
        {
            var draft = Path.Combine(folder.FullName, "crontab");
            await File.WriteAllTextAsync(draft, CronTable.WithoutHead(text));
            var psi = new ProcessStartInfo("crontab");
            foreach (var a in new[] { "-u", owner, draft }) psi.ArgumentList.Add(a);
            await RunAsync(psi);
        }
        finally { folder.Delete(true); }
    }

    /// <summary>Als eigene Einheit von systemd, damit der Befehl einen Neustart des Agents überlebt. Ohne systemd als Prozess daneben.</summary>
    internal static async Task StartAsync(string user, string[] command, IReadOnlyDictionary<string, string>? environment)
    {
        var home = Home(user);
        var env = new Dictionary<string, string> { ["PATH"] = "/usr/local/sbin:/usr/local/bin:/sbin:/bin:/usr/sbin:/usr/bin", ["HOME"] = home, ["LOGNAME"] = user, ["USER"] = user, ["SHELL"] = "/bin/sh" };
        foreach (var (key, value) in environment ?? new Dictionary<string, string>()) if (key is not ("LOGNAME" or "USER")) env[key] = value;
        if (HasSystemd)
        {
            var psi = new ProcessStartInfo("systemd-run");
            foreach (var a in new[] { "--quiet", "--collect", "--no-block", $"--uid={user}", $"--working-directory={home}", $"--description=Bastion: {command[^1].Replace('\n', ' ')}" }) psi.ArgumentList.Add(a);
            foreach (var (key, value) in env) psi.ArgumentList.Add($"--setenv={key}={value}");
            psi.ArgumentList.Add("--");
            // systemd ersetzt $NAME selbst, das soll erst die Shell tun.
            foreach (var a in command) psi.ArgumentList.Add(a.Replace("$", "$$"));
            await RunAsync(psi);
            return;
        }
        var direct = new ProcessStartInfo("runuser") { UseShellExecute = false, WorkingDirectory = Directory.Exists(home) ? home : "/" };
        foreach (var a in new[] { "-u", user, "--" }.Concat(command)) direct.ArgumentList.Add(a);
        foreach (var (key, value) in env) direct.Environment[key] = value;
        using var p = VerboseLog.Start(direct) ?? throw new Win32Exception("runuser ließ sich nicht starten.");
    }

    internal static List<(string Name, int Uid, string Home)> People()
        => File.ReadLines("/etc/passwd").Select(l => l.Split(':')).Where(f => f.Length >= 7 && int.TryParse(f[2], out _) && UserName().IsMatch(f[0])).Select(f => (f[0], int.Parse(f[2]), f[5])).ToList();

    private static string Home(string user) => People().FirstOrDefault(p => p.Name == user).Home is { Length: > 0 } home && Directory.Exists(home) ? home : "/";

    // ---- Autostart der grafischen Oberfläche ----
    private static void Desktop(List<AutostartItem> items)
    {
        foreach (var file in Files("/etc/xdg/autostart")) Add(file, null);
        foreach (var (name, _, home) in People().Where(p => p.Uid is >= 1000 and < 60000))
            foreach (var file in Files(Path.Combine(home, ".config/autostart"))) Add(file, name);

        void Add(string file, string? user)
        {
            // Im Ordner eines Benutzers könnte eine Verknüpfung auf beliebige Dateien zeigen.
            if (!file.EndsWith(".desktop", StringComparison.Ordinal) || new FileInfo(file) is not { LinkTarget: null, Length: < 256 * 1024 }) return;
            string[] lines;
            try { lines = File.ReadAllLines(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            var values = DesktopEntry(lines);
            if (values.GetValueOrDefault("Exec") is not { Length: > 0 } command) return;
            var name = values.GetValueOrDefault("Name[de]") ?? values.GetValueOrDefault("Name") ?? Path.GetFileNameWithoutExtension(file);
            items.Add(new(new AutostartEntryDto($"desktop|{file}", false, "desktop", AutostartActions.Clip(name, 200), values.GetValueOrDefault("Hidden") != "true" && values.GetValueOrDefault("X-GNOME-Autostart-enabled") != "false",
                AutostartActions.Text(command), user, AutostartActions.Text(file), "Bei der Anmeldung", System: user is null, Description: AutostartActions.Text(values.GetValueOrDefault("Comment[de]") ?? values.GetValueOrDefault("Comment"))),
                on => SetHiddenAsync(file, user, !on), Delete: () => DeleteDesktopAsync(file, user)));
        }
    }

    internal static Dictionary<string, string> DesktopEntry(IEnumerable<string> lines)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var inside = false;
        foreach (var line in lines.Select(l => l.Trim()))
        {
            if (line.StartsWith('[')) { inside = line == "[Desktop Entry]"; continue; }
            if (inside && line.IndexOf('=') is > 0 and var i) values.TryAdd(line[..i].Trim(), line[(i + 1)..].Trim());
        }
        return values;
    }

    /// <summary>Dateien eines Benutzers ändert er selbst: Als root könnte er den Agent sonst über eine Verknüpfung woandershin schreiben lassen.</summary>
    private static async Task SetHiddenAsync(string file, string? user, bool hidden)
    {
        List<string> command = ["sed", "-i", "-e", "/^Hidden=/d", "-e", "/^X-GNOME-Autostart-enabled=/d"];
        if (hidden) command.AddRange(["-e", @"/^\[Desktop Entry\]/a Hidden=true"]);
        command.AddRange(["--", file]);
        if (user is not null) command.InsertRange(0, ["runuser", "-u", user, "--"]);
        var psi = new ProcessStartInfo(command[0]);
        foreach (var a in command.Skip(1)) psi.ArgumentList.Add(a);
        await RunAsync(psi);
    }
}
