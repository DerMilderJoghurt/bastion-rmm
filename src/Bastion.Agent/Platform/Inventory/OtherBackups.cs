using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>Kurze Aufrufe der Befehlszeilen anderer Sicherungsprogramme (ab 0.102.0).</summary>
internal static partial class BackupTool
{
    internal sealed record Answer(int Code, string Output, string Error)
    {
        public string Text => Error.Length > 0 ? Error : Output;
    }

    public static Answer Run(string file, IEnumerable<string> args, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(file) };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = VerboseLog.Start(psi) ?? throw new InvalidOperationException($"{Path.GetFileName(file)} ließ sich nicht starten.");
        // Fragt ein Programm nach, soll es nicht ewig warten.
        p.StandardInput.Close();
        var (output, error) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        if (!p.WaitForExit(timeout ?? TimeSpan.FromSeconds(60)))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new TimeoutException($"{Path.GetFileName(file)} hat nicht rechtzeitig geantwortet.");
        }
        return new(p.ExitCode, Clean(output.GetAwaiter().GetResult()), Clean(error.GetAwaiter().GetResult()));
    }

    private static string Clean(string text) => (CleanText.Of(text) ?? "").Trim();

    /// <summary>Tabelle mit Überschrift: je Zeile Spalte → Wert. Ohne Überschrift gelten die übergebenen Namen.</summary>
    internal static List<Dictionary<string, string>> Table(string output, string? header = null, params string[] names)
    {
        var (list, keys) = (new List<Dictionary<string, string>>(), names);
        foreach (var line in output.Split('\n').Select(l => l.TrimEnd('\r', ' ')).Where(l => l.Trim().Length > 0))
        {
            var cells = line.Contains('\t') ? line.Split('\t') : Gaps().Split(line.Trim());
            if (cells.Length < 2) continue;
            if (header is not null && cells[0].Trim().Equals(header, StringComparison.OrdinalIgnoreCase)) { keys = [.. cells.Select(c => c.Trim())]; continue; }
            if (cells.All(c => c.Trim().All(x => x is '-' or '=' or '+'))) continue;
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < Math.Min(cells.Length, keys.Length); i++) row[keys[i]] = cells[i].Trim();
            list.Add(row);
        }
        return list;
    }

    private static readonly string[] Formats = ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm", "M/d/yyyy h:mm:ss tt", "M/d/yyyy H:mm:ss", "yyyy/MM/dd HH:mm:ss", "yyyy/MM/dd HH:mm"];
    /// <summary>Zeit in der Uhr des Geräts. Die Schreibweise hängt von Programm und Sprache ab.</summary>
    internal static DateTimeOffset? Time(string? text)
        => text is { Length: > 7 } && (DateTime.TryParseExact(text.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out at)) && at.Year is > 1980 and < 9000 ? new DateTimeOffset(at, TimeZoneInfo.Local.GetUtcOffset(at)).ToUniversalTime() : null;

    [GeneratedRegex(@"\s*\|\s*|\s{2,}")] private static partial Regex Gaps();
}

/// <summary>
/// Cove Data Protection von N-able (ab 0.102.0) über das mitgelieferte ClientTool.exe. Ein Auftrag ist bei Cove eine Datenquelle.
/// https://documentation.n-able.com/covedataprotection/USERGUIDE/documentation/Content/backup-manager/backup-manager-guide/command-line.htm
/// </summary>
internal static class CoveBackup
{
    private static string Tool => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Backup Manager", "ClientTool.exe");
    public static bool Installed => File.Exists(Tool);
    private static readonly string[] Columns = ["DSRC", "TYPE", "STATE", "FLAGS", "START", "END", "SELS", "SELC", "PROCS", "PROCC", "SENTS", "ERRC", "REMC"];

    internal static string Label(string source) => source.ToLowerInvariant() switch
    {
        "filesystem" => "Dateien und Ordner", "systemstate" => "Systemstatus", "mssql" or "vssmssql" => "SQL Server", "exchange" or "vssexchange" => "Exchange", "networkshares" => "Netzwerkfreigaben",
        "vmware" => "VMware", "hyperv" or "vsshyperv" => "Hyper-V", "mysql" => "MySQL", "oracle" => "Oracle", "vsssharepoint" or "sharepoint" => "SharePoint", _ => source,
    };

    public static List<BackupJob>? Jobs()
    {
        if (!Installed) return null;
        try
        {
            var answer = BackupTool.Run(Tool, ["control.session.list"]);
            if (answer.Code != 0) return [Broken(answer.Text)];
            return Build(answer.Output, Next(), Errors);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception) { return [Broken(ex.Message)]; }
    }

    private static BackupJob Broken(string text) => new(BackupAreas.Cove, null, "Alle Aufträge", null, "", "", [], Problem: text.Length > 0 ? text : "Cove hat nicht geantwortet.");

    /// <param name="errors">Meldungen zu einem Lauf, für die neuesten mit Fehlern.</param>
    internal static List<BackupJob> Build(string sessions, DateTimeOffset? next, Func<string, string, string?>? errors = null)
        => BackupTool.Table(sessions, "DSRC", Columns).Where(r => r.GetValueOrDefault("TYPE") is null or "" || r["TYPE"].Contains("Backup", StringComparison.OrdinalIgnoreCase)).GroupBy(r => r["DSRC"], StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var asked = 0;
            var runs = g.Select(r => (Row: r, Start: BackupTool.Time(r.GetValueOrDefault("START")))).Where(r => r.Start is not null).OrderByDescending(r => r.Start).Take(BackupAreas.RunsPerJob).Select(r =>
            {
                var state = r.Row.GetValueOrDefault("STATE") ?? "";
                var result = Result(state);
                long? Number(string key) => long.TryParse(r.Row.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
                var note = result is "warn" or "bad" && asked++ < 3 ? errors?.Invoke(g.Key, r.Row["START"]) : null;
                note ??= result switch { "bad" when state.Contains("Abort", StringComparison.OrdinalIgnoreCase) => "Der Lauf wurde abgebrochen.", "bad" or "warn" => Number("ERRC") is { } n ? $"{n} Fehler, Stand laut Cove: {state}" : $"Stand laut Cove: {state}", _ => null };
                return new BackupRun(r.Start!.Value, result is null ? null : BackupTool.Time(r.Row.GetValueOrDefault("END")), result, Size: Number("SENTS"), Percent: result is null && Number("SELS") is { } all && Number("PROCS") is { } done ? (int)Math.Clamp(done * 100.0 / all, 0, 99) : null, Note: note,
                    More: new BackupMore(Processed: Number("PROCS"), Sent: Number("SENTS")));
            }).ToList();
            return new BackupJob(BackupAreas.Cove, g.Key, Label(g.Key), "Datenquelle", "cove", "normal", runs, next, "Cove-Cloud", Stops: BackupAreas.StopNow);
        }).ToList();

    internal static string? Result(string state)
    {
        bool Has(string word) => state.Contains(word, StringComparison.OrdinalIgnoreCase);
        return Has("InProcess") || Has("InProgress") || Has("Running") || Has("Pending") ? null : Has("WithErrors") || Has("Warning") || Has("Partial") ? "warn" : Has("Completed") || Has("Success") ? "ok" : Has("Skipped") || state.Length == 0 ? "unknown" : "bad";
    }

    private static string? Errors(string source, string start)
    {
        try { return BackupTool.Run(Tool, ["control.session.error.list", "-datasource", source, "-no-header", "-limit", "5", "-time", start], TimeSpan.FromSeconds(20)) is { Code: 0 } a ? ErrorText(a.Output) : null; }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { return null; }
    }
    internal static string? ErrorText(string output)
    {
        var lines = BackupTool.Table(output, null, "DATETIME", "PATH", "CONTENT").Select(r => string.Join(": ", new[] { r.GetValueOrDefault("PATH"), r.GetValueOrDefault("CONTENT") }.Where(t => t is { Length: > 1 }))).Where(t => t.Length > 0).Distinct().Take(3).ToList();
        return lines.Count == 0 ? null : string.Join(" ", lines) is var all && all.Length > 600 ? all[..600] + " …" : all;
    }

    /// <summary>Nächster Termin aus dem Zeitplan: Uhrzeit und Wochentage der eingeschalteten Einträge.</summary>
    private static DateTimeOffset? Next()
    {
        try { return BackupTool.Run(Tool, ["control.schedule.list"], TimeSpan.FromSeconds(20)) is { Code: 0 } a ? Next(a.Output, DateTime.Now) : null; }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { return null; }
    }
    internal static DateTimeOffset? Next(string schedules, DateTime now)
    {
        DateTime? best = null;
        foreach (var r in BackupTool.Table(schedules, "ID", "ID", "ACTV", "NAME", "TIME", "DAYS", "DSRC", "PRESID", "POSTSID"))
        {
            if (r.GetValueOrDefault("ACTV") is not { } on || !(on.Equals("yes", StringComparison.OrdinalIgnoreCase) || on.Equals("true", StringComparison.OrdinalIgnoreCase) || on == "1") || !TimeOnly.TryParse(r.GetValueOrDefault("TIME"), CultureInfo.InvariantCulture, out var at)) continue;
            var days = r.GetValueOrDefault("DAYS") ?? "";
            for (var d = 0; d < 8; d++)
            {
                var day = now.Date.AddDays(d).Add(at.ToTimeSpan());
                if (day <= now || days.Any(char.IsLetter) && !days.Contains("all", StringComparison.OrdinalIgnoreCase) && !days.Contains(day.ToString("ddd", CultureInfo.InvariantCulture)[..2], StringComparison.OrdinalIgnoreCase)) continue;
                if (best is null || day < best) best = day;
                break;
            }
        }
        return best is { } next ? new DateTimeOffset(next, TimeZoneInfo.Local.GetUtcOffset(next)).ToUniversalTime() : null;
    }

    public static List<BackupProgress> Running() => !Installed ? [] : BackupTool.Run(Tool, ["control.session.list"], TimeSpan.FromSeconds(20)) is { Code: 0 } a
        ? Build(a.Output, null).Where(j => j.Runs.FirstOrDefault()?.Running == true).Select(j => new BackupProgress(j.Product, j.Id, j.Name, j.Runs[0].Percent)).ToList() : [];

    public static Task StartAsync(BackupStart order) => Task.Run(() => Must(BackupTool.Run(Tool, ["control.backup.start", "-datasource", Source(order.Id)])));
    /// <summary>Cove bricht immer alle laufenden Sicherungen ab, einzeln geht es nicht.</summary>
    public static Task StopAsync() => Task.Run(() => Must(BackupTool.Run(Tool, ["control.session.abort"])));

    private static string Source(string? id) => id is { Length: > 0 and < 40 } && id.All(char.IsAsciiLetterOrDigit) ? id : throw new InvalidOperationException("Diese Datenquelle kennt Cove nicht.");
    private static void Must(BackupTool.Answer a) { if (a.Code != 0) throw new InvalidOperationException(a.Text.Length > 0 ? a.Text : $"Cove hat den Auftrag nicht angenommen (Code {a.Code})."); }
}

/// <summary>
/// NAKIVO Backup &amp; Replication (ab 0.102.0) über cli.bat. Das Programm verlangt bei jedem Aufruf eine Anmeldung und nennt nur das letzte Ergebnis, keine Uhrzeit.
/// https://helpcenter.nakivo.com/display/NH/Available+Commands
/// </summary>
internal static class NakivoBackup
{
    private static string Tool => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NAKIVO Backup & Replication", "bin", "cli.bat");
    public static bool Installed => File.Exists(Tool);
    /// <summary>cli.bat läuft durch cmd.exe. Diese Zeichen hätten dort eine eigene Bedeutung.</summary>
    internal static bool Safe(string text) => text.Length is > 0 and <= 128 && !text.Any(c => char.IsControl(c) || c is '"' or '%' or '&' or '|' or '<' or '>' or '^' or '!' or '`');

    public static List<BackupJob>? Jobs()
    {
        if (!Installed || !OperatingSystem.IsWindows()) return null;
        try
        {
            if (LocalSecret.Load("nakivo") is null) return [new(BackupAreas.Nakivo, null, "Alle Aufträge", null, "", "", [], Problem: "NAKIVO gibt seine Aufträge nur nach einer Anmeldung heraus.", Fault: BackupAreas.FaultLogin)];
            var answer = Ask("--job-list");
            if (answer.Code != 0) return [new(BackupAreas.Nakivo, null, "Alle Aufträge", null, "", "", [], Problem: Reason(answer), Fault: Denied(answer) ? BackupAreas.FaultLogin : BackupAreas.FaultOther)];
            return Build(answer.Output);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException) { return [new(BackupAreas.Nakivo, null, "Alle Aufträge", null, "", "", [], Problem: ex.Message)]; }
    }

    /// <summary>Spalten laut Hersteller: Kennung, Name, Stand, letztes Ergebnis.</summary>
    internal static List<BackupJob> Build(string output) => BackupTool.Table(output, "Job ID", "Job ID", "Job name", "Current job status", "Job last run result").Where(r => long.TryParse(r.GetValueOrDefault("Job ID"), out _)).Select(r =>
    {
        var (state, last) = (r.Values.ElementAtOrDefault(2) ?? "", r.Values.ElementAtOrDefault(3) ?? "");
        bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
        var running = Has(state, "running") || Has(state, "progress");
        var result = Has(last, "success") && !Has(last, "unsuccess") ? "ok" : Has(last, "warn") || Has(last, "partial") ? "warn" : Has(last, "fail") || Has(last, "error") || Has(last, "stop") ? "bad" : null;
        return new BackupJob(BackupAreas.Nakivo, r["Job ID"], r.Values.ElementAtOrDefault(1) is { Length: > 0 } name ? name : $"Auftrag {r["Job ID"]}", null, "nakivo", "normal full", [], Enabled: !Has(state, "disabled"), Stops: BackupAreas.StopNow, Outcome: result, Busy: running,
            Note: result is "bad" or "warn" ? $"NAKIVO meldet nur das Ergebnis: {last}. Den Grund zeigt die Oberfläche von NAKIVO." : "NAKIVO nennt nur das letzte Ergebnis, keine Uhrzeit.");
    }).ToList();

    public static List<BackupProgress> Running()
    {
        if (!Installed || !OperatingSystem.IsWindows() || LocalSecret.Load("nakivo") is null) return [];
        return Ask("--job-list") is { Code: 0 } a ? Build(a.Output).Where(j => j.Busy).Select(j => new BackupProgress(j.Product, j.Id, j.Name, null)).ToList() : [];
    }

    [SupportedOSPlatform("windows")]
    public static Task StartAsync(BackupStart order) => Task.Run(() => Must(order.Mode == "full" ? Ask("--job-start", Id(order.Id), "--backup-type", "full", "--full-backup-mode", "active") : Ask("--job-start", Id(order.Id))));
    [SupportedOSPlatform("windows")]
    public static Task StopAsync(BackupStart order) => Task.Run(() => Must(Ask("--job-stop", Id(order.Id))));

    /// <summary>Erst prüfen, dann behalten.</summary>
    [SupportedOSPlatform("windows")]
    public static string Login(string? user, string? password)
    {
        if (!Installed) throw new InvalidOperationException("NAKIVO ist auf diesem Gerät nicht installiert.");
        if (user is not { Length: > 0 } && password is not { Length: > 0 }) { LocalSecret.Delete("nakivo"); return "Die Anmeldung für NAKIVO ist vom Gerät entfernt."; }
        if (user is null || password is null || !Safe(user) || !Safe(password)) throw new InvalidOperationException("Benutzername oder Kennwort enthält ein Zeichen, das die Befehlszeile von NAKIVO nicht verträgt (\" % & | < > ^ ! `). Lege in NAKIVO am besten einen eigenen Benutzer für Bastion an.");
        var answer = BackupTool.Run(Tool, ["--username", user, "--password", password, "--job-list"], TimeSpan.FromSeconds(90));
        if (answer.Code != 0) throw new InvalidOperationException(Reason(answer).Replace(password, "•••", StringComparison.Ordinal));
        LocalSecret.Save("nakivo", user + "\n" + password);
        return "NAKIVO hat die Anmeldung angenommen.";
    }

    [SupportedOSPlatform("windows")]
    private static BackupTool.Answer Ask(params string[] args)
    {
        var parts = (LocalSecret.Load("nakivo") ?? throw new InvalidOperationException("Für NAKIVO ist noch keine Anmeldung hinterlegt.")).Split('\n');
        if (parts.Length != 2 || !Safe(parts[0]) || !Safe(parts[1])) throw new InvalidOperationException("Die Anmeldung für NAKIVO ist nicht lesbar. Bitte neu hinterlegen.");
        var a = BackupTool.Run(Tool, ["--username", parts[0], "--password", parts[1], .. args], TimeSpan.FromSeconds(90));
        return a with { Output = a.Output.Replace(parts[1], "•••", StringComparison.Ordinal), Error = a.Error.Replace(parts[1], "•••", StringComparison.Ordinal) };
    }

    private static string Id(string? id) => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n.ToString(CultureInfo.InvariantCulture) : throw new InvalidOperationException("Diesen Auftrag kennt NAKIVO nicht.");
    private static bool Denied(BackupTool.Answer a) => new[] { "password", "login", "credential", "authenticat", "denied" }.Any(w => a.Text.Contains(w, StringComparison.OrdinalIgnoreCase));
    private static string Reason(BackupTool.Answer a) => Denied(a) ? "NAKIVO hat die Anmeldung abgelehnt." : a.Text.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() is { } line ? line.Length > 400 ? line[..400] : line : $"NAKIVO hat nicht geantwortet (Code {a.Code}).";
    private static void Must(BackupTool.Answer a) { if (a.Code != 0) throw new InvalidOperationException(Reason(a)); }
}

/// <summary>
/// Acronis Cyber Protect mit eigener Verwaltung (ab 0.102.0) über acrocmd.exe, nur lesen: Einen Befehl zum Starten eines Plans beschreibt Acronis nicht.
/// Die Ausgabe „raw“ ist durch Tabulatoren getrennt. https://www.acronis.com/en/support/documentation/AcronisCyberProtect_15_Command_Line_Reference/list-activities.html
/// </summary>
internal static class AcronisBackup
{
    internal const string NoStart = "Acronis bietet dafür keinen beschriebenen Befehl. Starten geht in der Acronis-Konsole.";
    private static string? Tool => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.SelectMany(f => new[] { "BackupClient", "Acronis" }.Select(d => Path.Combine(Environment.GetFolderPath(f), d, "CommandLineTool", "acrocmd.exe"))).FirstOrDefault(File.Exists);

    public static List<BackupJob>? Jobs()
    {
        if (Tool is not { } tool) return null;
        try
        {
            var plans = BackupTool.Run(tool, ["list", "plans", "--output=raw"], TimeSpan.FromSeconds(90));
            if (plans.Code != 0) return [Broken(plans.Text)];
            var activities = BackupTool.Run(tool, ["list", "activities", "--output=raw"], TimeSpan.FromSeconds(90));
            var jobs = Build(plans.Output, activities.Code == 0 ? activities.Output : "");
            // Ohne Plan sichert hier nichts, dann ist nur die Befehlszeile da.
            return jobs.Count > 0 ? jobs : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception) { return [Broken(ex.Message)]; }
    }

    private static BackupJob Broken(string text) => new(BackupAreas.Acronis, null, "Alle Pläne", null, "", "", [], Problem: text.Length > 0 ? text : "Acronis hat nicht geantwortet.", Locked: NoStart);

    internal static List<BackupJob> Build(string plans, string activities)
    {
        var acts = BackupTool.Table(activities, "Name", "Name", "Machine", "State", "Progress", "Start", "Elapsed", "Estimated", "GUID", "Resource", "Result")
            .Select(r => (Name: r.GetValueOrDefault("Name") ?? "", Row: r, Start: BackupTool.Time(r.GetValueOrDefault("Start")))).Where(a => a.Start is not null).ToList();
        var list = BackupTool.Table(plans, "Name", "Name", "State", "Status", "Last Start", "User", "GUID", "Next Start", "Enabled").Where(p => p.GetValueOrDefault("GUID") is { Length: > 0 }).ToList();
        return list.Select(p =>
        {
            var name = p["Name"];
            var mine = acts.Where(a => a.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
            // Bei nur einem Plan gehören alle Sicherungen dazu, auch wenn sein Name nicht dabeisteht.
            if (mine.Count == 0 && list.Count == 1) mine = acts.Where(a => a.Name.Contains("back", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("sicher", StringComparison.OrdinalIgnoreCase)).ToList();
            var runs = mine.OrderByDescending(a => a.Start).Take(BackupAreas.RunsPerJob).Select(a =>
            {
                var state = (a.Row.GetValueOrDefault("Result") + " " + a.Row.GetValueOrDefault("State")).ToLowerInvariant();
                var running = state.Contains("running") || state.Contains("in progress") || state.Contains("wird ausgeführt");
                var result = running ? null : state.Contains("warning") || state.Contains("warnung") ? "warn" : state.Contains("fail") || state.Contains("error") || state.Contains("stopped") || state.Contains("fehl") ? "bad" : state.Contains("succe") || state.Contains("ok") || state.Contains("erfolg") ? "ok" : "unknown";
                DateTimeOffset? end = !running && TimeSpan.TryParse(a.Row.GetValueOrDefault("Elapsed"), CultureInfo.InvariantCulture, out var took) ? a.Start!.Value + took : null;
                return new BackupRun(a.Start!.Value, end, result, Percent: running && int.TryParse(a.Row.GetValueOrDefault("Progress")?.TrimEnd('%', ' '), out var percent) && percent is >= 0 and <= 100 ? percent : null, Note: result is "bad" or "warn" ? a.Row.GetValueOrDefault("Result") : null);
            }).ToList();
            var off = p.GetValueOrDefault("Enabled") is { } on && (on.Equals("false", StringComparison.OrdinalIgnoreCase) || on.Equals("no", StringComparison.OrdinalIgnoreCase) || on == "0" || on.Equals("nein", StringComparison.OrdinalIgnoreCase));
            var status = (p.GetValueOrDefault("Status") ?? "").ToLowerInvariant();
            return new BackupJob(BackupAreas.Acronis, p["GUID"], name, "Schutzplan", "acronis", "", runs, BackupTool.Time(p.GetValueOrDefault("Next Start")), Enabled: !off, Locked: NoStart,
                Outcome: runs.Count > 0 ? null : status.Contains("ok") ? "ok" : status.Contains("warn") ? "warn" : status.Contains("error") || status.Contains("fail") ? "bad" : null);
        }).ToList();
    }

    public static List<BackupProgress> Running()
    {
        if (Tool is null || Jobs() is not { } jobs) return [];
        return jobs.Where(j => j.Runs.FirstOrDefault()?.Running == true).Select(j => new BackupProgress(j.Product, j.Id, j.Name, j.Runs[0].Percent)).ToList();
    }
}

/// <summary>Ein Zugang, den nur dieses Gerät lesen kann (ab 0.102.0): mit dem Schlüssel von Windows für das Konto SYSTEM verschlüsselt, im geschützten Ordner des Agents.</summary>
[SupportedOSPlatform("windows")]
internal static partial class LocalSecret
{
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public nint Data; }
    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(in Blob input, string? name, nint entropy, nint reserved, nint prompt, int flags, out Blob output);
    [LibraryImport("crypt32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(in Blob input, nint name, nint entropy, nint reserved, nint prompt, int flags, out Blob output);
    [LibraryImport("kernel32.dll")] private static partial nint LocalFree(nint memory);
    /// <summary>Nie ein Fenster zeigen.</summary>
    private const int Quiet = 1;

    /// <summary>Ordner für die Dateien, beim Start des Agents gesetzt.</summary>
    public static string Folder { get; set; } = AppContext.BaseDirectory;
    private static string File_(string name) => Path.Combine(Folder, $"backup-{name}.dat");

    public static string? Load(string name)
    {
        if (!File.Exists(File_(name))) return null;
        try { return Encoding.UTF8.GetString(Turn(File.ReadAllBytes(File_(name)), protect: false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return null; }
    }
    public static void Save(string name, string text) { Directory.CreateDirectory(Folder); File.WriteAllBytes(File_(name), Turn(Encoding.UTF8.GetBytes(text), protect: true)); }
    public static void Delete(string name) => File.Delete(File_(name));

    private static byte[] Turn(byte[] data, bool protect)
    {
        var memory = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, memory, data.Length);
            var input = new Blob { Size = data.Length, Data = memory };
            if (!(protect ? CryptProtectData(input, null, 0, 0, 0, Quiet, out var output) : CryptUnprotectData(input, 0, 0, 0, 0, Quiet, out output))) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            try { var result = new byte[output.Size]; Marshal.Copy(output.Data, result, 0, output.Size); return result; }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(memory); }
    }
}
