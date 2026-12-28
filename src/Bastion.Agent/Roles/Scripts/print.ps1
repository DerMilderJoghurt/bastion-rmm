Module 'PrintManagement' 'Drucker'

$spool = Quiet { [string](Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Print\Printers' -ErrorAction Stop).DefaultSpoolDirectory }
if (-not $spool) { $spool = "$env:SystemRoot\System32\spool\PRINTERS" }
function Queue([string]$name) { $q = Get-CimInstance Win32_Printer | Where-Object { $_.Name -eq $name } | Select-Object -First 1; if (-not $q) { throw "Den Drucker ‹$name› gibt es nicht mehr." }; $q }
function Queue-Do([string]$name, [string]$what, [string]$verb) {
  $r = Invoke-CimMethod -InputObject (Queue $name) -MethodName $what
  if ($r.ReturnValue -ne 0) { throw $(if ($r.ReturnValue -eq 5) { "Windows lässt das bei ‹$name› nicht zu." } else { "$verb ging nicht, Windows meldet Fehler $($r.ReturnValue)." }) }
}
function Job-Do([string]$printer, [string]$number, [string]$what) {
  $j = Get-CimInstance Win32_PrintJob | Where-Object { [string]$_.JobId -eq $number -and ([string]$_.Name).StartsWith("$printer,") } | Select-Object -First 1
  if (-not $j) { throw 'Diesen Auftrag gibt es nicht mehr.' }
  $r = Invoke-CimMethod -InputObject $j -MethodName $what
  if ($r.ReturnValue -ne 0) { throw "Windows meldet Fehler $($r.ReturnValue)." }
}

function Read-Service {
  if ((Get-Service Spooler).Status -ne 'Running') { throw 'Die Druckwarteschlange läuft nicht. Ohne sie nennt Windows weder Drucker noch Aufträge.' }
  Fact 'spool' $spool
  Try-Fact 'spoolBytes' { [long](@(Get-ChildItem -LiteralPath $spool -File -Force -ErrorAction Stop) | Measure-Object Length -Sum).Sum }
  $policy = Quiet { Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Printers' -ErrorAction Stop }
  $point = Quiet { Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Printers\PointAndPrint' -ErrorAction Stop }
  # Ohne Eintrag gilt seit 2021: nur Administratoren.
  Fact 'adminDrivers' (-not $point -or $null -eq $point.RestrictDriverInstallationToAdministrators -or $point.RestrictDriverInstallationToAdministrators -ne 0)
  Fact 'remote' (-not $policy -or $policy.RegisterSpoolerRemoteRpcEndPoint -ne 2)
  $today = @{ LogName = 'Microsoft-Windows-PrintService/Operational'; Id = 307; StartTime = (Get-Date).Date }
  $log = Quiet { Get-WinEvent -ListLog $today.LogName -ErrorAction Stop }
  if ($log) { Fact 'log' $log.IsEnabled }
  if ($log -and $log.IsEnabled) { $pages = 0; foreach ($e in @(Quiet { Get-WinEvent -FilterHashtable $today -MaxEvents 5000 -ErrorAction Stop })) { $n = 0; if ([int]::TryParse([string]$e.Properties[7].Value, [ref]$n)) { $pages += $n } }; Fact 'pagesToday' $pages }

  $queues = @(Get-CimInstance Win32_Printer); $list = @(Get-CimInstance Win32_PrintJob); $where = @(Get-PrinterPort)
  $of = @{}; foreach ($j in $list) { $n = [string]$j.Name; $at = $n.LastIndexOf(','); $key = if ($at -gt 0) { $n.Substring(0, $at) } else { $n }; if (-not $of[$key]) { $of[$key] = New-Object Collections.ArrayList }; [void]$of[$key].Add($j) }
  $stuck = @{}
  Table 'jobs' {
    foreach ($key in $of.Keys) {
      $place = 0
      foreach ($j in @($of[$key] | Sort-Object TimeSubmitted, JobId)) {
        $place++; $m = [int]$j.StatusMask; $old = $j.TimeSubmitted -and ((Get-Date) - $j.TimeSubmitted).TotalMinutes -gt 15
        $label = if ($m -band 1) { 'Angehalten', '' } elseif ($m -band 4) { 'Wird gelöscht', $(if ($old) { 'bad' } else { 'info' }) } elseif ($m -band 64) { 'Kein Papier', 'warn' } elseif ($m -band 1024) { 'Jemand muss an den Drucker', 'warn' } elseif ($m -band 32) { 'Drucker offline', 'warn' } elseif ($m -band 0x202) { 'Fehler', 'bad' } elseif ($m -band 8) { 'Kommt noch an', 'info' } elseif ($m -band 16) { 'Druckt', 'info' } else { 'Wartet', '' }
        # Der erste Auftrag bewegt sich seit einer Viertelstunde nicht: Dann kommt auch keiner dahinter dran.
        $hangs = $place -eq 1 -and $old -and -not ($m -band 1) -and -not ($m -band 0x460)
        if ($hangs) { $label = 'Hängt', 'bad'; $stuck[$key] = $true }
        Row @{ id = "$key|$($j.JobId)"; title = $(if ($j.Document) { $j.Document } else { 'Ohne Namen' }); printer = $key; user = $j.Owner; pages = $j.TotalPages; size = [long]$j.Size; at = $j.TimeSubmitted; place = $place; device = ([string]$j.HostPrintQueue).Trim('\'); paused = [int][bool]($m -band 1); state = $label[0]; tone = $label[1] }
      }
    }
  }
  Table 'printers' {
    foreach ($q in $queues) {
      if ($q.PortName -like 'TS0*' -or $q.DriverName -eq 'Remote Desktop Easy Print') { continue }
      $pause = [int][bool]([int]$q.PrinterState -band 1); $port = @($where | Where-Object { $_.Name -eq $q.PortName }) | Select-Object -First 1
      $label = if ($pause) { 'Angehalten', '' } elseif ($stuck[$q.Name]) { 'Auftrag hängt', 'bad' } elseif ($q.WorkOffline) { 'Offline', 'bad' } else {
        switch ([int]$q.DetectedErrorState) { 4 { 'Kein Papier', 'warn' } 5 { 'Wenig Toner', 'warn' } 6 { 'Kein Toner', 'bad' } 7 { 'Klappe offen', 'warn' } 8 { 'Papierstau', 'bad' } 9 { 'Offline', 'bad' } 10 { 'Wartung nötig', 'warn' } 11 { 'Ausgabefach voll', 'warn' }
          default { switch ([int]$q.PrinterStatus) { 4 { 'Druckt', 'info' } 7 { 'Offline', 'bad' } default { 'Bereit', 'ok' } } } } }
      Row @{ id = $q.Name; title = $q.Name; place = $q.Location; state = $label[0]; tone = $label[1]; jobs = $(if ($of[$q.Name]) { $of[$q.Name].Count } else { 0 }); share = $(if ($q.Shared) { $q.ShareName }); shared = [int][bool]$q.Shared; address = $(if ($port) { $port.PrinterHostAddress }); driver = $q.DriverName; port = $q.PortName; comment = $q.Comment; paused = $pause
        locked = $(if ($q.Name.StartsWith('\\')) { 'Dieser Drucker gehört einem anderen Server.' }) }
    }
  }
  Table 'drivers' {
    foreach ($d in @(Get-PrinterDriver)) {
      $n = @($queues | Where-Object { $_.DriverName -eq $d.Name }).Count; $x = [uint64]$d.DriverVersion
      $own = [string]$d.Manufacturer -eq 'Microsoft' -and $d.Name -match '^(Microsoft|Remote Desktop|Universal Print)'
      Row @{ id = "$($d.Name)|$($d.PrinterEnvironment)"; title = $d.Name; maker = $d.Manufacturer; environment = $d.PrinterEnvironment; used = $n; kind = "Typ $($d.MajorVersion)$(if ($d.PrinterEnvironment -ne 'Windows x64') { ", $($d.PrinterEnvironment)" })"
        version = $(if ($x) { '{0}.{1}.{2}.{3}' -f ($x -shr 48), (($x -shr 32) -band 0xffff), (($x -shr 16) -band 0xffff), ($x -band 0xffff) }); locked = $(if ($own) { 'Dieser Treiber gehört zu Windows.' }); state = $(if ($n) { 'Benutzt' } elseif ($own) { 'Gehört zu Windows' } else { 'Unbenutzt' }); tone = $(if ($n) { 'ok' } elseif ($own) { '' } else { 'warn' }) }
    }
  }
  Table 'ports' {
    foreach ($p in $where) {
      $use = @($queues | Where-Object { ([string]$_.PortName).Split(',') -contains $p.Name } | ForEach-Object { $_.Name })
      if (-not $p.PrinterHostAddress -and -not $use.Count) { continue }
      Row @{ id = $p.Name; title = $p.Name; address = $p.PrinterHostAddress; kind = $(if ($p.PrinterHostAddress) { 'Netzwerk' } elseif ($p.Name -like 'WSD-*') { 'WSD' } elseif ($p.Name -like 'USB*') { 'USB' } else { 'Lokal' }); printers = $use; deletable = [int](-not $use.Count); state = $(if ($use.Count) { 'Benutzt' } else { 'Unbenutzt' }); tone = $(if ($use.Count) { 'ok' } else { '' }) }
    }
  }
}

function Port-For([string]$address) {
  $p = @(Get-PrinterPort | Where-Object { $_.PrinterHostAddress -eq $address }) | Select-Object -First 1
  if ($p) { return [string]$p.Name }
  Add-PrinterPort -Name "IP_$address" -PrinterHostAddress $address; return "IP_$address"
}
$ops['printer.create'] = {
  if (@(Get-CimInstance Win32_Printer | Where-Object { $_.Name -eq [string]$v.name }).Count) { throw "Einen Drucker mit dem Namen ‹$($v.name)› gibt es schon." }
  $set = @{ Name = [string]$v.name; DriverName = ([string]$v.driver).Split('|')[0]; PortName = (Port-For $v.address) }
  if ($v.share) { $set.Shared = $true; $set.ShareName = [string]$v.share }
  if ($v.place) { $set.Location = [string]$v.place }
  if ($v.comment) { $set.Comment = [string]$v.comment }
  Add-Printer @set; Say "Der Drucker ‹$($v.name)› ist eingerichtet."
}
$ops['printer.pause'] = { Each { Queue-Do $id 'Pause' 'Anhalten' }; Say 'Angehalten.' }
$ops['printer.resume'] = { Each { Queue-Do $id 'Resume' 'Fortsetzen' }; Say 'Fortgesetzt.' }
$ops['printer.test'] = { Each { Queue-Do $id 'PrintTestPage' 'Die Testseite' }; Say 'Die Testseite ist unterwegs.' }
$ops['printer.purge'] = { Each { Queue-Do $id 'CancelAllJobs' 'Verwerfen' }; Say 'Alle Aufträge sind verworfen.' }
$ops['printer.delete'] = { Each { Remove-Printer -Name $id }; Say 'Drucker entfernt.' }
$ops['job.restart'] = { Each { Restart-PrintJob -PrinterName $part[0] -ID ([uint32]$part[1]) }; Say 'Der Auftrag beginnt von vorn.' }
$ops['job.pause'] = { Each { Job-Do $part[0] $part[1] 'Pause' }; Say 'Angehalten.' }
$ops['job.resume'] = { Each { Job-Do $part[0] $part[1] 'Resume' }; Say 'Fortgesetzt.' }
$ops['job.delete'] = { Each { Remove-PrintJob -PrinterName $part[0] -ID ([uint32]$part[1]) }; Say 'Auftrag gelöscht.' }
function Restart-Queue([scriptblock]$between) {
  Stop-Service Spooler -Force
  (Get-Service Spooler).WaitForStatus('Stopped', [timespan]::FromSeconds(40))
  # Der Dienst muss auch dann wieder laufen, wenn sich etwas nicht löschen lässt.
  try { . $between } finally { Start-Service Spooler; (Get-Service Spooler).WaitForStatus('Running', [timespan]::FromSeconds(40)) }
}
$ops['job.fix'] = {
  $part = $ids[0].Split('|')
  switch ([string]$v.step) {
    'delete' { Remove-PrintJob -PrinterName $part[0] -ID ([uint32]$part[1]); Say 'Auftrag gelöscht.' }
    'spooler' { Restart-Queue { }; Say 'Die Druckwarteschlange läuft wieder.' }
    'clean' { . $ops['spooler.clean'] }
    default { Restart-PrintJob -PrinterName $part[0] -ID ([uint32]$part[1]); Say 'Der Auftrag beginnt von vorn.' }
  }
}
$ops['spooler.clean'] = {
  $script:gone = 0
  Restart-Queue { foreach ($f in @(Get-ChildItem -LiteralPath $spool -File -Force)) { if ($f.Extension -in '.spl', '.shd', '.tmp') { Remove-Item -LiteralPath $f.FullName -Force; $script:gone++ } } }
  Say "Weggeräumt, $($script:gone) Dateien gelöscht. Die Druckwarteschlange läuft wieder."
}
$ops['driver.delete'] = {
  Each {
    if (@(Get-CimInstance Win32_Printer | Where-Object { $_.DriverName -eq $part[0] }).Count) { throw 'Diesen Treiber benutzt noch ein Drucker.' }
    # Mit dem Paket, sonst bliebe der alte Treiber im Speicher von Windows liegen. Hält ihn noch etwas fest, wenigstens ohne.
    try { Remove-PrinterDriver -Name $part[0] -PrinterEnvironment $part[1] -RemoveFromDriverStore } catch { Remove-PrinterDriver -Name $part[0] -PrinterEnvironment $part[1] }
  }
  Say 'Treiber entfernt.'
}
$ops['port.create'] = { if (@(Get-PrinterPort | Where-Object { $_.PrinterHostAddress -eq [string]$v.address }).Count) { throw 'Zu dieser Adresse gibt es schon einen Anschluss.' }; [void](Port-For $v.address); Say 'Anschluss angelegt.' }
$ops['port.delete'] = { Each { Remove-PrinterPort -Name $id }; Say 'Anschluss entfernt.' }
