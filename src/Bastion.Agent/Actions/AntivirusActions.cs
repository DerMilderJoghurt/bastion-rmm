using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Reiter „Virenscanner“ (ab 0.100.0): prüfen, aktualisieren, Funde behandeln und Defender einstellen. Nach jeder Änderung liest der Agent zurück, was wirklich gilt.
/// Den Manipulationsschutz umgeht er nicht, und was eine Richtlinie festlegt, fasst er nicht an.
/// </summary>
internal static class AntivirusActions
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object Sync = new();
    private static AvScanDto? _current;
    /// <summary>Das Programm hinter <see cref="_current"/>. Eine Ordnerprüfung lässt sich nur abbrechen, indem man es beendet.</summary>
    private static Process? _process;
    private static Task? _end;
    private static string PauseFile => Path.Combine(AgentPaths.DefaultDataDirectory(), "defender-pause.json");

    /// <summary>Fürs Log des Agents, setzt der <see cref="DefenderKeeper"/>.</summary>
    internal static Action<string>? Log { get; set; }

    /// <summary>Der Stand hat sich ohne Auftrag geändert und soll gleich an Bastion, setzt der <see cref="DefenderKeeper"/>.</summary>
    internal static Action? Changed { get; set; }

    /// <summary>Laufende oder zuletzt aus Bastion gestartete Prüfung, nach einem Tag vergessen.</summary>
    public static AvScanDto? Current { get { lock (Sync) return _current is { EndedUtc: { } end } && DateTimeOffset.UtcNow - end > TimeSpan.FromDays(1) ? null : _current; } }

    public static async Task<AgentActionResult> RunAsync(string op, string data, string by)
    {
        if (!OperatingSystem.IsWindows()) return new(false, "Das gibt es auf diesem Gerät nicht.");
        T Read<T>() => JsonSerializer.Deserialize<T>(data, JsonSerializerOptions.Web) ?? throw new JsonException();
        return op switch
        {
            AvArea.Scan => await ScanAsync(Read<AvScanOrder>(), by),
            AvArea.Update => await UpdateAsync(Read<AvScanOrder>(), by),
            AvArea.Cancel => await CancelAsync(by),
            AvArea.Offline => await OfflineAsync(by),
            AvArea.Pause => await PauseAsync(Read<AvPauseOrder>(), by),
            AvArea.Resume => await ResumeAsync(by),
            AvArea.Remove => await RemoveAsync(by),
            AvArea.Allow => await AllowAsync(Read<AvThreatOrder>(), true, by),
            AvArea.Unallow => await AllowAsync(Read<AvThreatOrder>(), false, by),
            AvArea.Restore => await RestoreAsync(Read<AvThreatOrder>(), by),
            AvArea.Apply => await ApplyAsync(Read<DefenderApplyOrder>(), by),
            _ => new(false, "Diese Aktion kennt der Agent nicht."),
        };
    }

    // ---------- Prüfen und aktualisieren ----------

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> ScanAsync(AvScanOrder order, string by)
    {
        if (AvArea.KindError(order.Kind) is { } unknown) return new(false, unknown);
        var kind = string.IsNullOrEmpty(order.Kind) ? AvArea.Quick : order.Kind;
        var path = kind == AvArea.Path ? order.Path?.Trim() : null;
        if (kind == AvArea.Path)
        {
            if (AvArea.PathError(path, windows: true) is { } error) return new(false, error);
            if (!File.Exists(path) && !Directory.Exists(path)) return new(false, "Diesen Ordner oder diese Datei gibt es auf dem Gerät nicht.");
        }
        return await StartAsync(order.Product, kind, path, by, TimeSpan.Zero);
    }

    [SupportedOSPlatform("windows")]
    private static Task<AgentActionResult> UpdateAsync(AvScanOrder order, string by) => StartAsync(order.Product, AvArea.Update, null, by, TimeSpan.FromSeconds(100));

    /// <param name="wait">So lange wartet die Antwort auf das Ende. Danach läuft es weiter und steht im Reiter.</param>
    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> StartAsync(string? product, string kind, string? path, string by, TimeSpan wait)
    {
        if (Current is { EndedUtc: null } running) return new(false, $"Auf dem Gerät läuft schon eine Aufgabe: {AvArea.ScanLabel(running.Kind)}, seit {running.StartedUtc.ToLocalTime():HH:mm} Uhr.");
        var state = AntivirusCollector.Collect()!;
        var wanted = kind == AvArea.Update ? AvArea.Update : AvArea.Scan;
        var target = string.IsNullOrEmpty(product) ? state.Products.FirstOrDefault(p => p.Can?.Contains(wanted) == true) : state.Products.FirstOrDefault(p => p.Id == product);
        if (target is null) return new(false, "Auf diesem Gerät gibt es keinen Virenscanner, den Bastion steuern kann.");
        if (target.Can?.Contains(wanted) != true) return new(false, target.Id == AvArea.Defender ? "Microsoft Defender läuft auf diesem Gerät nicht." : $"{target.Name} lässt sich dafür nicht aus Bastion steuern.");
        string? file;
        string[]? args;
        if (target.Id == AvArea.Defender)
        {
            file = Command();
            args = kind switch { AvArea.Update => ["-SignatureUpdate"], AvArea.Full => ["-Scan", "-ScanType", "2"], AvArea.Path => ["-Scan", "-ScanType", "3", "-File", path!], _ => ["-Scan", "-ScanType", "1"] };
        }
        else
        {
            var folder = AntivirusCollector.FolderOf(target.Id);
            file = ForeignScanners.File(target.Id, folder);
            var tool = ForeignScanners.Tools.First(t => t.Vendor == target.Id);
            args = kind == AvArea.Update ? tool.Update : tool.Scan(kind, path);
        }
        if (file is null || args is null) return new(false, $"Das Programm für die Befehlszeile von {target.Name} fehlt auf dem Gerät.");

        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var process = VerboseLog.Start(psi);
        if (process is null) return new(false, $"{target.Name} ließ sich nicht starten.");
        var started = new AvScanDto(target.Name, kind, DateTimeOffset.UtcNow, path);
        lock (Sync) (_current, _process) = (started, process);
        Log?.Invoke($"{target.Name}: {AvArea.ScanLabel(kind)}{(path is null ? "" : $" ({path})")} gestartet, angefordert von {by}");
        var end = Task.Run(async () =>
        {
            using (process)
            {
                var output = process.StandardOutput.ReadToEndAsync();
                _ = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                var (ok, text) = target.Id == AvArea.Defender ? Ended(kind, process.ExitCode, await output) : process.ExitCode == 0 ? (true, kind == AvArea.Update ? "Aktualisierung angestoßen." : $"Prüfung angestoßen. Das Ergebnis steht bei {target.Name}.") : (false, ForeignScanners.Failed(target.Id, process.ExitCode, await output));
                AvScanDto done;
                lock (Sync) (_process, _current) = (null, done = (_current ?? started) with { EndedUtc = DateTimeOffset.UtcNow, Result = _current?.Result ?? text, Ok = ok || _current?.Result is not null });
                Log?.Invoke($"{target.Name}: {AvArea.ScanLabel(kind)} beendet nach {Spoken.Time(done.EndedUtc!.Value - done.StartedUtc)}. {done.Result}");
                return done;
            }
        });
        lock (Sync) _end = end;
        // Sofortige Fehler gleich melden, eine Prüfung sonst nicht abwarten.
        var first = await Task.WhenAny(end, Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(target.Id == AvArea.Defender ? 3 : 12)));
        if (first == end && await end is var result) return new(result.Ok, result.Result ?? "Fertig.");
        return new(true, $"{AvArea.ScanLabel(kind)} läuft.");
    }

    /// <summary>MpCmdRun endet mit 0 ohne Fund und mit 2, wenn etwas gefunden wurde oder ein Fehler auftrat.</summary>
    internal static (bool Ok, string Text) Ended(string kind, int code, string output)
    {
        var failed = output.Contains("failed with hr", StringComparison.OrdinalIgnoreCase) || output.Contains("ERROR:", StringComparison.OrdinalIgnoreCase);
        var hr = System.Text.RegularExpressions.Regex.Match(output, "0x[0-9A-Fa-f]{8}") is { Success: true } m ? m.Value : null;
        if (kind == AvArea.Update) return code == 0 ? (true, "Definitionen aktualisiert.") : (false, $"Die Definitionen ließen sich nicht aktualisieren{(hr is null ? $" (Code {code})" : $" (Code {hr})")}. Meist erreicht das Gerät Microsoft oder den WSUS gerade nicht.");
        return code == 0 ? (true, "Ohne Fund beendet.") : failed || code != 2 ? (false, $"Die Prüfung ist abgebrochen{(hr is null ? $" (Code {code})" : $" (Code {hr})")}.") : (true, "Beendet, Defender hat etwas gefunden. Es steht unter „Funde“.");
    }

    internal const string NothingRuns = "Es läuft gerade keine Prüfung, die sich abbrechen lässt.";

    /// <summary>MpCmdRun endet auch dann mit 0, wenn es nichts abzubrechen gab. Das steht nur in der Ausgabe: „No on-going quick or full scan found.“</summary>
    internal static bool Cancelled(int code, string output) => code == 0 && !output.Contains("No on-going", StringComparison.OrdinalIgnoreCase) && !output.Contains("No ongoing", StringComparison.OrdinalIgnoreCase) && !output.Contains("failed", StringComparison.OrdinalIgnoreCase);

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> CancelAsync(string by)
    {
        if (Command() is not { } file) return new(false, "Microsoft Defender ist auf diesem Gerät nicht installiert.");
        var (running, process, end) = (Current is { EndedUtc: null } now ? now : null, (Process?)null, (Task?)null);
        if (running is not null && running.Product != "Microsoft Defender") return new(false, $"Eine Prüfung von {running.Product} lässt sich nur dort abbrechen.");
        if (running?.Kind == AvArea.Update) return new(false, "Gerade werden die Definitionen aktualisiert, das lässt sich nicht abbrechen. Es dauert meist nur wenige Minuten.");
        // Erst eintragen: Das Ende der Prüfung kommt oft schneller an als die Antwort auf das Abbrechen.
        if (running is not null) lock (Sync) if (_current is { EndedUtc: null }) (_current, process, end) = (_current with { Result = "Aus Bastion abgebrochen." }, _process, _end);
        var (stopped, why) = (false, "");
        // „-Cancel“ gilt nur für Schnell- und Vollprüfungen.
        if (running?.Kind != AvArea.Path)
        {
            var (code, output) = await AskAsync(file, TimeSpan.FromSeconds(60), "-Scan", "-Cancel");
            if (code is null && running is null) return new(false, "Defender hat auf das Abbrechen nicht reagiert.");
            (stopped, why) = (code is { } c && Cancelled(c, output), LastLine(output));
            Log?.Invoke($"Defender: Abbrechen angefordert von {by}, Code {code?.ToString(CultureInfo.InvariantCulture) ?? "keiner"}. {why}");
        }
        // Eine Ordnerprüfung hört auf, sobald das Programm endet, das sie gestartet hat (geprüft auf Windows 11 und Server 2025, Ereignis 1002).
        if (!stopped && process is not null)
        {
            try { process.Kill(entireProcessTree: true); stopped = true; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { why = ex.Message; }
            Log?.Invoke($"Defender: {AvArea.ScanLabel(running!.Kind)} {(stopped ? "beendet, dadurch hört Defender auf" : $"nicht beendet: {why}")}, angefordert von {by}");
        }
        if (stopped && end is not null && await Task.WhenAny(end, Task.Delay(TimeSpan.FromSeconds(20))) != end) (stopped, why) = (false, "Defender prüft noch.");
        if (stopped) return new(true, "Prüfung abgebrochen.");
        // Sie läuft weiter, also darf hinterher nicht „abgebrochen“ dastehen.
        lock (Sync) if (_current is { EndedUtc: null } still) _current = still with { Result = null };
        return running is null || Current is { EndedUtc: not null } ? new(false, NothingRuns) : new(false, $"Die Prüfung ließ sich nicht abbrechen und läuft weiter. {why}".Trim());
    }

    /// <returns>Code null = nicht gestartet oder keine Antwort in der Zeit.</returns>
    [SupportedOSPlatform("windows")]
    private static async Task<(int? Code, string Output)> AskAsync(string file, TimeSpan limit, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = VerboseLog.Start(psi);
        if (p is null) return (null, "");
        var output = p.StandardOutput.ReadToEndAsync();
        using var cts = new CancellationTokenSource(limit);
        try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { p.Kill(true); return (null, ""); }
        return (p.ExitCode, CleanText.Of(await output) ?? "");
    }

    private static string LastLine(string output) => output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";

    /// <summary>Der Dienst nutzt die neueste Fassung unter „Platform“, die im Programmordner ist oft älter.</summary>
    internal static string? Command()
    {
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender", "Platform");
            var newest = Directory.Exists(root) ? Directory.EnumerateDirectories(root).Select(d => Path.Combine(d, "MpCmdRun.exe")).Where(File.Exists).OrderByDescending(f => Version(Path.GetFileName(Path.GetDirectoryName(f))!)).FirstOrDefault() : null;
            if (newest is not null) return newest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        return File.Exists(old) ? old : null;
    }

    /// <summary>„4.18.26110.10-0“.</summary>
    internal static Version Version(string folder) => System.Version.TryParse(folder.Split('-')[0], out var v) ? v : new();

    /// <summary>
    /// Prüfung vor dem Start von Windows. Bis 0.103.1 kam „startet jetzt neu“ schon vor dem Aufruf, ein Fehler stand dann nur im Log des Agents. Jetzt antwortet der Agent erst, wenn Windows
    /// den Auftrag angenommen hat, herunterfährt oder ablehnt.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> OfflineAsync(string by)
    {
        if (AntivirusCollector.Collect()?.Defender is not { Enabled: true }) return new(false, "Microsoft Defender läuft auf diesem Gerät nicht.");
        if (AvArea.NoOffline(DeviceHealth.IsServer() == true, RuntimeInformation.OSArchitecture is Architecture.Arm64 or Architecture.Arm) is { } never)
        {
            Log?.Invoke($"Defender: Prüfung beim Neustart abgelehnt, angefordert von {by}. {never}");
            return new(false, never);
        }
        var (code, info) = await AskAsync(Path.Combine(Environment.SystemDirectory, "reagentc.exe"), TimeSpan.FromSeconds(20), "/info");
        var recovery = OfflineScan.HasRecovery(code, info);
        Log?.Invoke($"Defender: Wiederherstellungsumgebung von Windows {recovery switch { true => "ist an", false => "ist aus oder fehlt", _ => $"ließ sich nicht prüfen, Code {code}" }}");
        if (recovery == false) return new(false, OfflineScan.NoRecovery);
        Log?.Invoke($"Defender: Prüfung beim Neustart angefordert von {by}, Windows läuft seit {Spoken.Time(TimeSpan.FromMilliseconds(Environment.TickCount64))}");
        // Vorher merken: Danach bleibt vielleicht keine Zeit mehr.
        OfflineResult.Ask(DateTimeOffset.UtcNow, by);
        // Ein geplanter Neustart kann schon länger angekündigt sein, es zählt nur ein neuer.
        var (before, started) = (ShutdownWatcher.Announced, DateTimeOffset.UtcNow);
        var (ok, message) = await OfflineScan.RunAsync(StartOfflineAsync, () => ShutdownWatcher.SystemIsShuttingDown || ShutdownWatcher.Announced is { } now && now != before,
            text => Log?.Invoke($"Defender: {text}"), late =>
            {
                // Die Antwort ist schon weg. Der Reiter „Virenscanner“ zeigt es beim nächsten Laden.
                OfflineResult.Drop();
                Show(new(OfflineResult.Product, AvArea.Offline, started, null, DateTimeOffset.UtcNow, late, false));
                Changed?.Invoke();
            }, () => TimeSpan.FromMilliseconds(Environment.TickCount64));
        if (!ok) OfflineResult.Drop();
        return new(ok, message);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<PowerShellRunner.Result> StartOfflineAsync()
    {
        var from = DateTime.UtcNow;
        var r = await PowerShellRunner.RunAsync("Start-MpWDOScan", null, TimeSpan.FromMinutes(3));
        if (r.ExitCode == 0) return r;
        // Das Ereignis steht manchmal erst einen Moment später im Protokoll.
        await Task.Delay(1000);
        return r with { Error = OfflineScan.WithCode(r.Error, OfflineEvents(from)) };
    }

    [SupportedOSPlatform("windows")]
    private static List<string?> OfflineEvents(DateTime from)
    {
        List<string?> texts = [];
        try
        {
            var query = new EventLogQuery("Microsoft-Windows-Windows Defender/Operational", PathType.LogName, $"*[System[EventID={OfflineScan.FailedEvent} and TimeCreated[@SystemTime>='{from.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)}']]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (var n = 0; n < 5 && reader.ReadEvent(TimeSpan.FromSeconds(5)) is { } record; n++)
                using (record)
                {
                    texts.AddRange(record.Properties.Select(p => p.Value?.ToString()));
                    try { texts.Add(record.FormatDescription()); } catch (EventLogException) { }
                }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { Log?.Invoke($"Defender: Sein Protokoll ließ sich nicht lesen, {ex.Message}"); }
        return texts;
    }

    /// <summary>Eine laufende oder jüngere Prüfung geht vor.</summary>
    private static bool Show(AvScanDto scan)
    {
        lock (Sync)
        {
            if (_current is { EndedUtc: null } || _current?.EndedUtc >= scan.EndedUtc) return false;
            _current = scan;
            return true;
        }
    }

    /// <summary>Nach dem Neustart: Hat die Prüfung etwas ergeben, steht es im Reiter „Virenscanner“ und geht gleich an Bastion.</summary>
    [SupportedOSPlatform("windows")]
    internal static void AfterRestart(DateTimeOffset now)
    {
        if (OfflineResult.Check(now, PlatformInfoFactory.BootTime()) is { } done && Show(done.Scan) && done.Fresh) Changed?.Invoke();
    }

    // ---------- Funde ----------

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> RemoveAsync(string by)
    {
        var r = await PowerShellRunner.RunAsync("Remove-MpThreat", new Dictionary<string, string>(), TimeSpan.FromMinutes(3));
        Log?.Invoke($"Defender: Offene Funde entfernen, angefordert von {by}, Code {r.ExitCode}{(r.Error.Length > 0 ? $". {r.Error}" : "")}");
        if (r.ExitCode != 0) return new(false, $"Defender hat das abgelehnt: {(r.Error.Length > 0 ? r.Error : $"Code {r.ExitCode}")}");
        await Task.Delay(1500);
        var open = AntivirusCollector.Collect()?.Threats?.Count(t => t.State == "open") ?? 0;
        return open == 0 ? new(true, "Defender hat die offenen Funde entfernt.") : new(false, $"{(open == 1 ? "1 Fund ist" : $"{open} Funde sind")} noch offen. Meist ist die Datei gerade geöffnet. Schließ das Programm und versuch es noch einmal, sonst hilft die Prüfung beim Neustart.");
    }

    /// <summary>
    /// Trägt die Schadsoftware bei Defender als zugelassen ein oder nimmt das zurück. Was gilt, sagt danach nur der Eintrag selbst: Beim Entfernen meldet Windows „0x57“, auch wenn es
    /// geklappt hat. Und auf neueren Fassungen sperrt Defender manche Schadsoftware trotz des Eintrags, das zeigt erst der nächste Fund (<see cref="AvThreatDto.Allow"/>).
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> AllowAsync(AvThreatOrder order, bool allow, string by)
    {
        if (!long.TryParse(order.Threat, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)) return new(false, "Die Nummer des Funds fehlt.");
        var id = number.ToString(CultureInfo.InvariantCulture);
        var before = AntivirusCollector.Allowed();
        if (before?.Contains(id) == allow) { AllowedSince.Set(id, allow); return new(true, allow ? "Das war bei Defender schon als zugelassen eingetragen. Sperrt Defender die Schadsoftware trotzdem, hilft nur eine Ausnahme für die Datei oder den Ordner." : "Das war bei Defender nicht mehr als zugelassen eingetragen."); }
        var r = await PowerShellRunner.RunAsync(allow ? "Add-MpPreference -ThreatIDDefaultAction_Ids $env:BASTION_ARG_ID -ThreatIDDefaultAction_Actions Allow" : "Remove-MpPreference -ThreatIDDefaultAction_Ids $env:BASTION_ARG_ID",
            new Dictionary<string, string> { ["id"] = id }, TimeSpan.FromMinutes(3));
        var now = AntivirusCollector.Allowed();
        for (var i = 0; i < 6 && now?.Contains(id) != allow; i++) { await Task.Delay(500); now = AntivirusCollector.Allowed(); }
        var (ok, message) = Judge(allow, now?.Contains(id), r.ExitCode, r.Error);
        // Erst vergessen: Der Zeitpunkt kann von einem früheren Zulassen stammen, das jemand am Gerät zurückgenommen hat.
        if (ok) { AllowedSince.Set(id, false); if (allow) AllowedSince.Set(id, true); }
        Log?.Invoke($"Defender: {(allow ? "Zulassen" : "Zulassen zurücknehmen")} für {id}, angefordert von {by}, Code {r.ExitCode}, danach {(now is null ? "nicht nachgelesen" : now.Contains(id) ? "eingetragen" : "nicht eingetragen")}{(r.Error.Length > 0 ? $". Windows meldet: {r.Error}" : "")}");
        return new(ok, message);
    }

    internal const string Listed = AvArea.AllowText;

    /// <param name="there">Steht der Eintrag jetzt da? null = Defender hat nicht geantwortet, dann zählt der Code.</param>
    internal static (bool Ok, string Message) Judge(bool allow, bool? there, int code, string error)
        => (there ?? (code == 0 ? allow : !allow)) == allow ? (true, allow ? Listed : "Nicht mehr zugelassen, Defender meldet diese Schadsoftware wieder.")
            : (false, $"{(allow ? "Defender hat das nicht übernommen" : "Der Eintrag ist noch da")}: {(error.Length > 0 ? error : code == 0 ? "Vermutlich legt eine Richtlinie ihn fest." : $"Code {code}")}");

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> RestoreAsync(AvThreatOrder order, string by)
    {
        // Nur Dateien, die Defender selbst in einem Fund nennt.
        var found = AntivirusCollector.Collect()?.Threats?.FirstOrDefault(t => t.Id == order.Id && t.State == "quarantine");
        var path = found?.Files.FirstOrDefault(f => string.Equals(f, order.File, StringComparison.OrdinalIgnoreCase)) ?? found?.Files.FirstOrDefault();
        if (path is null || Command() is not { } file) return new(false, "Diesen Fund gibt es in der Quarantäne nicht mehr.");
        path = path.Split("->")[0];
        var (code, said) = await AskAsync(file, TimeSpan.FromMinutes(2), "-Restore", "-FilePath", path);
        if (code is null) return new(false, "Defender hat nicht rechtzeitig geantwortet.");
        Log?.Invoke($"Defender: {path} {(code == 0 ? "aus der Quarantäne geholt" : "nicht aus der Quarantäne geholt")}, angefordert von {by}, Code {code}");
        return code == 0 ? new(true, $"Wiederhergestellt: {path}") : new(false, $"Defender konnte die Datei nicht wiederherstellen (Code {code}). {LastLine(said)}".Trim());
    }

    // ---------- Einstellen ----------

    private const string ApplyScript = """
        $all = $env:BASTION_ARG_ITEMS | ConvertFrom-Json
        foreach ($i in $all) {
            try {
                $n = $i.n
                switch ($i.m) {
                    'bool' { $a = @{ $n = ($i.v -eq '1') }; Set-MpPreference @a }
                    'number' { $a = @{ $n = [int]$i.v }; Set-MpPreference @a }
                    'time' { $a = @{ $n = [datetime]::ParseExact($i.v, 'HH:mm', $null) }; Set-MpPreference @a }
                    'text' { $a = @{ $n = $i.v }; Set-MpPreference @a }
                    'array' { $a = @{ $n = @($i.v -split "`n") }; Set-MpPreference @a }
                    'clear' { $a = @{ $n = $true }; Remove-MpPreference @a }
                    'add' { $a = @{ $n = $i.v }; Add-MpPreference @a }
                    'drop' { $a = @{ $n = $i.v }; Remove-MpPreference @a }
                    'rule' { Add-MpPreference -AttackSurfaceReductionRules_Ids $n -AttackSurfaceReductionRules_Actions ([int]$i.v) }
                }
                @{ k = $i.k } | ConvertTo-Json -Compress
            } catch { @{ k = $i.k; e = [string]$_.Exception.Message } | ConvertTo-Json -Compress }
        }
        """;

    /// <summary>Ein Aufruf für PowerShell.</summary>
    /// <param name="M">bool, number, time, text, array, clear, add, drop oder rule.</param>
    internal sealed record Step(string K, string N, string M, string V);

    /// <summary>Wie sich ein Wert bei Windows setzen lässt.</summary>
    internal static IEnumerable<Step> Steps(DefenderSetting s, string value, string? now)
    {
        if (s.Key.StartsWith(DefenderSettings.AsrPrefix, StringComparison.Ordinal)) return [new(s.Key, s.Key[DefenderSettings.AsrPrefix.Length..], "rule", value)];
        switch (s.Type)
        {
            case "switch": return [new(s.Key, s.Name, "bool", (value == "1") != s.Invert ? "1" : "0")];
            // „Empfehlung von Microsoft“ heißt: nichts festlegen.
            case "choice" when s.Group == "actions" && value == "0": return [new(s.Key, s.Name, "clear", "")];
            case "choice" when s.Key == "sigsource": return [new(s.Key, s.Name, "text", "{" + string.Join('|', new[] { value, "MicrosoftUpdateServer", "MMPC" }.Distinct()) + "}")];
            case "choice" or "number": return [new(s.Key, s.Name, "number", value)];
            case "time": return [new(s.Key, s.Name, "time", value)];
            case "text": return [new(s.Key, s.Name, value.Length == 0 ? "clear" : "text", value)];
            case "list" when s.Key == "proxybypass": return [new(s.Key, s.Name, value.Length == 0 ? "clear" : "array", value)];
            default:
                var (want, have) = (value.Split('\n', StringSplitOptions.RemoveEmptyEntries), (now ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries));
                return [.. have.Except(want, StringComparer.OrdinalIgnoreCase).Select(v => new Step(s.Key, s.Name, "drop", v)), .. want.Except(have, StringComparer.OrdinalIgnoreCase).Select(v => new Step(s.Key, s.Name, "add", v))];
        }
    }

    /// <summary>Was sich davon ändern lässt, und was schon stimmt oder festgehalten wird.</summary>
    internal static (List<(DefenderSetting S, string Value)> Do, List<DefenderResultDto> Said) Plan(IReadOnlyDictionary<string, string>? wanted, IReadOnlyDictionary<string, string> now, IReadOnlyDictionary<string, string> locks, bool paused)
    {
        var (todo, said) = (new List<(DefenderSetting, string)>(), new List<DefenderResultDto>());
        foreach (var (key, raw) in wanted ?? new Dictionary<string, string>())
        {
            if (DefenderSettings.Find(key) is not { } s) { said.Add(new(key, false, "missing")); continue; }
            var value = DefenderSettings.Clean(s, raw);
            if (DefenderSettings.Error(s, value) is { } error) { said.Add(new(key, false, error)); continue; }
            if (!now.TryGetValue(key, out var there)) { said.Add(new(key, false, "missing")); continue; }
            if (DefenderSettings.Same(s, there, value)) { said.Add(new(key, true, Had: true)); continue; }
            // Auf Zeit ausgeschaltet: Der Agent schaltet ihn von selbst wieder ein.
            if (paused && key == DefenderSettings.Realtime) { said.Add(new(key, true, "paused", true)); continue; }
            var held = locks.GetValueOrDefault(key);
            if (held is "policy" or "intune" || held == "tamper" && DefenderSettings.Weaker(s, there, value)) { said.Add(new(key, false, held)); continue; }
            todo.Add((s, value));
        }
        return (todo, said);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> ApplyAsync(DefenderApplyOrder order, string by)
    {
        await Gate.WaitAsync();
        try
        {
            var state = AntivirusCollector.Collect()?.Defender;
            if (state is not { Enabled: true }) return new(false, "Microsoft Defender läuft auf diesem Gerät nicht. Meist schützt dann ein anderer Virenscanner.");
            var (todo, results) = Plan(order.Values, state.Values, state.Locks ?? new Dictionary<string, string>(), PausedUntil is not null);
            var steps = todo.SelectMany(t => Steps(t.S, t.Value, state.Values.GetValueOrDefault(t.S.Key))).ToList();
            var have = new HashSet<string>(state.Exclusions ?? [], StringComparer.OrdinalIgnoreCase);
            var exclusions = new List<(string Key, bool Add)>();
            foreach (var (item, add) in (order.Add ?? []).Select(x => (x, true)).Concat((order.Drop ?? []).Select(x => (x, false))))
            {
                var value = add ? DefenderExclusions.Clean(item.Kind, item.Value) : (item.Value ?? "").Trim();
                var key = $"{item.Kind}|{value}";
                if (DefenderExclusions.Label(item.Kind) is null || add && DefenderExclusions.Error(item.Kind, value) is not null) { results.Add(new(key, false, DefenderExclusions.Error(item.Kind, value))); continue; }
                if (have.Contains(key) == add) { results.Add(new(key, true, Had: true)); continue; }
                if (add && state.CentralOnly is { } central) { results.Add(new(key, false, central)); continue; }
                steps.Add(new(key, item.Kind switch { DefenderExclusions.Path => "ExclusionPath", DefenderExclusions.Extension => "ExclusionExtension", _ => "ExclusionProcess" }, add ? "add" : "drop", value));
                exclusions.Add((key, add));
            }
            if (steps.Count > 0)
            {
                var errors = new Dictionary<string, string>();
                // Eine Umgebungsvariable fasst höchstens 32.767 Zeichen.
                foreach (var part in Parts(steps))
                {
                    var r = await PowerShellRunner.RunAsync(ApplyScript, new Dictionary<string, string> { ["items"] = JsonSerializer.Serialize(part, JsonSerializerOptions.Web) }, TimeSpan.FromSeconds(90));
                    if (r.ExitCode != 0) return new(false, $"Defender hat die Änderung abgelehnt: {(r.Error.Length > 0 ? r.Error : $"Code {r.ExitCode}")}");
                    foreach (var line in r.Output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('{')))
                    {
                        using var json = JsonDocument.Parse(line);
                        if (json.RootElement.TryGetProperty("e", out var e)) errors[json.RootElement.GetProperty("k").GetString()!] = PowerShellRunner.CleanError(e.GetString() ?? "");
                    }
                }
                // Defender übernimmt manches erst nach einem Moment. Was dann noch anders ist, hat nicht gegriffen.
                var now = state;
                for (var i = 0; i < 6; i++)
                {
                    await Task.Delay(500);
                    now = AntivirusCollector.Collect()?.Defender ?? now;
                    if (todo.All(t => DefenderSettings.Same(t.S, now.Values.GetValueOrDefault(t.S.Key), t.Value)) && exclusions.All(x => Has(now, x.Key) == x.Add)) break;
                }
                foreach (var (s, value) in todo) results.Add(DefenderSettings.Same(s, now.Values.GetValueOrDefault(s.Key), value) ? new(s.Key, true) : new(s.Key, false, errors.GetValueOrDefault(s.Key) is { Length: > 0 } e ? e : state.Tamper == true ? "tamper" : "ignored"));
                foreach (var (key, add) in exclusions) results.Add(Has(now, key) == add ? new(key, true) : new(key, false, errors.GetValueOrDefault(key) is { Length: > 0 } e ? e : state.Tamper == true ? "tamper" : "ignored"));
            }
            var (good, bad, changed) = (results.Count(r => r.Ok), results.Count(r => !r.Ok), results.Count(r => r is { Ok: true, Had: false }));
            string Did(DefenderResultDto r) => !r.Ok ? $"nicht übernommen ({r.Why})" : exclusions.FirstOrDefault(x => x.Key == r.Key) is { Key: not null } x ? x.Add ? "gesetzt" : "entfernt" : "übernommen";
            if (changed + bad > 0) Log?.Invoke($"Defender eingestellt, angefordert von {by}: {string.Join(", ", results.Where(r => !r.Had).Select(r => $"{Title(r.Key)} {Did(r)}"))}");
            var message = bad == 0 ? changed == 0 ? "Am Gerät war schon alles so eingestellt." : "Übernommen." : good == 0 ? "Defender hat nichts davon übernommen." : $"{good} von {results.Count} übernommen.";
            return new(good > 0 || results.Count == 0, message, Output(results));
        }
        finally { Gate.Release(); }
        static bool Has(DefenderStateDto s, string key) => s.Exclusions?.Contains(key, StringComparer.OrdinalIgnoreCase) == true;
        // „path|C:\Daten“ → „Ausnahme Ordner oder Datei C:\Daten“.
        static string Title(string key) => DefenderSettings.Find(key)?.Title ?? (key.IndexOf('|') is > 0 and var at && DefenderExclusions.Label(key[..at]) is { } kind ? $"Ausnahme {kind} {key[(at + 1)..]}" : key);
    }

    internal static IEnumerable<List<Step>> Parts(IReadOnlyList<Step> steps)
    {
        var (part, size) = (new List<Step>(), 0);
        foreach (var step in steps)
        {
            // Umlaute und Sonderzeichen werden in JSON bis zu sechs Zeichen lang.
            var length = 60 + step.K.Length + step.N.Length + step.V.Length * 6;
            if (part.Count > 0 && size + length > 28_000) { yield return part; (part, size) = ([], 0); }
            part.Add(step); size += length;
        }
        if (part.Count > 0) yield return part;
    }

    /// <summary>Neuer Stand und dazu, was aus jedem Wert geworden ist.</summary>
    [SupportedOSPlatform("windows")]
    private static string? Output(List<DefenderResultDto> results)
    {
        if (System.Text.Json.Nodes.JsonNode.Parse(SystemInventory.List(AvArea.Area).Output ?? "{}") is not System.Text.Json.Nodes.JsonObject state) return null;
        state[AvArea.Results] = JsonSerializer.SerializeToNode(results, CleanTextConverter.Web);
        // Die Ausnahmen stehen auch im Reiter „System“.
        if (SystemInventory.List(DefenderExclusions.Area).Output is { } rows && System.Text.Json.Nodes.JsonNode.Parse(rows) is System.Text.Json.Nodes.JsonObject more) state[DefenderExclusions.Area] = more[DefenderExclusions.Area]?.DeepClone();
        return state.ToJsonString();
    }

    // ---------- Echtzeitschutz auf Zeit aus ----------

    internal sealed record Pause(DateTimeOffset Until, string By);

    /// <summary>Bis wann der Echtzeitschutz auf Zeit aus ist, null = nicht auf Zeit.</summary>
    public static DateTimeOffset? PausedUntil => ReadPause()?.Until;

    private static Pause? ReadPause()
    {
        try { return File.Exists(PauseFile) ? JsonSerializer.Deserialize<Pause>(File.ReadAllText(PauseFile), JsonSerializerOptions.Web) : null; }
        // Unlesbar: Lieber gleich wieder einschalten als gar nicht mehr.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(DateTimeOffset.MinValue, ""); }
    }

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> PauseAsync(AvPauseOrder order, string by)
    {
        if (order.Minutes is < 1 or > AvArea.MaxPause) return new(false, $"Möglich sind 1 bis {AvArea.MaxPause / 60} Stunden.");
        var state = AntivirusCollector.Collect()?.Defender;
        if (state is not { Enabled: true }) return new(false, "Microsoft Defender läuft auf diesem Gerät nicht.");
        if (state.Locks?.GetValueOrDefault(DefenderSettings.Realtime) is { } held) return new(false, Held(held, "Der Echtzeitschutz bleibt an."));
        // Erst merken, dann ausschalten: Stürzt der Agent dazwischen ab, schaltet er ihn trotzdem wieder ein.
        var until = DateTimeOffset.UtcNow.AddMinutes(order.Minutes);
        await File.WriteAllTextAsync(PauseFile, JsonSerializer.Serialize(new Pause(until, by), JsonSerializerOptions.Web));
        if (await SetRealtimeAsync(false) is { } error) { DropPause(); return new(false, error); }
        Log?.Invoke($"Defender: Echtzeitschutz bis {until.ToLocalTime():dd.MM.yyyy HH:mm} ausgeschaltet, angefordert von {by}");
        return new(true, $"Der Echtzeitschutz ist aus. Der Agent schaltet ihn um {until.ToLocalTime():HH:mm} Uhr wieder ein, auch ohne Verbindung.");
    }

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> ResumeAsync(string by)
    {
        if (await SetRealtimeAsync(true) is { } error) return new(false, error);
        DropPause();
        Log?.Invoke($"Defender: Echtzeitschutz wieder eingeschaltet, angefordert von {by}");
        return new(true, "Der Echtzeitschutz ist wieder an.");
    }

    /// <summary>Schaltet den Echtzeitschutz nach Ablauf wieder ein.</summary>
    /// <returns>Was geschehen ist, null = nichts zu tun.</returns>
    [SupportedOSPlatform("windows")]
    internal static async Task<string?> KeepAsync(DateTimeOffset now)
    {
        if (ReadPause() is not { } pause || pause.Until > now) return null;
        if (await SetRealtimeAsync(true) is { } error) return $"Der Echtzeitschutz von Defender sollte wieder an sein, das ging nicht: {error}";
        DropPause();
        return "Die Zeit ist um, der Echtzeitschutz von Defender ist wieder an";
    }

    private static void DropPause() { try { File.Delete(PauseFile); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log?.Invoke($"{PauseFile} nicht gelöscht: {ex.Message}"); } }

    internal static string Held(string held, string then) => held switch
    {
        "policy" => $"Das legt eine Gruppenrichtlinie fest. {then}",
        "intune" => $"Das legt Intune fest. {then}",
        _ => $"Der Manipulationsschutz von Windows verhindert das. {then} Ausschalten lässt er sich nur in der Windows-Sicherheit am Gerät oder über Intune.",
    };

    /// <returns>Warum es nicht ging, null = erledigt.</returns>
    [SupportedOSPlatform("windows")]
    private static async Task<string?> SetRealtimeAsync(bool on)
    {
        const string Script = """
            $on = $env:BASTION_ARG_ON -eq '1'
            Set-MpPreference -DisableRealtimeMonitoring (-not $on)
            for ($i = 0; $i -lt 16; $i++) { Start-Sleep -Milliseconds 500; if ((Get-MpComputerStatus).RealTimeProtectionEnabled -eq $on) { 'done'; exit 0 } }
            'ignored|' + (Get-MpComputerStatus).IsTamperProtected
            """;
        var r = await PowerShellRunner.RunAsync(Script, new Dictionary<string, string> { ["on"] = on ? "1" : "0" }, TimeSpan.FromSeconds(60));
        if (r.ExitCode != 0) return $"Defender hat die Änderung abgelehnt: {(r.Error.Length > 0 ? r.Error : $"Code {r.ExitCode}")}";
        if (r.Output.EndsWith("done", StringComparison.Ordinal)) return null;
        return on ? "Defender hat den Echtzeitschutz nicht wieder eingeschaltet. Vielleicht schützt inzwischen ein anderer Virenscanner." : r.Output.EndsWith("True", StringComparison.Ordinal) ? Held("tamper", "Der Echtzeitschutz bleibt an.") : "Defender hat den Echtzeitschutz nicht ausgeschaltet. Vermutlich legt eine Richtlinie ihn fest.";
    }
}
