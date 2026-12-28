using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Agent.Channels;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Ein Eintrag der Warteschlange.</summary>
/// <param name="op">appinstall, appupgrade, appreinstall, appuninstall, uninstall, install, extra oder die Einrichtung einer Paketverwaltung.</param>
/// <param name="args">So, wie der Server den Auftrag geschickt hat.</param>
internal sealed class InstallJob(string id, string op, string name, IReadOnlyDictionary<string, string> args)
{
    public string Id { get; } = id;
    public string Op { get; } = op;
    public string Name { get; set; } = name;
    public IReadOnlyDictionary<string, string> Args { get; } = args;
    public string Manager = "", Package = "", RunAs = "system";
    public string? Version, Extra;
    /// <summary>Mit den Administratorrechten des angemeldeten Benutzers (ab 0.96.0).</summary>
    public bool Elevated;
    /// <summary>Windows-Sitzung, in der es laufen soll, null = wer gerade am Gerät arbeitet.</summary>
    public uint? Session;
    /// <summary>Auftrag für ein eigenes Paket (ab 0.98.0). Er kann Kennwörter enthalten und steht deshalb nie auf der Platte.</summary>
    public OwnPackageOrder? Order;
    /// <summary>Kennungen der Programme und Updates darin, null = alle verfügbaren.</summary>
    public string[]? Items = [];
    public string Status = "queued";
    /// <summary>Warum es gerade nicht weitergeht, wenn es nicht an der Reihenfolge liegt.</summary>
    public string? Wait;
    public readonly OutputLog Output = new(12_000);
    public DateTimeOffset StartedUtc = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedUtc;
    public int? ExitCode;
    public string? Message;
    /// <summary>Protokoll des Installationsprogramms, wenn es eins gibt.</summary>
    public string? Log;
    /// <summary>Jemand hat den wartenden Eintrag entfernt.</summary>
    public readonly CancellationTokenSource Removed = new();
    /// <summary>Hat schon begonnen und wartet nur auf den nächsten Versuch.</summary>
    public bool Begun;
    /// <summary>Neu installieren: Das alte Programm ist weg, das neue noch nicht da. Ab hier lässt sich der Eintrag nicht mehr herausnehmen.</summary>
    public bool Gone;
}

/// <summary>
/// Warteschlange für alles, was Programme und Updates installiert oder entfernt (ab 0.23.0 für den Dialog „Software installieren“, ab 0.84.0 für alle Wege).
/// Immer eins nach dem anderen, denn winget, msiexec und die Paketverwaltungen vertragen keine parallelen Läufe. Vor jedem Start prüft sie,
/// ob am Gerät etwas anderes installiert, und wartet dann. Was wartet, übersteht einen Neustart.
/// </summary>
public sealed partial class InstallJobs(ILogger logger, string? file = null)
{
    private const int MaxFinished = 10;
    internal const int MaxWaiting = 100;
    /// <summary>So lange wartet die Schlange auf fremde Installationen. Danach hängt dort vermutlich etwas.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromHours(2);
    internal const int MaxAttempts = 10;

    private readonly Lock _gate = new();
    private readonly List<InstallJob> _jobs = [];
    /// <summary>Hält, wer gerade installiert.</summary>
    private readonly SemaphoreSlim _turn = new(1, 1);
    private bool _pumping;
    private volatile bool _paused;
    private DateTimeOffset? _blocked;

    /// <summary>Wird aufgerufen, wenn alles abgearbeitet ist (Updates neu einlesen).</summary>
    public Func<Task>? Finished { get; set; }

    /// <summary>Meldet das Ergebnis jedes Auftrags (Id, Erfolg, Fehlertext).</summary>
    public Action<string, bool, string?>? Completed { get; set; }

    /// <summary>Meldet jede fertige Aktualisierung (Paket, Name, Fehlertext oder null).</summary>
    public Action<string, string, string?>? Upgraded { get; set; }

    /// <summary>Nummer eines Auftrags, nach dem das Gerät einen Neustart braucht.</summary>
    public Action<string>? RestartNeeded { get; set; }

    /// <summary>Führt aus, was kein einzelnes Paket ist. Gibt den Fehlertext zurück oder null.</summary>
    internal Func<InstallJob, Task<string?>>? Execute { get; set; }

    /// <summary>Bringt vor einem Paket dessen Paketverwaltung in Ordnung. Gibt zurück, warum es nicht losgehen kann, oder null.</summary>
    internal Func<InstallJob, Task<string?>>? Prepare { get; set; }

    /// <summary>Was am Gerät sonst gerade installiert, null = nichts.</summary>
    internal Func<Task<string?>> Foreign { get; set; } = ForeignInstalls.FindAsync;

    /// <summary>Pause bis zum nächsten Blick auf fremde Installationen und bis zum nächsten Versuch.</summary>
    internal Func<int, TimeSpan> Pause { get; set; } = attempt => attempt == 0 ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(Math.Min(300, 30 * attempt));

    public bool Busy { get { lock (_gate) return _jobs.Any(j => j.Status is "queued" or "running"); } }

    public List<InstallJobDto> Snapshot(bool output = true)
    {
        lock (_gate)
        {
            var waiting = _jobs.Where(j => j.Status == "queued").Reverse().ToList();
            return _jobs.Select(j => new InstallJobDto(j.Id, j.Op, j.Name, j.Package, j.Manager, j.Version, j.RunAs, j.Status, output ? j.Output.ToString() : "", j.StartedUtc, j.FinishedUtc, j.ExitCode, j.Message,
                waiting.IndexOf(j) + 1, j.Wait, j.Items, j.Gone && j.Status == "failed")).ToList();
        }
    }

    // ---------- Änderungen melden ----------

    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private void Changed() => Interlocked.Exchange(ref _changed, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    /// <summary>Schickt den Stand der Schlange ohne Ausgaben, sobald sich etwas ändert.</summary>
    internal async Task WatchAsync(Func<IReadOnlyList<InstallJobDto>, Task> send, CancellationToken ct)
    {
        var last = "";
        while (!ct.IsCancellationRequested)
        {
            var next = Volatile.Read(ref _changed).Task;
            var now = Snapshot(output: false);
            var text = System.Text.Json.JsonSerializer.Serialize(now);
            if (text != last) { await send(now); last = text; }
            await next.WaitAsync(ct);
            // Mehrere Klicks hintereinander gehen zusammen raus.
            await Task.Delay(250, ct);
        }
    }

    // ---------- Einreihen und entfernen ----------

    public bool Dismiss(string id)
    {
        lock (_gate) if (_jobs.RemoveAll(j => j.Id == id && j.Status is "ok" or "failed") == 0) return false;
        Changed();
        return true;
    }

    /// <summary>Nimmt einen wartenden Eintrag heraus. Was schon installiert, lässt sich nicht gefahrlos abbrechen.</summary>
    public bool Remove(string id)
    {
        InstallJob? job;
        lock (_gate)
        {
            job = _jobs.FirstOrDefault(j => j.Id == id && j.Status == "queued");
            if (job is null) return false;
            _jobs.Remove(job);
            job.Status = "removed";
        }
        job.Removed.Cancel();
        Save();
        Changed();
        Completed?.Invoke(id, false, "Aus der Warteschlange entfernt.");
        return true;
    }

    /// <summary>op = appinstall, appupgrade, appreinstall oder appuninstall; package = "manager:id".</summary>
    public (string Id, string Text) Enqueue(string op, string package, string name, string? version, bool asUser, string? extra = null, string? mode = null, IReadOnlyDictionary<string, string>? order = null)
    {
        var args = new Dictionary<string, string> { ["op"] = op, ["id"] = package, ["name"] = name };
        if (!string.IsNullOrEmpty(version)) args["version"] = version;
        if (asUser) args["runAs"] = "user";
        if (!string.IsNullOrWhiteSpace(extra)) args["extra"] = extra;
        if (!string.IsNullOrEmpty(mode)) args["mode"] = mode;
        foreach (var key in (string[])["elevated", "session", "why"])
            if (order?.GetValueOrDefault(key) is { Length: > 0 and <= 300 } value) args[key] = value;
        return Add(FromArgs(NewId(), op, name, args));
    }

    /// <summary>Ein einzelnes Paket einer Paketverwaltung.</summary>
    private static bool IsPackage(string op) => op is "appinstall" or "appupgrade" or "appuninstall" or Reinstall.Op;

    internal static string NewId() => Guid.NewGuid().ToString("N")[..12];

    private static InstallJob FromArgs(string id, string op, string name, IReadOnlyDictionary<string, string> args)
    {
        var key = args.GetValueOrDefault("id") ?? "";
        if (IsPackage(op))
        {
            var (manager, package) = key.Split(':', 2) is [var m, var p] ? (m, p) : ("", key);
            return new InstallJob(id, op, name.Length > 0 ? name : package, args)
            {
                Manager = manager, Package = package, Items = [key], Version = args.GetValueOrDefault("version") is { Length: > 0 } v ? v : null,
                RunAs = args.GetValueOrDefault("runAs") == "user" ? "user" : "system", Extra = args.GetValueOrDefault("extra"),
                Elevated = args.GetValueOrDefault("elevated") == "1", Session = uint.TryParse(args.GetValueOrDefault("session"), out var session) ? session : null,
            };
        }
        var list = args.GetValueOrDefault("ids") is { Length: > 0 } ids ? ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : key.Length > 0 ? [key] : op == "install" ? null : (string[])[];
        return new InstallJob(id, op, name, args) { Items = list, Package = list is [var only] ? only : "" };
    }

    /// <summary>Auftrag, den <see cref="Execute"/> erledigt.</summary>
    internal (string Id, string Text) Enqueue(string op, string name, IReadOnlyDictionary<string, string> args) => Add(FromArgs(NewId(), op, name, args));

    /// <summary>Kennungen, um die sich noch kein wartender oder laufender Eintrag kümmert.</summary>
    internal string[] Open(string op, string[] items)
    {
        lock (_gate)
            return [.. items.Where(i => !_jobs.Any(j => j.Status is "queued" or "running" && Covers(j, new InstallJob("", op, "", new Dictionary<string, string>()) { Items = [i] })))];
    }

    /// <summary>Tut der wartende oder laufende Eintrag schon dasselbe?</summary>
    private static bool Covers(InstallJob known, InstallJob wanted)
    {
        static string Kind(string op) => op switch { "appupgrade" or "install" or "extra" => "upgrade", "appuninstall" or "uninstall" => "uninstall", _ => op };
        if (Kind(known.Op) != Kind(wanted.Op)) return false;
        // „Alle“ meint nur, was unter „Verfügbare Updates“ steht, nicht die weiteren Quellen.
        if (known.Items is null) return wanted.Op != "extra";
        return wanted.Items is { } items && (items.Length > 0 ? items.All(i => known.Items.Contains(i, StringComparer.OrdinalIgnoreCase)) : known.Op == wanted.Op);
    }

    private (string Id, string Text) Add(InstallJob job)
    {
        int place;
        lock (_gate)
        {
            var open = _jobs.Where(j => j.Status is "queued" or "running").ToList();
            if (open.FirstOrDefault(j => Covers(j, job)) is { } same)
                return (same.Id, same.Status == "running" ? "Das läuft auf diesem Gerät schon." : "Das steht auf diesem Gerät schon in der Warteschlange.");
            if (open.Count >= MaxWaiting) return ("", $"In der Warteschlange des Geräts stehen schon {MaxWaiting} Einträge.");
            _jobs.Insert(0, job);
            Trim();
            place = open.Count == 0 ? 0 : _jobs.Count(j => j.Status == "queued");
        }
        Save();
        Changed();
        Pump();
        return (job.Id, place == 0 ? job.Op switch { "appinstall" => "Installation gestartet.", "appupgrade" => "Aktualisierung gestartet.", Reinstall.Op => "Neuinstallation gestartet.", "appuninstall" or "uninstall" => "Deinstallation gestartet.", _ => "Gestartet. Das kann eine Weile dauern." }
            : $"In die Warteschlange eingereiht, Platz {place}.");
    }

    private void Trim()
    {
        foreach (var old in _jobs.Where(j => j.Status is "ok" or "failed").Skip(MaxFinished).ToList()) _jobs.Remove(old);
    }

    // ---------- Neustart ----------

    private sealed record Saved(string Id, string Op, string Name, bool Started, bool Extra, Dictionary<string, string> Args, bool Gone = false);
    private readonly Lock _disk = new();

    private void Save()
    {
        if (file is null) return;
        lock (_disk)
        {
            List<Saved> list;
            // Weitere Parameter können Lizenzschlüssel enthalten und stehen deshalb nie auf der Platte.
            lock (_gate) list = _jobs.Where(j => j.Status is "queued" or "running").Reverse().Select(j => new Saved(j.Id, j.Op, j.Name, j.Status == "running" || j.Begun, !string.IsNullOrWhiteSpace(j.Extra) || j.Order is not null, j.Args.Where(a => a.Key is not ("extra" or OwnPackaging.OrderArg or OwnPackaging.SignatureArg)).ToDictionary(), j.Gone)).ToList();
            try { if (list.Count == 0) File.Delete(file); else File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(list)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Warteschlange der Installationen nicht gespeichert: {Message}", ex.Message); }
        }
    }

    private bool _restored;
    /// <summary>Holt nach einem Neustart zurück, was noch wartete. Was gerade lief, hat vielleicht gewirkt und beginnt nicht von vorn.</summary>
    public void Restore()
    {
        if (file is null || _restored) return;
        _restored = true;
        List<Saved> list;
        try { if (!File.Exists(file)) return; list = System.Text.Json.JsonSerializer.Deserialize<List<Saved>>(File.ReadAllText(file)) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { logger.LogWarning("Warteschlange der Installationen nicht gelesen: {Message}", ex.Message); return; }
        // In der Liste steht der neueste Auftrag vorn, in der Datei der älteste.
        foreach (var s in Enumerable.Reverse(list))
        {
            // Zwischen Deinstallieren und Installieren unterbrochen: Das Programm fehlt, der zweite Teil muss noch laufen.
            var job = FromArgs(s.Id, s.Gone ? "appinstall" : s.Op, s.Name, s.Args);
            var problem = s.Gone ? null : s.Started ? "Dabei wurde das Gerät oder der Agent neu gestartet. Ob es gewirkt hat, zeigt die Liste nach der nächsten Suche."
                : job.Manager == OwnPackaging.Manager ? "Das Gerät wurde neu gestartet, bevor es losging. Bitte noch einmal starten. Geplante Pakete kommen beim nächsten Termin von selbst wieder an die Reihe."
                : s.Extra ? "Das Gerät wurde neu gestartet. Weitere Parameter merkt sich Bastion nicht, bitte noch einmal starten." : null;
            lock (_gate)
            {
                if (_jobs.Any(j => j.Id == s.Id)) continue;
                if (problem is not null) (job.Status, job.Message, job.FinishedUtc) = ("failed", problem, DateTimeOffset.UtcNow);
                // Was inzwischen neu dazukam, steht weiter hinten.
                _jobs.Insert(_jobs.FindLastIndex(j => j.Status is "queued" or "running") + 1, job);
            }
            if (problem is not null) Completed?.Invoke(s.Id, false, problem);
        }
        Save();
        Changed();
        Pump();
    }

    /// <summary>Beginnt nichts Neues mehr und wartet auf das, was gerade läuft (vor dem Update des Agents). false = es dauert zu lange.</summary>
    public async Task<bool> HoldAsync(TimeSpan limit, CancellationToken ct)
    {
        lock (_gate) _paused = true;
        for (var end = DateTimeOffset.UtcNow + limit; ; await Task.Delay(1000, ct))
        {
            lock (_gate) if (!_jobs.Any(j => j.Status == "running" || j.Begun && j.Status == "queued")) return true;
            if (DateTimeOffset.UtcNow > end) return false;
        }
    }

    public void Release()
    {
        lock (_gate) _paused = false;
        Pump();
    }

    // ---------- Abarbeiten ----------

    private void Pump()
    {
        lock (_gate)
        {
            if (_pumping || _paused || !_jobs.Any(j => j.Status == "queued")) return;
            _pumping = true;
        }
        _ = Task.Run(async () =>
        {
            while (Next() is { } job)
            {
                await _turn.WaitAsync();
                try { await RunAsync(job); }
                finally { _turn.Release(); }
            }
            if (Finished is { } f && !Busy) { try { await f(); } catch (Exception ex) { logger.LogDebug("Nachlauf: {Message}", ex.Message); } }
        });
    }

    private InstallJob? Next()
    {
        lock (_gate)
        {
            var next = _paused ? null : _jobs.LastOrDefault(j => j.Status == "queued");
            _pumping = next is not null;
            return next;
        }
    }

    /// <summary>Führt etwas Eigenes aus, wenn gerade niemand installiert. false = die Schlange ist beschäftigt.</summary>
    internal async Task<bool> TryAloneAsync(Func<Task> run)
    {
        if (Busy || !await _turn.WaitAsync(0)) return false;
        try { await run(); return true; }
        finally { _turn.Release(); }
    }

    private async Task RunAsync(InstallJob job)
    {
        try
        {
            if (IsPackage(job.Op) && Prepare is { } prepare)
            {
                await FreeAsync(job);
                if (await prepare(job) is { } missing) { Done(job, false, null, missing); return; }
            }
            if (job.Op == Reinstall.Op) await RunReinstallAsync(job);
            else if (IsPackage(job.Op)) await RunPackageAsync(job);
            else
            {
                await FreeAsync(job);
                var problem = Execute is { } run ? await run(job) : "Diesen Auftrag kennt der Agent nicht.";
                Finish(job, problem is null, job.ExitCode, problem);
            }
        }
        catch (OperationCanceledException) when (job.Removed.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ex is not WaitedTooLongException) logger.LogWarning(ex, "Installation {Package} fehlgeschlagen", job.Name);
            Done(job, false, null, ex.Message);
        }
    }

    private sealed class WaitedTooLongException(string message) : Exception(message);

    private void Waiting(InstallJob job, string? why)
    {
        lock (_gate)
        {
            // Mehrere Programme in einem Auftrag: Er ist mittendrin und lässt sich nicht mehr einfach herausnehmen.
            if (job.Status is "queued" or "running" && !(job.Gone || job.Begun && job.Items is not [_])) job.Status = why is null ? "running" : "queued";
            if (job.Wait == why) return;
            job.Wait = why;
        }
        Changed();
    }

    /// <summary>Wartet, bis am Gerät niemand sonst installiert.</summary>
    private async Task FreeAsync(InstallJob job)
    {
        string? last = null;
        while (await Foreign() is { } other)
        {
            var since = _blocked ??= DateTimeOffset.UtcNow;
            if (DateTimeOffset.UtcNow - since > Patience)
                throw new WaitedTooLongException($"Auf dem Gerät läuft seit über {(int)Patience.TotalHours} Stunden eine andere Installation ({other}). So lange wartet Bastion nicht.");
            if (other != last) job.Output.Line($"[hinweis] Wartet, auf dem Gerät läuft eine andere Installation: {last = other}");
            Waiting(job, $"Auf dem Gerät läuft eine andere Installation: {other}");
            await Task.Delay(Pause(0), job.Removed.Token);
        }
        _blocked = null;
        // Vor dem Update des Agents beginnt nichts Neues mehr.
        while (_paused && !job.Begun) await Task.Delay(1000, job.Removed.Token);
        job.Removed.Token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (job.Status == "removed") throw new OperationCanceledException(job.Removed.Token);
            if (!job.Begun) job.StartedUtc = DateTimeOffset.UtcNow;
            (job.Status, job.Wait, job.Begun) = ("running", null, true);
        }
        Save();
        Changed();
    }

    /// <summary>Wiederholt einen Schritt, solange er nur an einer anderen Installation scheitert (Code 1618 und die Meldungen von winget, apt und Co.).</summary>
    internal async Task<T> RepeatAsync<T>(InstallJob job, Func<Task<T>> run, Func<T, bool> busy, Action<string>? note = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            await FreeAsync(job);
            var result = await run();
            if (attempt >= MaxAttempts || !busy(result)) return result;
            var pause = Pause(attempt);
            (note ?? job.Output.Line)($"[hinweis] Eine andere Installation war noch nicht fertig. Neuer Versuch in {(pause.TotalSeconds < 90 ? $"{(int)pause.TotalSeconds} Sekunden" : $"{(int)pause.TotalMinutes} Minuten")} ({attempt + 1} von {MaxAttempts}).");
            Waiting(job, $"Eine andere Installation war noch nicht fertig, Versuch {attempt + 1} von {MaxAttempts} folgt gleich");
            await Task.Delay(pause, job.Removed.Token);
        }
    }

    internal static bool IsBusy(string source, int? code, string? message, string? output)
        => InstallCauses.Find(source, code, source == "winget" ? InstallCauses.InnerCode(output) : null, message, output) == "busy";

    private async Task<int> RunCommandAsync(InstallJob job, PackageCommand command, bool asUser)
    {
        job.Output.Line($"[start] {command.Display} runAs={(asUser ? "Benutzer" : "System")}{(asUser && job.Elevated ? ", mit erhöhten Rechten" : "")}");
        var (logged, logFile) = command.Args is ["download", ..] ? (command, null) : InstallerLog.For(command, asUser);
        int exit;
        try { exit = asUser && OperatingSystem.IsWindows() ? await RunAsUserAsync(job.Output, command, job.Session, job.Elevated) : await RunProcessAsync(job, logged); }
        finally { job.Log = InstallerLog.Take(logFile) ?? job.Log; }
        job.Output.Line($"[ende] Exit-Code {exit}");
        return exit;
    }

    private sealed record Outcome(bool Ok, int? Code, string? Error);

    private async Task RunPackageAsync(InstallJob job)
    {
        if (job.Manager == OwnPackaging.Manager) { await RunOwnAsync(job); return; }
        var package = $"{job.Manager}:{job.Package}";
        var verb = job.Op switch { "appupgrade" => "upgrade", "appuninstall" => "uninstall", _ => "install" };
        if (package == AppManagers.OfficeId)
        {
            await FreeAsync(job);
            var problem = verb == "upgrade" ? await OfficeUpdate.RunAsync(job.Output.Line) : "Office kann Bastion nur aktualisieren.";
            Done(job, problem is null, null, problem);
            return;
        }
        Task<int> Run(PackageCommand command, bool asUser) => RunCommandAsync(job, command, asUser);
        // Die Ausgabe dieses Versuchs allein, sonst sähe der nächste die Meldung des vorigen.
        var own = new OutputLog(60_000);
        job.Output.Watch = own.Add;
        var outcome = await RepeatAsync(job, async () =>
        {
            own.Clear();
            var (cmd, error) = await AppManagers.CommandAsync(package, verb, job.Version, job.RunAs == "user", job.Extra, job.Elevated);
            if (cmd is null) return new Outcome(false, null, error);
            if (verb == "upgrade" && cmd.Tool == "winget")
            {
                var result = await AppManagers.UpgradeWingetAsync(package, cmd, job.RunAs == "user", Run, job.Output.Line);
                return new Outcome(result.Error is null, result.Code, result.Error);
            }
            var code = await Run(cmd, job.RunAs == "user");
            var failure = AppManagers.Failure(cmd, code, LastLine(job), job.Output.ToString());
            return new Outcome(failure is null, code, failure);
        }, o => !o.Ok && IsBusy(job.Manager, o.Code, o.Error, own.ToString()));
        Done(job, outcome.Ok, outcome.Code, outcome.Error);
    }

    /// <summary>Ein Paket ist fertig: melden und für „Installationsfehler“ festhalten.</summary>
    private void Done(InstallJob job, bool ok, int? code, string? message, SoftwareDto? program = null)
    {
        if (job.Manager == OwnPackaging.Manager)
        {
            InstallReports.Add(job.Op switch { "appupgrade" => InstallActions.Upgrade, "appuninstall" => InstallActions.Uninstall, _ => InstallActions.Install }, $"{job.Manager}:{job.Package}", job.Name, job.Manager,
                ok ? null : message ?? "", code, job.Output.ToString(), job.Log, job.Version, job.Id, job.RunAs == "user", program: program);
            job.Log = null;
        }
        else if (IsPackage(job.Op))
        {
            // Fehlt das Programm nach einer Neuinstallation, ist der nächste sinnvolle Schritt eine Installation.
            InstallReports.Add(job.Op switch { "appupgrade" => InstallActions.Upgrade, "appuninstall" => InstallActions.Uninstall, Reinstall.Op when !job.Gone => job.Args.GetValueOrDefault("mode") == Reinstall.Clean ? InstallActions.CleanReinstall : InstallActions.Reinstall, _ => InstallActions.Install }, $"{job.Manager}:{job.Package}", job.Name, job.Manager,
                ok ? null : message ?? "", code, job.Output.ToString(), job.Log, job.Version, job.Id, job.RunAs == "user", !string.IsNullOrWhiteSpace(job.Extra));
            job.Log = null;
            if (job.Op == "appupgrade" || job.Op == Reinstall.Op && ok) Upgraded?.Invoke($"{job.Manager}:{job.Package}", job.Name, ok ? null : message ?? "Die Aktualisierung ist fehlgeschlagen.");
        }
        Finish(job, ok, code, message);
    }

    private void Finish(InstallJob job, bool ok, int? code, string? message)
    {
        if (message is not null) job.Output.Line($"[{(ok ? "hinweis" : "fehler")}] {message}");
        logger.LogInformation("{Name} ({Op}): {Result}{Why}", job.Name, job.Op, ok ? "fertig" : $"fehlgeschlagen{(code is { } c ? $" ({InstallCauses.Show(c)})" : "")}, {message}", job.Args.GetValueOrDefault("why") is { } why ? $" ({why})" : "");
        lock (_gate) { (job.Status, job.ExitCode, job.Message, job.FinishedUtc, job.Wait) = (ok ? "ok" : "failed", code, message, DateTimeOffset.UtcNow, null); Trim(); }
        Save();
        Changed();
        Completed?.Invoke(job.Id, ok, message);
    }

    private static string LastLine(InstallJob job) => LastLine(job.Output.ToString());
    /// <summary>Die letzte Zeile, die etwas über das Ergebnis sagt: keine eigenen Marken, keine reine Adresse, keine Werbung und kein Verweis auf ein Protokoll am Gerät.</summary>
    internal static string LastLine(string text) => text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !Noise().IsMatch(l)) ?? "";
    [GeneratedRegex(@"^(?:\[(?:start|ende|hinweis|fehler|fertig|warten)\]|https?://\S+$|Enjoy using |Did you know |Software installed as |.*(?:to the next level at|for detailed information about)\b|See the log for details|Exit code was )", RegexOptions.IgnoreCase)] private static partial Regex Noise();

    private async Task<int> RunProcessAsync(InstallJob job, PackageCommand cmd)
    {
        var psi = new ProcessStartInfo(cmd.File)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = ConsoleText.Encoding, StandardErrorEncoding = ConsoleText.Encoding,
            WorkingDirectory = OperatingSystem.IsWindows() ? Environment.SystemDirectory : "/tmp",
        };
        foreach (var a in cmd.Args) psi.ArgumentList.Add(a);
        if (!OperatingSystem.IsWindows()) { psi.Environment["LC_ALL"] = "C"; psi.Environment["LANG"] = "C"; }
        foreach (var (k, v) in cmd.Env ?? new Dictionary<string, string>()) psi.Environment[k] = v;
        using var p = VerboseLog.Start(psi)!;
        p.StandardInput.Close();
        var outTask = PumpAsync(job, p.StandardOutput);
        var errTask = PumpAsync(job, p.StandardError);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(60));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } job.Output.Line("[fehler] Zeitüberschreitung nach 60 Minuten"); return -1; }
        await Task.WhenAll(outTask, errTask);
        return p.ExitCode;
    }

    private static async Task PumpAsync(InstallJob job, StreamReader reader)
    {
        var buffer = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buffer)) > 0) job.Output.Add(new string(buffer, 0, n));
    }

    /// <summary>winget als angemeldeter Benutzer in dessen Sitzung (Pseudo-Konsole, Ausgabe ohne Steuerzeichen).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static async Task<int> RunAsUserAsync(OutputLog output, PackageCommand cmd, uint? wanted = null, bool elevated = false)
    {
        var session = SessionFor(wanted) ?? throw new InvalidOperationException("Es ist niemand am Bildschirm angemeldet.");
        var admin = elevated && ConPtyProcess.CanElevate(session);
        // Mit erhöhten Rechten nur, wenn der Verweis des Benutzers wirklich zum winget von Microsoft führt. Bis zum Ende bleibt er offen, damit ihn niemand austauscht.
        using var alias = admin && cmd.Tool == "winget" && ConPtyProcess.ProfileOf(session) is { } profile ? WingetAlias.Hold(profile) : null;
        if (elevated) output.Line(alias is not null ? "[hinweis] Läuft mit den Administratorrechten des angemeldeten Benutzers."
            : admin ? "[hinweis] winget ist beim angemeldeten Benutzer nicht wie üblich eingerichtet, es geht mit seinen normalen Rechten weiter."
            : "[hinweis] Der angemeldete Benutzer ist kein Administrator, es geht mit seinen normalen Rechten weiter.");
        // /d: Was der Benutzer für jede Eingabeaufforderung eingetragen hat, soll hier nicht mitlaufen.
        string[] args = ["/d", "/c", alias is null ? cmd.Tool : WingetAlias.Relative, .. cmd.Args];
        using var term = TerminalFactory.Start(Path.Combine(Environment.SystemDirectory, "cmd.exe"), args, Environment.SystemDirectory, 160, 40, session, alias is not null);
        var buffer = new byte[8192];
        var pump = Task.Run(async () =>
        {
            try { int n; while ((n = await term.Output.ReadAsync(buffer)) > 0) output.Add(Encoding.UTF8.GetString(buffer, 0, n)); }
            catch (IOException) { }
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(60));
        var code = await term.WaitForExitAsync(cts.Token);
        await Task.WhenAny(pump, Task.Delay(2000));
        return code;
    }

    /// <summary>Die gewünschte Sitzung, solange dort noch jemand angemeldet ist, sonst der Bildschirm am Gerät und zuletzt eine aktive Remotedesktop-Sitzung.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static uint? SessionFor(uint? wanted)
    {
        var people = Remote.Windows.WindowsSessions.List().Where(s => s.User.Length > 0).ToList();
        if (wanted is { } id) return people.Exists(s => s.Id == id) ? id : null;
        var screen = Remote.Windows.Native.WTSGetActiveConsoleSessionId();
        return people.Find(s => s.Id == screen)?.Id ?? people.Find(s => s.State == "Aktiv")?.Id;
    }

    /// <summary>Eintrag aus dem Reiter „Software“ entfernen. Der Fehler kommt zurück, gemeldet ist er dann schon.</summary>
    internal async Task<string?> UninstallAsync(InstallJob job)
    {
        var result = await RepeatAsync(job, () => SoftwareActions.UninstallAsync(job.Args, job.Output), r => r.Error is not null && IsBusy(r.Source, r.Code, r.Error, r.Log));
        job.ExitCode = result.Code;
        if (result.Error is null) job.Output.Line($"[fertig] {result.Text}");
        InstallReports.Add(InstallActions.Uninstall, result.Key, result.Name, result.Source, result.Error, result.Code, job.Output.ToString(), result.Log, result.Version, job.Id, result.User);
        return result.Error;
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07]*\x07|\x1B[()][A-Z0-9]|[\x00-\x08\x0B\x0C\x0E-\x1F]")] private static partial Regex Control();

    /// <summary>Farben, Cursorbewegungen und andere Steuerzeichen entfernen; Zeilenende und Wagenrücklauf bleiben.</summary>
    internal static string StripControl(string text) => Control().Replace(text.Replace("\b", ""), "");

    internal static bool IsSpinner(string line)
    {
        var t = line.Trim();
        return t.Length > 0 && t.Length <= 2 && t.All(c => c is '-' or '\\' or '|' or '/');
    }
}
