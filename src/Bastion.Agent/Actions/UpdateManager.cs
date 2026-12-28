using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Agent.Platform;
using Bastion.Extensions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Updates des Betriebssystems. Suche und Installation dauern Minuten, deshalb laufen sie im Hintergrund;
/// die Weboberfläche fragt den Stand ab (<see cref="AgentActions.Updates"/>). Windows über die Windows-Update-API
/// (COM, per PowerShell), Linux über apt bzw. dnf, sonst (zypper, pacman, Homebrew) über UnixPackages.
/// </summary>
public sealed partial class UpdateManager(ILogger<UpdateManager> logger, LogBuffer? log = null, OwnPackageOrders? own = null)
{
    private readonly object _gate = new();
    private DateTimeOffset? _scanned;
    private string? _source;
    private List<UpdateDto> _available = [];
    /// <summary>Nur Windows: zur Auswahl angeboten, zum Beispiel eine Vorschau. Zählt nicht als ausstehend.</summary>
    private List<UpdateDto> _optional = [];
    private List<UpdateDto> _history = [];
    /// <summary>Kategorien der ausstehenden Windows-Updates, null außerhalb von Windows.</summary>
    private List<UpdateCategoryDto>? _categories;
    private string? _lastError;

    /// <summary>Was gerade läuft, mit dem Stand für den Balken. Suchen und Installieren dürfen zugleich laufen (ab 0.84.0).</summary>
    private sealed class Work(string op, string message) { public readonly string Op = op; public string Message = message; public int Percent; }
    private Work? _scan, _install;
    /// <summary>Wozu ein Fortschritt gehört, sagt der Ablauf, aus dem er kommt.</summary>
    private readonly AsyncLocal<Work?> _current = new();
    /// <summary>Suche, die nach der Warteschlange oder der laufenden Suche fällig ist.</summary>
    private string? _next;
    private List<AppVersionDto> _apps = [];
    private List<string> _managers = [];
    /// <summary>Weitere Quellen (ab 0.67.0): Docker, Firmware, macOS, Store, BIOS … Null, solange noch nicht gesucht wurde.</summary>
    private List<ExtraUpdateDto>? _extras;
    private List<string> _extraNotes = [];
    /// <summary>Mac: Kennungen aus der Software-Liste, deren neueste Version bekannt ist (ab 0.67.1).</summary>
    private List<string>? _compared;
    /// <summary>Programme mit passendem Paket in einer Erweiterung (ab 0.69.0), null = es gibt keine Erweiterung.</summary>
    private List<PackageMatchDto>? _matches;
    private List<string> _matchNotes = [];
    private readonly UpdateFailures _failures = new(Path.Combine(AgentPaths.DefaultDataDirectory(), "update-failures.json"));
    private readonly UpdateSuccesses _successes = new(Path.Combine(AgentPaths.DefaultDataDirectory(), "update-successes.json"));
    private readonly UpdateRuns _runs = new();

    /// <summary>Windows, Linux mit apt, dnf, zypper oder pacman, macOS (Homebrew, lässt sich nachinstallieren).</summary>
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || (OperatingSystem.IsLinux() && UnixPackages.Managers().Count > 0);

    /// <summary>Linux mit apt oder dnf: Updates kommen aus dem eigenen Suchlauf, sonst aus <see cref="UnixPackages"/>.</summary>
    private static bool ClassicLinux => OperatingSystem.IsLinux() && UnixPackages.Managers() is ["apt"] or ["dnf"];

    private DateTimeOffset? _appsScanned;
    /// <summary>Stand von <see cref="SoftwareActions.Fingerprint"/> beim letzten Suchlauf.</summary>
    private string? _programs;

    /// <summary>
    /// Seit dem letzten Suchlauf kam am Gerät selbst ein Programm dazu oder ging weg (ab 0.91.1). Ohne neue Suche böte „Software installieren“ für ein
    /// entferntes Programm bis zu zwölf Stunden lang nur „Aktualisieren“ an. Nur unter _gate aufrufen.
    /// </summary>
    private bool ProgramsChanged()
        => _appsScanned is { } at && DateTimeOffset.UtcNow - at > TimeSpan.FromSeconds(15) && _scan is null && _installs is not { Busy: true }
            && SoftwareActions.Fingerprint() is { } now && _programs is { } before && now != before;
    /// <summary>Ausgabe der laufenden oder letzten Installation für den Reiter „Updates“ (ab 0.60.0).</summary>
    private readonly OutputLog _output = new(48_000);

    private InstallJobs? _installs;
    /// <summary>Installationen aus dem Dialog mit Konsolenausgabe (ab 0.23.0).</summary>
    private InstallJobs Installs
    {
        get
        {
            lock (_gate)
            {
                if (_installs is null)
                {
                    _installs = new InstallJobs(logger, Path.Combine(AgentPaths.DefaultDataDirectory(), "install-queue.json"))
                    {
                        Completed = Complete, Upgraded = (id, name, error) => Track(id, name, error), Execute = ExecuteAsync, OwnFiles = own, RestartNeeded = id => _reboots[id] = true,
                        Prepare = job => Care.PrepareAsync(job.Manager, job.Op != "appuninstall", job.Output),
                        // Erst wenn alles abgearbeitet ist, lohnt sich der Blick auf den neuen Stand.
                        Finished = () => { string op; lock (_gate) (op, _next) = (_next ?? "appscan", null); Scan(op, again: true); return Task.CompletedTask; },
                    };
                }
                return _installs;
            }
        }
    }

    /// <summary>Wie alt ein Suchlauf höchstens sein darf, bevor das Inventar einen neuen anstößt (ab 0.27.0).</summary>
    public static readonly TimeSpan ScanInterval = TimeSpan.FromHours(12);

    /// <summary>
    /// Anzahl ausstehender System- und Anwendungs-Updates für das Inventar (Cockpit). Stößt im Hintergrund einen
    /// Suchlauf an, wenn der letzte älter als <see cref="ScanInterval"/> ist; bis dahin null.
    /// </summary>
    public (int? Os, int? Apps) Counts()
    {
        if (!Supported) return (null, null);
        string? start = null;
        (int?, int?) result;
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (_scan is null)
                start = _scanned is null || now - _scanned > ScanInterval ? "scan"
                    : _appsScanned is null || now - _appsScanned > ScanInterval || ProgramsChanged() ? "appscan" : null;
            result = (_scanned is null ? null : OperatingSystem.IsWindows() ? PendingUpdates.Windows(_available).Count : _available.Count,
                // Unter Linux und macOS sind die Paket-Updates schon die System-Updates.
                _appsScanned is null || !OperatingSystem.IsWindows() ? null : _apps.Count(a => !string.IsNullOrEmpty(a.Available) && a.Available != a.Version));
        }
        if (start is not null) Scan(start);
        return result;
    }

    /// <summary>
    /// Ausstehende Software-Updates aus winget, Homebrew und Erweiterungen für das Inventar (Seite „Ausstehende Software-Updates“);
    /// null, solange noch nicht gesucht wurde. System-Updates (Windows Update, apt, dnf …) zählen nicht dazu.
    /// </summary>
    public IReadOnlyList<AppVersionDto>? AppUpdateList()
    {
        lock (_gate)
            return _appsScanned is null ? null : PendingUpdates.Software(_apps);
    }

    /// <summary>Ausstehende Windows-Updates für das Inventar (Kundenseite, Reiter „Updates“; ab 0.44.0); null, solange noch nicht gesucht wurde.</summary>
    public IReadOnlyList<UpdateDto>? OsUpdateList()
    {
        if (!OperatingSystem.IsWindows()) return null;
        lock (_gate)
            return _scanned is null ? null : PendingUpdates.Windows(_available).Take(PendingUpdates.MaxSystem).ToList();
    }

    /// <summary>Optionale Windows-Updates für das Inventar (ab 0.94.4); null, solange noch nicht gesucht wurde.</summary>
    public IReadOnlyList<UpdateDto>? OptionalUpdateList()
    {
        if (!OperatingSystem.IsWindows()) return null;
        lock (_gate)
            return _scanned is null ? null : _optional.Take(PendingUpdates.MaxSystem).ToList();
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<JobResultDto> _results = new();
    /// <summary>Ergebnisse fertiger Aufträge, die der Server noch nicht kennt (für den Activity Feed; ab 0.46.0).</summary>
    public bool TryPeekResult([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JobResultDto? result) => _results.TryPeek(out result);
    public void DropResult() => _results.TryDequeue(out _);
    internal void Complete(string jobId, bool ok, string? message) => _results.Enqueue(new JobResultDto(jobId, ok, message ?? "", _reboots.TryRemove(jobId, out var reboot) ? reboot : null, _partial.TryRemove(jobId, out _)));
    /// <summary>Aufträge mit Windows-Updates: Braucht Windows danach einen Neustart?</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _reboots = new();
    /// <summary>Aufträge, bei denen Windows nur einen Teil fehlerfrei installiert hat.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _partial = new();

    private int _revision;
    /// <summary>Zählt fertige Suchläufe. Ändert sich der Wert, schickt der Agent gleich ein neues Inventar (ab 0.44.0).</summary>
    public int Revision => Volatile.Read(ref _revision);

    public AgentActionResult State(IReadOnlyDictionary<string, string>? args = null)
    {
        // Fortschritt laufender Aufträge (ab 0.56.0): nur die Aufträge, ohne Suche und ohne die langen Listen.
        if (args?.GetValueOrDefault("jobs") == "1")
            return new(true, "", JsonSerializer.Serialize(new UpdateStateDto(null, null, [], [], null, 0, null, null, false, Supported, Installs: Installs.Snapshot()), JsonSerializerOptions.Web));
        // Beim ersten Öffnen gleich suchen; der Dialog „Software installieren“ braucht nur die Anwendungen.
        var appsOnly = args?.GetValueOrDefault("apps") == "1";
        bool first;
        lock (_gate) first = (appsOnly ? _appsScanned is null && _scanned is null : _scanned is null) && _scan is null && _lastError is null || appsOnly && ProgramsChanged();
        if (first && Supported) Scan(appsOnly ? "appscan" : "scan");
        return Current(withInstalls: true);
    }

    /// <summary>Stand für das Inventar (ab 0.46.0), ohne selbst zu suchen; null, solange noch nicht gesucht wurde.</summary>
    public AgentActionResult? Snapshot()
    {
        lock (_gate) if (_scanned is null) return null;
        return Current(withInstalls: false);
    }

    /// <summary>Stand für das Agent-Fenster (ab 0.53.0), ohne selbst zu suchen.</summary>
    public UpdateStateDto Peek() => Dto(withInstalls: false);

    private AgentActionResult Current(bool withInstalls) => new(true, "", JsonSerializer.Serialize(Dto(withInstalls), JsonSerializerOptions.Web));

    /// <summary>Weitere Quellen samt Programmen, die eine Erweiterung übernehmen kann. Nur unter _gate aufrufen.</summary>
    private List<ExtraUpdateDto>? AllExtras() => _matches is null ? _extras : [.. _extras ?? [], .. PackageSources.Extras(_matches)];

    private UpdateStateDto Dto(bool withInstalls)
    {
        var office = OfficeUpdate.Read();
        lock (_gate)
            return new UpdateStateDto(_scanned, _source, _available, [.. _history.Concat(_successes.List()).OrderByDescending(h => h.Date)], (_install ?? _scan)?.Op, (_install ?? _scan)?.Percent ?? 0, (_install ?? _scan)?.Message, _lastError,
                DeviceHealth.RebootReasons().Count > 0, Supported, _apps, _managers, AppManagers.Installable(), withInstalls ? Installs.Snapshot() : null, withInstalls ? _output.ToString() : null,
                AllExtras(), _extraNotes.Count + _matchNotes.Count > 0 ? [.. _extraNotes, .. _matchNotes] : null, office, _compared, _failures.List(), _matches, _runs.List(), Flatpak.State, Queue: true, Categories: _categories, Optional: _optional.Count > 0 ? _optional : null);
    }

    public AgentActionResult Action(IReadOnlyDictionary<string, string> args)
    {
        if (!Supported) return new AgentActionResult(false, "Auf diesem Gerät gibt es keine bekannte Paketverwaltung (apt, dnf, zypper, pacman).");
        var op = args.TryGetValue("op", out var o) ? o : "";
        if (op is not ("scan" or "install" or "appscan" or "appinstall" or "appupgrade" or "appreinstall" or "appuninstall" or "sourceinstall" or "wingetinstall" or "brewinstall" or "flathubinstall" or "appdismiss" or "appcancel" or "extra")) return new AgentActionResult(false, "Unbekannte Aktion.");
        if (op == "appdismiss")
            return Installs.Dismiss(args.GetValueOrDefault("id") ?? "") ? new AgentActionResult(true, "Eintrag entfernt.") : new AgentActionResult(false, "Der Eintrag läuft noch oder ist schon weg.");
        if (op == "appcancel")
            return Installs.Remove(args.GetValueOrDefault("id") ?? "") ? new AgentActionResult(true, "Aus der Warteschlange entfernt.") : new AgentActionResult(false, "Der Eintrag läuft schon oder ist nicht mehr da.");
        if (op.StartsWith("app", StringComparison.Ordinal) || op is "sourceinstall" or "wingetinstall" or "brewinstall" or "flathubinstall")
        {
            if (op == "wingetinstall" && !OperatingSystem.IsWindows()) return new AgentActionResult(false, "winget gibt es nur unter Windows.");
            if (op == "brewinstall" && !UnixPackages.Installable().Contains("brew"))
                return new AgentActionResult(false, OperatingSystem.IsMacOS() ? "Homebrew ist schon installiert." : "Homebrew gibt es hier nur auf dem Mac.");
            if (op == "flathubinstall" && !UnixPackages.Installable().Contains(Flatpak.Flathub)) return new AgentActionResult(false, Flatpak.Installed ? "Flathub ist schon eingerichtet." : "Flatpak ist auf diesem Gerät nicht installiert.");
            var id = args.TryGetValue("id", out var x) ? x : "";
            if (op is "appinstall" or "appupgrade" or "appreinstall" or "appuninstall" && !AppManagers.ValidId(id)) return new AgentActionResult(false, "Ungültige Paket-Kennung.");
            var source = op == "sourceinstall" ? PackageSources.Find(id) : null;
            if (op == "sourceinstall" && source is not { IsInstalled: false })
                return new AgentActionResult(false, source is null ? "Für diese Paketverwaltung gilt auf dem Gerät keine Paketquelle." : $"{source.Manifest.Name} ist schon installiert.");
            if (op == "wingetinstall" && !AppManagers.Installable().Contains("winget"))
                return new AgentActionResult(false, AppManagers.WingetPath() is not null ? "winget ist schon installiert." : "winget braucht Windows 10 1809, Windows Server 2019 oder neuer.");
            if (op is "appinstall" or "appupgrade" or "appreinstall" or "appuninstall")
            {
                // Mit Ausgabe in der Liste „Laufende und abgeschlossene Installationen“; mehrere Aufträge laufen nacheinander.
                var version = args.GetValueOrDefault("version");
                if (!AppManagers.ValidVersion(version)) return new AgentActionResult(false, "Ungültige Version.");
                var asUser = args.GetValueOrDefault("runAs") == "user";
                if (asUser && !(OperatingSystem.IsWindows() && id.StartsWith("winget:", StringComparison.Ordinal)))
                    return new AgentActionResult(false, "Als angemeldeter Benutzer geht es nur mit winget unter Windows.");
                var name = (args.GetValueOrDefault("name") ?? "").Trim();
                if (name.Length > 120 || name.Any(char.IsControl)) name = "";
                var extra = args.GetValueOrDefault("extra");
                if (AppManagers.SplitArguments(extra) is null) return new AgentActionResult(false, "Die weiteren Parameter enthalten unerlaubte Zeichen (& | < > ^ % !) oder ein offenes Anführungszeichen.");
                var mode = op == Reinstall.Op ? args.GetValueOrDefault("mode") ?? Reinstall.Over : null;
                if (mode is not null && !Reinstall.Allows(id, mode)) return new AgentActionResult(false, "So lässt sich dieses Programm nicht neu installieren.");
                return Queued(Installs.Enqueue(op, id, name, op == Reinstall.Op ? null : version, asUser, op == Reinstall.Op ? null : extra, mode, args));
            }
            if (op != "appscan") return Queued(Installs.Enqueue(op, op switch { "wingetinstall" => "winget", "brewinstall" => "Homebrew", "flathubinstall" => "Flathub", _ => source!.Manifest.Name }, args));
            lock (_gate) if (_scan is not null) return new AgentActionResult(false, "Es wird gerade nach Updates gesucht.");
            var job = InstallJobs.NewId();
            Scan(op, job);
            return new AgentActionResult(true, "Anwendungen werden geprüft.", AgentActions.JobPrefix + job);
        }
        if (op == "extra")
        {
            // Mehrere Einträge ab Agent 0.75.0 in „ids“, einzeln wie bisher in „id“.
            var extras = (args.GetValueOrDefault("ids") is { Length: > 0 } list ? list : args.GetValueOrDefault("id") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
            if (ExtraRefusal(extras) is { } no) return new AgentActionResult(false, no);
            return Queued(Batch(op, extras, args));
        }
        var ids = (args.TryGetValue("ids", out var i) ? i : "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ids.Any(id => !SafeId().IsMatch(id))) return new AgentActionResult(false, "Ungültige Update-Kennung.");
        lock (_gate)
        {
            if (Refusal(op, op == "scan" ? _scan?.Op : null, ids.Length, _available.Count) is { } refusal) return new AgentActionResult(false, refusal);
        }
        if (op == "install")
        {
            // Gesperrt hat sie jemand im Patchmanagement. Das gilt auch für Benutzer, die im Agent-Fenster auf „Installieren“ klicken.
            var blocked = WindowsAutomatic.Blocked();
            if (blocked.Count > 0)
            {
                if (ids.Length == 0) lock (_gate) ids = [.. _available.Select(u => u.Id)];
                ids = [.. ids.Where(id => !blocked.Contains(id))];
                if (ids.Length == 0) return new AgentActionResult(false, "Diese Updates sind im Patchmanagement gesperrt.");
            }
            return Queued(Batch(op, ids, args));
        }
        var number = InstallJobs.NewId();
        Scan(op, number);
        return new AgentActionResult(true, "Suche nach Updates gestartet.", AgentActions.JobPrefix + number);
    }

    private static AgentActionResult Queued((string Id, string Text) entry) => entry.Id.Length == 0 ? new(false, entry.Text) : new(true, entry.Text, AgentActions.JobPrefix + entry.Id);

    /// <summary>Mehrere Updates in einem Eintrag. Was schon wartet oder läuft, kommt nicht ein zweites Mal dazu.</summary>
    private (string Id, string Text) Batch(string op, string[] ids, IReadOnlyDictionary<string, string> args)
    {
        var open = Installs.Open(op, ids);
        var left = open.Length > 0 ? open : ids;
        string name;
        lock (_gate)
            name = left is [var only] ? op == "extra" ? ExtraName(only) : _available.Concat(_optional).FirstOrDefault(u => u.Id == only)?.Title ?? (only == AppManagers.OfficeId ? "Microsoft 365 / Office" : only)
                : left.Length == 0 ? "Alle verfügbaren Updates" : op == "extra" ? $"{left.Length} Programme" : $"{left.Length} Updates";
        var clean = new Dictionary<string, string> { ["op"] = op, ["ids"] = string.Join(',', left), ["quit"] = args.GetValueOrDefault("quit") ?? "", ["why"] = args.GetValueOrDefault("why") ?? "" };
        return Installs.Enqueue(op, name, clean);
    }

    /// <summary>Deinstallation aus dem Reiter „Software“. Was dagegen spricht, steht sofort in der Antwort.</summary>
    public async Task<AgentActionResult> UninstallAsync(IReadOnlyDictionary<string, string> args)
    {
        var (refusal, name) = await SoftwareActions.CheckUninstallAsync(args);
        return refusal ?? Queued(Installs.Enqueue("uninstall", name, args.Where(a => a.Key is "id" or "with").ToDictionary()));
    }

    /// <summary>Auftrag für ein eigenes Paket (ab 0.98.0).</summary>
    public AgentActionResult OwnPackage(IReadOnlyDictionary<string, string> args)
    {
        if (own is null || !OperatingSystem.IsWindows()) return new(false, "Eigene Pakete gibt es bisher nur unter Windows.");
        var (order, refusal) = own.Read(args);
        return order is null ? new(false, refusal ?? "Diesen Auftrag versteht der Agent nicht.") : Queued(Installs.Enqueue(order, args));
    }

    /// <summary>Nach dem Start: Was noch wartete, geht weiter.</summary>
    public void Restore() { if (Supported) Installs.Restore(); }

    /// <summary>Schickt den Stand der Warteschlange, sobald er sich ändert.</summary>
    internal Task WatchInstallsAsync(Func<IReadOnlyList<InstallJobDto>, Task> send, CancellationToken ct) => Installs.WatchAsync(send, ct);
    /// <inheritdoc cref="InstallJobs.HoldAsync"/>
    internal Task<bool> HoldInstallsAsync(TimeSpan limit, CancellationToken ct) => Installs.HoldAsync(limit, ct);
    internal void ReleaseInstalls() => Installs.Release();

    private const int MaxExtras = 100;

    /// <summary>Warum sich diese Einträge aus „Weitere Quellen“ nicht starten lassen, null = es geht.</summary>
    internal static string? ExtraRefusal(string[] ids)
    {
        if (ids.Length == 0 || ids.Length > MaxExtras) return ids.Length == 0 ? "Unbekannter Eintrag." : $"Höchstens {MaxExtras} Einträge auf einmal.";
        // Das BIOS wird beim nächsten Neustart beschrieben, das soll niemand nebenbei mit auswählen.
        if (ids.Length > 1 && ids.Contains(VendorUpdates.BiosId)) return "Das BIOS lässt sich nur einzeln aktualisieren.";
        foreach (var id in ids)
        {
            var takeover = PackageSources.Takeover(id);
            if (takeover is null && !ExtraUpdates.ValidId(id)) return "Unbekannter Eintrag.";
            if (takeover is { Source.IsInstalled: false } missing) return $"{missing.Source.Manifest.Name} ist auf diesem Gerät nicht installiert.";
        }
        return null;
    }

    /// <summary>Warum Suche oder Installation jetzt nicht beginnt. Office kennt nur der Server als veraltet, genannte Kennungen gelten deshalb auch bei leerer eigener Liste.</summary>
    internal static string? Refusal(string op, string? running, int ids, int available)
        => running is not null ? running == "scan" ? "Es wird gerade nach Updates gesucht." : "Es werden gerade Updates installiert."
            : op == "install" && ids == 0 && available == 0 ? "Es sind keine Updates verfügbar." : null;

    // Windows: GUID (UpdateID) mit optionaler Revision; Linux: Paketname.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+:_@-]{0,127}$")] private static partial Regex SafeId();

    /// <summary>Sucht im Hintergrund alles neu, zum Beispiel nach einer geänderten Vorgabe.</summary>
    public void Rescan() => Scan("scan", again: true);

    /// <summary>Sucht im Hintergrund. op = scan (alles) oder appscan (nur Anwendungen).</summary>
    /// <param name="again">Läuft schon eine Suche, folgt danach eine zweite, weil die laufende den neuen Stand nicht kennt.</param>
    private void Scan(string op, string? jobId = null, bool again = false)
    {
        var work = new Work(op, op == "scan" ? "Suche nach Updates …" : "Anwendungen werden geprüft …");
        lock (_gate)
        {
            if (_scan is not null)
            {
                if (again) _next = op == "scan" ? op : _next ?? op;
                if (jobId is not null) Complete(jobId, false, "Es wurde gerade schon gesucht.");
                return;
            }
            _scan = work;
            // Woran das Installieren gescheitert ist, soll die Suche danach nicht verdecken.
            if (!again) _lastError = null;
        }
        _ = Task.Run(async () =>
        {
            _current.Value = work;
            try
            {
                var programs = SoftwareActions.Fingerprint();
                lock (_gate) _programs = programs;
                string? failed = null;
                if (op == "scan")
                {
                    // Scheitert die Hauptsuche, sollen die weiteren Quellen trotzdem erscheinen.
                    try { await ScanAsync(); }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Suche nach Updates fehlgeschlagen");
                        failed = ex.Message;
                    }
                    await CheckSourcesAsync();
                }
                else await AppScanAsync();
                // Auf dem Mac braucht der Reiter „Software“ den Vergleich der Apps, dort gehört er auch zur Suche nach Anwendungen.
                if (op == "scan" || OperatingSystem.IsMacOS()) await ExtraScanAsync();
                Interlocked.Increment(ref _revision);
                if (failed is not null) lock (_gate) _lastError = failed;
                else log?.Resolve(nameof(UpdateManager), op);
                if (jobId is not null) Complete(jobId, failed is null, failed);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Updates: {Op} fehlgeschlagen", op);
                lock (_gate) _lastError = ex.Message;
                if (jobId is not null) Complete(jobId, false, ex.Message);
            }
            finally
            {
                string? next;
                lock (_gate)
                {
                    _scan = null;
                    // Solange noch etwas in der Schlange steht, sucht sie am Ende selbst.
                    next = _next is not null && _installs is not { Busy: true } ? _next : null;
                    if (next is not null) _next = null;
                }
                if (next is not null) Scan(next);
            }
        });
    }

    /// <summary>Erledigt einen Eintrag der Warteschlange, der kein einzelnes Paket ist. Gibt den Fehler zurück oder null.</summary>
    private async Task<string?> ExecuteAsync(InstallJob job)
    {
        if (job.Op == "uninstall")
        {
            lock (_gate) _next ??= "appscan";
            return await Installs.UninstallAsync(job);
        }
        var ids = job.Items ?? [];
        var quit = job.Args.GetValueOrDefault("quit") switch { "ask" => QuitMode.Ask, "force" => QuitMode.Force, _ => QuitMode.Leave };
        var work = new Work(job.Op, job.Op switch
        {
            "install" => "Updates werden heruntergeladen …", "extra" => ids.Length == 1 ? $"{job.Name} wird vorbereitet …" : $"{ids.Length} Programme werden vorbereitet …",
            "flathubinstall" => "Flathub wird eingerichtet …", _ => $"{job.Name} wird installiert …",
        });
        lock (_gate)
        {
            _install = work;
            _lastError = null;
            // Nach dem Einschalten anderer Microsoft-Produkte kommen neue Windows-Updates dazu, und nach jedem Update stimmen die weiteren Quellen nicht mehr.
            _next = job.Op is "install" or "extra" ? "scan" : _next ?? "appscan";
        }
        _output.Clear();
        _runs.Clear();
        _current.Value = work;
        _job = job;
        try
        {
            string? failed;
            try
            {
                failed = job.Op switch
                {
                    "sourceinstall" => await SetupSourceAsync(ids[0]),
                    "wingetinstall" => await AppManagers.InstallWingetAsync(),
                    "brewinstall" => await UnixPackages.InstallBrewAsync(),
                    "flathubinstall" => await Flatpak.AddFlathubAsync(),
                    "extra" => await ExtrasAsync(ids, quit),
                    "install" => await InstallAsync(ids, quit),
                    _ => "Diesen Auftrag kennt der Agent nicht.",
                };
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Updates: {Op} fehlgeschlagen", job.Op);
                failed = ex.Message;
                _output.Line($"[fehler] {failed}");
            }
            lock (_gate) if (failed is not null) _lastError = failed;
            if (failed is null) log?.Resolve(nameof(UpdateManager), job.Op);
            // Der nächste Eintrag beginnt mit leerer Ausgabe, das Ende bleibt deshalb am Eintrag stehen.
            job.Output.Add(_output.ToString());
            return failed;
        }
        finally { lock (_gate) _install = null; _job = null; }
    }

    /// <summary>Eintrag, den <see cref="ExecuteAsync"/> gerade abarbeitet.</summary>
    private InstallJob? _job;

    private void Progress(int percent, string message)
    {
        lock (_gate) if ((_current.Value ?? _install ?? _scan) is { } work) (work.Percent, work.Message) = (percent, message);
    }

    // ---------- Windows ----------
    private const string WindowsScan = """
        $session = New-Object -ComObject Microsoft.Update.Session
        $searcher = $session.CreateUpdateSearcher()
        $source = 'Windows Update'
        $wsus = (Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' -ErrorAction SilentlyContinue).WUServer
        $useWsus = (Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU' -ErrorAction SilentlyContinue).UseWUServer
        if ($wsus -and $useWsus -eq 1) { $source = 'WSUS' }
        elseif ((New-Object -ComObject Microsoft.Update.ServiceManager).Services | Where-Object { $_.IsDefaultAUService -and $_.Name -like '*Microsoft Update*' }) { $source = 'Microsoft Update' }
        function Get-Category($u) {
            $c = @($u.Categories | Where-Object { $_.Type -eq 'UpdateClassification' } | Select-Object -First 1)
            if ($c) { $c[0].Name } else { $null }
        }
        # Installiert, aber erst nach dem Neustart fertig: Windows nennt es bis dahin weiter als nicht installiert.
        $rebooting = $false; $done = @{}
        try {
            $rebooting = [bool](New-Object -ComObject Microsoft.Update.SystemInfo).RebootRequired
            if ($rebooting) {
                $boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime()
                $total = $searcher.GetTotalHistoryCount()
                if ($total -gt 0) { foreach ($h in $searcher.QueryHistory(0, [Math]::Min($total, 100))) { if ($h.Operation -eq 1 -and (2, 3) -contains $h.ResultCode -and $h.Date -gt $boot) { $done[$h.UpdateIdentity.UpdateID] = $true } } }
            }
        } catch { }
        $waiting = @{}
        $known = @{}
        function Get-Entries($updates, $optional) { foreach ($u in $updates) {
            if ($u.RebootRequired -or ($rebooting -and $done.ContainsKey($u.Identity.UpdateID))) { $waiting[$u.Identity.UpdateID] = $u.Title; continue }
            foreach ($c in $u.Categories) {
                if ($c.CategoryID -and -not $known.ContainsKey($c.CategoryID)) { $known[$c.CategoryID] = [pscustomobject]@{ id = $c.CategoryID; name = $c.Name; description = $c.Description; type = $c.Type } }
            }
            [pscustomobject]@{
                id = $u.Identity.UpdateID; title = $u.Title; kb = $(if ($u.KBArticleIDs.Count -gt 0) { 'KB' + $u.KBArticleIDs.Item(0) } else { $null })
                category = Get-Category $u; severity = $u.MsrcSeverity; sizeBytes = [long]$u.MaxDownloadSize
                status = $(if ($u.IsDownloaded) { 'downloaded' } else { 'available' })
                date = $(if ($u.LastDeploymentChangeTime) { $u.LastDeploymentChangeTime.ToUniversalTime().ToString('o') } else { $null })
                rebootRequired = ($u.InstallationBehavior.RebootBehavior -ne 0)
                # Typ 2 ist ein Treiber. Nicht jeder nennt auch die Klasse dafür.
                categories = (@(@($u.Categories | ForEach-Object { $_.CategoryID }) + $(if ($u.Type -eq 2) { 'ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0' }) | Where-Object { $_ } | Select-Object -Unique) -join ',')
                # Steht so im Treiber und ist in jeder Sprache gleich. Der Titel nennt sie bei neueren Treibern nicht mehr.
                driverClass = $(if ($u.Type -eq 2 -and $u.DriverClass) { [string]$u.DriverClass } else { $null })
                # BrowseOnly: Windows zählt es zu den optionalen, obwohl es die normale Suche findet.
                optional = $(if ($optional -or $u.BrowseOnly) { $true } else { $null })
            }
        } }
        $found = $searcher.Search('IsInstalled=0 and IsHidden=0').Updates
        $all = @(Get-Entries $found $false)
        $available = @($all | Where-Object { -not $_.optional })
        # Was Windows nur zur Auswahl anbietet (Vorschau), nennt die normale Suche nicht. Ältere Systeme kennen die Bedingung nicht.
        $optional = @($all | Where-Object { $_.optional }); $note = $null
        try {
            $found = $searcher.Search("IsInstalled=0 and IsHidden=0 and DeploymentAction='OptionalInstallation'").Updates
            $seen = @($all | ForEach-Object { $_.id })
            $optional += @(Get-Entries $found $true | Where-Object { $seen -notcontains $_.id })
        } catch { $note = $_.Exception.Message }
        $count = $searcher.GetTotalHistoryCount()
        $history = @()
        if ($count -gt 0) {
            $history = foreach ($h in $searcher.QueryHistory(0, [Math]::Min($count, 100))) {
                if ($h.Operation -ne 1 -or -not $h.Title) { continue }
                [pscustomobject]@{
                    id = $h.UpdateIdentity.UpdateID; title = $h.Title
                    kb = $(if ($h.Title -match '(KB\d+)') { $Matches[1] } else { $null })
                    category = $null; severity = $null; sizeBytes = $null
                    status = switch ($h.ResultCode) { 2 { 'installed' } 3 { 'installed' } 4 { 'failed' } 5 { 'failed' } default { 'pending' } }
                    # Windows nennt die Zeit schon in UTC, nur ohne es dazuzuschreiben. ToUniversalTime zöge die Zeitzone ein zweites Mal ab.
                    date = [DateTime]::SpecifyKind($h.Date, [DateTimeKind]::Utc).ToString('o'); rebootRequired = $false
                    reason = $(if ($h.ResultCode -ge 3) { '0x' + $h.HResult.ToString('X8') } else { $null })
                    client = $(if ($h.ClientApplicationID) { $h.ClientApplicationID } else { $null })
                }
            }
        }
        [pscustomobject]@{ source = $source; available = @($available); optional = @($optional); optionalNote = $note; waiting = @($waiting.Values); history = @($history); categories = @($known.Values) } | ConvertTo-Json -Depth 4 -Compress
        """;

    private const string WindowsInstall = """
        $session = New-Object -ComObject Microsoft.Update.Session
        $session.ClientApplicationID = 'Bastion RMM'
        $searcher = $session.CreateUpdateSearcher()
        $ids = @($env:BASTION_ARG_IDS -split ',' | Where-Object { $_ })
        $found = $searcher.Search('IsInstalled=0 and IsHidden=0').Updates
        $list = New-Object -ComObject Microsoft.Update.UpdateColl
        $added = @{}
        function Add-Chosen($updates) {
            foreach ($u in $updates) {
                $key = $u.Identity.UpdateID
                # PowerShell wertet -and und -or gleichrangig von links aus, deshalb die Klammern.
                if (-not $added.ContainsKey($key) -and (($ids -contains $key) -or ($ids.Count -eq 0 -and -not $u.BrowseOnly))) {
                    if (-not $u.EulaAccepted) { $u.AcceptEula() }
                    [void]$list.Add($u); $added[$key] = $true
                }
            }
        }
        Add-Chosen $found
        # Optionale nur, wenn sie jemand ausdrücklich gewählt hat.
        if ($ids.Count -gt $list.Count) {
            try {
                $extra = $searcher.Search("IsInstalled=0 and IsHidden=0 and DeploymentAction='OptionalInstallation'").Updates
                Add-Chosen $extra
            }
            catch { [Console]::Out.WriteLine("log Optionale Updates nicht gefunden: $($_.Exception.Message)") }
        }
        # Was Windows nicht mehr anbietet: Hat es inzwischen jemand anderes installiert?
        foreach ($id in @($ids | Where-Object { -not $added.ContainsKey($_) })) {
            $there = $false
            try { foreach ($u in $searcher.Search("IsInstalled=1 and UpdateID='$id'").Updates) { $there = $true } } catch { }
            [Console]::Out.WriteLine("gone $(if ($there) { 'installed' } else { 'missing' }) $id")
        }
        if ($list.Count -eq 0) { 'none'; return }
        # Einzeln laden, damit der Fortschritt je Update sichtbar ist; installiert wird zusammen.
        $n = 0
        foreach ($u in $list) {
            $n++
            [Console]::Out.WriteLine("progress $(5 + [int](45 * ($n - 1) / $list.Count)) $($u.Title) wird heruntergeladen ($n von $($list.Count)) …")
            if ($u.IsDownloaded) { continue }
            $one = New-Object -ComObject Microsoft.Update.UpdateColl; [void]$one.Add($u)
            $dl = $session.CreateUpdateDownloader(); $dl.Updates = $one
            $d = $dl.Download()
            if ($d.ResultCode -ge 4) { [Console]::Out.WriteLine("log Download fehlgeschlagen: 0x$($d.HResult.ToString('X8'))") }
        }
        [Console]::Out.WriteLine("progress 50 $($list.Count) $(if ($list.Count -eq 1) { 'Update wird' } else { 'Updates werden' }) installiert …")
        $inst = $session.CreateUpdateInstaller(); $inst.Updates = $list
        $r = $inst.Install()
        for ($i = 0; $i -lt $list.Count; $i++) {
            $one = $r.GetUpdateResult($i)
            $text = switch ($one.ResultCode) { 2 { 'Installiert' } 3 { "Installiert, mit Fehlern (0x$($one.HResult.ToString('X8')))" } default { "Fehlgeschlagen (0x$($one.HResult.ToString('X8')))" } }
            [Console]::Out.WriteLine("log $($text): $($list.Item($i).Title)")
        }
        if ($r.RebootRequired) { [Console]::Out.WriteLine('log Neustart nötig, damit alle Updates fertig werden.') }
        [Console]::Out.WriteLine("result $($r.ResultCode) $([int]$r.RebootRequired)")
        """;

    private async Task ScanAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            try { if (await WindowsAutomatic.ProductsAsync()) logger.LogInformation(WindowsAutomatic.ProductsOn); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Updates für andere Microsoft-Produkte nicht eingeschaltet: {Message}", ex.Message); }
            var r = await PowerShellRunner.RunAsync(WindowsScan, timeout: TimeSpan.FromMinutes(20));
            if (r.ExitCode != 0) throw new InvalidOperationException(r.Error.Length > 0 ? r.Error : "Die Suche nach Updates ist fehlgeschlagen.");
            var raw = JsonSerializer.Deserialize<RawScan>(r.Output, JsonSerializerOptions.Web);
            if (raw?.OptionalNote is { Length: > 0 } note) logger.LogWarning("Optionale Windows-Updates nicht abgefragt: {Message}", note);
            else if (raw?.Optional is { Count: > 0 } offered) logger.LogInformation("{Found}: {Titles}", OptionalFound(offered.Count), string.Join("; ", offered.Select(u => u.Title)));
            if (raw?.Waiting is { Count: > 0 } waiting) logger.LogInformation("Schon installiert, wartet auf den Neustart und wird bis dahin nicht angeboten: {Titles}", string.Join("; ", waiting));
            if ((raw?.Available ?? []).Concat(raw?.Optional ?? []).Where(u => u.Categories?.Contains(PendingUpdates.DriverId, StringComparison.OrdinalIgnoreCase) == true).ToList() is { Count: > 0 } drivers)
                logger.LogInformation("Treiber von Windows Update: {Drivers}", string.Join("; ", drivers.Select(u => $"{u.Title} (Klasse {u.DriverClass ?? "nicht genannt"})")));
            // Anwendungen über winget und Erweiterungen (falls vorhanden).
            Progress(70, "Anwendungen werden geprüft …");
            var (apps, managers) = await AppManagers.ScanAsync(logger);
            var appUpdates = AppUpdates(apps);
            lock (_gate)
            {
                _apps = apps; _managers = managers; _appsScanned = DateTimeOffset.UtcNow;
                _source = raw?.Source;
                _available = [.. raw?.Available ?? [], .. appUpdates];
                _optional = raw?.Optional ?? [];
                _history = (raw?.History ?? []).OrderByDescending(h => h.Date).ToList();
                _categories = raw?.Categories ?? [];
                _scanned = DateTimeOffset.UtcNow;
            }
            return;
        }
        if (!ClassicLinux)
        {
            // zypper, pacman, Homebrew: die Paketverwaltung liefert die Updates direkt.
            Progress(10, "Paketlisten werden aktualisiert …");
            var unixApps = await UnixPackages.ScanAsync();
            var past = OperatingSystem.IsMacOS() && File.Exists(UpdateHistory.MacFile) ? UpdateHistory.ParseMac(await File.ReadAllTextAsync(UpdateHistory.MacFile)) : [];
            lock (_gate)
            {
                _apps = unixApps; _managers = UnixPackages.DialogManagers(); _appsScanned = DateTimeOffset.UtcNow;
                _source = UnixPackages.Managers().FirstOrDefault(); _available = AppUpdates(unixApps); _history = past; _scanned = DateTimeOffset.UtcNow;
            }
            return;
        }
        if (Which("apt-get"))
        {
            Progress(10, "Paketlisten werden aktualisiert …");
            await RunAsync("apt-get", ["update", "-q"], TimeSpan.FromMinutes(10));
            var (_, list) = await RunAsync("apt", ["list", "--upgradable"], TimeSpan.FromMinutes(2));
            var history = File.Exists("/var/log/apt/history.log") ? ParseAptHistory(await File.ReadAllTextAsync("/var/log/apt/history.log")) : [];
            var more = AppUpdates(await UnixPackages.ScanAdditionalAsync());
            lock (_gate) { _source = "apt"; _managers = UnixPackages.DialogManagers(); _available = [.. ParseAptUpgradable(list), .. more]; _history = history; _scanned = DateTimeOffset.UtcNow; }
            return;
        }
        var (code, output) = await RunAsync("dnf", ["-q", "check-update"], TimeSpan.FromMinutes(10));
        if (code is not (0 or 100)) throw new InvalidOperationException($"dnf check-update meldet Fehler {code}.");
        var rpm = Which("rpm") ? UpdateHistory.ParseRpm((await RunAsync("rpm", UpdateHistory.RpmArgs, TimeSpan.FromMinutes(2))).Output) : [];
        var additional = AppUpdates(await UnixPackages.ScanAdditionalAsync());
        lock (_gate) { _source = "dnf"; _managers = UnixPackages.DialogManagers(); _available = [.. ParseDnf(output), .. additional]; _history = rpm; _scanned = DateTimeOffset.UtcNow; }
    }

    private async Task ExtraScanAsync()
    {
        Progress(90, "Weitere Quellen werden geprüft …");
        List<AppVersionDto> apps;
        lock (_gate) apps = _apps;
        var (items, notes, compared) = await new ExtraUpdates(logger).ScanAsync(apps);
        lock (_gate) { _extras = items; _extraNotes = notes; _compared = compared; }
    }

    /// <summary>Nur winget und die übrigen Paketquellen neu einlesen und die Anwendungs-Updates in der Liste ersetzen.</summary>
    private async Task AppScanAsync()
    {
        var (apps, managers) = await AppManagers.ScanAsync(logger);
        var appUpdates = AppUpdates(apps);
        lock (_gate)
        {
            _apps = apps; _managers = managers; _appsScanned = DateTimeOffset.UtcNow;
            // apt/dnf: die Updates-Liste kommt aus dem eigenen Suchlauf und bleibt, nur Snap und Flatpak werden ersetzt.
            if (ClassicLinux) _available = [.. _available.Where(u => !Additional(u.Id)), .. appUpdates.Where(u => Additional(u.Id))];
            else
                _available = [.. _available.Where(u => u.Source != "winget" && !ExtensionPackage.IsId(u.Source) && !UnixPackages.Names.Contains(u.Source ?? "")), .. appUpdates];
        }
        await CheckSourcesAsync();
    }

    // ---------- Erweiterungen (ab 0.69.0) ----------

    /// <summary>Eine Erweiterung kam dazu, wurde ersetzt oder ging weg.</summary>
    public void SourcesChanged()
    {
        var scan = false;
        lock (_gate)
        {
            bool Gone(string? source) => ExtensionPackage.IsId(source) && PackageSources.Find(source) is null;
            _apps = _apps.Where(a => !Gone(a.Source)).ToList();
            _available = _available.Where(u => !Gone(u.Source)).ToList();
            _managers = _managers.Where(m => !Gone(m)).ToList();
            _matches = PackageSources.Active.Count == 0 ? null : _matches?.Where(m => !Gone(m.Source)).ToList();
            _matchNotes = [];
            // Vor dem ersten Suchlauf ist nichts nachzuholen. Läuft gerade einer, folgt der nächste mit dem nächsten Inventar.
            if (PackageSources.Active.Count > 0 && _scanned is not null) { scan = _scan is null; if (!scan) _appsScanned = null; }
        }
        Interlocked.Increment(ref _revision);
        if (scan) Scan("appscan");
    }

    /// <summary>Hält die Paketverwaltungen selbst aktuell und vergleicht die Programme, die sie nicht verwalten.</summary>
    private async Task CheckSourcesAsync()
    {
        if (PackageSources.Active is not { Count: > 0 } sources) return;
        var matches = new List<PackageMatchDto>();
        var notes = new List<string>();
        foreach (var source in sources.Where(s => s.IsInstalled))
        {
            source.Attach(_output, text => Progress(85, text));
            try
            {
                await UpdateSourceAsync(source);
                List<AppVersionDto> apps;
                lock (_gate) apps = _apps;
                var (found, note) = await source.CompareAsync(apps);
                matches.AddRange(found);
                if (note is not null) notes.Add(note);
                // Übernommene Programme aktualisiert nur noch ihre Paketverwaltung, winget böte sie sonst ein zweites Mal an.
                var taken = found.Where(m => m.Managed).ToList();
                lock (_gate)
                {
                    var twice = _apps.Where(a => a is { Source: "winget", Available: not null } && taken.Any(m => PackageSource.SameProgram(a, m.Name))).ToList();
                    if (twice.Count == 0) continue;
                    _apps = _apps.Select(a => twice.Contains(a) ? a with { Available = null } : a).ToList();
                    _available = _available.Where(u => u.Source != "winget" || !twice.Any(a => u.Id == $"winget:{a.Id}")).ToList();
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "{Source}: Abgleich fehlgeschlagen", source.Manifest.Name);
                notes.Add($"{source.Manifest.Name}: {ex.Message}");
            }
        }
        // Wurde die Quelle währenddessen ausgeschaltet, ist auch ihr Ergebnis hinfällig.
        lock (_gate) if (PackageSources.Active.Count > 0) (_matches, _matchNotes) = (matches.Where(m => PackageSources.Find(m.Source) is not null).DistinctBy(m => m.App).ToList(), notes);
    }

    private SourceCare? _care;
    /// <summary>Richtet weitere Paketverwaltungen vor einem Auftrag ein und hält sie aktuell (ab 0.96.1).</summary>
    private SourceCare Care => _care ??= new(logger, PackageSources.Find, FailedLately, (id, output) => AppManagers.UpgradeAsync(id, output), (id, name, error) => Track(id, name, error));

    /// <summary>Ein Fehlschlag wird frühestens nach einem Tag wiederholt.</summary>
    private bool FailedLately(string id) => _failures.List().Any(f => f.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && f.Date > DateTimeOffset.UtcNow.AddDays(-1));

    private async Task UpdateSourceAsync(PackageSource source)
    {
        AppVersionDto? outdated;
        lock (_gate) outdated = _apps.FirstOrDefault(a => a.Source == source.Id && a.Available is { Length: > 0 } && source.IsSelf(a.Id));
        if (outdated is null) return;
        var id = $"{source.Id}:{outdated.Id}";
        if (FailedLately(id)) return;
        string? error = null;
        // Während einer Installation ist die Paketverwaltung womöglich in Benutzung.
        if (!await Installs.TryAloneAsync(async () =>
        {
            Progress(80, $"{source.Manifest.Name} wird aktualisiert …");
            error = await AppManagers.UpgradeAsync(id);
        })) return;
        Track(id, source.Manifest.Name, error);
        if (error is not null) { logger.LogWarning("{Source} ließ sich nicht aktualisieren: {Message}", source.Manifest.Name, error); return; }
        source.SelfUpdated(outdated.Version);
        logger.LogInformation("{Source} aktualisiert: {Old} → {New}", source.Manifest.Name, outdated.Version, outdated.Available);
        lock (_gate)
        {
            _apps = _apps.Where(a => a != outdated).ToList();
            _available = _available.Where(u => !u.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    private async Task<string?> SetupSourceAsync(string id)
    {
        if (PackageSources.Find(id) is not { } source) return "Für diese Paketverwaltung gilt auf dem Gerät keine Paketquelle.";
        source.Attach(_output, text => Progress(20, text));
        return await source.SetupAsync();
    }

    private string ExtraName(string id)
    {
        lock (_gate)
            return AllExtras()?.FirstOrDefault(x => x.Id == id)?.Name
                ?? (PackageSources.Takeover(id) is { } t ? _matches?.FirstOrDefault(m => m.Source == t.Source.Id && m.Package == t.Package)?.Name ?? t.Package : id[(id.IndexOf(':') + 1)..]);
    }

    private Task<string?> ExtrasAsync(string[] ids, QuitMode quit)
        => RunAllAsync([.. ids.Select(id => (id, ExtraName(id)))], 100, id => id.StartsWith("adopt:", StringComparison.Ordinal) || PackageSources.Takeover(id) is not null ? "wird übernommen" : id == VendorUpdates.ScanId ? "läuft" : "wird aktualisiert",
            async (id, name) =>
            {
                if (PackageSources.Takeover(id) is not { } takeover) return await ExtraUpdates.RunAsync(id, _output, quit);
                Task<string?> Adopt() => TakeoverAsync(takeover.Source, takeover.Package);
                if (quit == QuitMode.Leave) return await Adopt();
                string? app;
                lock (_gate) app = _matches?.FirstOrDefault(m => m.Source == takeover.Source.Id && m.Package == takeover.Package)?.App;
                return await QuitAsync(name, app is null ? null : AppRestart.FindInstalled(app), quit, Adopt);
            });

    private async Task<string?> QuitAsync(string name, IAppControl? control, QuitMode quit, Func<Task<string?>> update)
    {
        if (control is not null) return await AppRestart.RunAsync(name, control, quit, update, _output.Line);
        _output.Line($"[hinweis] Bastion weiß nicht, wo {name} liegt, und schließt es deshalb nicht.");
        return await update();
    }

    /// <summary>Nacheinander, ein Fehler hält die übrigen nicht auf. Gibt die Fehler zusammen zurück oder null.</summary>
    /// <param name="share">Anteil am Balken, den diese Programme zusammen haben.</param>
    private async Task<string?> RunAllAsync(IReadOnlyList<(string Id, string Name)> items, int share, Func<string, string> doing, Func<string, string, Task<string?>> run)
    {
        var errors = new List<string>();
        void Show() { var (percent, text) = _runs.Now(share); if (text.Length > 0) Progress(percent, text); }
        _runs.Plan(items);
        var own = new OutputLog(ReportOutput);
        _output.Watch = text => { own.Add(text); if (_runs.Read(text)) Show(); };
        try
        {
            for (var n = 0; n < items.Count; n++)
            {
                var (id, name) = items[n];
                _runs.Begin(n, $"{name} {doing(id)}");
                Show();
                _output.Line("[programm] " + name);
                own.Clear();
                _installer = default;
                string? error;
                try
                {
                    error = _job is not { } job ? await run(id, name) : await Installs.RepeatAsync(job, () => { own.Clear(); _installer = default; return run(id, name); },
                        e => e is not null && InstallJobs.IsBusy(SourceOf(id), _installer.Code, e, own.ToString()), _output.Line);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Update {Id} fehlgeschlagen", id);
                    error = ex.Message;
                }
                _output.Line(error is null ? $"[fertig] {name} ist fertig." : "[fehler] " + error);
                _runs.End(error);
                Track(id, name, error, new Proof(_installer.Code, own.ToString(), _installer.Log));
                if (error is not null) errors.Add(items.Count == 1 ? error : $"{name}: {error}");
            }
        }
        finally { _output.Watch = null; }
        return errors.Count == 0 ? null : string.Join("; ", errors);
    }

    /// <summary>Anwendungen über ihre Paketquelle aktualisieren (winget, Homebrew, Snap, Flatpak, Erweiterungen).</summary>
    private Task<string?> UpgradeAllAsync(string[] ids, IReadOnlyList<UpdateDto> known, int share, QuitMode quit)
        => RunAllAsync([.. ids.Select(id => (id, known.FirstOrDefault(u => u.Id == id)?.Title ?? (id == AppManagers.OfficeId ? "Microsoft 365 / Office" : id)))], share, _ => "wird aktualisiert",
            // Office schließt und öffnet sich über sein eigenes Update-Programm.
            (id, name) => quit == QuitMode.Leave || id == AppManagers.OfficeId ? Upgrade(id) : QuitAsync(name, AppRestart.Find(id, name), quit, () => Upgrade(id)));

    private string SourceOf(string id) => id.Contains(':') ? id.Split(':')[0] : id == AppManagers.OfficeId ? "office" : _source ?? "windows";

    private async Task<string?> Upgrade(string id)
        => await Care.PrepareAsync(id.Split(':')[0], true, _output) ?? await AppManagers.UpgradeAsync(id, _output, (code, log) => _installer = (code, log ?? _installer.Log));

    private async Task<string?> TakeoverAsync(PackageSource source, string package)
    {
        List<AppVersionDto> apps;
        lock (_gate) apps = _apps;
        if (await Care.PrepareAsync(source.Id, true, _output) is { } missing) return missing;
        source.Attach(_output, text => { Progress(0, text); _output.Line(text); });
        return await source.AdoptAsync(package, apps);
    }

    private static List<UpdateDto> AppUpdates(List<AppVersionDto> apps)
        => apps.Where(a => !string.IsNullOrEmpty(a.Available))
            .Select(a => new UpdateDto($"{a.Source}:{a.Id}", a.Name, null, SourceLabel(a.Source), null, null, "available", null, false,
                a.Source, a.Version, a.Available)).ToList();

    private const int ReportOutput = 60_000;
    /// <summary>Exit-Code und Protokoll des Installationsprogramms, das gerade gelaufen ist.</summary>
    private (int? Code, string? Log) _installer;
    private sealed record Proof(int? Code, string Output, string? Log);

    /// <summary>Merkt sich, ob ein Update geklappt hat (error = null), für die Ansicht „Fehlgeschlagen“.</summary>
    /// <param name="proof">Für „Installationsfehler“ (ab 0.82.0). Fehlt er, meldet der Auftrag selbst.</param>
    private void Track(string id, string title, string? error, Proof? proof = null)
    {
        string? version = null, source;
        lock (_gate)
        {
            var update = _available.Concat(_optional).FirstOrDefault(u => u.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            var extra = AllExtras()?.FirstOrDefault(x => x.Id == id);
            if (PackageSources.Takeover(id) is { } takeover && _matches?.FirstOrDefault(m => m.Source == takeover.Source.Id && m.Package == takeover.Package) is { } match)
                (title, version) = (match.Name, match.Version);
            version = update?.NewVersion ?? extra?.Available ?? version;
            source = extra?.Source ?? (id == AppManagers.OfficeId || id.Contains(':') && id != FailedUpdates.AllPackages ? id.Split(':')[0] : _source);
            title = extra?.Name ?? title;
        }
        _failures.Record(id, title, source, version, error);
        // Erledigtes verschwindet sofort aus den Listen. Gesucht wird erst, wenn die Warteschlange leer ist.
        if (error is null) Drop(id);
        if (proof is not null) InstallReports.Add(InstallActions.Upgrade, id, title, source ?? "windows", error, proof.Code, proof.Output, proof.Log, version, _job?.Id);
        // Pakete und Windows-Updates stehen schon im Verlauf des Systems.
        if (error is null && id.Contains(':') && id != FailedUpdates.AllPackages)
            _successes.Record(new UpdateDto(id, version is null ? title : $"{title} {version}", null, id.StartsWith("adopt:", StringComparison.Ordinal) ? "Übernahme in Homebrew"
                : PackageSources.Takeover(id) is { } taken ? $"Übernahme in {taken.Source.Manifest.Name}" : SourceLabel(source ?? ""), null, null, "installed", DateTimeOffset.UtcNow, false, source));
    }

    private void Drop(string id)
    {
        lock (_gate)
        {
            _available = _available.Where(u => !u.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
            _optional = _optional.Where(u => !u.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
            _extras = _extras?.Where(x => x.Id != id).ToList();
            _apps = _apps.Select(a => a.Available is { Length: > 0 } now && $"{a.Source}:{a.Id}".Equals(id, StringComparison.OrdinalIgnoreCase) ? a with { Version = now, Available = null } : a).ToList();
        }
    }

    /// <summary>Snap und Flatpak stehen unter Linux neben den Paketen von apt oder dnf und gehen über eigene Befehle.</summary>
    private static bool Additional(string id) => id.StartsWith("snap:", StringComparison.Ordinal) || id.StartsWith("flatpak:", StringComparison.Ordinal);

    private static string SourceLabel(string source) => source switch
    {
        "snap" => "Snap", "flatpak" => "Flatpak", "mau" => "Microsoft AutoUpdate",
        "winget" => "winget", "office" => "Microsoft 365 / Office", "macos" => "macOS", "store" => "Microsoft Store", "vendor" => "BIOS und Treiber", "msproducts" => "Windows Update", "brew" => "Homebrew (Terminal)", "cask" => "Homebrew (App)", _ => PackageSources.Find(source)?.Manifest.Name ?? source,
    };

    private async Task<string?> InstallAsync(string[] ids, QuitMode quit)
    {
        if (!OperatingSystem.IsWindows() && !ClassicLinux)
        {
            List<UpdateDto> pending;
            lock (_gate) pending = [.. _available];
            var todo = ids.Length == 0 ? pending.Select(u => u.Id).ToArray() : ids;
            // pacman: ein Systemupdate (-Syu) erledigt alle Pakete auf einmal.
            if (UnixPackages.Managers() is ["pacman"] && todo.Length > 1) todo = todo[..1];
            return await UpgradeAllAsync(todo, pending, 100, quit);
        }
        if (OperatingSystem.IsWindows())
        {
            // Anwendungs-Updates (winget:…, Erweiterungen) einzeln, danach die Windows-Updates.
            var apps = ids.Where(i => i.StartsWith("winget:", StringComparison.Ordinal) || i.Contains(':') && ExtensionPackage.IsId(i.Split(':')[0]) || i == AppManagers.OfficeId).ToArray();
            List<UpdateDto> available;
            lock (_gate) available = [.. _available];
            if (ids.Length == 0) apps = available.Where(u => u.Source == "winget" || PackageSources.Find(u.Source) is not null).Select(u => u.Id).ToArray();
            var windowsIds = ids.Except(apps).ToArray();
            var windowsUpdates = available.Count(u => u.Source is null or "windows");
            var appsOnly = ids.Length == 0 ? windowsUpdates == 0 : windowsIds.Length == 0;
            var failed = new List<string>();
            if (apps.Length > 0 && await UpgradeAllAsync(apps, available, appsOnly ? 100 : 45, quit) is { } problems) failed.Add(problems);
            if (appsOnly) return failed.Count > 0 ? failed[0] : null;
            if (apps.Length > 0) _output.Line("[programm] Windows Update");
            ids = windowsIds;
            var own = new OutputLog(ReportOutput);
            _output.Watch = own.Add;
            // Optionale kommen nur mit, wenn sie jemand ausdrücklich gewählt hat.
            if (ids.Length > 0) lock (_gate) available = [.. available, .. _optional];
            var chosen = available.Where(u => u.Source is null or "windows" && (ids.Length == 0 || ids.Contains(u.Id))).ToList();
            var why = _job?.Args.GetValueOrDefault("why") is { Length: > 0 } reason ? reason : "von Hand";
            foreach (var u in chosen) logger.LogInformation("Windows-Update wird installiert, Anlass {Why}: {Update}", why, Named(u));
            var clock = Stopwatch.StartNew();
            PowerShellRunner.Result r;
            Task<PowerShellRunner.Result> Install() { own.Clear(); return PowerShellRunner.RunAsync(WindowsInstall, new Dictionary<string, string> { ["ids"] = string.Join(',', ids) }, TimeSpan.FromHours(3), WindowsLine); }
            try { r = _job is { } job ? await Installs.RepeatAsync(job, Install, WindowsBusy, _output.Line) : await Install(); }
            finally { _output.Watch = null; }
            var problem = r.ExitCode == 0 ? null : r.Error.Length > 0 ? r.Error : "Die Installation ist fehlgeschlagen.";
            // Einzelne Fehlschläge stehen im Verlauf von Windows Update. Bricht der Auftrag selbst ab, weiß der davon nichts.
            var outcome = WindowsResults(r.Output);
            var hints = WindowsHints(r.Output);
            var gone = WindowsGone(r.Output);
            foreach (var u in chosen)
            {
                var lost = problem is null && !outcome.ContainsKey(u.Title) ? gone.GetValueOrDefault(u.Id, GoneUpdates.Missing) : null;
                logger.Log(problem is not null || outcome.GetValueOrDefault(u.Title) is not null || hints.ContainsKey(u.Title) ? LogLevel.Warning : LogLevel.Information, "Windows-Update {Result}: {Update}", lost == GoneUpdates.Installed ? "nicht mehr nötig, es war schon installiert" : hints.TryGetValue(u.Title, out var noted) ? $"mit Fehlern installiert (0x{noted:X8})" : Outcome(u, problem, outcome), Named(u));
                if (lost is not null) _output.Line($"{(lost == GoneUpdates.Installed ? "Nicht mehr nötig, war schon installiert" : "Windows Update bietet es nicht mehr an")}: {Named(u)}");
                Track(u.Id, u.Title, problem);
                // Findet Windows Update ein Update nicht mehr, ist es weder von Bastion eingespielt noch fehlgeschlagen.
                if (lost is not null) InstallReports.AddGone(u.Id, u.Title, lost, _job?.Id);
                else if (problem is not null) InstallReports.Add(InstallActions.Upgrade, u.Id, u.Title, "windows", problem, null, own.ToString(), jobId: _job?.Id);
                else if (hints.TryGetValue(u.Title, out var hint)) InstallReports.AddPartial(u.Id, u.Title, hint, _job?.Id);
                else if (outcome.TryGetValue(u.Title, out var number)) InstallReports.Add(InstallActions.Upgrade, u.Id, u.Title, "windows", number is null ? null : FailedUpdates.Explain($"0x{number:X8}"), number, own.ToString(), jobId: _job?.Id);
            }
            if (problem is not null) { failed.Add(problem); _output.Line("[fehler] " + problem); }
            var result = r.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("result ", StringComparison.Ordinal));
            var restart = result?.Split(' ') is [_, _, "1"];
            var none = problem is null && WindowsNone(r.Output);
            logger.LogInformation("Installation der Windows-Updates beendet nach {Time}, {Restart}", Took(clock.Elapsed), none ? "nichts installiert, kein Neustart nötig" : result is null ? "ob ein Neustart nötig ist, ist nicht bekannt" : restart ? "Windows braucht einen Neustart" : "kein Neustart nötig");
            if (_job is { } current && (none || result?.Split(' ') is [_, _, _])) _reboots[current.Id] = restart;
            if (result?.Split(' ') is [_, var code, _])
            {
                if (code is "4" or "5") failed.Add("Windows Update meldet einen Fehler bei der Installation.");
                else if (code == "3")
                {
                    var broken = outcome.Values.Count(v => v is not null);
                    logger.LogWarning("Windows Update hat nur einen Teil fehlerfrei installiert: {Failed} von {All} fehlgeschlagen, {Hints} mit Fehlern installiert", broken, outcome.Count, hints.Count);
                    if (_job is { } part) _partial[part.Id] = true;
                    if (broken > 0) failed.Add(PartlyFailed(broken, outcome.Count));
                }
            }
            return failed.Count > 0 ? string.Join("; ", failed) : null;
        }
        return await InstallClassicAsync(ids, quit);
    }

    internal static string OptionalFound(int count) => count == 1 ? "1 optionales Windows-Update gefunden, es zählt nicht als ausstehend" : $"{count} optionale Windows-Updates gefunden, sie zählen nicht als ausstehend";

    /// <summary>Wie ein Auftrag ausging, bei dem Windows nur einen Teil der Updates installiert hat.</summary>
    internal static string PartlyFailed(int failed, int all) => $"Teilweise fehlgeschlagen: {failed} von {all} Updates {(failed == 1 ? "wurde" : "wurden")} nicht installiert.";

    /// <summary>Titel für das Log. Die KB-Nummer steht meist schon darin.</summary>
    internal static string Named(UpdateDto u) => u.Kb is { Length: > 0 } kb && !u.Title.Contains(kb, StringComparison.OrdinalIgnoreCase) ? $"{u.Title} ({kb})" : u.Title;

    /// <summary>Ergebnis eines Windows-Updates für das Log, bei Fehlern mit der Nummer.</summary>
    /// <param name="problem">Woran der ganze Auftrag gescheitert ist.</param>
    /// <param name="outcome">Siehe <see cref="WindowsResults"/>.</param>
    internal static string Outcome(UpdateDto u, string? problem, IReadOnlyDictionary<string, int?> outcome)
        => problem is not null ? $"nicht installiert, {problem.Trim().TrimEnd('.')}"
            : !outcome.TryGetValue(u.Title, out var code) ? "nicht mehr gefunden" : code is { } number ? $"fehlgeschlagen (0x{number:X8})" : "installiert";

    internal static string Took(TimeSpan time) => time.TotalMinutes < 1 ? $"{(int)time.TotalSeconds} s" : $"{(int)time.TotalMinutes} min {time.Seconds} s";

    private async Task<string?> InstallClassicAsync(string[] ids, QuitMode quit)
    {
        List<UpdateDto> known;
        lock (_gate) known = [.. _available];
        var additional = (ids.Length == 0 ? known.Select(u => u.Id) : ids).Where(Additional).ToArray();
        var failed = new List<string>();
        var packages = ids.Except(additional).ToArray();
        var system = ids.Length == 0 ? known.Any(u => !Additional(u.Id)) : packages.Length > 0;
        if (additional.Length > 0 && await UpgradeAllAsync(additional, known, system ? 45 : 100, quit) is { } problems) failed.Add(problems);
        if (system)
        {
            if (additional.Length > 0) _output.Line("[programm] Systempakete");
            string? error = null;
            int? code = null;
            var own = new OutputLog(ReportOutput);
            _output.Watch = own.Add;
            try
            {
                Task<int> Install() { own.Clear(); return InstallPackagesAsync(packages); }
                code = _job is { } job ? await Installs.RepeatAsync(job, Install, c => c != 0 && InstallJobs.IsBusy(_source ?? "apt", c, null, own.ToString()), _output.Line) : await Install();
                if (code != 0) error = $"Installation fehlgeschlagen (Code {code}): {own.ToString().Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim()}";
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { error = ex.Message; }
            finally { _output.Watch = null; }
            if (error is not null) { failed.Add(error); _output.Line("[fehler] " + error); }
            var proof = new Proof(code, own.ToString(), null);
            // Mehrere Pakete gehen in einem Lauf. Woran er scheitert, gilt für alle zusammen.
            if (packages.Length != 1) InstallReports.Add(InstallActions.Upgrade, FailedUpdates.AllPackages, "Systempakete", _source ?? "apt", error, code, own.ToString(), custom: packages.Length > 1);
            if (ids.Length == 0)
            {
                Track(FailedUpdates.AllPackages, "Alle Systempakete", error);
                if (error is null) foreach (var u in known.Where(u => !Additional(u.Id))) Track(u.Id, u.Title, null);
            }
            else
            {
                foreach (var id in packages) Track(id, known.FirstOrDefault(u => u.Id == id)?.Title ?? id, error, packages.Length == 1 || error is null ? proof : null);
                // Alle einzeln genannt und geklappt: Dann ist auch ein früherer Fehlschlag für alle zusammen erledigt.
                if (error is null && known.All(u => Additional(u.Id) || packages.Contains(u.Id))) Track(FailedUpdates.AllPackages, "", null);
            }
        }
        return failed.Count > 0 ? string.Join("; ", failed) : null;
    }

    private async Task<int> InstallPackagesAsync(string[] ids)
    {
        Progress(50, "Updates werden installiert …");
        var env = new Dictionary<string, string> { ["DEBIAN_FRONTEND"] = "noninteractive" };
        var (exit, _) = Which("apt-get")
            ? await RunAsync("apt-get", ids.Length == 0
                ? ["-y", "-o", "Dpkg::Options::=--force-confdef", "-o", "Dpkg::Options::=--force-confold", "upgrade"]
                : ["-y", "-o", "Dpkg::Options::=--force-confdef", "-o", "Dpkg::Options::=--force-confold", "install", "--only-upgrade", "--", .. ids],
                TimeSpan.FromHours(2), env, _output)
            : await RunAsync("dnf", ids.Length == 0 ? ["-y", "upgrade"] : ["-y", "upgrade", "--", .. ids], TimeSpan.FromHours(2), null, _output);
        return exit;
    }

    /// <summary>Ergebnis je Update aus <see cref="WindowsInstall"/>: Titel und Fehlernummer, null = installiert.</summary>
    internal static Dictionary<string, int?> WindowsResults(string output)
    {
        var results = new Dictionary<string, int?>();
        foreach (Match m in Regex.Matches(output, @"^log (?:Installiert(?:, mit Fehlern \(0x[0-9A-F]{1,8}\))?|Fehlgeschlagen \(0x([0-9A-F]{1,8})\)): (.+?)\r?$", RegexOptions.Multiline))
            results[m.Groups[2].Value] = m.Groups[1].Success ? unchecked((int)Convert.ToUInt32(m.Groups[1].Value, 16)) : null;
        return results;
    }

    /// <summary>Updates aus <see cref="WindowsInstall"/>, die Windows installiert hat, aber nicht ohne Fehler: Titel und Fehlernummer, 0 = Windows nennt keine.</summary>
    internal static Dictionary<string, int> WindowsHints(string output)
    {
        var hints = new Dictionary<string, int>();
        foreach (Match m in Regex.Matches(output, @"^log Installiert, mit Fehlern \(0x([0-9A-F]{1,8})\): (.+?)\r?$", RegexOptions.Multiline)) hints[m.Groups[2].Value] = unchecked((int)Convert.ToUInt32(m.Groups[1].Value, 16));
        return hints;
    }

    /// <summary>Updates aus <see cref="WindowsInstall"/>, die Windows nicht mehr anbot: Kennung und <see cref="GoneUpdates"/>.</summary>
    internal static Dictionary<string, string> WindowsGone(string output)
    {
        var gone = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(output, @"^gone (installed|missing) (\S+?)\r?$", RegexOptions.Multiline)) gone[m.Groups[2].Value] = m.Groups[1].Value;
        return gone;
    }

    /// <summary>Windows Update bot keins der Updates mehr an, es wurde nichts installiert.</summary>
    internal static bool WindowsNone(string output) => Regex.IsMatch(output, @"^none\r?$", RegexOptions.Multiline);

    /// <summary>Windows Update installiert gerade von selbst (WU_E_INSTALL_NOT_ALLOWED) und hat deshalb nichts eingespielt.</summary>
    internal static bool WindowsBusy(PowerShellRunner.Result r)
        => (r.Error + r.Output).Contains("80240016", StringComparison.OrdinalIgnoreCase) && !WindowsResults(r.Output).Values.Contains(null);

    /// <summary>Zeile aus <see cref="WindowsInstall"/>: „progress 50 Text“ setzt den Balken, „log Text“ steht nur in der Ausgabe.</summary>
    private void WindowsLine(string line)
    {
        var f = line.Split(' ', 3);
        if (f is ["progress", var percent, var text] && int.TryParse(percent, out var value)) { Progress(value, text); _output.Line(text); }
        else if (line.StartsWith("log ", StringComparison.Ordinal)) _output.Line(line[4..]);
        else if (line == "none") _output.Line("Windows Update findet diese Updates nicht mehr.");
    }

    // ---------- Linux-Ausgaben ----------
    /// <summary>„paket/quelle 1.2-3 amd64 [upgradable from: 1.2-2]“</summary>
    internal static List<UpdateDto> ParseAptUpgradable(string output)
    {
        var list = new List<UpdateDto>();
        foreach (var line in output.Split('\n'))
        {
            var m = Regex.Match(line.Trim(), @"^([^/\s]+)/(\S+)\s+(\S+)\s+\S+\s+\[upgradable from: ([^\]]+)\]");
            if (!m.Success) continue;
            var security = m.Groups[2].Value.Contains("security", StringComparison.Ordinal);
            list.Add(new UpdateDto(m.Groups[1].Value, $"{m.Groups[1].Value} {m.Groups[4].Value} → {m.Groups[3].Value}", null,
                security ? "Sicherheitsupdates" : "Updates", security ? "Important" : null, null, "available", null, false));
        }
        return list;
    }

    /// <summary>Blöcke aus /var/log/apt/history.log mit Upgrade-/Install-Zeile.</summary>
    internal static List<UpdateDto> ParseAptHistory(string log)
    {
        var list = new List<UpdateDto>();
        foreach (var block in log.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var date = Regex.Match(block, @"Start-Date: (\d{4}-\d\d-\d\d)\s+(\d\d:\d\d:\d\d)");
            // „Error:“ steht im Block, wenn dpkg abgebrochen hat.
            var status = Regex.IsMatch(block, @"^Error: ", RegexOptions.Multiline) ? "failed" : "installed";
            DateTimeOffset? when = date.Success && DateTime.TryParse($"{date.Groups[1].Value} {date.Groups[2].Value}", out var t) ? new DateTimeOffset(t, TimeZoneInfo.Local.GetUtcOffset(t)).ToUniversalTime() : null;
            foreach (Match m in Regex.Matches(block, @"^(Upgrade|Install): (.+)$", RegexOptions.Multiline))
                foreach (Match p in Regex.Matches(m.Groups[2].Value, @"([^\s,:]+)(?::\w+)? \(([^)]*)\)"))
                    list.Add(new UpdateDto(p.Groups[1].Value, $"{p.Groups[1].Value} {p.Groups[2].Value.Replace(", ", " → ")}", null,
                        m.Groups[1].Value == "Upgrade" ? "Update" : "Installation", null, null, status, when, false));
        }
        return list.OrderByDescending(u => u.Date).Take(200).ToList();
    }

    /// <summary>„paket.arch  version  repo“ aus dnf check-update.</summary>
    internal static List<UpdateDto> ParseDnf(string output)
    {
        var list = new List<UpdateDto>();
        foreach (var line in output.Split('\n'))
        {
            var f = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length != 3 || !f[0].Contains('.')) continue;
            var name = f[0][..f[0].LastIndexOf('.')];
            list.Add(new UpdateDto(name, $"{name} → {f[1]}", null, "Updates", null, null, "available", null, false));
        }
        return list;
    }

    private static bool Which(string file)
        => (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':').Any(d => File.Exists(Path.Combine(d, file)));

    private static async Task<(int Code, string Output)> RunAsync(string file, string[] args, TimeSpan timeout, Dictionary<string, string>? env = null, OutputLog? output = null)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C";
        foreach (var (k, v) in env ?? []) psi.Environment[k] = v;
        if (output is not null)
        {
            output.Line($"[start] {file} {string.Join(' ', args)}");
            var result = await output.RunAsync(psi, timeout);
            output.Line($"[ende] Exit-Code {result.Code}");
            return result;
        }
        using var p = VerboseLog.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } throw new TimeoutException($"{file} hat zu lange gebraucht."); }
        return (p.ExitCode, await stdout + await stderr);
    }

    private sealed record RawScan(string? Source, List<UpdateDto>? Available, List<UpdateDto>? Optional, string? OptionalNote, List<string>? Waiting, List<UpdateDto>? History, List<UpdateCategoryDto>? Categories);
}
