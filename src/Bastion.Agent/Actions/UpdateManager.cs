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
public sealed partial class UpdateManager(ILogger<UpdateManager> logger, LogBuffer? log = null)
{
    private readonly object _gate = new();
    private DateTimeOffset? _scanned;
    private string? _source;
    private List<UpdateDto> _available = [];
    private List<UpdateDto> _history = [];
    private string? _job, _jobMessage, _lastError;
    private int _progress;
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

    /// <summary>Windows, Linux mit apt, dnf, zypper oder pacman, macOS (Homebrew, lässt sich nachinstallieren).</summary>
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || (OperatingSystem.IsLinux() && UnixPackages.Managers().Count > 0);

    /// <summary>Linux mit apt oder dnf: Updates kommen aus dem eigenen Suchlauf, sonst aus <see cref="UnixPackages"/>.</summary>
    private static bool ClassicLinux => OperatingSystem.IsLinux() && UnixPackages.Managers() is ["apt"] or ["dnf"];

    private DateTimeOffset? _appsScanned;
    /// <summary>Ausgabe der laufenden oder letzten Installation für den Reiter „Updates“ (ab 0.60.0).</summary>
    private readonly OutputLog _output = new();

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
                    _installs = new InstallJobs(logger) { Completed = Complete, Upgraded = (id, name, error) => Track(id, name, error) };
                    _installs.Finished = async () => { if (!_installs.Busy) { await AppScanAsync(); Interlocked.Increment(ref _revision); } };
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
            if (_job is null)
                start = _scanned is null || now - _scanned > ScanInterval ? "scan"
                    : _appsScanned is null || now - _appsScanned > ScanInterval ? "appscan" : null;
            result = (_scanned is null ? null : OperatingSystem.IsWindows() ? PendingUpdates.Windows(_available).Count : _available.Count,
                // Unter Linux und macOS sind die Paket-Updates schon die System-Updates.
                _appsScanned is null || !OperatingSystem.IsWindows() ? null : _apps.Count(a => !string.IsNullOrEmpty(a.Available) && a.Available != a.Version));
        }
        if (start is not null) Start(start, []);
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

    private readonly System.Collections.Concurrent.ConcurrentQueue<JobResultDto> _results = new();
    /// <summary>Ergebnisse fertiger Aufträge, die der Server noch nicht kennt (für den Activity Feed; ab 0.46.0).</summary>
    public bool TryPeekResult([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JobResultDto? result) => _results.TryPeek(out result);
    public void DropResult() => _results.TryDequeue(out _);
    private void Complete(string jobId, bool ok, string? message) => _results.Enqueue(new JobResultDto(jobId, ok, message ?? ""));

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
        lock (_gate) first = (appsOnly ? _appsScanned is null && _scanned is null : _scanned is null) && _job is null && _lastError is null;
        if (first && Supported) Start(appsOnly ? "appscan" : "scan", []);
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
            return new UpdateStateDto(_scanned, _source, _available, _history, _job, _progress, _jobMessage, _lastError,
                DeviceHealth.RebootReasons().Count > 0, Supported, _apps, _managers, AppManagers.Installable(), withInstalls ? Installs.Snapshot() : null, withInstalls ? _output.ToString() : null,
                AllExtras(), _extraNotes.Count + _matchNotes.Count > 0 ? [.. _extraNotes, .. _matchNotes] : null, office, _compared, _failures.List(), _matches);
    }

    public AgentActionResult Action(IReadOnlyDictionary<string, string> args)
    {
        if (!Supported) return new AgentActionResult(false, "Auf diesem Gerät gibt es keine bekannte Paketverwaltung (apt, dnf, zypper, pacman).");
        var op = args.TryGetValue("op", out var o) ? o : "";
        if (op is not ("scan" or "install" or "appscan" or "appinstall" or "appupgrade" or "appuninstall" or "sourceinstall" or "wingetinstall" or "brewinstall" or "appdismiss" or "extra")) return new AgentActionResult(false, "Unbekannte Aktion.");
        if (op == "appdismiss")
            return Installs.Dismiss(args.GetValueOrDefault("id") ?? "") ? new AgentActionResult(true, "Eintrag entfernt.") : new AgentActionResult(false, "Der Eintrag läuft noch oder ist schon weg.");
        if (op.StartsWith("app", StringComparison.Ordinal) || op is "sourceinstall" or "wingetinstall" or "brewinstall")
        {
            if (op == "wingetinstall" && !OperatingSystem.IsWindows()) return new AgentActionResult(false, "winget gibt es nur unter Windows.");
            if (op == "brewinstall" && !UnixPackages.Installable().Contains("brew"))
                return new AgentActionResult(false, OperatingSystem.IsMacOS() ? "Homebrew ist schon installiert." : "Homebrew gibt es hier nur auf dem Mac.");
            var id = args.TryGetValue("id", out var x) ? x : "";
            if (op is "appinstall" or "appupgrade" or "appuninstall" && !AppManagers.ValidId(id)) return new AgentActionResult(false, "Ungültige Paket-Kennung.");
            var source = op == "sourceinstall" ? PackageSources.Find(id) : null;
            if (op == "sourceinstall" && source is not { IsInstalled: false })
                return new AgentActionResult(false, source is null ? "Für diese Paketverwaltung gilt auf dem Gerät keine Paketquelle." : $"{source.Manifest.Name} ist schon installiert.");
            if (op == "wingetinstall" && !AppManagers.Installable().Contains("winget"))
                return new AgentActionResult(false, AppManagers.WingetPath() is not null ? "winget ist schon installiert." : "winget braucht Windows 10 1809, Windows Server 2019 oder neuer.");
            if (op is "appinstall" or "appupgrade" or "appuninstall")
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
                var jobId = Installs.Enqueue(op, id, name, version, asUser, extra);
                return new AgentActionResult(true, op switch { "appinstall" => "Installation gestartet.", "appupgrade" => "Aktualisierung gestartet.", _ => "Deinstallation gestartet." }, AgentActions.JobPrefix + jobId);
            }
            lock (_gate) if (_job is not null) return new AgentActionResult(false, "Es läuft gerade ein anderer Auftrag. Bitte kurz warten.");
            var job = Guid.NewGuid().ToString("N")[..12];
            Start(op, op is "appscan" or "wingetinstall" or "brewinstall" ? [] : [id], job);
            return new AgentActionResult(true, op switch
            {
                "appscan" => "Anwendungen werden geprüft.", "appinstall" => "Installation gestartet.", "appupgrade" => "Aktualisierung gestartet.",
                "appuninstall" => "Deinstallation gestartet.", "wingetinstall" => "winget wird installiert.", "brewinstall" => "Homebrew wird installiert.", _ => $"{source?.Manifest.Name} wird installiert.",
            }, AgentActions.JobPrefix + job);
        }
        if (op == "extra")
        {
            var extra = args.GetValueOrDefault("id") ?? "";
            var takeover = PackageSources.Takeover(extra);
            if (takeover is null && !ExtraUpdates.ValidId(extra)) return new AgentActionResult(false, "Unbekannter Eintrag.");
            if (takeover is { Source.IsInstalled: false } missing) return new AgentActionResult(false, $"{missing.Source.Manifest.Name} ist auf diesem Gerät nicht installiert.");
            if (takeover is not null && Installs.Busy) return new AgentActionResult(false, "Es läuft gerade eine andere Installation. Bitte kurz warten.");
            lock (_gate) if (_job is not null) return new AgentActionResult(false, "Es läuft gerade ein anderer Auftrag. Bitte kurz warten.");
            var number = Guid.NewGuid().ToString("N")[..12];
            Start(op, [extra], number);
            return new AgentActionResult(true, "Gestartet. Das kann eine Weile dauern.", AgentActions.JobPrefix + number);
        }
        var ids = (args.TryGetValue("ids", out var i) ? i : "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ids.Any(id => !SafeId().IsMatch(id))) return new AgentActionResult(false, "Ungültige Update-Kennung.");
        lock (_gate)
        {
            if (Refusal(op, _job, ids.Length, _available.Count) is { } refusal) return new AgentActionResult(false, refusal);
        }
        var jobNo = Guid.NewGuid().ToString("N")[..12];
        Start(op, ids, jobNo);
        return new AgentActionResult(true, op == "scan" ? "Suche nach Updates gestartet." : "Installation gestartet. Das kann eine Weile dauern.", AgentActions.JobPrefix + jobNo);
    }

    /// <summary>Warum Suche oder Installation jetzt nicht beginnt. Office kennt nur der Server als veraltet, genannte Kennungen gelten deshalb auch bei leerer eigener Liste.</summary>
    internal static string? Refusal(string op, string? running, int ids, int available)
        => running is not null ? running == "scan" ? "Es wird gerade nach Updates gesucht." : "Es werden gerade Updates installiert."
            : op == "install" && ids == 0 && available == 0 ? "Es sind keine Updates verfügbar." : null;

    // Windows: GUID (UpdateID) mit optionaler Revision; Linux: Paketname.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+:_-]{0,127}$")] private static partial Regex SafeId();

    private void Start(string op, string[] ids, string? jobId = null)
    {
        lock (_gate)
        {
            if (_job is not null)
            {
                if (jobId is not null) Complete(jobId, false, "Es lief gerade ein anderer Auftrag.");
                return;
            }
            _job = op; _progress = 0; _lastError = null;
            if (op is not ("scan" or "appscan")) _output.Clear();
            _jobMessage = op switch
            {
                "scan" => "Suche nach Updates …", "install" => "Updates werden heruntergeladen …", "extra" => "Auftrag läuft …", "appscan" => "Anwendungen werden geprüft …",
                "appinstall" => $"{ids[0]} wird installiert …", "appupgrade" => $"{ids[0]} wird aktualisiert …", "appuninstall" => $"{ids[0]} wird deinstalliert …",
                "sourceinstall" => $"{PackageSources.Find(ids[0])?.Manifest.Name} wird installiert …", "brewinstall" => "Homebrew wird installiert …", _ => "winget wird installiert …",
            };
        }
        _ = Task.Run(async () =>
        {
            try
            {
                string? failed = op switch
                {
                    "appinstall" => await AppManagers.InstallAsync(ids[0]),
                    "appupgrade" => await AppManagers.UpgradeAsync(ids[0], _output),
                    "appuninstall" => await AppManagers.UninstallAsync(ids[0]),
                    "sourceinstall" => await SetupSourceAsync(ids[0]),
                    "wingetinstall" => await AppManagers.InstallWingetAsync(),
                    "brewinstall" => await UnixPackages.InstallBrewAsync(),
                    "extra" when PackageSources.Takeover(ids[0]) is { } takeover => await TakeoverAsync(takeover.Source, takeover.Package),
                    "extra" => await ExtraUpdates.RunAsync(ids[0], _output),
                    _ => null,
                };
                if (op == "extra") Track(ids[0], ids[0], failed);
                if (op == "install") await InstallAsync(ids);
                // Nach dem Einschalten anderer Microsoft-Produkte kommen neue Windows-Updates dazu, sonst reicht die eigene Liste.
                if (op is "install" or "scan" || op == "extra" && failed is null && ids[0].StartsWith("msproducts:", StringComparison.Ordinal))
                {
                    // Scheitert die Hauptsuche, sollen die weiteren Quellen trotzdem erscheinen.
                    try { await ScanAsync(); }
                    catch (Exception ex) when (op == "scan")
                    {
                        logger.LogWarning(ex, "Suche nach Updates fehlgeschlagen");
                        failed = ex.Message;
                    }
                    await CheckSourcesAsync();
                }
                else if (op != "extra" || ids[0].StartsWith("adopt:", StringComparison.Ordinal) || ids[0].StartsWith(PackageSources.TakeoverPrefix, StringComparison.Ordinal)) await AppScanAsync();
                // Auf dem Mac braucht der Reiter „Software“ den Vergleich der Apps, dort gehört er auch zur Suche nach Anwendungen.
                if (op is "install" or "scan" or "extra" || op == "appscan" && OperatingSystem.IsMacOS()) await ExtraScanAsync();
                Interlocked.Increment(ref _revision);
                if (failed is not null) lock (_gate) _lastError = failed;
                else log?.Resolve(nameof(UpdateManager), op);
                if (jobId is not null) Complete(jobId, failed is null, failed);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Updates: {Op} fehlgeschlagen", op);
                if (op == "install") _output.Line($"[fehler] {ex.Message}");
                lock (_gate) _lastError = ex.Message;
                if (jobId is not null) Complete(jobId, false, ex.Message);
            }
            finally { lock (_gate) { _job = null; _jobMessage = null; _progress = 0; } }
        });
    }

    private void Progress(int percent, string message) { lock (_gate) { _progress = percent; _jobMessage = message; } }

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
        $result = $searcher.Search('IsInstalled=0 and IsHidden=0')
        $available = foreach ($u in $result.Updates) {
            [pscustomobject]@{
                id = $u.Identity.UpdateID; title = $u.Title; kb = $(if ($u.KBArticleIDs.Count -gt 0) { 'KB' + $u.KBArticleIDs.Item(0) } else { $null })
                category = Get-Category $u; severity = $u.MsrcSeverity; sizeBytes = [long]$u.MaxDownloadSize
                status = $(if ($u.IsDownloaded) { 'downloaded' } else { 'available' })
                date = $(if ($u.LastDeploymentChangeTime) { $u.LastDeploymentChangeTime.ToUniversalTime().ToString('o') } else { $null })
                rebootRequired = ($u.InstallationBehavior.RebootBehavior -ne 0)
            }
        }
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
                    date = $h.Date.ToUniversalTime().ToString('o'); rebootRequired = $false
                    reason = $(if ($h.ResultCode -ge 4) { '0x' + $h.HResult.ToString('X8') } else { $null })
                }
            }
        }
        [pscustomobject]@{ source = $source; available = @($available); history = @($history) } | ConvertTo-Json -Depth 4 -Compress
        """;

    private const string WindowsInstall = """
        $session = New-Object -ComObject Microsoft.Update.Session
        $searcher = $session.CreateUpdateSearcher()
        $ids = @($env:BASTION_ARG_IDS -split ',' | Where-Object { $_ })
        $found = $searcher.Search('IsInstalled=0 and IsHidden=0').Updates
        $list = New-Object -ComObject Microsoft.Update.UpdateColl
        foreach ($u in $found) {
            if ($ids.Count -eq 0 -or $ids -contains $u.Identity.UpdateID) {
                if (-not $u.EulaAccepted) { $u.AcceptEula() }
                [void]$list.Add($u)
            }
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
            $text = switch ($one.ResultCode) { 2 { 'Installiert' } 3 { 'Installiert, mit Hinweisen' } default { "Fehlgeschlagen (0x$($one.HResult.ToString('X8')))" } }
            [Console]::Out.WriteLine("log $($text): $($list.Item($i).Title)")
        }
        if ($r.RebootRequired) { [Console]::Out.WriteLine('log Neustart nötig, damit alle Updates fertig werden.') }
        [Console]::Out.WriteLine("result $($r.ResultCode) $([int]$r.RebootRequired)")
        """;

    private async Task ScanAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            var r = await PowerShellRunner.RunAsync(WindowsScan, timeout: TimeSpan.FromMinutes(20));
            if (r.ExitCode != 0) throw new InvalidOperationException(r.Error.Length > 0 ? r.Error : "Die Suche nach Updates ist fehlgeschlagen.");
            var raw = JsonSerializer.Deserialize<RawScan>(r.Output, JsonSerializerOptions.Web);
            // Anwendungen über winget und Erweiterungen (falls vorhanden).
            Progress(70, "Anwendungen werden geprüft …");
            var (apps, managers) = await AppManagers.ScanAsync(logger);
            var appUpdates = AppUpdates(apps);
            lock (_gate)
            {
                _apps = apps; _managers = managers; _appsScanned = DateTimeOffset.UtcNow;
                _source = raw?.Source;
                _available = [.. raw?.Available ?? [], .. appUpdates];
                _history = (raw?.History ?? []).OrderByDescending(h => h.Date).ToList();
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
                _apps = unixApps; _managers = UnixPackages.Managers(); _appsScanned = DateTimeOffset.UtcNow;
                _source = _managers.FirstOrDefault(); _available = AppUpdates(unixApps); _history = past; _scanned = DateTimeOffset.UtcNow;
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
            lock (_gate) { _source = "apt"; _available = [.. ParseAptUpgradable(list), .. more]; _history = history; _scanned = DateTimeOffset.UtcNow; }
            return;
        }
        var (code, output) = await RunAsync("dnf", ["-q", "check-update"], TimeSpan.FromMinutes(10));
        if (code is not (0 or 100)) throw new InvalidOperationException($"dnf check-update meldet Fehler {code}.");
        var rpm = Which("rpm") ? UpdateHistory.ParseRpm((await RunAsync("rpm", UpdateHistory.RpmArgs, TimeSpan.FromMinutes(2))).Output) : [];
        var additional = AppUpdates(await UnixPackages.ScanAdditionalAsync());
        lock (_gate) { _source = "dnf"; _available = [.. ParseDnf(output), .. additional]; _history = rpm; _scanned = DateTimeOffset.UtcNow; }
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
            if (PackageSources.Active.Count > 0 && _scanned is not null) { scan = _job is null; if (!scan) _appsScanned = null; }
        }
        Interlocked.Increment(ref _revision);
        if (scan) Start("appscan", []);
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

    private async Task UpdateSourceAsync(PackageSource source)
    {
        AppVersionDto? outdated;
        lock (_gate) outdated = _apps.FirstOrDefault(a => a.Source == source.Id && a.Available is { Length: > 0 } && source.IsSelf(a.Id));
        if (outdated is null) return;
        var id = $"{source.Id}:{outdated.Id}";
        // Während einer Installation ist die Paketverwaltung womöglich in Benutzung. Ein Fehlschlag wird frühestens nach einem Tag wiederholt.
        if (Installs.Busy || _failures.List().Any(f => f.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && f.Date > DateTimeOffset.UtcNow.AddDays(-1))) return;
        Progress(80, $"{source.Manifest.Name} wird aktualisiert …");
        var error = await AppManagers.UpgradeAsync(id);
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

    private async Task<string?> TakeoverAsync(PackageSource source, string package)
    {
        List<AppVersionDto> apps;
        lock (_gate) { apps = _apps; _jobMessage = $"{package} wird in {source.Manifest.Name} übernommen …"; }
        source.Attach(_output, text => Progress(20, text));
        return await source.AdoptAsync(package, apps);
    }

    private static List<UpdateDto> AppUpdates(List<AppVersionDto> apps)
        => apps.Where(a => !string.IsNullOrEmpty(a.Available))
            .Select(a => new UpdateDto($"{a.Source}:{a.Id}", a.Name, null, SourceLabel(a.Source), null, null, "available", null, false,
                a.Source, a.Version, a.Available)).ToList();

    /// <summary>Merkt sich, ob ein Update geklappt hat (error = null), für die Ansicht „Fehlgeschlagen“.</summary>
    private void Track(string id, string title, string? error)
    {
        string? version = null, source;
        lock (_gate)
        {
            var update = _available.FirstOrDefault(u => u.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            var extra = AllExtras()?.FirstOrDefault(x => x.Id == id);
            if (PackageSources.Takeover(id) is { } takeover && _matches?.FirstOrDefault(m => m.Source == takeover.Source.Id && m.Package == takeover.Package) is { } match)
                (title, version) = (match.Name, match.Version);
            version = update?.NewVersion ?? extra?.Available ?? version;
            source = extra?.Source ?? (id == AppManagers.OfficeId || id.Contains(':') && id != FailedUpdates.AllPackages ? id.Split(':')[0] : _source);
            title = extra?.Name ?? title;
        }
        _failures.Record(id, title, source, version, error);
    }

    /// <summary>Snap und Flatpak stehen unter Linux neben den Paketen von apt oder dnf und gehen über eigene Befehle.</summary>
    private static bool Additional(string id) => id.StartsWith("snap:", StringComparison.Ordinal) || id.StartsWith("flatpak:", StringComparison.Ordinal);

    private static string SourceLabel(string source) => source switch
    {
        "snap" => "Snap", "flatpak" => "Flatpak", "mau" => "Microsoft AutoUpdate",
        "winget" => "winget", "brew" => "Homebrew", "cask" => "Homebrew (Apps)", _ => PackageSources.Find(source)?.Manifest.Name ?? source,
    };

    private async Task InstallAsync(string[] ids)
    {
        if (!OperatingSystem.IsWindows() && !ClassicLinux)
        {
            List<UpdateDto> pending;
            lock (_gate) pending = [.. _available];
            var todo = ids.Length == 0 ? pending.Select(u => u.Id).ToArray() : ids;
            // pacman: ein Systemupdate (-Syu) erledigt alle Pakete auf einmal.
            if (UnixPackages.Managers() is ["pacman"] && todo.Length > 1) todo = todo[..1];
            var errors = new List<string>();
            for (var n = 0; n < todo.Length; n++)
            {
                var title = pending.FirstOrDefault(u => u.Id == todo[n])?.Title ?? todo[n];
                Progress(5 + 90 * n / Math.Max(1, todo.Length), $"{title} wird aktualisiert ({n + 1} von {todo.Length}) …");
                var error = await AppManagers.UpgradeAsync(todo[n], _output);
                Track(todo[n], title, error);
                if (error is { } err) errors.Add($"{title}: {err}");
            }
            if (errors.Count > 0) throw new InvalidOperationException(string.Join("; ", errors));
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            // Anwendungs-Updates (winget:…, Erweiterungen) einzeln, danach die Windows-Updates.
            var apps = ids.Where(i => i.StartsWith("winget:", StringComparison.Ordinal) || i.Contains(':') && ExtensionPackage.IsId(i.Split(':')[0]) || i == AppManagers.OfficeId).ToArray();
            List<UpdateDto> available;
            lock (_gate) available = [.. _available];
            if (ids.Length == 0) apps = available.Where(u => u.Source == "winget" || PackageSources.Find(u.Source) is not null).Select(u => u.Id).ToArray();
            var failed = new List<string>();
            for (var n = 0; n < apps.Length; n++)
            {
                var title = available.FirstOrDefault(u => u.Id == apps[n])?.Title ?? (apps[n] == AppManagers.OfficeId ? "Microsoft 365 / Office" : apps[n]);
                Progress(5 + 40 * n / Math.Max(1, apps.Length), $"{title} wird aktualisiert ({n + 1} von {apps.Length}) …");
                var error = await AppManagers.UpgradeAsync(apps[n], _output);
                Track(apps[n], title, error);
                if (error is { } err) failed.Add($"{title}: {err}");
            }
            var windowsIds = ids.Except(apps).ToArray();
            var windowsUpdates = available.Count(u => u.Source is null or "windows");
            if ((ids.Length == 0 && windowsUpdates == 0) || (ids.Length > 0 && windowsIds.Length == 0))
            {
                if (failed.Count > 0) throw new InvalidOperationException(string.Join("; ", failed));
                return;
            }
            ids = windowsIds;
            var r = await PowerShellRunner.RunAsync(WindowsInstall, new Dictionary<string, string> { ["ids"] = string.Join(',', ids) }, TimeSpan.FromHours(3), WindowsLine);
            var problem = r.ExitCode == 0 ? null : r.Error.Length > 0 ? r.Error : "Die Installation ist fehlgeschlagen.";
            // Einzelne Fehlschläge stehen im Verlauf von Windows Update. Bricht der Auftrag selbst ab, weiß der davon nichts.
            foreach (var u in available.Where(u => u.Source is null or "windows" && (ids.Length == 0 || ids.Contains(u.Id)))) Track(u.Id, u.Title, problem);
            if (problem is not null) throw new InvalidOperationException(string.Join("; ", [.. failed, problem]));
            var result = r.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("result ", StringComparison.Ordinal));
            if (result is not null && result.Split(' ') is [_, var code, _] && code is "4" or "5")
                failed.Add("Windows Update meldet einen Fehler bei der Installation.");
            if (failed.Count > 0) throw new InvalidOperationException(string.Join("; ", failed));
            return;
        }
        await InstallClassicAsync(ids);
    }

    private async Task InstallClassicAsync(string[] ids)
    {
        List<UpdateDto> known;
        lock (_gate) known = [.. _available];
        var additional = (ids.Length == 0 ? known.Select(u => u.Id) : ids).Where(Additional).ToArray();
        var failed = new List<string>();
        for (var n = 0; n < additional.Length; n++)
        {
            var title = known.FirstOrDefault(u => u.Id == additional[n])?.Title ?? additional[n];
            Progress(5 + 40 * n / additional.Length, $"{title} wird aktualisiert ({n + 1} von {additional.Length}) …");
            var error = await AppManagers.UpgradeAsync(additional[n], _output);
            Track(additional[n], title, error);
            if (error is { } err) failed.Add($"{title}: {err}");
        }
        var packages = ids.Except(additional).ToArray();
        if (ids.Length == 0 ? known.Any(u => !Additional(u.Id)) : packages.Length > 0)
        {
            string? error = null;
            try { await InstallPackagesAsync(packages); }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { failed.Add(error = ex.Message); }
            if (ids.Length == 0)
            {
                Track(FailedUpdates.AllPackages, "Alle Systempakete", error);
                if (error is null) foreach (var u in known.Where(u => !Additional(u.Id))) Track(u.Id, u.Title, null);
            }
            else
            {
                foreach (var id in packages) Track(id, known.FirstOrDefault(u => u.Id == id)?.Title ?? id, error);
                // Alle einzeln genannt und geklappt: Dann ist auch ein früherer Fehlschlag für alle zusammen erledigt.
                if (error is null && known.All(u => Additional(u.Id) || packages.Contains(u.Id))) Track(FailedUpdates.AllPackages, "", null);
            }
        }
        if (failed.Count > 0) throw new InvalidOperationException(string.Join("; ", failed));
    }

    private async Task InstallPackagesAsync(string[] ids)
    {
        Progress(50, "Updates werden installiert …");
        var env = new Dictionary<string, string> { ["DEBIAN_FRONTEND"] = "noninteractive" };
        var (exit, output) = Which("apt-get")
            ? await RunAsync("apt-get", ids.Length == 0
                ? ["-y", "-o", "Dpkg::Options::=--force-confdef", "-o", "Dpkg::Options::=--force-confold", "upgrade"]
                : ["-y", "-o", "Dpkg::Options::=--force-confdef", "-o", "Dpkg::Options::=--force-confold", "install", "--only-upgrade", "--", .. ids],
                TimeSpan.FromHours(2), env, _output)
            : await RunAsync("dnf", ids.Length == 0 ? ["-y", "upgrade"] : ["-y", "upgrade", "--", .. ids], TimeSpan.FromHours(2), null, _output);
        if (exit != 0) throw new InvalidOperationException($"Installation fehlgeschlagen (Code {exit}): {output.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim()}");
    }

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

    private sealed record RawScan(string? Source, List<UpdateDto>? Available, List<UpdateDto>? History);
}
