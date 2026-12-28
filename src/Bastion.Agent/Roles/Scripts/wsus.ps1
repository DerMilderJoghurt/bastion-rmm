Module 'UpdateServices' 'WSUS'
$ws = Get-WsusServer
$ns = 'Microsoft.UpdateServices.Administration'
$allGroup = 'a0a08746-4dbe-4a37-9adf-9e7652c0b421'; $noGroup = 'b73ca6ed-5727-47f3-84de-015e03f6a88a'
# WSUS rechnet überall in UTC, sagt es aber nicht dazu.
function Utc($t) { if ($t -and $t.Year -gt 1980) { [DateTimeOffset][datetime]::SpecifyKind([datetime]$t, 'Utc') } }
function Group-Of([string]$key) { $ws.GetComputerTargetGroup([guid]$key) }
function Sync-Error($s) {
  switch -Wildcard ("$($s.Error)") { 'NotApplicable' { '' } '*Credential*' { 'Die Anmeldung am Proxy ging nicht.' } '*WebException*' { 'Die Quelle war nicht erreichbar.' } '*Timeout*' { 'Die Quelle hat nicht rechtzeitig geantwortet.' } '*Ssl*' { 'Die gesicherte Verbindung zur Quelle ging nicht.' } default { "$($s.ErrorText)".Trim() } }
}

function Read-Service {
  $conf = $ws.GetConfiguration(); $sub = $ws.GetSubscription(); $stat = $ws.GetStatus()
  Fact 'version' "$($ws.Version)"; Fact 'port' ([int]$ws.PortNumber); Fact 'ssl' ([bool]$ws.UseSecureConnection)
  Fact 'source' $(if ($conf.SyncFromMicrosoftUpdate) { 'Microsoft Update' } else { [string]$conf.UpstreamWsusServerName })
  Fact 'replica' ([bool]$conf.IsReplicaServer)
  Try-Fact 'database' { $d = $ws.GetDatabaseConfiguration(); if ($d.IsUsingWindowsInternalDatabase) { 'Interne Windows-Datenbank' } else { "SQL Server auf $($d.ServerName)" } }
  Fact 'stale' ([int]$stat.UpdatesWithStaleUpdateApprovalsCount); Fact 'expired' ([int]$stat.ExpiredUpdateCount); Fact 'waitingImportant' ([int]$stat.CriticalOrSecurityUpdatesNotApprovedForInstallCount); Fact 'updateCount' ([int]$stat.UpdateCount); Fact 'computersOk' ([int]$stat.ComputersUpToDateCount); Fact 'computersFailed' ([int]$stat.ComputerTargetsWithUpdateErrorsCount)
  if (-not $conf.HostBinariesOnMicrosoftUpdate) {
    Fact 'content' ([string]$conf.LocalContentCachePath)
    Try-Fact 'contentFree' { [long]([IO.DriveInfo]([IO.Path]::GetPathRoot([string]$conf.LocalContentCachePath))).AvailableFreeSpace }
  }
  Fact 'auto' ([bool]$sub.SynchronizeAutomatically)
  if ($sub.SynchronizeAutomatically) { Fact 'autoTime' ([datetime]::SpecifyKind([datetime]::UtcNow.Date + $sub.SynchronizeAutomaticallyTimeOfDay, 'Utc').ToLocalTime().ToString('HH:mm')); Fact 'autoTimes' ([int]$sub.NumberOfSynchronizationsPerDay) }
  Try-Fact 'rules' { (@($ws.GetInstallApprovalRules() | Where-Object { $_.Enabled } | ForEach-Object { $_.Name }) -join ', ') }
  Fact 'syncing' ("$($sub.GetSynchronizationStatus())" -ne 'NotProcessing')

  $all = @($ws.GetComputerTargetGroups()); $names = @{}; foreach ($g in $all) { $names["$($g.Id)"] = $g.Name }
  $members = @{}
  Table 'computers' {
    $sums = @{}; $us = New-Object "$ns.UpdateScope"; $cs = New-Object "$ns.ComputerTargetScope"; $cs.IncludeDownstreamComputerTargets = $true
    foreach ($s in @($ws.GetSummariesPerComputerTarget($us, $cs))) { $sums["$($s.ComputerTargetId)"] = $s }
    foreach ($c in @($ws.GetComputerTargets($cs))) {
      $s = $sums["$($c.Id)"]; $in = @($c.ComputerTargetGroupIds | ForEach-Object { "$_" } | Where-Object { $_ -ne $allGroup }); foreach ($k in $in) { $members[$k] = 1 + [int]$members[$k] }
      $done = 0; $miss = 0; $bad = 0; $sum = 0
      if ($s) { $done = $s.InstalledCount + $s.NotApplicableCount + $s.InstalledPendingRebootCount; $miss = $s.NotInstalledCount + $s.DownloadedCount; $bad = $s.FailedCount; $sum = $done + $miss + $bad }
      $last = Utc $c.LastReportedStatusTime; $quiet = if ($last) { [int][math]::Floor(([DateTimeOffset]::UtcNow - $last).TotalDays) } else { -1 }
      Row @{
        id = "$($c.Id)"; title = $c.FullDomainName; device = ([string]$c.FullDomainName).Split('.')[0]; group = (@($in | ForEach-Object { $names[$_] }) -join ', '); groupId = ($in -join '|'); os = $c.OSDescription; ip = "$($c.IPAddress)"; model = ("$($c.Make) $($c.Model)").Trim(); last = $last; needed = $miss; failed = $bad
        current = $(if ($sum) { [math]::Floor(1000 * $done / $sum) / 10 }); state = $(if ($quiet -lt 0) { 'Noch nie gemeldet' } elseif ($bad -eq 1) { '1 Fehler' } elseif ($bad) { "$bad Fehler" } elseif ($quiet -ge 7) { "Still seit $quiet Tagen" } elseif ($miss) { 'Updates fehlen' } else { 'Aktuell' }); tone = $(if ($bad) { 'bad' } elseif ($quiet -lt 0 -or $quiet -ge 7) { 'warn' } elseif ($miss) { 'info' } else { 'ok' })
      }
    }
  }
  Table 'updates' {
    $cs = New-Object "$ns.ComputerTargetScope"; $cs.IncludeDownstreamComputerTargets = $true; $seen = @{}
    foreach ($part in 'NotApproved', 'LatestRevisionApproved, HasStaleUpdateApprovals') {
      $us = New-Object "$ns.UpdateScope"; $us.ApprovedStates = $part; $us.IncludedInstallationStates = 'NotInstalled, Downloaded, Failed'
      $sums = @{}; foreach ($s in @($ws.GetSummariesPerUpdate($us, $cs))) { $sums["$($s.UpdateId)"] = $s }
      foreach ($u in @($ws.GetUpdates($us))) {
        $key = "$($u.Id.UpdateId)"; if ($seen[$key]) { continue }; $seen[$key] = $true
        $s = $sums[$key]; $ok = [bool]$u.IsApproved; $bad = if ($s) { [int]$s.FailedCount } else { 0 }
        Row @{
          id = "$key|$($u.Id.RevisionNumber)"; title = $u.Title; kb = (@($u.KnowledgebaseArticles | ForEach-Object { "KB$_" }) -join ', '); kind = $u.UpdateClassificationTitle; product = (@($u.ProductTitles) -join ', '); released = (Utc $u.CreationDate); failed = $bad; approved = [int]$ok
          severity = $(switch ("$($u.MsrcSeverity)") { 'Critical' { 'Kritisch' } 'Important' { 'Hoch' } 'Moderate' { 'Mittel' } 'Low' { 'Niedrig' } default { $null } })
          needed = $(if ($s) { $s.NotInstalledCount + $s.DownloadedCount + $s.FailedCount }); installed = $(if ($s) { $s.InstalledCount + $s.InstalledPendingRebootCount })
          groups = $(if ($ok) { @($u.GetUpdateApprovals() | Where-Object { "$($_.Action)" -eq 'Install' } | ForEach-Object { $names["$($_.ComputerTargetGroupId)"] }) }); state = $(if ($ok) { 'Freigegeben' } else { 'Wartet auf Freigabe' }); tone = $(if ($bad) { 'bad' } elseif ($ok) { 'ok' } else { 'info' })
        }
      }
    }
  }
  Table 'groups' {
    foreach ($g in $all) {
      $key = "$($g.Id)"; $up = Quiet { $g.GetParentTargetGroup() }
      Row @{ id = $key; title = $g.Name; parent = $(if ($up) { $up.Name }); computers = $(if ($key -eq $allGroup) { [int]$stat.ComputerTargetCount } else { [int]$members[$key] }); locked = $(if ($key -eq $allGroup -or $key -eq $noGroup) { 'Diese Gruppe gehört zu WSUS selbst.' }) }
    }
  }
  Table 'syncs' {
    foreach ($s in @($sub.GetSynchronizationHistory() | Select-Object -First 50)) {
      $r = "$($s.Result)"
      Row @{ id = "$($s.Id)"; title = (Utc $s.StartTime); end = (Utc $s.EndTime); state = $(switch ($r) { 'Succeeded' { 'Erfolgreich' } 'Failed' { 'Fehlgeschlagen' } 'Canceled' { 'Abgebrochen' } 'Running' { 'Läuft' } default { 'Unbekannt' } }); tone = $(switch ($r) { 'Succeeded' { 'ok' } 'Failed' { 'bad' } 'Running' { 'info' } default { 'warn' } }); started = $(if ($s.StartedManually) { 'Von Hand' } else { 'Von selbst' }); error = (Sync-Error $s) }
    }
  }
}

function Update-Of { $ws.GetUpdate((New-Object "$ns.UpdateRevisionId" ([guid]$part[0]), ([int]$part[1]))) }
$ops['computer.move'] = {
  if ([string]$v.group -eq $allGroup) { throw 'In „Alle Computer“ sind ohnehin alle. Bitte eine andere Gruppe wählen.' }
  if ("$($ws.GetConfiguration().TargetingMode)" -eq 'Client') { throw 'Die Gruppen vergibt hier eine Gruppenrichtlinie, WSUS selbst darf sie nicht ändern. Das steht in der WSUS-Konsole unter „Optionen“, „Computer“.' }
  Each {
    $c = $ws.GetComputerTarget($id)
    foreach ($g in @($c.GetComputerTargetGroups())) { if ("$($g.Id)" -notin $allGroup, $noGroup, [string]$v.group) { $g.RemoveComputerTarget($c) } }
    if ([string]$v.group -ne $noGroup) { (Group-Of $v.group).AddComputerTarget($c) }
  }
  Say 'Verschoben.'
}
$ops['computer.delete'] = { Each { $ws.GetComputerTarget($id).Delete() }; Say 'Aus WSUS entfernt.' }
$ops['update.approve'] = {
  $g = Group-Of $(if ($v.group) { [string]$v.group } else { $allGroup })
  Each {
    $u = Update-Of
    if ($u.RequiresLicenseAgreementAcceptance) { $u.AcceptLicenseAgreement() }
    if ($v.days) { $u.Approve('Install', $g, [datetime]::UtcNow.AddDays([int]$v.days)) } else { $u.Approve('Install', $g) }
  }
  Say "Freigegeben für ‹$($g.Name)›."
}
$ops['update.decline'] = { Each { (Update-Of).Decline() }; Say 'Abgelehnt.' }
$ops['group.create'] = { [void]$ws.CreateComputerTargetGroup([string]$v.name); Say 'Gruppe angelegt.' }
$ops['group.delete'] = { Each { if ($id -in $allGroup, $noGroup) { throw 'Diese Gruppe gehört zu WSUS selbst.' }; (Group-Of $id).Delete() }; Say 'Gruppe gelöscht.' }
$ops['sync.now'] = { $sub = $ws.GetSubscription(); if ("$($sub.GetSynchronizationStatus())" -ne 'NotProcessing') { throw 'Die Synchronisierung läuft schon.' }; $sub.StartSynchronization(); Say 'Die Synchronisierung läuft.' }
$ops['sync.plan'] = {
  $sub = $ws.GetSubscription(); $sub.SynchronizeAutomatically = (On 'on')
  if (On 'on') { $at = [datetime]::ParseExact([string]$v.time, 'HH:mm', [Globalization.CultureInfo]::InvariantCulture); $sub.SynchronizeAutomaticallyTimeOfDay = $at.ToUniversalTime().TimeOfDay; $sub.NumberOfSynchronizationsPerDay = [int]$v.times }
  $sub.Save(); Say 'Zeitplan gespeichert.'
}
$ops['cleanup'] = {
  $set = [ordered]@{ DeclineSupersededUpdates = (On 'superseded'); DeclineExpiredUpdates = (On 'expired'); CleanupObsoleteUpdates = (On 'obsolete'); CompressUpdates = (On 'obsolete'); CleanupObsoleteComputers = (On 'computers'); CleanupUnneededContentFiles = (On 'files') }
  $use = @($set.Keys | Where-Object { $set[$_] })
  if (-not $use.Count) { throw 'Bitte mindestens eins auswählen.' }
  if ([string]$v.when -eq 'night') {
    # Eine einmalige Aufgabe von Windows, damit es auch nach einem Neustart des Agents dabei bleibt. Nach dem Lauf löscht Windows sie.
    $at = [datetime]::Today.AddHours(2); if ($at -lt [datetime]::Now.AddMinutes(1)) { $at = $at.AddDays(1) }
    $trigger = New-ScheduledTaskTrigger -Once -At $at; $trigger.EndBoundary = $at.AddHours(20).ToString('s')
    $names = @($use | ForEach-Object { "-$_" }) -join ' '
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -NonInteractive -Command `"Get-WsusServer | Invoke-WsusServerCleanup $names`""
    [void](Register-ScheduledTask -TaskName 'Bastion WSUS aufräumen' -Action $action -Trigger $trigger -Principal (New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -RunLevel Highest) -Settings (New-ScheduledTaskSettingsSet -StartWhenAvailable -DeleteExpiredTaskAfter (New-TimeSpan -Hours 1)) -Force)
    Say "Windows räumt am $($at.ToString('dd.MM.')) um 02:00 Uhr auf."; return
  }
  $man = $ws.GetCleanupManager(); $freed = 0; $off = 0; $gone = 0; $pcs = 0
  # Schritt für Schritt: Bricht einer ab, bleibt getan, was davor kam.
  foreach ($k in $use) {
    $cs = New-Object "$ns.CleanupScope"; $cs.$k = $true
    $r = $man.PerformCleanup($cs); $freed += [long]$r.DiskSpaceFreed; $off += [int]$r.SupersededUpdatesDeclined + [int]$r.ExpiredUpdatesDeclined; $gone += [int]$r.ObsoleteUpdatesDeleted; $pcs += [int]$r.ObsoleteComputersDeleted
  }
  Say "Aufgeräumt: $off Updates abgelehnt, $gone gelöscht, $([math]::Round($freed / 1GB, 1).ToString([Globalization.CultureInfo]::GetCultureInfo('de-DE'))) GB frei geworden$(if ($pcs) { ", $pcs Computer entfernt" })."
}
