Module 'SmbShare' 'Freigaben'

$dfsr = 'root\MicrosoftDFS'
# Wer hier etwas ändern darf, ist praktisch jeder: Jeder, Authentifizierte Benutzer, Benutzer, Domänen-Benutzer.
function Is-Everyone([string]$sid) { return $sid -eq 'S-1-1-0' -or $sid -eq 'S-1-5-11' -or $sid -eq 'S-1-5-32-545' -or $sid -eq 'S-1-5-7' -or ($sid -like 'S-1-5-21-*' -and $sid -like '*-513') }
function Sid-Of([string]$name) { try { ([Security.Principal.NTAccount]$name).Translate([Security.Principal.SecurityIdentifier]).Value } catch { '' } }
function Open-Folder([string]$path) {
  $write = [int]([Security.AccessControl.FileSystemRights]'CreateFiles, AppendData, Delete')
  try {
    foreach ($a in (Get-Acl -LiteralPath $path).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
      if ([string]$a.AccessControlType -eq 'Allow' -and (Is-Everyone $a.IdentityReference.Value) -and (([int]$a.FileSystemRights -band $write) -ne 0)) { return $true }
    }
  } catch { }
  return $false
}
function Volume-Guid([string]$path) { if ($path -match '\{[0-9a-fA-F-]{36}\}') { $Matches[0].ToLowerInvariant() } else { '' } }
function Volumes { @(Get-CimInstance Win32_Volume -Filter 'DriveType = 3' | Where-Object { $_.Capacity -gt 0 -and ($_.DriveLetter -or ($_.Name -and $_.Name -notlike '\\?\*')) }) }
function Volume-Name($x) { if ($x.DriveLetter) { [string]$x.DriveLetter } else { ([string]$x.Name).TrimEnd('\') } }
# Windows selbst nennt die Aufgabe im Fenster „Schattenkopien“ genauso, deshalb lässt sie sich auch dort ändern.
function Shadow-Task([string]$guid) { Quiet { @(Get-ScheduledTask -TaskName "ShadowCopyVolume$guid" -ErrorAction Stop) | Select-Object -First 1 } }
function Has-Module([string]$name) { [bool](Get-Module -ListAvailable $name) }
function Folder-State([string]$s) { if ($s -eq 'Online') { 'Erreichbar' } elseif ($s -eq 'Offline') { 'Ausgeschaltet' } else { $s } }

function Read-Service {
  $conf = Quiet { Get-SmbServerConfiguration }
  if ($conf) { Fact 'smb1' $conf.EnableSMB1Protocol; Fact 'encrypt' $conf.EncryptData; Fact 'signing' $conf.RequireSecuritySignature }
  $guest = Quiet { Get-CimInstance Win32_UserAccount -Filter "LocalAccount = TRUE AND SID LIKE 'S-1-5-21-%-501'" }; if ($guest) { Fact 'guest' (-not $guest.Disabled) }
  Fact 'fsrm' (Has-Module 'FileServerResourceManager')

  Table 'shares' {
    foreach ($s in @(Get-SmbShare | Where-Object { -not $_.Special -and [string]$_.ShareType -eq 'FileSystemDirectory' })) {
      $lines = @(); $wide = $false
      foreach ($a in @(Quiet { Get-SmbShareAccess -Name $s.Name })) {
        $right = switch ([string]$a.AccessRight) { 'Full' { 'Vollzugriff' } 'Change' { 'Ändern' } 'Read' { 'Lesen' } default { 'Besondere Rechte' } }
        if ([string]$a.AccessControlType -eq 'Deny') { $lines += "$($a.AccountName): verboten"; continue }
        $lines += "$($a.AccountName): $right"
        if ([string]$a.AccessRight -ne 'Read' -and (Is-Everyone (Sid-Of $a.AccountName))) { $wide = $true }
      }
      $there = [IO.Directory]::Exists([string]$s.Path)
      $risk = $there -and $wide -and (Open-Folder $s.Path)
      $own = $s.Name -match '^(SYSVOL|NETLOGON)$'
      Row @{
        id = $s.Name; title = $s.Name; path = $s.Path; description = $s.Description; users = $s.CurrentUsers; hidden = [int]($s.Name -like '*$'); special = [int]$own; rights = $lines; encrypted = $(if ($s.EncryptData) { 'Ja' } else { 'Nein' }); abe = $(if ([string]$s.FolderEnumerationMode -eq 'AccessBased') { 'Ja' } else { 'Nein' })
        caching = $(switch ([string]$s.CachingMode) { 'None' { 'Aus' } 'Manual' { 'Auf Wunsch des Benutzers' } 'BranchCache' { 'BranchCache' } default { 'Automatisch' } })
        locked = $(if ($own) { 'Diese Freigabe gehört zum Active Directory.' })
        state = $(if (-not $there) { 'Ordner fehlt' } elseif ($risk) { 'Jeder darf ändern' } else { 'In Ordnung' }); tone = $(if (-not $there) { 'bad' } elseif ($risk) { 'warn' } else { 'ok' })
      }
    }
  }
  $sessions = @{}
  Table 'sessions' {
    foreach ($s in @(Get-SmbSession)) {
      $begin = (Get-Date).AddSeconds(-[long]$s.SecondsExists); $sessions["$($s.SessionId)"] = $begin
      $old = [string]$s.Dialect -like '1.*'
      Row @{
        id = "$($s.SessionId)"; title = $(if ($s.ClientUserName) { $s.ClientUserName } else { 'Unbekannt' }); device = ([string]$s.ClientComputerName).Trim('[', ']'); files = $s.NumOpens; since = $begin; idle = (Span ([timespan]::FromSeconds([long]$s.SecondsIdle)))
        dialect = $s.Dialect; state = $(if ($old) { 'Veraltet (SMB 1)' } else { 'In Ordnung' }); tone = $(if ($old) { 'warn' } else { 'ok' })
      }
    }
  }
  Table 'open' {
    foreach ($f in @(Get-SmbOpenFile)) {
      $path = [string]$f.Path
      # Offene Ordner sind nur Fenster des Explorers.
      if ($path.EndsWith('\') -or [IO.Directory]::Exists($path)) { continue }
      $at = $path.LastIndexOf('\'); $write = ([long]$f.Permissions -band 0x10116) -ne 0
      Row @{
        id = "$($f.FileId)"; title = $(if ($at -ge 0) { $path.Substring($at + 1) } else { $path }); folder = $(if ($at -gt 0) { $path.Substring(0, $at) }); path = $path; user = $f.ClientUserName; device = ([string]$f.ClientComputerName).Trim('[', ']')
        session = "$($f.SessionId)"; since = $sessions["$($f.SessionId)"]; mode = $(if ($write) { 'Bearbeiten' } else { 'Lesen' }); tone = $(if ($write) { 'info' } else { '' })
      }
    }
  }
  $vols = @(Volumes); $copies = @(Quiet { Get-CimInstance Win32_ShadowCopy }); $store = @(Quiet { Get-CimInstance Win32_ShadowStorage })
  Table 'volumes' {
    foreach ($x in $vols) {
      $guid = Volume-Guid $x.DeviceID; $used = [math]::Round(100 * (1 - $x.FreeSpace / $x.Capacity), 1)
      $own = @($store | Where-Object { (Volume-Guid ([string]$_.Volume.DeviceID)) -eq $guid }) | Select-Object -First 1
      $mine = @($copies | Where-Object { (Volume-Guid $_.VolumeName) -eq $guid -and $_.ClientAccessible } | Sort-Object InstallDate); $count = $mine.Count
      $task = Shadow-Task $guid; $on = $task -and [string]$task.State -ne 'Disabled'
      $times = @(); $days = 0
      if ($task) { foreach ($t in @($task.Triggers)) { if ($t.StartBoundary) { $times += ([datetime]$t.StartBoundary).ToString('HH:mm') }; if ($t.DaysOfWeek) { $days = $days -bor [int]$t.DaysOfWeek } else { $days = 127 } } }
      $times = @($times | Sort-Object -Unique); $week = $days -eq 62
      $max = if ($own -and [double]$own.MaxSpace -lt 1e18) { [long]$own.MaxSpace } else { $null }
      Row @{
        id = $guid; oldest = $(if ($count) { $mine[0].InstallDate }); title = (Volume-Name $x) + $(if ($x.Label) { " ($($x.Label))" }); used = $used; free = [long]$x.FreeSpace; size = [long]$x.Capacity; on = [int][bool]$on; times = ($times -join ', '); days = $(if ($days -eq 0 -or $week) { 'week' } else { 'all' })
        shadow = $(if ($on) { "An, $count vorhanden" } elseif ($count) { "Nur von Hand, $count vorhanden" } else { 'Aus' }); shadowUsed = $(if ($own) { [long]$own.UsedSpace }); shadowMax = $max; maxGb = $(if ($max) { [long][math]::Ceiling($max / 1GB) })
        schedule = $(if ($on -and $times.Count) { "$(if ($week) { 'Montag bis Freitag' } else { 'Jeden Tag' }), $($times -join ' und ')" }); tone = $(if ($used -ge 90) { 'bad' } elseif ($used -ge 80) { 'warn' } else { '' })
      }
    }
  }
  Table 'shadows' {
    foreach ($c in @($copies | Sort-Object InstallDate -Descending)) {
      $x = @($vols | Where-Object { (Volume-Guid $_.DeviceID) -eq (Volume-Guid $c.VolumeName) }) | Select-Object -First 1
      Row @{ id = [string]$c.ID; title = $c.InstallDate; volume = $(if ($x) { Volume-Name $x }); origin = $(if ($c.ClientAccessible) { 'Schattenkopien für Benutzer' } else { 'Datensicherung oder Windows' }); visible = $(if ($c.ClientAccessible) { 'Ja' } else { 'Nein' }); locked = $(if (-not $c.ClientAccessible) { 'Diese Schattenkopie gehört einer Datensicherung.' }) }
    }
  }
  Table 'quotas' {
    if (-not (Has-Module 'FileServerResourceManager')) { return }
    Module 'FileServerResourceManager' 'Kontingente'
    foreach ($q in @(Get-FsrmQuota)) {
      $p = if ($q.Size) { [math]::Round(100 * $q.Usage / $q.Size, 1) } else { 0 }
      $warn = @($q.Threshold | ForEach-Object { [int]$_.Percentage } | Sort-Object) | Select-Object -First 1
      Row @{ id = $q.Path; title = $q.Path; used = $p; usedBytes = [long]$q.Usage; limit = [long]$q.Size; limitGb = [long][math]::Max(1, [math]::Round($q.Size / 1GB)); warn = $warn; kindKey = $(if ($q.SoftLimit) { 'soft' } else { 'hard' }); kind = $(if ($q.Disabled) { 'Ausgeschaltet' } elseif ($q.SoftLimit) { 'Weich' } else { 'Hart' }); tone = $(if ($q.Disabled) { '' } elseif ($p -ge 100 -or $p -ge 90) { 'bad' } elseif ($p -ge 80) { 'warn' } else { 'ok' }) }
    }
  }

  $space = @(); $places = New-Object Collections.ArrayList
  Table 'dfsn' {
    if (-not (Has-Module 'DFSN')) { return }
    Module 'DFSN' 'DFS-Namespaces'
    foreach ($r in @(Get-DfsnRoot -ComputerName $env:COMPUTERNAME -ErrorAction SilentlyContinue)) {
      $all = @([pscustomobject]@{ Item = $r; Type = 'root' }) + @(Get-DfsnFolder -Path "$($r.Path)\*" -ErrorAction SilentlyContinue | ForEach-Object { [pscustomobject]@{ Item = $_; Type = 'folder' } })
      foreach ($e in $all) {
        $f = $e.Item
        $to = @(if ($e.Type -eq 'root') { Get-DfsnRootTarget -Path $f.Path -ErrorAction SilentlyContinue } else { Get-DfsnFolderTarget -Path $f.Path -ErrorAction SilentlyContinue })
        $bad = 0; $live = 0
        foreach ($t in $to) {
          $on = [string]$t.State -eq 'Online'; $there = $on -and [IO.Directory]::Exists([string]$t.TargetPath)
          if ($there) { $live++ } elseif ($on) { $bad++ }
          if ($e.Type -eq 'folder') { [void]$places.Add((Row @{ id = "$($f.Path)|$($t.TargetPath)"; title = $t.TargetPath; path = $f.Path; folder = $f.Path; on = [int]$on; state = $(if (-not $on) { 'Ausgeschaltet' } elseif ($there) { 'Erreichbar' } else { 'Nicht erreichbar' }); tone = $(if (-not $on) { '' } elseif ($there) { 'ok' } else { 'bad' }); priority = $(switch ([string]$t.ReferralPriorityClass) { 'GlobalHigh' { 'Immer zuerst' } 'GlobalLow' { 'Immer zuletzt' } 'SiteCostHigh' { 'Bei gleichem Standort zuerst' } 'SiteCostLow' { 'Bei gleichem Standort zuletzt' } default { 'Nach Standort' } }) })) }
        }
        $off = [string]$f.State -ne 'Online'
        Row @{
          id = $f.Path; title = $f.Path; type = $e.Type; root = $r.Path; description = $f.Description; targets = @($to | ForEach-Object { $_.TargetPath })
          state = $(if ($off) { 'Ausgeschaltet' } elseif (-not $live) { 'Nicht erreichbar' } elseif ($bad) { "$bad von $($to.Count) Zielen fehlen" } else { 'Erreichbar' }); tone = $(if ($off) { '' } elseif (-not $live) { 'bad' } elseif ($bad) { 'warn' } else { 'ok' })
        }
      }
    }
  }
  if ($tables.ContainsKey('dfsn')) { $tables['dfstargets'] = $places }

  Table 'dfsr' {
    if (-not (Get-Service DFSR -ErrorAction SilentlyContinue)) { return }
    $folders = @(Quiet { Get-CimInstance -Namespace $dfsr -ClassName DfsrReplicatedFolderConfig -ErrorAction Stop }); if (-not $folders.Count) { return }
    $now = @{}; foreach ($i in @(Quiet { Get-CimInstance -Namespace $dfsr -ClassName DfsrReplicatedFolderInfo -ErrorAction Stop })) { $now[[string]$i.ReplicatedFolderGuid] = $i }
    $groups = @{}; foreach ($g in @(Quiet { Get-CimInstance -Namespace $dfsr -ClassName DfsrReplicationGroupConfig -ErrorAction Stop })) { $groups[[string]$g.ReplicationGroupGuid] = $g.ReplicationGroupName }
    $links = @(Quiet { Get-CimInstance -Namespace $dfsr -ClassName DfsrConnectionConfig -ErrorAction Stop })
    $syncs = @(Quiet { Get-CimInstance -Namespace $dfsr -ClassName DfsrSyncInfo -ErrorAction Stop })
    $volumes = @(Quiet { Get-CimInstance -Namespace $dfsr -ClassName DfsrVolumeConfig -ErrorAction Stop })
    # Nach einem harten Ausschalten hält der Dienst an und schreibt 2213. Geht es weiter, folgen 2214 oder 2218.
    $halt = @{}
    foreach ($e in @(Quiet { Get-WinEvent -FilterHashtable @{ LogName = 'DFS Replication'; Id = 2213, 2214, 2218; StartTime = (Get-Date).AddDays(-90) } -ErrorAction Stop } | Sort-Object TimeCreated)) { $at = Volume-Guid $e.Message; if ($at) { $halt[$at] = $e.Id -eq 2213 } }
    foreach ($f in $folders) {
      $i = $now[[string]$f.ReplicatedFolderGuid]; $root = [string]$f.RootPath
      $vol = @($volumes | Where-Object { $_.VolumePath -and $root.StartsWith(([string]$_.VolumePath).Replace('\\.\', '').TrimEnd('\'), 'OrdinalIgnoreCase') }) | Select-Object -First 1
      $guid = if ($vol) { Volume-Guid "{$(([string]$vol.VolumeGuid).Trim('{', '}'))}" } else { '' }
      $stopped = $guid -and $halt[$guid]; $n = if ($i) { [int]$i.State } else { -1 }
      $label = if (-not $f.Enabled) { 'Ausgeschaltet' } elseif ($stopped) { 'Angehalten' } else { switch ($n) { 0 { 'Startet' } 1 { 'Vorbereitet' } 2 { 'Erster Abgleich' } 3 { 'Stellt sich wieder her' } 4 { 'Läuft' } 5 { 'Fehler' } default { 'Kein Stand' } } }
      Row @{
        id = [string]$f.ReplicatedFolderGuid; folderId = [string]$f.ReplicatedFolderGuid; groupId = [string]$f.ReplicationGroupGuid; volume = $guid; title = $f.ReplicatedFolderName; group = $groups[[string]$f.ReplicationGroupGuid]; path = $root; paused = [int][bool]$stopped
        partners = @($links | Where-Object { [string]$_.ReplicationGroupGuid -eq [string]$f.ReplicationGroupGuid } | ForEach-Object { [string]$_.PartnerName } | Sort-Object -Unique)
        staging = $(if ($i -and $f.StagingSizeInMb) { [math]::Min(100, [math]::Round(100 * $i.CurrentStageSizeInMb / $f.StagingSizeInMb, 1)) }); stagingMb = [long]$f.StagingSizeInMb; conflicts = $(if ($i) { [long]$i.CurrentConflictSizeInMb * 1MB }); last = (@($syncs | Where-Object { [string]$_.ReplicationGroupGuid -eq [string]$f.ReplicationGroupGuid -and $_.EndTime } | Sort-Object EndTime) | Select-Object -Last 1).EndTime
        state = $label; tone = $(if (-not $f.Enabled) { '' } elseif ($stopped -or $n -eq 5) { 'bad' } elseif ($n -eq 4) { 'ok' } else { 'warn' })
      }
    }
  }
}

$ops['file.close'] = { Each { Close-SmbOpenFile -FileId ([uint64]$id) -Force }; Say 'Datei geschlossen.' }
$ops['session.close'] = { Each { Close-SmbSession -SessionId ([uint64]$id) -Force }; Say 'Sitzung getrennt.' }
$ops['shadow.setup'] = {
  $x = @(Volumes | Where-Object { (Volume-Guid $_.DeviceID) -eq $ids[0] }) | Select-Object -First 1
  if (-not $x) { throw 'Dieses Laufwerk gibt es nicht mehr.' }
  if ([string]$x.FileSystem -ne 'NTFS') { throw 'Schattenkopien für Benutzer gehen nur auf Laufwerken mit NTFS.' }
  $name = "ShadowCopyVolume$($ids[0])"; $task = Shadow-Task $ids[0]
  if (-not (On 'on')) { if ($task) { Unregister-ScheduledTask -TaskName $name -Confirm:$false }; Say 'Der Zeitplan ist aus. Vorhandene Schattenkopien bleiben, bis du sie löschst.'; return }
  $times = @(List ([string]$v.times)); if (-not $times.Count) { throw 'Bitte mindestens eine Uhrzeit angeben.' }
  $triggers = @(foreach ($t in $times) {
      $at = [datetime]::MinValue
      if (-not [datetime]::TryParseExact($t, [string[]]('HH:mm', 'H:mm'), [Globalization.CultureInfo]::InvariantCulture, 'None', [ref]$at)) { throw "‹$t› ist keine Uhrzeit. Richtig ist zum Beispiel 07:00." }
      if ([string]$v.days -eq 'all') { New-ScheduledTaskTrigger -Daily -At $at } else { New-ScheduledTaskTrigger -Weekly -DaysOfWeek Monday, Tuesday, Wednesday, Thursday, Friday -At $at }
    })
  $max = [long]$v.max * 1GB
  if ($max -lt 320MB) { throw 'Windows braucht dafür mindestens 320 MB.' }
  $path = Volume-Name $x; $device = [string]$x.DeviceID
  $out = & vssadmin.exe Resize ShadowStorage "/For=$path" "/On=$path" "/MaxSize=$max" 2>&1
  if ($LASTEXITCODE -ne 0) { $out = & vssadmin.exe Add ShadowStorage "/For=$path" "/On=$path" "/MaxSize=$max" 2>&1; if ($LASTEXITCODE -ne 0) { throw "Der Platz ließ sich nicht festlegen: $((@($out) | Select-Object -Last 1))" } }
  $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\vssadmin.exe" -Argument "Create Shadow /AutoRetry=15 /For=$device" -WorkingDirectory "$env:SystemRoot\System32"
  $who = New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -RunLevel Highest
  Register-ScheduledTask -TaskName $name -Action $action -Trigger $triggers -Principal $who -Settings (New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries) -Force | Out-Null
  Say "Schattenkopien für $path sind eingerichtet."
}
$ops['shadow.create'] = {
  Each {
    $x = @(Volumes | Where-Object { (Volume-Guid $_.DeviceID) -eq $id }) | Select-Object -First 1
    if (-not $x) { throw 'Dieses Laufwerk gibt es nicht mehr.' }
    $r = Invoke-CimMethod -ClassName Win32_ShadowCopy -MethodName Create -Arguments @{ Volume = [string]$x.DeviceID; Context = 'ClientAccessible' }
    if ($r.ReturnValue -ne 0) { throw $(switch ([int]$r.ReturnValue) { 3 { 'Dieses Laufwerk lässt keine Schattenkopien zu.' } 6 { 'Der Platz für Schattenkopien reicht nicht oder es gibt schon 64 davon.' } 9 { 'Der Dienst für Schattenkopien hat zu lange gebraucht. Bitte später noch einmal.' } 11 { 'Gerade läuft schon eine andere Schattenkopie. Bitte kurz warten.' } default { "Windows meldet Fehler $($r.ReturnValue)." } }) }
  }
  Say 'Schattenkopie angelegt.'
}
$ops['shadow.delete'] = {
  Each {
    $c = @(Get-CimInstance Win32_ShadowCopy | Where-Object { [string]$_.ID -eq $id }) | Select-Object -First 1
    if (-not $c) { return }
    if (-not $c.ClientAccessible) { throw 'Diese Schattenkopie gehört einer Datensicherung.' }
    $c | Remove-CimInstance
  }
  Say 'Schattenkopie gelöscht.'
}
function Thresholds { @(New-FsrmQuotaThreshold -Percentage ([int]$v.warn) -Action (New-FsrmAction -Type Event -EventType Warning -Body 'Das Kontingent für [Quota Path] ist zu [Quota Used Percent] % voll.' -RunLimitInterval 60)) }
$ops['quota.create'] = {
  Module 'FileServerResourceManager' 'Kontingente'
  if (-not [IO.Directory]::Exists([string]$v.path)) { throw "Den Ordner ‹$($v.path)› gibt es nicht." }
  $set = @{ Path = [string]$v.path; Size = [uint64]([long]$v.limit * 1GB) }
  if ([string]$v.kind -eq 'soft') { $set.SoftLimit = $true }
  if ($v.warn -and [int]$v.warn -gt 0) { $set.Threshold = Thresholds }
  New-FsrmQuota @set; Say 'Kontingent angelegt.'
}
$ops['quota.edit'] = {
  Module 'FileServerResourceManager' 'Kontingente'
  $set = @{ Path = $ids[0]; Size = [uint64]([long]$v.limit * 1GB); SoftLimit = ([string]$v.kind -eq 'soft') }
  if ($v.warn -and [int]$v.warn -gt 0) { $set.Threshold = Thresholds }
  Set-FsrmQuota @set; Say 'Kontingent geändert.'
}
$ops['quota.delete'] = { Module 'FileServerResourceManager' 'Kontingente'; Each { Remove-FsrmQuota -Path $id -Confirm:$false }; Say 'Kontingent gelöscht.' }
$ops['dfs.create'] = {
  Module 'DFSN' 'DFS-Namespaces'
  if (Quiet { Get-DfsnFolder -Path $v.path -ErrorAction Stop }) { throw "Den Pfad ‹$($v.path)› gibt es schon." }
  $set = @{ Path = [string]$v.path; TargetPath = [string]$v.target }
  if ($v.description) { $set.Description = [string]$v.description }
  New-DfsnFolder @set
  if ([IO.Directory]::Exists([string]$v.target)) { Say 'Ordner angelegt.' } else { Say 'Ordner angelegt. Dieser Server erreicht das Ziel gerade aber nicht.' }
}
$ops['dfs.delete'] = { Module 'DFSN' 'DFS-Namespaces'; Each { Remove-DfsnFolder -Path $id -Force }; Say 'Ordner entfernt.' }
$ops['target.add'] = { Module 'DFSN' 'DFS-Namespaces'; New-DfsnFolderTarget -Path $ids[0] -TargetPath $v.target; Say 'Ziel hinzugefügt.' }
$ops['target.on'] = { Module 'DFSN' 'DFS-Namespaces'; Each { Set-DfsnFolderTarget -Path $part[0] -TargetPath $part[1] -State Online }; Say 'Ziel eingeschaltet.' }
$ops['target.off'] = { Module 'DFSN' 'DFS-Namespaces'; Each { Set-DfsnFolderTarget -Path $part[0] -TargetPath $part[1] -State Offline }; Say 'Ziel ausgeschaltet.' }
$ops['target.delete'] = {
  Module 'DFSN' 'DFS-Namespaces'
  Each { if (@(Get-DfsnFolderTarget -Path $part[0]).Count -le 1) { throw 'Das ist das letzte Ziel. Entferne stattdessen den Ordner.' }; Remove-DfsnFolderTarget -Path $part[0] -TargetPath $part[1] -Force }
  Say 'Ziel entfernt.'
}
function Folder-Of([string]$key) { $f = @(Get-CimInstance -Namespace $dfsr -ClassName DfsrReplicatedFolderConfig | Where-Object { [string]$_.ReplicatedFolderGuid -eq $key }) | Select-Object -First 1; if (-not $f) { throw 'Diesen replizierten Ordner gibt es hier nicht mehr.' }; $f }
$ops['dfsr.resume'] = {
  Each {
    $root = [string](Folder-Of $id).RootPath
    $vol = @(Get-CimInstance -Namespace $dfsr -ClassName DfsrVolumeConfig | Where-Object { $_.VolumePath -and $root.StartsWith(([string]$_.VolumePath).Replace('\\.\', '').TrimEnd('\'), 'OrdinalIgnoreCase') }) | Select-Object -First 1
    if (-not $vol) { throw 'Windows nennt zu diesem Ordner kein Laufwerk.' }
    $r = Invoke-CimMethod -InputObject $vol -MethodName ResumeReplication
    if ($r.ReturnValue -ne 0) { throw "Windows meldet Fehler $($r.ReturnValue)." }
  }
  Say 'Die Replikation läuft wieder an. Der Abgleich kann eine Weile dauern.'
}
$ops['dfsr.staging'] = {
  Module 'DFSR' 'die DFS-Replikation'
  $f = Folder-Of $ids[0]
  $group = @(Get-CimInstance -Namespace $dfsr -ClassName DfsrReplicationGroupConfig | Where-Object { [string]$_.ReplicationGroupGuid -eq [string]$f.ReplicationGroupGuid }) | Select-Object -First 1
  Set-DfsrMembership -GroupName $group.ReplicationGroupName -FolderName $f.ReplicatedFolderName -ComputerName $env:COMPUTERNAME -StagingPathQuotaInMB ([uint32]$v.mb) -Force -Confirm:$false
  [void](Invoke-CimMethod -Namespace $dfsr -ClassName DfsrConfig -MethodName PollDsNow -Arguments @{ ComputerName = $env:COMPUTERNAME })
  Say 'Gespeichert. Es gilt, sobald der Server die Änderung aus dem Active Directory gelesen hat.'
}
$ops['dfsr.poll'] = { $r = Invoke-CimMethod -Namespace $dfsr -ClassName DfsrConfig -MethodName PollDsNow -Arguments @{ ComputerName = $env:COMPUTERNAME }; if ($r.ReturnValue -ne 0) { throw "Windows meldet Fehler $($r.ReturnValue)." }; Say 'Der Server liest die Einstellungen neu.' }
function Info-Of([string]$key) { $f = @(Get-CimInstance -Namespace $dfsr -ClassName DfsrReplicatedFolderInfo | Where-Object { [string]$_.ReplicatedFolderGuid -eq $key }) | Select-Object -First 1; if (-not $f) { throw 'Zu diesem Ordner gibt es noch keinen Stand.' }; $f }
$ops['dfsr.vector'] = { $r = Invoke-CimMethod -InputObject (Info-Of $ids[0]) -MethodName GetVersionVector; if ($r.ReturnValue -ne 0) { throw "Windows meldet Fehler $($r.ReturnValue)." }; $answer['vector'] = [string]$r.VersionVector }
$ops['dfsr.backlog'] = { $r = Invoke-CimMethod -InputObject (Info-Of $ids[0]) -MethodName GetOutboundBacklogFileCount -Arguments @{ VersionVector = [string]$v.vector }; if ($r.ReturnValue -ne 0) { throw "Windows meldet Fehler $($r.ReturnValue)." }; $answer['backlog'] = [long]$r.BacklogFileCount }
