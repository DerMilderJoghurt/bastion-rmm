if (-not (Get-Service ClusSvc -ErrorAction SilentlyContinue)) { throw 'Dieser Server gehört zu keinem Cluster.' }
Module 'FailoverClusters' 'den Failover-Cluster'
try { $cl = Get-Cluster } catch { throw "Der Clusterdienst antwortet hier nicht. Läuft er auf diesem Server? Meldung von Windows: $(Why $_)" }
$kinds = @{ VirtualMachine = 'Virtueller Computer'; FileServer = 'Dateiserver'; ScaleoutFileServer = 'Dateiserver für Anwendungen'; PrintServer = 'Druckserver'; DhcpServer = 'DHCP-Server'; GenericService = 'Dienst'; GenericApplication = 'Anwendung'; GenericScript = 'Skript'; IScsiTargetServer = 'iSCSI-Ziel'; IScsiNameService = 'iSNS-Server'; VMReplicaBroker = 'Broker für die Hyper-V-Replikation'; TaskScheduler = 'Aufgabenplanung'; ClusterUpdateAgent = 'Clusterfähiges Aktualisieren'; DistributedFileSystem = 'DFS-Namespace'; Unknown = 'Andere' }
$groupStates = @{ Online = @('Online', 'ok'); Offline = @('Aus', ''); Failed = @('Fehlgeschlagen', 'bad'); PartialOnline = @('Nur teilweise online', 'warn'); Pending = @('Wechselt gerade', 'info') }
$slowWhy = @{ UserRequest = 'Jemand hat das von Hand eingeschaltet.'; IncompatibleFileSystemFilter = 'Ein Filter im Dateisystem passt nicht zum Cluster, meist von Virenscanner oder Backup.'; IncompatibleVolumeFilter = 'Ein Filter am Volume passt nicht zum Cluster, meist vom Backup.'; NoDiskConnectivity = 'Dieser Knoten erreicht den Datenträger nicht direkt.'; BitLockerInitializing = 'BitLocker verschlüsselt gerade.'; FileSystemTiering = 'Das Volume verteilt Daten auf schnelle und langsame Datenträger.' }
$me = $env:COMPUTERNAME
function Nodes { @(Get-ClusterNode) }
function Groups { @(Get-ClusterGroup | Where-Object { -not $_.IsCoreGroup }) }
function Load($node) {
  $far = @{}; if ($node.Name -ne $me) { $far = @{ ComputerName = $node.Name; OperationTimeoutSec = 6 } }
  # Andere Knoten geben nur Auskunft, wenn dieser Server dort Rechte hat. Sonst bleibt das Feld leer.
  Quiet { $os = Get-CimInstance Win32_OperatingSystem @far; $cpu = Get-CimInstance Win32_Processor @far | Measure-Object LoadPercentage -Average; @{ all = [long]$os.TotalVisibleMemorySize * 1024; used = ([long]$os.TotalVisibleMemorySize - [long]$os.FreePhysicalMemory) * 1024; cpu = $cpu.Average } }
}

function Read-Service {
  $nodes = Nodes; $groups = @(Get-ClusterGroup); $core = $groups | Where-Object { "$($_.GroupType)" -eq 'Cluster' } | Select-Object -First 1
  Fact 'name' $cl.Name; Fact 'domain' $cl.Domain
  Fact 'coordinator' "$($core.OwnerNode)"; Fact 'node' $me
  Fact 'level' $(switch ([int]$cl.ClusterFunctionalLevel) { 8 { 'Windows Server 2012 R2' } 9 { 'Windows Server 2016' } 10 { 'Windows Server 2019' } 11 { 'Windows Server 2022' } 12 { 'Windows Server 2025' } default { [string]$_ } })
  Fact 'address' (Quiet { @(Get-ClusterResource | Where-Object { "$($_.OwnerGroup)" -eq "$($core.Name)" -and "$($_.ResourceType)" -like 'IP*' } | ForEach-Object { (Get-ClusterParameter -InputObject $_ -Name Address).Value }) -join ', ' })
  Try-Fact 'witness' {
    $w = (Get-ClusterQuorum).QuorumResource
    if (-not $w) { 'Keiner' } else {
      Fact 'witnessOk' ("$($w.State)" -eq 'Online'); Fact 'witnessVote' ([int]$cl.WitnessDynamicWeight)
      switch -wildcard ("$($w.ResourceType)") { 'File Share*' { $p = Quiet { (Get-ClusterParameter -InputObject $w -Name SharePath).Value }; if ($p) { "Dateifreigabe $p" } else { 'Dateifreigabe' } } 'Cloud*' { 'Cloud' } 'Physical*' { 'Datenträger' } default { [string]$_ } }
    }
  }
  Fact 's2d' (Quiet { [int]$cl.S2DEnabled -eq 1 })
  Fact 'dynamic' (Quiet { [int]$cl.DynamicQuorum -eq 1 })
  Fact 'checked' (Quiet { (Get-ChildItem (Join-Path $env:SystemRoot 'Cluster/Reports') -Filter '*.htm*' | Where-Object { $_.Name -match 'alidat|berpr' } | Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime })

  Table 'nodes' {
    foreach ($n in $nodes) {
      $s = "$($n.State)"; $use = if ($s -ne 'Down') { Load $n }
      $drain = "$($n.DrainStatus)"
      Row @{ id = $n.Name; title = $n.Name; device = $n.Name; stateKey = $s; self = [int]($n.Name -eq $me); roles = @($groups | Where-Object { -not $_.IsCoreGroup -and "$($_.OwnerNode)" -eq $n.Name }).Count
        state = $(switch ($s) { 'Up' { 'Läuft' } 'Down' { 'Ausgefallen' } 'Joining' { 'Tritt gerade bei' } 'Paused' { if ($drain -eq 'InProgress') { 'Wird geleert' } elseif ($drain -eq 'Failed') { 'Leeren gescheitert' } else { 'Angehalten' } } default { $s } }); tone = $(switch ($s) { 'Up' { 'ok' } 'Down' { 'bad' } 'Paused' { 'warn' } default { 'info' } })
        cpu = $(if ($use) { $use.cpu }); memory = $(if ($use) { $use.all }); memoryUsed = $(if ($use) { $use.used }); used = $(if ($use -and $use.all) { [math]::Round($use.used * 100 / $use.all, 1) })
        votes = $(if ([int]$n.NodeWeight -eq 0) { 'Nein, abgeschaltet' } elseif ([int]$n.DynamicWeight -eq 0) { 'Gerade nicht' } else { 'Ja' }); vote = [int]$n.DynamicWeight }
    }
  }
  $script:recent = @()
  Table 'events' {
    # Get-WinEvent meldet „nichts gefunden“ als Fehler.
    $script:recent = @(foreach ($log in 'System', 'Microsoft-Windows-FailoverClustering/Operational') { $want = @{ LogName = $log; Level = 1, 2, 3; StartTime = (Get-Date).AddDays(-14) }; if ($log -eq 'System') { $want.ProviderName = 'Microsoft-Windows-FailoverClustering' }; Quiet { Get-WinEvent -FilterHashtable $want -MaxEvents 200 -ErrorAction Stop } }) | Sort-Object TimeCreated -Descending
    foreach ($e in $script:recent) { Row @{ id = "$($e.LogName)|$($e.RecordId)"; title = $e.TimeCreated; level = $(if ($e.Level -le 2) { 'Fehler' } else { 'Warnung' }); tone = $(if ($e.Level -le 2) { 'bad' } else { 'warn' }); message = ([string]$e.Message).Trim(); event = $e.Id } }
  }
  Table 'roles' {
    foreach ($g in ($groups | Where-Object { -not $_.IsCoreGroup -and "$($_.GroupType)" -ne 'AvailableStorage' })) {
      $s = "$($g.State)"; $st = $groupStates[$s]; if (-not $st) { $st = @($s, '') }; $why = ''
      if ($s -in 'Failed', 'PartialOnline') {
        $bad = @(Quiet { Get-ClusterResource -InputObject $g | Where-Object { "$($_.State)" -in 'Failed', 'Offline' } | ForEach-Object { $_.Name } })
        if ($bad.Count) { $why = "Betroffen: $($bad -join ', ')." }
        $last = $script:recent | Where-Object { $_.Message -and $_.Message.Contains($g.Name) } | Select-Object -First 1
        if ($last) { $why = "$why $(([string]$last.Message -split "`r?`n")[0])".Trim() }
      }
      $p = [int]$g.Priority; $kind = "$($g.GroupType)"
      Row @{ id = $g.Name; title = $g.Name; kind = $(if ($kinds[$kind]) { $kinds[$kind] } else { $kind }); vm = [int]($kind -eq 'VirtualMachine'); stateKey = $s; state = $st[0]; tone = $st[1]; device = "$($g.OwnerNode)"; priorityKey = $(if ($p -in 0, 1000, 2000, 3000) { [string]$p }); priority = $(switch ($p) { 3000 { 'Hoch' } 2000 { 'Mittel' } 1000 { 'Niedrig' } 0 { 'Startet nicht von selbst' } default { [string]$p } }); reason = $why }
    }
  }
  Table 'disks' {
    $csvState = @{}; foreach ($x in @(Quiet { Get-ClusterSharedVolumeState })) { if ($x -and "$($x.Node)" -eq $me) { $csvState["$($x.Name)"] = $x } }
    foreach ($c in @(Quiet { Get-ClusterSharedVolume })) {
      if (-not $c) { continue }
      $info = @($c.SharedVolumeInfo)[0]; $part = $info.Partition; $size = [long]$part.Size; $free = [long]$part.FreeSpace; $io = $csvState["$($c.Name)"]; $way = "$($io.StateInfo)"; $slow = $way -and $way -ne 'Direct' -and $way -ne 'Unavailable' -and "$($io.FileSystemRedirectedIOReason)" -ne 'FileSystemReFs'
      Row @{ id = $c.Name; title = $c.Name; path = $info.FriendlyVolumeName; kind = 'Freigegebenes Volume'; csv = 1; size = $size; free = $free; used = $(if ($size) { [math]::Round(($size - $free) * 100 / $size, 1) }); device = "$($c.OwnerNode)"
        state = $(if ("$($c.State)" -ne 'Online') { 'Ausgefallen' } elseif ($slow) { 'Umgeleitet, langsam' } else { 'Online' }); tone = $(if ("$($c.State)" -ne 'Online') { 'bad' } elseif ($slow) { 'warn' } else { 'ok' })
        reason = $(if ($slow) { @(foreach ($w in "$($io.FileSystemRedirectedIOReason)", "$($io.BlockRedirectedIOReason)") { if ($slowWhy[$w]) { $slowWhy[$w] } elseif ($w -and $w -notlike 'Not*Redirected') { $w } }) -join ' ' }) }
    }
    foreach ($r in @(Get-ClusterResource | Where-Object { "$($_.ResourceType)" -eq 'Physical Disk' })) {
      $on = "$($r.State)" -eq 'Online'
      Row @{ id = $r.Name; title = $r.Name; kind = $(if ("$($r.OwnerGroup)" -eq "$($core.Name)") { 'Zeuge' } elseif (($groups | Where-Object Name -eq "$($r.OwnerGroup)").IsCoreGroup) { 'Noch keiner Rolle zugeordnet' } else { "Gehört zu $($r.OwnerGroup)" }); csv = 0; device = "$($r.OwnerNode)"; state = $(if ($on) { 'Online' } else { 'Ausgefallen' }); tone = $(if ($on) { 'ok' } else { 'bad' }) }
    }
  }
  Table 'networks' {
    $cards = @(Quiet { Get-ClusterNetworkInterface })
    foreach ($n in @(Get-ClusterNetwork)) {
      $s = "$($n.State)"; $role = "$($n.Role)"
      Row @{ id = $n.Name; title = $n.Name; address = $(if ($n.Address) { "$($n.Address) / $($n.AddressMask)" } else { @($n.Ipv6Addresses)[0] }); roleKey = $role; use = $(switch ($role) { 'None' { 'Nicht für den Cluster' } 'Cluster' { 'Nur zwischen den Knoten' } 'ClusterAndClient' { 'Knoten und Clients' } '0' { 'Nicht für den Cluster' } '1' { 'Nur zwischen den Knoten' } '3' { 'Knoten und Clients' } default { $role } })
        state = $(switch ($s) { 'Up' { 'Läuft' } 'Partitioned' { 'Knoten sehen sich nicht alle' } 'Down' { 'Ausgefallen' } default { $s } }); tone = $(switch ($s) { 'Up' { 'ok' } 'Partitioned' { 'bad' } 'Down' { 'bad' } default { 'warn' } })
        cards = @($cards | Where-Object { "$($_.Network)" -eq $n.Name } | ForEach-Object { "$($_.Node): $($_.Name)$(if ("$($_.State)" -ne 'Up') { ' (ausgefallen)' })" }) }
    }
  }
}

function One-Group { $g = Get-ClusterGroup -Name $id; if ($g.IsCoreGroup) { throw 'Diese Gruppe gehört zum Cluster selbst.' }; $g }
$ops['role.start'] = { Each { $g = One-Group; [void](Start-ClusterGroup -InputObject $g -Wait 180); if ("$((Get-ClusterGroup -Name $id).State)" -ne 'Online') { throw "‹$id› ist noch nicht ganz online. Den Grund zeigen die Ereignisse." } }; Say 'Gestartet.' }
$ops['role.stop'] = { Each { $g = One-Group; [void](Stop-ClusterGroup -InputObject $g -Wait 200) }; Say 'Beendet.' }
$ops['role.priority'] = { Each { $g = One-Group; $g.Priority = [int]$v.priority }; Say 'Die Priorität ist geändert.' }
$ops['role.move'] = {
  if ($v.node -and "$((Get-ClusterNode -Name $v.node).State)" -ne 'Up') { throw "$($v.node) nimmt gerade keine Rollen an." }
  Each {
    $g = One-Group; $to = @{}; if ($v.node) { $to.Node = [string]$v.node; if ("$($g.OwnerNode)" -eq [string]$v.node) { return } }
    if ("$($g.GroupType)" -eq 'VirtualMachine' -and "$($g.State)" -eq 'Online') { [void](Move-ClusterVirtualMachineRole -Name $g.Name @to -MigrationType $(if (On 'live') { 'Live' } else { 'Quick' })) } else { [void](Move-ClusterGroup -InputObject $g @to) }
  }
  Say 'Verschoben.'
}
$ops['disk.move'] = {
  $to = @{}; if ($v.node) { $to.Node = [string]$v.node }
  Each { $c = Quiet { Get-ClusterSharedVolume -Name $id }; if ($c) { [void](Move-ClusterSharedVolume -InputObject $c @to) } else { [void](Move-ClusterGroup -Name "$((Get-ClusterResource -Name $id).OwnerGroup)" @to) } }
  Say 'Geändert.'
}
$ops['node.check'] = {
  $n = Get-ClusterNode -Name $ids[0]; $mine = @(Groups | Where-Object { "$($_.OwnerNode)" -eq $n.Name -and "$($_.GroupType)" -ne 'AvailableStorage' }); $rest = @(Nodes | Where-Object { $_.Name -ne $n.Name -and "$($_.State)" -eq 'Up' }); $rows = New-Object Collections.ArrayList
  $vms = @($mine | Where-Object { "$($_.GroupType)" -eq 'VirtualMachine' }).Count; $others = $mine.Count - $vms
  [void]$rows.Add((Row @{ title = 'Andere Knoten, die laufen'; value = $rest.Count; state = $(if ($rest.Count) { 'In Ordnung' } else { 'Geht nicht' }); tone = $(if ($rest.Count) { 'ok' } else { 'bad' }) }))
  if ($vms) { [void]$rows.Add((Row @{ title = 'Virtuelle Computer'; value = $vms; state = 'Ziehen im Betrieb um'; tone = 'ok' })) }
  if ($others) { [void]$rows.Add((Row @{ title = 'Andere Rollen'; value = $others; state = 'Kurz weg'; tone = 'warn' })) }
  $need = Load $n; $spare = @($rest | ForEach-Object { Load $_ } | Where-Object { $_ })
  if ($need -and $spare.Count -eq $rest.Count -and $rest.Count) {
    $all = ($spare | ForEach-Object { $_.all } | Measure-Object -Sum).Sum; $after = [math]::Round((($spare | ForEach-Object { $_.used } | Measure-Object -Sum).Sum + $need.used) * 100 / $all)
    [void]$rows.Add((Row @{ title = 'Arbeitsspeicher der anderen danach'; value = "höchstens $after %"; state = $(if ($after -ge 100) { 'Reicht nicht' } elseif ($after -ge 85) { 'Knapp' } else { 'In Ordnung' }); tone = $(if ($after -ge 100) { 'bad' } elseif ($after -ge 85) { 'warn' } else { 'ok' }) }))
  }
  if ([int](Quiet { $cl.S2DEnabled }) -eq 1) { $busy = @(Quiet { Get-StorageJob | Where-Object { "$($_.JobState)" -in 'Running', 'Suspended', 'New' } }) | Where-Object { $_ }; [void]$rows.Add((Row @{ title = 'Abgleich der Datenträger'; value = $(if ($busy) { 'Läuft noch' } else { 'Fertig' }); state = $(if ($busy) { 'Erst abwarten' } else { 'In Ordnung' }); tone = $(if ($busy) { 'bad' } else { 'ok' }) })) }
  [void]$rows.Add((Row @{ title = 'Bis der Knoten zurück ist'; value = "$($rest.Count) von $(@(Nodes).Count) Knoten"; state = $(if ($rest.Count -gt 1) { 'Weiter geschützt' } else { 'Kein Ausfallschutz' }); tone = $(if ($rest.Count -gt 1) { 'ok' } else { 'warn' }) }))
}
function Drain([string]$name) {
  if (-not @(Nodes | Where-Object { $_.Name -ne $name -and "$($_.State)" -eq 'Up' }).Count) { throw 'Kein anderer Knoten läuft. Die Rollen hätten keinen Platz.' }
  if ([int](Quiet { $cl.S2DEnabled }) -eq 1 -and @(Quiet { Get-StorageJob | Where-Object { "$($_.JobState)" -eq 'Running' } } | Where-Object { $_ }).Count) { throw 'Die Datenträger des Clusters gleichen sich gerade noch ab. Bitte warten, bis das fertig ist, sonst können Daten verloren gehen.' }
  [void](Suspend-ClusterNode -Name $name -Drain -Wait)
  $left = @(Groups | Where-Object { "$($_.OwnerNode)" -eq $name -and "$($_.GroupType)" -ne 'AvailableStorage' -and "$($_.State)" -ne 'Offline' })
  if ($left.Count) { return "Diese Rollen ließen sich nicht verschieben: $(@($left | ForEach-Object { $_.Name }) -join ', ')." }
}
$ops['node.drain'] = { $bad = Drain $ids[0]; if ($bad) { throw "$bad Der Knoten bleibt angehalten und nimmt keine neuen Rollen an." }; Say "$($ids[0]) ist leer und angehalten." }
$ops['node.resume'] = { [void](Resume-ClusterNode -Name $ids[0] -Failback $(if (On 'back') { 'Immediate' } else { 'NoFailback' })); Say "$($ids[0]) ist wieder dabei." }
$ops['node.restart'] = {
  if ($ids[0] -ne $me) { throw "Das geht nur am Gerät $($ids[0]) selbst." }
  $bad = Drain $me
  if ($bad) { [void](Quiet { Resume-ClusterNode -Name $me -Failback NoFailback }); throw "$bad Bastion hat deshalb nicht neu gestartet, der Knoten läuft normal weiter." }
  # Eine Aufgabe von Windows holt den Knoten zurück, auch wenn der Agent dann noch nicht läuft. Danach löscht sie sich selbst.
  $code = "`$i=0; while(`$i -lt 90){ try { Import-Module FailoverClusters; `$s=[string](Get-ClusterNode -Name '$me').State; if(`$s -eq 'Paused'){ Resume-ClusterNode -Name '$me' -Failback Immediate; break }; if(`$s -eq 'Up'){ break } } catch { }; Start-Sleep 10; `$i++ }; Unregister-ScheduledTask -TaskName 'Bastion Clusterknoten zurückholen' -Confirm:`$false"
  $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -NonInteractive -EncodedCommand $([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code)))"
  [void](Register-ScheduledTask -TaskName 'Bastion Clusterknoten zurückholen' -Action $action -Trigger (New-ScheduledTaskTrigger -AtStartup) -Principal (New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -RunLevel Highest) -Force)
  & shutdown.exe /r /t 30 /d p:4:1; if ($LASTEXITCODE -ne 0) { throw 'Windows hat den Neustart abgelehnt. Der Knoten ist leer und angehalten.' }
  Say 'Der Knoten ist leer und startet in 30 Sekunden neu. Danach holt er seine Rollen zurück.'
}
