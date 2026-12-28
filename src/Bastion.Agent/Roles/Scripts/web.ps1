# IIS ab Windows Server 2012. Die Protokolle wertet WebRoleService.cs aus, das wäre hier zu langsam.
$iis = $null
function manager {
  if (-not $script:iis) {
    [void][Reflection.Assembly]::LoadFrom("$env:windir\System32\inetsrv\Microsoft.Web.Administration.dll")
    $script:iis = New-Object Microsoft.Web.Administration.ServerManager
  }
  $script:iis
}
# Nach einer Änderung kennt der alte Verwalter noch den vorigen Zustand.
function forget { if ($script:iis) { $script:iis.Dispose(); $script:iis = $null } }
function serviceRuns([string]$name) { "$((Get-Service $name -ErrorAction SilentlyContinue).Status)" -eq 'Running' }

$poolStates = @{ Started = @('Läuft', 'ok'); Stopped = @('Angehalten', 'bad'); Starting = @('Startet', 'info'); Stopping = @('Hält an', 'warn') }
# Warum Windows einen Anwendungspool abgeschaltet hat, steht nur im Ereignisprotokoll.
$poolReasons = @{ 5002 = 'Der Prozess ist mehrmals kurz hintereinander abgestürzt, deshalb hat ihn der IIS abgeschaltet.'; 5021 = 'Das Konto, unter dem er läuft, ist ungültig. Meist hat sich dessen Kennwort geändert.'
  5057 = 'Das Konto, unter dem er läuft, ist ungültig. Meist hat sich dessen Kennwort geändert.'; 5059 = 'Der Prozess ließ sich nicht starten, deshalb hat ihn der IIS abgeschaltet.' }

function readPools {
  $byPool = @{}
  foreach ($s in (manager).Sites) { foreach ($a in $s.Applications) { $n = $a.ApplicationPoolName; if (-not $n) { continue }; if (-not $byPool[$n]) { $byPool[$n] = New-Object Collections.ArrayList }; if (-not $byPool[$n].Contains($s.Name)) { [void]$byPool[$n].Add($s.Name) } } }
  $events = $null
  foreach ($p in (manager).ApplicationPools) {
    $state = Quiet { [string]$p.State }
    $run = $state -eq 'Started'
    $x = @{ id = "iis|$($p.Name)"; instance = 'iis'; title = $p.Name; run = $run; sites = $byPool[$p.Name]; bits = $p.Enable32BitAppOnWin64
      runtime = $(if ($p.ManagedRuntimeVersion) { $p.ManagedRuntimeVersion } else { 'Ohne (.NET Core, PHP, nur Dateien)' }); identity = $(if ([string]$p.ProcessModel.IdentityType -eq 'SpecificUser') { $p.ProcessModel.UserName } else { [string]$p.ProcessModel.IdentityType }) }
    $x.state, $x.tone = $(if ($poolStates[$state]) { $poolStates[$state] } else { @('Unbekannt', 'outline') })
    $memory = 0L; $since = $null
    foreach ($w in $p.WorkerProcesses) { $o = Get-Process -Id $w.ProcessId -ErrorAction SilentlyContinue; if ($o) { $memory += $o.WorkingSet64; if (-not $since -or $o.StartTime -lt $since) { $since = $o.StartTime } } }
    if ($memory) { $x.memory = $memory; $x.started = $since } elseif ($run) { $x.state = 'Bereit' }
    if ($state -eq 'Stopped') {
      if ($null -eq $events) { $events = @(Quiet { Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-WAS'; Id = 5002, 5021, 5057, 5059; StartTime = (Get-Date).AddDays(-30) } -MaxEvents 200 -ErrorAction SilentlyContinue }) }
      $e = $events | Where-Object { $_ -and @($_.Properties | ForEach-Object { [string]$_.Value }) -contains $p.Name } | Select-Object -First 1
      if ($e) { $x.reason = "$($poolReasons[[int]$e.Id]) ($($e.TimeCreated.ToString('dd.MM.yyyy, HH:mm')))"; $x.crashed = $true }
    }
    Row $x
  }
}

$storeCerts = @{}
function certificate($b) {
  if (-not $b.CertificateHash) { return }
  $thumb = [BitConverter]::ToString($b.CertificateHash).Replace('-', '')
  if (-not $storeCerts.ContainsKey($thumb)) { $storeCerts[$thumb] = Quiet { Get-Item "Cert:\LocalMachine\$(if ($b.CertificateStoreName) { $b.CertificateStoreName } else { 'My' })\$thumb" -ErrorAction Stop } }
  @{ thumb = $thumb; cert = $storeCerts[$thumb] }
}

function readSites {
  $pools = @{}; foreach ($p in (manager).ApplicationPools) { $pools[$p.Name] = (Quiet { [string]$p.State }) -eq 'Started' }
  foreach ($s in (manager).Sites) {
    # Bei FTP-Seiten gibt es keinen Zustand über diesen Weg.
    $state = Quiet { [string]$s.State }
    $root = $s.Applications['/']; $dir = if ($root) { $root.VirtualDirectories['/'] }
    $folder = if ($dir) { [Environment]::ExpandEnvironmentVariables($dir.PhysicalPath) }
    $hosts = @(); $ports = @(); $worst = $null; $lost = $false
    foreach ($b in $s.Bindings) {
      $bits = $b.BindingInformation -split ':'
      if ($b.Protocol -notin 'http', 'https') { $hosts += "$($b.Protocol) $($b.BindingInformation)"; continue }
      $name = $bits[-1]; $port = $bits[-2]; $ip = ($bits[0..($bits.Count - 3)] -join ':')
      if (-not $name) { $name = if ($ip -and $ip -ne '*') { $ip } else { $env:COMPUTERNAME.ToLowerInvariant() } }
      $hosts += "$($b.Protocol)://$name" + $(if (($b.Protocol -eq 'http' -and $port -ne '80') -or ($b.Protocol -eq 'https' -and $port -ne '443')) { ":$port" }) + '/'
      $ports += $port
      if ($b.Protocol -eq 'https') { $found = certificate $b; if ($found -and -not $found.cert) { $lost = $true } elseif ($found -and (-not $worst -or $found.cert.NotAfter -lt $worst.cert.NotAfter)) { $worst = $found } }
    }
    $pool = if ($root) { $root.ApplicationPoolName }
    $run = $state -eq 'Started'
    $x = @{ id = "iis|$($s.Id)"; instance = 'iis'; type = 'iis'; title = $s.Name; folder = $folder; target = $folder; hosts = ($hosts | Select-Object -Unique); run = $run; pool = $pool; poolRun = $(if ($pool) { $pools[$pool] }) }
    if ($worst) { $x.thumb = $worst.thumb; $x.expires = $worst.cert.NotAfter; $x.cert = $worst.cert.GetNameInfo('SimpleName', $false) } elseif ($lost) { $x.cert = 'Fehlt auf dem Server' }
    if ($s.LogFile.Enabled) { $x.log = [IO.Path]::Combine([Environment]::ExpandEnvironmentVariables($s.LogFile.Directory), "W3SVC$($s.Id)") }
    if (-not $state) { $x.state = 'Unbekannt'; $x.tone = 'outline' }
    elseif (-not $run) { $x.state = 'Angehalten'; $x.tone = $(if ($s.ServerAutoStart) { 'bad' } else { 'outline' }) }
    elseif ($pool -and -not $pools[$pool]) { $x.state = 'Anwendungspool steht'; $x.tone = 'bad' }
    elseif ($folder -and $folder -match '^[A-Za-z]:' -and -not (Test-Path -LiteralPath $folder)) { $x.state = 'Ordner fehlt'; $x.tone = 'bad' }
    else { $x.state = 'Läuft'; $x.tone = 'ok' }
    $script:ports += $ports
    Row $x
  }
}

function Read-Service {
  $script:ports = @()
  $run = serviceRuns 'W3SVC'
  $broken = $null
  try { [void](manager).Sites.Count } catch { $broken = Why $_ }
  $x = @{ id = 'iis'; title = 'IIS'; type = 'iis'; run = $run; state = $(if ($run) { 'Läuft' } else { 'Gestoppt' }); tone = $(if (-not $run -or $broken) { 'bad' } else { 'ok' }); source = 'Rolle von Windows'; restart = 1; reload = 0; check = 0; path = "$env:windir\System32\inetsrv\config\applicationHost.config"
    config = $(if ($broken) { 'Fehlerhaft' } else { 'In Ordnung' }); problem = $broken; product = ('IIS ' + ([string](Quiet { (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\InetStp').VersionString })).Replace('Version ', '')).Trim() }
  if ($broken) { $errors.sites = 'Die Konfiguration vom IIS lässt sich nicht lesen.'; $errors.pools = $errors.sites }
  else {
    Table 'sites' { readSites }
    Table 'pools' { readPools }
    $x.sites = @($tables.sites).Count
    $x.ports = (@($script:ports | Sort-Object { [int]$_ } -Unique) -join ', ')
  }
  if ($run) {
    $x.connections = Quiet { (Get-CimInstance Win32_PerfRawData_W3SVC_WebService -Filter "Name='_Total'").CurrentConnections }
    $x.started = Quiet { (Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='W3SVC'").ProcessId).StartTime }
  }
  $tables.instances = @(Row $x)
}

function site { $s = (manager).Sites | Where-Object { [string]$_.Id -eq $part[1] }; if (-not $s) { throw 'Diese Seite gibt es nicht mehr.' }; $s }
function pool { $name = $id.Substring($id.IndexOf('|') + 1); $p = (manager).ApplicationPools[$name]; if (-not $p) { throw 'Diesen Anwendungspool gibt es nicht mehr.' }; $p }
function settled($what, [string]$wanted, [string]$why) {
  for ($n = 0; $n -lt 40 -and (Quiet { [string]$what.State }) -ne $wanted; $n++) { Start-Sleep -Milliseconds 250 }
  if ((Quiet { [string]$what.State }) -ne $wanted) { throw $why }
}
# Zwei Seiten mit derselben Adresse können nicht zugleich laufen, Windows meldet dazu nur eine Nummer.
function startSite($s) {
  try { [void]$s.Start() } catch { if ("$_" -match '800700B7|800700b7|0x80070020') { throw 'Eine andere Seite oder ein anderes Programm benutzt schon dieselbe Adresse und denselben Port.' }; throw }
  settled $s 'Started' 'Die Seite ist nicht angelaufen. Mehr steht im Ereignisprotokoll von Windows.'
}
function needRunning { if (-not (serviceRuns 'W3SVC')) { throw 'Der Dienst vom IIS läuft nicht. Starte ihn zuerst auf der Übersicht.' } }

$ops['site.start'] = { needRunning; Each { startSite (site) }; forget; Say 'Die Seite läuft.' }
$ops['site.stop'] = { Each { $s = site; [void]$s.Stop(); settled $s 'Stopped' 'Die Seite hat noch nicht angehalten.' }; forget; Say 'Angehalten.' }
$ops['site.restart'] = { needRunning; Each { $s = site; [void]$s.Stop(); settled $s 'Stopped' 'Die Seite hat noch nicht angehalten.'; startSite $s }; forget; Say 'Neu gestartet.' }
$ops['pool.start'] = { needRunning; Each { $p = pool; [void]$p.Start(); settled $p 'Started' 'Der Anwendungspool ist nicht angelaufen. Mehr steht im Ereignisprotokoll von Windows.' }; forget; Say 'Der Anwendungspool läuft.' }
$ops['pool.recycle'] = { needRunning; Each { $p = pool; [void]$p.Recycle() }; Start-Sleep -Seconds 1; forget; Say 'Neu gestartet.' }
$ops['pool.stop'] = { Each { $p = pool; [void]$p.Stop(); settled $p 'Stopped' 'Der Anwendungspool hat noch nicht angehalten.' }; forget; Say 'Angehalten.' }
$ops['instance.restart'] = {
  $out = & "$env:windir\System32\iisreset.exe" /restart /timeout:120 2>&1
  if ($LASTEXITCODE -ne 0) { throw "Der IIS ließ sich nicht neu starten. $(($out | ForEach-Object { "$_".Trim() } | Where-Object { $_ }) -join ' ')" }
  forget
  Say 'Der IIS ist neu gestartet.'
}
