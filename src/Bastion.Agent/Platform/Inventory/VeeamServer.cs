using System.Diagnostics;
using System.Runtime.Versioning;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>
/// Veeam Backup &amp; Replication auf diesem Server (ab 0.79.0), alles über das PowerShell-Modul von Veeam. Ab Version 13 braucht es PowerShell 7, ältere Versionen Windows PowerShell.
/// https://helpcenter.veeam.com/docs/vbr/powershell/running_ps_sessions_windows.html
/// </summary>
[SupportedOSPlatform("windows")]
internal static class VeeamServer
{
    public static readonly BackupWatcher Watcher = new(BackupAreas.VeeamServer, () => (Head + ProgressScript, Shell()));

    public static bool Installed => WindowsServices.Installed("VeeamBackupSvc");

    /// <summary>Erster Start des Moduls und eine lange Liste von Läufen brauchen auf vollen Servern ihre Zeit.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(4);

    public static List<BackupJob>? Jobs()
    {
        if (!Installed) return null;
        try
        {
            var result = PowerShellRunner.RunAsync(Head + JobsScript, timeout: Limit, program: Shell()).GetAwaiter().GetResult();
            if (result.ExitCode != 0) throw new InvalidOperationException(Reason(result.Error));
            // Module schreiben gern eigene Zeilen davor.
            return BackupJobs.Parse(result.Output.Split('\n').LastOrDefault(l => l.StartsWith('[')) ?? "", BackupAreas.VeeamServer);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { return [new(BackupAreas.VeeamServer, null, "Alle Aufträge", null, "", "", [], Problem: ex.Message)]; }
    }

    public static async Task StartAsync(BackupStart order)
    {
        var result = await PowerShellRunner.RunAsync(Head + StartScript, new Dictionary<string, string> { ["id"] = order.Id ?? "", ["type"] = order.Type ?? "", ["mode"] = order.Mode }, TimeSpan.FromMinutes(3), program: Shell());
        if (result.ExitCode != 0) throw new InvalidOperationException(Reason(result.Error));
    }

    internal static string Reason(string error)
    {
        if (error.Length == 0) return "PowerShell hat die Abfrage abgebrochen.";
        var denied = new[] { "access is denied", "zugriff verweigert", "not authorized", "unauthorized", "insufficient", "permission", "role", "multi-factor", "mfa", "logon", "credential" }.Any(w => error.Contains(w, StringComparison.OrdinalIgnoreCase));
        return denied ? $"Veeam lässt das Konto SYSTEM nicht hinein: {error} Der Agent läuft als SYSTEM. In Veeam braucht dieses Konto unter „Users and Roles“ die Rolle „Veeam Backup Administrator“, bei eingeschalteter Mehrfaktor-Anmeldung als Dienstkonto." : error;
    }

    /// <summary>PowerShell 7 ab Veeam 13, null = Windows PowerShell.</summary>
    private static string? Shell()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Veeam\Veeam Backup and Replication");
        var core = key?.Text("CorePath") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Veeam", "Backup and Replication", "Backup");
        var major = 0;
        foreach (var name in new[] { "Veeam.Backup.Service.exe", "Veeam.Backup.Core.dll", "Veeam.Backup.Manager.exe" })
            if (Path.Combine(core, name) is var file && File.Exists(file) && (major = FileVersionInfo.GetVersionInfo(file).FileMajorPart) > 0) break;
        if (major is > 0 and < 13) return null;
        var pwsh = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(f => Path.Combine(Environment.GetFolderPath(f), "PowerShell", "7", "pwsh.exe")).FirstOrDefault(File.Exists);
        return pwsh ?? (major == 0 ? null : throw new InvalidOperationException("Veeam ab Version 13 lässt sich nur mit PowerShell 7 abfragen. Auf diesem Server ist es nicht installiert."));
    }

    /// <summary>Modul laden und am eigenen Server anmelden, mit dem Konto des Agents.</summary>
    private const string Head = """
        $WarningPreference = 'SilentlyContinue'
        function ms($d) { if ($d -is [datetime] -and $d.Year -gt 1980 -and $d.Year -lt 9000) { ([DateTimeOffset]$d).ToUnixTimeMilliseconds() } }
        if (-not (Get-Module -ListAvailable -Name Veeam.Backup.PowerShell)) {
          $core = "$((Get-ItemProperty 'HKLM:\SOFTWARE\Veeam\Veeam Backup and Replication' -ErrorAction SilentlyContinue).CorePath)"
          $places = @("$env:ProgramFiles\Veeam\Backup and Replication\Console"); if ($core) { $places += (Join-Path (Split-Path $core.TrimEnd('\') -Parent) 'Console') }
          foreach ($p in $places) { if (Test-Path "$p\Veeam.Backup.PowerShell") { $env:PSModulePath += ";$p" } }
        }
        if (Get-Module -ListAvailable -Name Veeam.Backup.PowerShell) { Import-Module Veeam.Backup.PowerShell -DisableNameChecking -WarningAction SilentlyContinue }
        elseif (Get-PSSnapin -Registered -Name VeeamPSSnapin -ErrorAction SilentlyContinue) { Add-PSSnapin VeeamPSSnapin }
        else { throw 'Das PowerShell-Modul von Veeam fehlt. Es kommt mit der Veeam-Konsole.' }
        if (-not (Get-VBRServerSession -ErrorAction SilentlyContinue)) {
          $c = @{ Server = 'localhost' }
          if ((Get-Command Connect-VBRServer).Parameters.ContainsKey('ForceAcceptTlsCertificate')) { $c.ForceAcceptTlsCertificate = $true }
          Connect-VBRServer @c
        }
        function has($name) { [bool](Get-Command $name -ErrorAction SilentlyContinue) }
        function percent($s) {
          $p = $s.Progress
          if ($p -is [int] -or $p -is [double]) { return [int]$p }
          if ($null -ne $p -and $null -ne $p.Percents) { return [int]$p.Percents }
          if ($null -ne $s.BaseProgress) { return [int]$s.BaseProgress }
        }
        function active($s) { "$($s.State)" -in 'Working', 'Starting', 'Stopping', 'Pausing', 'Resuming', 'Postprocessing', 'WaitingTape', 'WaitingRepository', 'Pending', 'WaitingSlot' }

        """;

    /// <summary>Alle Läufe auf einmal holen: Einzeln je Auftrag dauert es ein Vielfaches. Eigenschaften unterscheiden sich je Version, deshalb wird jede nur gelesen, wenn es sie gibt.</summary>
    private const string JobsScript = """
        $since = (Get-Date).AddDays(-60); $out = New-Object System.Collections.ArrayList; $seen = @{}; $byJob = @{}; $errors = @()
        function keep($list) { foreach ($s in $list) { if ($s.CreationTime -lt $since) { continue }; $k = "$($s.JobId)"; if (-not $byJob.ContainsKey($k)) { $byJob[$k] = New-Object System.Collections.ArrayList }; [void]$byJob[$k].Add($s) } }
        function why($s) {
          try { $t = @($s.Log | Where-Object { "$($_.Status)" -match 'Fail|Warn' } | Select-Object -First 3 | ForEach-Object { "$($_.Title)" }); if ($t) { return $t -join ' ' } } catch { }
          try { $t = @($s.Logger.GetLog().UpdatedRecords | Where-Object { "$($_.Status)" -match 'Fail|Warn' } | Select-Object -First 3 | ForEach-Object { "$($_.Title)" }); if ($t) { return $t -join ' ' } } catch { }
          try { $t = "$($s.GetDetails())"; if ($t) { return $t } } catch { }
        }
        # Ausführlich nur für die neuesten Läufe und höchstens eine Minute lang, der Server behält sie. Diese Eigenschaften gibt es nicht in jeder Version.
        $clock = [Diagnostics.Stopwatch]::StartNew()
        function number($v) { if ($v -is [ValueType] -and $v -isnot [datetime] -and $v -isnot [bool] -and $v -isnot [timespan]) { try { return [long]$v } catch { } } }
        function detail($s, $h) {
          $p = $s.Progress
          try { $h.processed = number $p.ProcessedSize; $h.read = number $p.ReadSize; $h.sent = number $p.TransferedSize; $h.speed = number $p.AvgSpeed } catch { }
          try { $h.neck = "$($p.BottleneckInfo.Bottleneck)" } catch { }
          try {
            $records = @($s.Logger.GetLog().UpdatedRecords | Sort-Object Ordinal); if (-not $records) { $records = @($s.Log) }
            $h.log = @($records | Where-Object { "$($_.Title)" } | Select-Object -Last 200 | ForEach-Object {
              $at = $(if ($_.StartTime -is [datetime]) { $_.StartTime.ToString('HH:mm:ss') + '  ' }); $mark = $(if ("$($_.Status)" -match 'Fail') { 'Failed: ' } elseif ("$($_.Status)" -match 'Warn') { 'Warning: ' }); "$at$mark$($_.Title)" })
            if (-not $h.neck) { foreach ($r in $records) { if ("$($r.Title)" -match 'Primary bottleneck:\s*(\w+)') { $h.neck = $Matches[1] } } }
          } catch { }
          try {
            $h.objects = @(Get-VBRTaskSession -Session $s -ErrorAction Stop | Select-Object -First 200 | ForEach-Object {
              $t = $_; $q = $t.Progress; $state = "$($t.Status)"; $o = @{ name = "$($t.Name)"; result = $(if ($state -eq 'Success') { 'ok' } elseif ($state -eq 'Warning') { 'warn' } elseif ($state -eq 'Failed') { 'bad' } else { '' }) }
              try { $o.processed = number $q.ProcessedSize; $o.read = number $q.ReadSize; $o.sent = number $q.TransferedSize; if ($q.Duration -is [timespan]) { $o.seconds = [long]$q.Duration.TotalSeconds } } catch { }
              if ($state -in 'Failed', 'Warning') { try { $o.note = "$($t.GetDetails())" } catch { }; if (-not $o.note) { $o.note = why $t }; if ("$($o.note)".Length -gt 200) { $o.note = "$($o.note)".Substring(0, 200) + ' …' } }
              $o })
          } catch { }
        }
        function runs($id) {
          if (-not $byJob.ContainsKey("$id")) { return @() }
          $n = 0; $m = 0
          @($byJob["$id"] | Sort-Object CreationTime -Descending | Select-Object -First 50 | ForEach-Object {
            $s = $_; $on = active $s; $result = "$($s.Result)"; $size = $null
            try { $size = $s.BackupStats.BackupSize } catch { }
            if (-not $size) { try { $size = $s.Progress.TransferedSize } catch { } }
            $full = $null
            try { if ($null -ne $s.IsFullMode) { $full = [bool]$s.IsFullMode } } catch { }
            if ($null -eq $full -and "$($s.Name)" -match '\((.*Full.*|Increment.*)\)') { $full = $Matches[1] -match 'Full' }
            $note = $null
            if (-not $on -and $result -in 'Failed', 'Warning' -and $n -lt 5) { $n++; $note = why $s; if ($note -and $note.Length -gt 600) { $note = $note.Substring(0, 600) + ' …' } }
            $h = @{ start = ms $s.CreationTime; end = $(if (-not $on) { ms $s.EndTime }); result = $(if ($on) { 'running' } elseif ($result -eq 'Success') { 'ok' } elseif ($result -eq 'Warning') { 'warn' } elseif ($result -eq 'Failed') { 'bad' } else { 'unknown' })
              mode = $(if ($full -eq $true) { 'Voll' } elseif ($full -eq $false) { 'Inkrementell' }); size = $(if ($size) { [long]$size }); percent = $(if ($on) { percent $s }); note = $note }
            if (-not $on -and $m -lt 3 -and $clock.Elapsed.TotalSeconds -lt 60) { $m++; detail $s $h }
            $h
          })
        }
        function put($job, $type, $kind, $modes) {
          $id = "$($job.Id)"; if ($seen.ContainsKey($id)) { return }; $seen[$id] = $true
          $next = $null; $target = $null; $enabled = $true
          try { $next = $job.NextRun } catch { }
          if ($next -isnot [datetime]) { try { $next = $job.GetScheduleOptions().NextRun } catch { }; if ($next -is [string] -and $next) { try { $next = [datetime]::Parse($next, [Globalization.CultureInfo]::InvariantCulture) } catch { $next = $null } } }
          try { $target = "$($job.BackupRepository.Name)" } catch { }
          if (-not $target) { try { $target = "$($job.FindTargetRepository().Name)" } catch { } }
          if (-not $target) { try { $target = "$($job.GetTargetRepository().Name)" } catch { } }
          foreach ($p in 'IsScheduleEnabled', 'JobEnabled', 'Enabled', 'ScheduleEnabled') { if ($null -ne $job.$p) { $enabled = [bool]$job.$p; break } }
          [void]$out.Add(@{ id = $id; name = "$($job.Name)"; kind = $kind; type = $type; modes = $modes; next = $(if ($enabled) { ms $next }); target = $target; enabled = $(if ($enabled) { '1' } else { '0' }); runs = @(runs $id) })
        }
        function part($what, $block) { try { & $block } catch { $script:errors += "${what}: $($_.Exception.Message)" } }
        part 'Läufe' { keep (Get-VBRBackupSession) }
        if (has Get-VBRComputerBackupJob) { part 'Agent-Läufe' { keep (Get-VBRComputerBackupJobSession) }; part 'Agent-Aufträge' { foreach ($j in Get-VBRComputerBackupJob) { put $j 'computer' 'Veeam Agent, verwaltet' 'normal full' } } }
        foreach ($name in 'Get-VBRUnstructuredBackupJob', 'Get-VBRNASBackupJob') { if (has $name) { part 'Dateisicherung' { if (has Get-VBRUnstructuredBackupSession) { keep (Get-VBRUnstructuredBackupSession) }; foreach ($j in & $name) { put $j 'files' 'Dateisicherung' 'normal' } }; break } }
        part 'Aufträge' {
          foreach ($j in Get-VBRJob) {
            $t = "$($j.JobType)"; if ($t -match 'EpAgent|Endpoint') { continue }
            $label = $(if ($j.TypeToString) { "$($j.TypeToString)" } else { $t })
            $kind = $(if ($t -match 'Replica') { 'Replikation' } elseif ($t -match 'Sync|Copy') { 'Sicherungskopie' } elseif ($t -eq 'Backup') { 'Sicherung' } else { $label })
            put $j 'job' $kind $(if ($t -eq 'Backup') { 'normal full' } else { 'normal' })
          }
        }
        if (has Get-VBRTapeJob) { part 'Bandsicherung' { foreach ($j in Get-VBRTapeJob) { if (-not $byJob.ContainsKey("$($j.Id)")) { try { keep @(Get-VBRSession -Job $j) } catch { } }; put $j 'tape' 'Bandsicherung' 'normal' } } }
        if ($out.Count -eq 0 -and $errors.Count -gt 0) { throw ($errors -join ' ') }
        ConvertTo-Json -InputObject @($out) -Compress -Depth 7
        """;

    /// <summary>Alle fünf Sekunden eine Zeile, drei Minuten lang.</summary>
    private const string ProgressScript = """
        $end = (Get-Date).AddMinutes(3); $quick = (Get-Command Get-VBRBackupSession).Parameters.ContainsKey('State'); $names = @{}
        while ((Get-Date) -lt $end) {
          $from = Get-Date
          $all = @(if ($quick) { Get-VBRBackupSession -State Working } else { Get-VBRBackupSession | Where-Object { active $_ } })
          if (has Get-VBRComputerBackupJobSession) { try { $all += @(Get-VBRComputerBackupJobSession | Where-Object { active $_ }) } catch { } }
          $list = @($all | ForEach-Object { $n = "$($_.JobName)"; if (-not $n) { $n = "$($_.Name)" }; @{ id = "$($_.JobId)"; name = $n; percent = percent $_ } })
          [Console]::Out.WriteLine((ConvertTo-Json -InputObject $list -Compress -Depth 3)); [Console]::Out.Flush()
          # Ältere Versionen lesen dafür immer alle Läufe. Der Server soll davon nichts merken.
          $took = ((Get-Date) - $from).TotalSeconds
          Start-Sleep -Seconds ([math]::Min(60, [math]::Max(5, [int]($took * 4))))
        }
        """;

    private const string StartScript = """
        $id = $env:BASTION_ARG_ID; $full = $env:BASTION_ARG_MODE -eq 'full'; $extra = @{}
        switch ($env:BASTION_ARG_TYPE) {
          'computer' { $job = Get-VBRComputerBackupJob | Where-Object { "$($_.Id)" -eq $id }; $start = 'Start-VBRComputerBackupJob' }
          'files' { if (has Get-VBRUnstructuredBackupJob) { $job = Get-VBRUnstructuredBackupJob | Where-Object { "$($_.Id)" -eq $id }; $start = 'Start-VBRUnstructuredBackupJob' } else { $job = Get-VBRNASBackupJob | Where-Object { "$($_.Id)" -eq $id }; $start = 'Start-VBRNASBackupJob' } }
          'tape' { $job = Get-VBRTapeJob | Where-Object { "$($_.Id)" -eq $id }; $start = 'Start-VBRJob' }
          default { $job = Get-VBRJob | Where-Object { "$($_.Id)" -eq $id }; $start = 'Start-VBRJob' }
        }
        $job = @($job)[0]
        if (-not $job) { throw 'Diesen Auftrag gibt es in Veeam nicht mehr.' }
        $busy = $false
        try { $busy = [bool]$job.IsRunning } catch { }
        if (-not $busy) { $busy = [bool](@(if ((Get-Command Get-VBRBackupSession).Parameters.ContainsKey('State')) { Get-VBRBackupSession -State Working } else { Get-VBRBackupSession | Where-Object { active $_ } }) | Where-Object { "$($_.JobId)" -eq $id }) }
        if (-not $busy -and $env:BASTION_ARG_TYPE -eq 'computer') { $busy = [bool](Get-VBRComputerBackupJobSession | Where-Object { "$($_.JobId)" -eq $id -and (active $_) }) }
        if ($busy) { throw 'Dieser Auftrag läuft gerade schon.' }
        $can = (Get-Command $start).Parameters
        if ($full) { if (-not $can.ContainsKey('FullBackup')) { throw 'Diese Art von Auftrag kennt kein aktives Vollbackup.' }; $extra.FullBackup = $true }
        if ($can.ContainsKey('RunAsync')) { $extra.RunAsync = $true }
        & $start -Job $job @extra | Out-Null
        """;
}

/// <summary>Windows Server-Sicherung und die Systemabbilder unter Windows (ab 0.79.0).</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsBackup
{
    public static readonly BackupWatcher Watcher = new(BackupAreas.Windows, () => (ProgressScript, null));
    private static bool _used;

    private static bool HasModule => Directory.Exists(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "Modules", "WindowsServerBackup"));
    /// <summary>Nur beobachten, wenn die Sicherung auch eingerichtet ist.</summary>
    public static bool HasServerBackup => _used && HasModule;

    public static List<BackupJob>? Jobs()
    {
        if (!HasModule) return FromEvents();
        var result = PowerShellRunner.RunAsync(JobsScript, timeout: TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
        if (result.ExitCode != 0) return [new(BackupAreas.Windows, null, "Windows Server-Sicherung", null, "", "", [], Problem: result.Error)];
        var jobs = BackupJobs.Parse(result.Output, BackupAreas.Windows);
        _used = jobs.Count > 0;
        return _used ? jobs : null;
    }

    /// <summary>Unter Windows 10 und 11 gibt es keine Befehle dafür. Läufe eines Systemabbilds stehen im Ereignisprotokoll: 1 = gestartet, 4 = fertig, 5 = fehlgeschlagen.</summary>
    private static List<BackupJob>? FromEvents()
    {
        var events = new List<(int Id, DateTimeOffset At, string Text)>();
        try
        {
            using var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(new System.Diagnostics.Eventing.Reader.EventLogQuery("Microsoft-Windows-Backup", System.Diagnostics.Eventing.Reader.PathType.LogName, "*[System[(EventID=1 or EventID=4 or EventID=5)]]") { ReverseDirection = true });
            for (var n = 0; n < 300 && reader.ReadEvent(TimeSpan.FromSeconds(5)) is { } record; n++)
                using (record)
                {
                    if (record.TimeCreated is not { } at) continue;
                    string text;
                    try { text = record.Id == 5 ? CleanText.Of(record.FormatDescription()) ?? "" : ""; } catch (System.Diagnostics.Eventing.Reader.EventLogException) { text = ""; }
                    events.Add((record.Id, new DateTimeOffset(at).ToUniversalTime(), text));
                }
        }
        catch (Exception ex) when (ex is System.Diagnostics.Eventing.Reader.EventLogException or UnauthorizedAccessException) { return null; }
        return Runs(events) is { Count: > 0 } runs ? [new(BackupAreas.Windows, null, "Systemabbild", "Dieses Gerät", "", "", runs, Note: "Windows bietet dafür keinen Befehl zum Starten.")] : null;
    }

    internal static List<BackupRun> Runs(IEnumerable<(int Id, DateTimeOffset At, string Text)> events)
    {
        var (runs, start) = (new List<BackupRun>(), (DateTimeOffset?)null);
        foreach (var e in events.OrderBy(e => e.At))
            if (e.Id == 1) start = e.At;
            else { runs.Add(new(start ?? e.At, e.At, e.Id == 4 ? "ok" : "bad", Note: e.Text.Length > 0 ? e.Text : null)); start = null; }
        runs.Reverse();
        return runs;
    }

    /// <summary>Der Befehl wartet bis zum Ende der Sicherung. Der Prozess läuft deshalb allein weiter, gewartet wird nur auf einen schnellen Fehler.</summary>
    public static Task StartAsync() => BackupStarter.RunAsync("powershell.exe", ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(StartScript))], code => $"Windows hat die Sicherung nicht gestartet (Code {code}).");

    private const string JobsScript = """
        function ms($d) { if ($d -is [datetime] -and $d.Year -gt 1980 -and $d.Year -lt 9000) { ([DateTimeOffset]$d).ToUnixTimeMilliseconds() } }
        Import-Module WindowsServerBackup
        $policy = Get-WBPolicy -ErrorAction SilentlyContinue; $sum = Get-WBSummary
        $runs = @(Get-WBJob -Previous 50 -ErrorAction SilentlyContinue | Where-Object { "$($_.JobType)" -eq 'Backup' } | ForEach-Object {
          @{ start = ms $_.StartTime; end = ms $_.EndTime; result = $(if ($_.HResult -eq 0 -and $_.DetailedHResult -eq 0) { 'ok' } elseif ($_.HResult -eq 0) { 'warn' } else { 'bad' }); note = $(if ($_.HResult -ne 0 -or $_.DetailedHResult -ne 0) { "$($_.ErrorDescription)" }) } })
        # Ausführlich nur für die neuesten Läufe, der Server behält sie.
        $n = 0
        foreach ($old in @(Get-WBJob -Previous 50 -ErrorAction SilentlyContinue | Where-Object { "$($_.JobType)" -eq 'Backup' } | Select-Object -First 3)) {
          $r = $runs[$n]; $n++
          try { if ("$($old.VersionId)") { $r.version = "$($old.VersionId)" }; if ("$($old.BackupTarget)") { $r.target = "$($old.BackupTarget)" } } catch { }
          try { $r.objects = @($old.JobItems | Where-Object { "$($_.Name)" } | ForEach-Object { $i = $_; $bad = $i.HResult -and $i.HResult -ne 0; @{ name = "$($i.Name)"; result = $(if ($bad) { 'bad' } elseif ("$($i.State)" -match 'Complete') { 'ok' } else { '' }); processed = $(if ($i.TotalBytes -is [ValueType]) { [long]$i.TotalBytes }); sent = $(if ($i.BytesProcessed -is [ValueType]) { [long]$i.BytesProcessed }); note = $(if ($bad) { "$($i.ErrorDescription)" }) } }) } catch { }
          try { $file = $(if ("$($old.FailureLogPath)" -and $r.result -ne 'ok') { "$($old.FailureLogPath)" } else { "$($old.SuccessLogPath)" }); if ($file -and (Test-Path -LiteralPath $file)) { $r.log = @(Get-Content -LiteralPath $file -TotalCount 200 | ForEach-Object { "$_" }) } } catch { }
        }
        $now = Get-WBJob -ErrorAction SilentlyContinue
        if ($now -and "$($now.JobState)" -eq 'Running' -and "$($now.JobType)" -eq 'Backup') { $runs = @(@{ start = ms $now.StartTime; result = 'running'; percent = $(if ("$($now.CurrentOperation)" -match '(\d+)\s*%') { [int]$Matches[1] }) }) + $runs }
        if (-not $policy -and $runs.Count -eq 0) { '[]'; exit 0 }
        $what = @(); if ($policy) { try { $what = @(Get-WBVolume -Policy $policy | ForEach-Object { "$($_.MountPath)" } | Where-Object { $_ }) } catch { } }
        $j = @{ id = 'wsb'; name = 'Windows Server-Sicherung'; kind = $(if ($what) { $what -join ', ' }); type = 'wsb'; modes = $(if ($policy) { 'normal' } else { '' }); next = ms $sum.NextBackupTime; target = "$($sum.LastBackupTarget)"; enabled = $(if ($policy) { '1' } else { '0' }); runs = $runs
          note = $(if ($policy) { "$($sum.NumberOfVersions) Versionen vorhanden" } else { 'Kein Zeitplan eingerichtet, deshalb lässt sie sich hier nicht starten.' }) }
        ConvertTo-Json -InputObject @($j) -Compress -Depth 7
        """;

    private const string ProgressScript = """
        Import-Module WindowsServerBackup
        $end = (Get-Date).AddMinutes(3)
        while ((Get-Date) -lt $end) {
          $now = Get-WBJob -ErrorAction SilentlyContinue
          $list = @(if ($now -and "$($now.JobState)" -eq 'Running' -and "$($now.JobType)" -eq 'Backup') { @{ id = 'wsb'; name = 'Windows Server-Sicherung'; percent = $(if ("$($now.CurrentOperation)" -match '(\d+)\s*%') { [int]$Matches[1] }) } })
          [Console]::Out.WriteLine((ConvertTo-Json -InputObject $list -Compress)); [Console]::Out.Flush()
          Start-Sleep -Seconds 5
        }
        """;

    private const string StartScript = """
        $ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'
        try {
          Import-Module WindowsServerBackup
          $now = Get-WBJob; if ($now -and "$($now.JobState)" -eq 'Running') { [Console]::Error.WriteLine('Es läuft gerade schon eine Sicherung oder Wiederherstellung.'); exit 5 }
          $policy = Get-WBPolicy; if (-not $policy) { [Console]::Error.WriteLine('Auf diesem Server ist keine Sicherung eingerichtet.'); exit 2 }
          Start-WBBackup -Policy $policy -Force | Out-Null
        } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
        """;
}

/// <summary>Startet ein Programm, das bis zum Ende der Sicherung läuft. Es gehört nicht zum Agent und überlebt dessen Neustart.</summary>
internal static class BackupStarter
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(12);

    /// <param name="explain">Meldung zum Rückgabewert, wenn das Programm selbst nichts sagt.</param>
    public static async Task RunAsync(string program, IEnumerable<string> args, Func<int, string> explain)
    {
        var psi = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = VerboseLog.Start(psi) ?? throw new InvalidOperationException("Die Sicherung ließ sich nicht starten.");
        // Volle Puffer würden das Programm anhalten, deshalb liest der Agent bis zum Ende mit.
        var error = p.StandardError.ReadToEndAsync();
        _ = p.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        using var cts = new CancellationTokenSource(Wait);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { _ = p.WaitForExitAsync().ContinueWith(_ => p.Dispose(), TaskScheduler.Default); return; }
        var (code, text) = (p.ExitCode, PowerShellRunner.CleanError(await error));
        p.Dispose();
        if (code != 0) throw new InvalidOperationException(text.Length > 0 ? text : explain(code));
    }
}
