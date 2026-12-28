if (-not (Get-Service vmms -ErrorAction SilentlyContinue)) { throw 'Hyper-V ist hier nicht eingerichtet.' }
Module 'Hyper-V' 'Hyper-V'
$tests = 'HKLM:\SOFTWARE\Bastion\ReplicaTests'
$texts = @{
  Replicating = @('Normal', 'ok'); ReadyForInitialReplication = @('Wartet auf die erste Übertragung', 'warn'); InitialReplicationInProgress = @('Erste Übertragung läuft', 'info'); WaitingForInitialReplication = @('Wartet auf die erste Übertragung', 'info'); Suspended = @('Angehalten', 'warn'); Error = @('Fehler', 'bad')
  WaitingForStartResynchronize = @('Voller Abgleich nötig', 'bad'); Resynchronizing = @('Gleicht alles neu ab', 'info'); ResynchronizeSuspended = @('Abgleich angehalten', 'warn'); PreparedForFailover = @('Wartet auf das Umschalten', 'warn'); FailedOverWaitingCompletion = @('Umgeschaltet, ohne Schutz', 'warn'); FailedOver = @('Umgeschaltet, ohne Schutz', 'warn')
  WaitingForUpdateCompletion = @('Wird geändert', 'info'); WaitingForRepurposeCompletion = @('Wird umgestellt', 'info'); RecoveryInProgress = @('Wird wiederhergestellt', 'info'); PreparedForSyncReplication = @('Wird vorbereitet', 'info'); PreparedForGroupReverseReplication = @('Wird umgestellt', 'info')
}
$vmStates = @{ Running = 'Läuft'; Off = 'Aus'; Saved = 'Gespeichert'; Paused = 'Angehalten' }
function Vm-State($s) { if ($vmStates["$s"]) { $vmStates["$s"] } else { "$s" } }
function Prop($o, [string]$n) { if ($o -and $o.PSObject.Properties[$n]) { $o.PSObject.Properties[$n].Value } }
function One-Vm { $x = Quiet { Get-VM -Id ([guid]$id) }; if (-not $x) { throw 'Diese VM gibt es hier nicht mehr.' }; $x }
function Repl($vm) { Get-VMReplication -VMName $vm.Name | Where-Object { "$($_.VMId)" -eq "$($vm.Id)" -and "$($_.ReplicationMode)$($_.Mode)" -notlike 'Test*' } | Select-Object -First 1 }
function Mode($r) { $m = "$(Prop $r 'ReplicationMode')"; if (-not $m) { $m = "$(Prop $r 'Mode')" }; $m }
function State($r) { $m = "$(Prop $r 'ReplicationState')"; if (-not $m) { $m = "$(Prop $r 'State')" }; $m }
function Health($r) { $m = "$(Prop $r 'ReplicationHealth')"; if (-not $m) { $m = "$(Prop $r 'Health')" }; $m }
function Short([string]$n) { $n.Split('.')[0].ToUpperInvariant() }
function Test-Copies([string]$name) { @(Get-VM | Where-Object { $_.Name -like "$([WildcardPattern]::Escape($name)) - Test*" }) }

function Read-Service {
  $all = @(Get-VMReplication); $vms = @(Get-VM); $byId = @{}; foreach ($x in $vms) { $byId["$($x.Id)"] = $x }; $used = @{}
  Try-Fact 'accepts' {
    $s = Get-VMReplicationServer; if ($s.ReplicationEnabled) { Fact 'path' $s.DefaultStorageLocation; Fact 'auth' $(switch -wildcard ("$($s.AllowedAuthenticationType)") { 'Kerberos' { 'Kerberos' } 'Certificate' { 'Zertifikat' } '*And*' { 'Kerberos und Zertifikat' } default { [string]$_ } }); Fact 'port' $s.KerberosAuthenticationPort
      Fact 'pathFree' (Quiet { (Get-PSDrive ([string]$s.DefaultStorageLocation).Substring(0, 1)).Free }) }
    [bool]$s.ReplicationEnabled
  }
  Table 'vms' {
    foreach ($r in $all) {
      $mode = Mode $r; if ($mode -like 'Test*') { continue }
      $used["$($r.VMId)"] = $true; $vm = $byId["$($r.VMId)"]; $key = State $r; $state = $texts[$key]; if (-not $state) { $state = @($key, '') }
      $primary = $mode -eq 'Primary'; $extended = "$(Prop $r 'RelationshipType')$(Prop $r 'ReplicationRelationshipType')" -like '*Extended*'
      $other = [string]$(if ($primary -or $extended) { $r.ReplicaServer } else { $r.PrimaryServer }); if ($primary -or $extended) { $current = "$(Prop $r 'CurrentReplicaServerName')"; if ($current) { $other = $current } }
      $m = Quiet { Measure-VMReplication -VMName $r.VMName | Where-Object { "$(Prop $_ 'VMId')" -in '', "$($r.VMId)" } | Select-Object -First 1 }
      $health = Health $r; $tone = $state[1]; $text = $state[0]
      if ($key -eq 'Replicating' -and $health -eq 'Critical') { $text = 'Kritisch'; $tone = 'bad' } elseif ($key -eq 'Replicating' -and $health -eq 'Warning') { $text = 'Warnung'; $tone = 'warn' }
      $last = Prop $r 'LastReplicationTime'; $test = $null; $old = Quiet { (Get-ItemProperty -LiteralPath $tests -Name "$($r.VMId)" -ErrorAction Stop)."$($r.VMId)" }
      if ($old) { $test = [datetime]::FromFileTimeUtc([long]$old) } else { $test = Prop $m 'LastTestFailoverInitiatedTime' }
      $freq = [int](Prop $r 'FrequencySec'); if (-not $freq) { $freq = [int](Prop $r 'ReplicationFrequencySec') }
      $why = @(Prop $m 'ReplicationHealthDetails' | Where-Object { $_ }) -join ' '
      Row @{ id = "$($r.VMId)"; title = $r.VMName; side = $(if ($primary -or $extended) { 'primary' } else { 'replica' }); partner = $other; device = (Short $other); way = $(if ($primary -or $extended) { "Nach $(Short $other)" } else { "Kommt von $(Short $other)" }); stateKey = $key; state = $text; tone = $tone; last = $last
        every = $(if ($freq -eq 30) { '30 Sekunden' } elseif ($freq) { "$($freq / 60) Minuten" }); frequency = [string]$freq; pending = $(if ($primary -or $extended) { Prop $m 'PendingReplicationSize' }); test = $test; vm = (Vm-State $vm.State); points = (Prop $r 'RecoveryHistory'); reason = $why; testing = [int]((Test-Copies $r.VMName).Count -gt 0) }
    }
  }
  Table 'free' {
    foreach ($x in $vms) {
      if ($used["$($x.Id)"] -or $x.Name -match ' - Test') { continue }
      $size = 0; $disks = @(Quiet { Get-VMHardDiskDrive -VM $x } | Where-Object { $_ }); foreach ($d in $disks) { $f = Quiet { (Get-Item -LiteralPath $d.Path).Length }; if ($f) { $size += $f } }
      $shared = @($disks | Where-Object { "$($_.Path)" -like '*.vhds' }).Count
      Row @{ id = "$($x.Id)"; title = $x.Name; state = (Vm-State $x.State); size = $size; disks = $disks.Count; locked = $(if (-not $disks.Count) { 'Die VM hat keine Festplatte.' } elseif ($shared) { 'Gemeinsam benutzte Festplatten kann Hyper-V so nicht übertragen.' }) }
    }
  }
}

$ops['replica.pause'] = { Each { Suspend-VMReplication -VMName (One-Vm).Name }; Say 'Die Replikation ist angehalten.' }
$ops['replica.resume'] = {
  Each {
    $vm = One-Vm
    switch (State (Repl $vm)) { 'ReadyForInitialReplication' { Start-VMInitialReplication -VMName $vm.Name } { $_ -in 'WaitingForStartResynchronize', 'ResynchronizeSuspended' } { Resume-VMReplication -VMName $vm.Name -Resynchronize } default { Resume-VMReplication -VMName $vm.Name } }
  }
  Say 'Die Replikation läuft wieder.'
}
$ops['replica.edit'] = { Each { Set-VMReplication -VMName (One-Vm).Name -ReplicationFrequencySec ([int]$v.frequency) -RecoveryHistory ([int]$v.points) }; Say 'Gespeichert.' }
$ops['replica.remove'] = { Each { Remove-VMReplication -VMName (One-Vm).Name }; Say 'Die Replikation ist hier entfernt.' }
$ops['replica.enable'] = {
  $to = @{ ReplicaServerName = [string]$v.server; ReplicaServerPort = [int]$v.port; AuthenticationType = 'Kerberos' }
  try { [void](Test-VMReplicationConnection @to) } catch { throw "$($v.server) nimmt keine Kopien an. Dort muss ‹Kopien annehmen› an sein und der Anschluss $($v.port) offen. Meldung von Windows: $(Why $_)" }
  Each {
    $vm = One-Vm; Enable-VMReplication -VMName $vm.Name @to -ReplicationFrequencySec ([int]$v.frequency) -RecoveryHistory ([int]$v.points) -CompressionEnabled $true
    if ([string]$v.start -eq 'night') { $at = [datetime]::Today.AddHours(22); if ($at -lt (Get-Date).AddMinutes(5)) { $at = $at.AddDays(1) }; Start-VMInitialReplication -VMName $vm.Name -InitialReplicationStartTime $at } else { Start-VMInitialReplication -VMName $vm.Name }
  }
  Say 'Eingerichtet.'
}
$ops['server.accept'] = {
  if (-not (On 'on')) { Set-VMReplicationServer -ReplicationEnabled $false -Confirm:$false; Say 'Dieser Server nimmt keine Kopien mehr an.'; return }
  if (-not (Test-Path -LiteralPath $v.path -PathType Container)) { [void](New-Item -ItemType Directory -Path $v.path -Force) }
  $set = @{ ReplicationEnabled = $true; AllowedAuthenticationType = 'Kerberos'; KerberosAuthenticationPort = [int]$v.port; Confirm = $false }
  if ($v.from) {
    Set-VMReplicationServer @set -ReplicationAllowedFromAnyServer $false
    if (Get-VMReplicationAuthorizationEntry | Where-Object { $_.AllowedPrimaryServer -eq [string]$v.from }) { Set-VMReplicationAuthorizationEntry -AllowedPrimaryServer $v.from -ReplicaStorageLocation $v.path } else { [void](New-VMReplicationAuthorizationEntry -AllowedPrimaryServer $v.from -ReplicaStorageLocation $v.path -TrustGroup 'Bastion') }
  } else { Set-VMReplicationServer @set -ReplicationAllowedFromAnyServer $true -DefaultStorageLocation $v.path }
  if ([int]$v.port -eq 80) { Enable-NetFirewallRule -Name 'VIRT-HVRHTTPL-In-TCP-NoScope' }
  else { if (-not (Quiet { Get-NetFirewallRule -Name 'Bastion-HyperV-Replica' -ErrorAction Stop })) { [void](New-NetFirewallRule -Name 'Bastion-HyperV-Replica' -DisplayName 'Hyper-V-Replikation (Bastion)' -Direction Inbound -Protocol TCP -LocalPort ([int]$v.port) -Action Allow) } else { Set-NetFirewallRule -Name 'Bastion-HyperV-Replica' -LocalPort ([int]$v.port) } }
  Say 'Dieser Server nimmt jetzt Kopien an.'
}
function Check-Row([string]$title, $value, [string]$state, [string]$tone, [string]$key = '') { [void]$rows.Add((Row @{ title = $title; value = $value; state = $state; tone = $tone; key = $key })) }
$ops['replica.check'] = {
  $rows = New-Object Collections.ArrayList; $id = $ids[0]; $vm = One-Vm; $r = Repl $vm; $here = $env:COMPUTERNAME; $on = "$($vm.State)" -eq 'Running'
  $accepts = [bool](Quiet { (Get-VMReplicationServer).ReplicationEnabled })
  if ((Mode $r) -eq 'Primary') {
    Check-Row "VM auf $here" (Vm-State $vm.State) $(if ($on) { 'Wird heruntergefahren' } else { 'In Ordnung' }) $(if ($on) { 'info' } else { 'ok' }) $(if ($on) { 'running' })
    if ($on -and "$($vm.Heartbeat)" -notlike 'Ok*') { Check-Row 'Windows in der VM' 'Antwortet Hyper-V nicht' 'Fahre es selbst herunter' 'bad' }
    $m = Quiet { Measure-VMReplication -VMName $vm.Name | Select-Object -First 1 }; $size = [long](Prop $m 'PendingReplicationSize')
    Check-Row 'Noch zu übertragen' $(if ($size -ge 1GB) { "$([math]::Round($size / 1GB, 1).ToString([Globalization.CultureInfo]::GetCultureInfo('de-DE'))) GB" } else { "$([math]::Ceiling($size / 1MB)) MB" }) $(if ($size -ge 10GB) { 'Dauert länger' } else { 'In Ordnung' }) $(if ($size -ge 10GB) { 'warn' } else { 'ok' })
    Check-Row "$here nimmt danach Kopien an" $(if ($accepts) { 'Ja' } else { 'Nein' }) $(if ($accepts) { 'In Ordnung' } else { 'Danach ohne Schutz' }) $(if ($accepts) { 'ok' } else { 'warn' })
  } else {
    $need = [long]$vm.MemoryStartup; $free = [long](Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory * 1024
    Check-Row "Arbeitsspeicher auf $here" "$([math]::Round($free / 1GB)) GB frei, die VM braucht $([math]::Round($need / 1GB)) GB" $(if ($free -gt $need) { 'Reicht' } else { 'Reicht nicht' }) $(if ($free -gt $need) { 'ok' } else { 'bad' })
    $nets = @(Get-VMNetworkAdapter -VM $vm); $open = @($nets | Where-Object { -not $_.SwitchName }).Count
    Check-Row "Netzwerk auf $here" $(if ($open -or -not $nets.Count) { 'Nicht verbunden' } else { @($nets | ForEach-Object { $_.SwitchName } | Sort-Object -Unique) -join ', ' }) $(if ($open -or -not $nets.Count) { 'Danach ohne Netz' } else { 'Vorhanden' }) $(if ($open -or -not $nets.Count) { 'warn' } else { 'ok' })
    foreach ($d in @(Get-VMHardDiskDrive -VM $vm | ForEach-Object { "$($_.Path)".Substring(0, 1) } | Sort-Object -Unique)) { $left = Quiet { (Get-PSDrive $d).Free }; if ($null -ne $left) { Check-Row "Platz auf $here, Laufwerk ${d}:" "$([math]::Round($left / 1GB)) GB frei" $(if ($left -lt 10GB) { 'Zu wenig' } else { 'In Ordnung' }) $(if ($left -lt 10GB) { 'bad' } else { 'ok' }) } }
  }
}
$ops['replica.test'] = {
  $id = $ids[0]; $vm = One-Vm; $name = $vm.Name; $before = @(Get-VM | ForEach-Object { "$($_.Id)" })
  if ((Test-Copies $name).Count) { throw 'Es gibt schon eine Testkopie dieser VM. Räum sie zuerst auf.' }
  Start-VMFailover -VMName $name -AsTest -Confirm:$false
  $copy = Get-VM | Where-Object { "$($_.Id)" -notin $before } | Select-Object -First 1
  try {
    if (-not $copy) { throw 'Hyper-V hat keine Testkopie angelegt.' }
    # Nie ins echte Netz: Zwei gleiche Rechner stören sich dort, ein zweiter Domänencontroller kann das Active Directory beschädigen.
    Get-VMNetworkAdapter -VM $copy | Disconnect-VMNetworkAdapter
    Start-VM -VM $copy; $alive = $false
    foreach ($i in 1..60) { if ("$((Get-VM -Id $copy.Id).Heartbeat)" -like 'Ok*') { $alive = $true; break }; Start-Sleep -Seconds 10 }
    if (-not $alive) { throw 'Die Testkopie ist gestartet, aber Windows darin hat sich in zehn Minuten nicht gemeldet. Schau sie dir ohne ‹Danach selbst aufräumen› in der Konsole an.' }
    [void](Quiet { if (-not (Test-Path $tests)) { [void](New-Item -Path $tests -Force) }; New-ItemProperty -LiteralPath $tests -Name $id -Value ([string][datetime]::UtcNow.ToFileTimeUtc()) -Force })
    Say "Test bestanden: ‹$name› ist gestartet und Windows darin antwortet."
  } finally { if (On 'clean') { Tidy $name } }
}
function Tidy([string]$name) { foreach ($t in Test-Copies $name) { if ("$($t.State)" -ne 'Off') { Stop-VM -VM $t -TurnOff -Force -Confirm:$false } }; Stop-VMFailover -VMName $name -Confirm:$false }
$ops['replica.testend'] = { $id = $ids[0]; Tidy (One-Vm).Name; Say 'Die Testkopie ist weg.' }
$ops['failover.prepare'] = {
  $id = $ids[0]; $vm = One-Vm
  if ("$($vm.State)" -ne 'Off') { Stop-VM -VM $vm -Force -Confirm:$false; if ("$((Get-VM -Id $vm.Id).State)" -ne 'Off') { throw 'Die VM ließ sich nicht herunterfahren. Es ist nichts umgeschaltet.' } }
  try { Start-VMFailover -VMName $vm.Name -Prepare -Confirm:$false } catch { $why = Why $_; Quiet { Start-VM -VM $vm }; throw "Der Rest ließ sich nicht übertragen. Die VM läuft wieder hier. Meldung von Windows: $why" }
  Say 'Heruntergefahren, der Rest ist übertragen.'
}
$ops['failover.finish'] = {
  $id = $ids[0]; $vm = One-Vm; Start-VMFailover -VMName $vm.Name -Confirm:$false
  $turned = $true; if (On 'reverse') { try { Set-VMReplication -VMName $vm.Name -Reverse } catch { $turned = $false; Say "Die Richtung ließ sich nicht umdrehen, die VM ist deshalb gerade ohne Schutz. Meldung von Windows: $(Why $_)" } }
  Start-VM -VM $vm; Say "‹$($vm.Name)› läuft jetzt auf $env:COMPUTERNAME."
}
$ops['failover.now'] = { $id = $ids[0]; $vm = One-Vm; Start-VMFailover -VMName $vm.Name -Confirm:$false; Start-VM -VM $vm; Say "‹$($vm.Name)› läuft jetzt hier. Ist der andere Server wieder da, dreh die Richtung um, damit die VM wieder geschützt ist." }
$ops['failover.cancel'] = {
  $id = $ids[0]; $vm = One-Vm; $primary = (Mode (Repl $vm)) -eq 'Primary'
  if (-not $primary -and "$($vm.State)" -ne 'Off') { Stop-VM -VM $vm -TurnOff -Force -Confirm:$false }
  Stop-VMFailover -VMName $vm.Name -Confirm:$false; if ($primary) { Start-VM -VM $vm; Say 'Zurückgenommen, die VM läuft wieder hier.' } else { Say 'Zurückgenommen.' }
}
$ops['failover.reverse'] = { $id = $ids[0]; Set-VMReplication -VMName (One-Vm).Name -Reverse; Say 'Ab jetzt überträgt dieser Server die VM auf den anderen.' }
