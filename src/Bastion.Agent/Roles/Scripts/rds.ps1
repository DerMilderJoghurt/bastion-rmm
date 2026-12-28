$ts = 'root\cimv2\TerminalServices'
$tcp = 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp'
$policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services'
function Setting { Get-CimInstance -Namespace $ts -ClassName Win32_TerminalServiceSetting }
function Value([string]$path, [string]$name) { Quiet { (Get-ItemProperty -LiteralPath $path -Name $name -ErrorAction Stop).$name } }
# Der Verbindungsbroker kann ein anderer Server sein.
function Broker { $b = Value 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server\ClusterSettings' 'SessionDirectoryLocation'; if ($b) { return ([string]$b).Split(';')[0] }; if (Get-Service Tssdis -ErrorAction SilentlyContinue) { return [Net.Dns]::GetHostEntry('').HostName }; return $null }
function Own-Broker { [bool](Get-Service Tssdis -ErrorAction SilentlyContinue) }
# FSLogix legt je Benutzer eine Datei ab, die Benutzerprofil-Datenträger von Windows auch.
function Disk-Places {
  foreach ($k in 'Profiles', 'ODFC') {
    $key = "HKLM:\SOFTWARE\$(if ($k -eq 'ODFC') { 'Policies\FSLogix' } else { 'FSLogix' })\$k"
    if ((Value $key 'Enabled') -ne 1) { continue }
    foreach ($p in @(Value $key 'VHDLocations')) { foreach ($one in ([string]$p).Split(';')) { if ($one.Trim()) { @{ path = $one.Trim(); kind = $(if ($k -eq 'ODFC') { 'Office-Datenträger (FSLogix)' } else { 'Profildatenträger (FSLogix)' }); max = $(if ($m = Value $key 'SizeInMBs') { [long]$m * 1MB } else { 30000MB }) } } } }
  }
}
function Disk-Files { foreach ($p in @(Disk-Places)) { foreach ($f in @(Get-ChildItem -Path $p.path -Recurse -Depth 1 -File -ErrorAction Stop | Where-Object { $_.Extension -in '.vhd', '.vhdx' })) { @{ file = $f; place = $p } } } }
function Account([string]$sid) { try { ([Security.Principal.SecurityIdentifier]$sid).Translate([Security.Principal.NTAccount]).Value } catch { '' } }

function Read-Service {
  $s = Setting
  $mode = [int]$s.SessionBrokerDrainMode
  Fact 'drain' $(if ([int]$s.Logons -eq 1) { 'off' } else { switch ($mode) { 1 { 'reboot' } 2 { 'always' } default { 'open' } } })
  Fact 'licenseMode' ([int]$s.LicensingType)
  Fact 'licenseServer' (@(Quiet { (Invoke-CimMethod -InputObject $s -MethodName GetSpecifiedLicenseServerList).SpecifiedLSList }) | Where-Object { $_ })
  Fact 'licensePolicy' ($null -ne (Value $policy 'LicenseServers'))
  Fact 'grace' (Quiet { $g = Invoke-CimMethod -InputObject $s -MethodName GetGracePeriodDays; if ($g.ReturnValue -eq 0) { [int]$g.DaysLeft } })
  foreach ($p in @(@('active', 'MaxConnectionTime'), @('disconnected', 'MaxDisconnectionTime'), @('idle', 'MaxIdleTime'))) {
    $fixed = Value $policy $p[1]; $n = if ($null -ne $fixed) { $fixed } else { Value $tcp $p[1] }
    Fact $p[0] ([long][math]::Round([double]$n / 60000))
    if ($null -ne $fixed) { Fact 'limitPolicy' $true }
  }
  foreach ($p in @(@('drives', 'fDisableCdm'), @('clipboard', 'fDisableClip'))) { $fixed = Value $policy $p[1]; Fact $p[0] (1 -ne $(if ($null -ne $fixed) { $fixed } else { Value $tcp $p[1] })) }
  $cs = Get-CimInstance Win32_OperatingSystem
  Fact 'memory' ([long]$cs.TotalVisibleMemorySize * 1KB); Fact 'memoryFree' ([long]$cs.FreePhysicalMemory * 1KB)
  Fact 'cpu' (Quiet { [math]::Round((@(Get-CimInstance Win32_Processor | Where-Object { $null -ne $_.LoadPercentage }) | Measure-Object LoadPercentage -Average).Average) })
  $print = Quiet { [string](Get-CimInstance -Namespace $ts -ClassName Win32_TSGeneralSetting -Filter "TerminalName = 'RDP-Tcp'").SSLCertificateSHA1Hash }
  if ($print) { $cert = Quiet { Get-Item -LiteralPath "Cert:\LocalMachine\My\$print" -ErrorAction Stop }; if ($cert) { Fact 'certUntil' $cert.NotAfter; Fact 'certName' $cert.Subject } }
  if (Get-Service TermServLicensing -ErrorAction SilentlyContinue) {
    # 4 = befristet, 6 = bei Windows schon dabei, dort steht 4294967295 fuer unbegrenzt.
    $packs = @(Quiet { Get-CimInstance Win32_TSLicenseKeyPack -ErrorAction Stop } | Where-Object { $_.KeyPackType -notin 4, 6 -and $_.TotalLicenses -gt 0 -and $_.TotalLicenses -lt 4294967295 })
    Fact 'licenseHost' $true; Fact 'licenses' (($packs | Measure-Object TotalLicenses -Sum).Sum); Fact 'licensesUsed' (($packs | Measure-Object IssuedLicenses -Sum).Sum)
    Fact 'licenseKinds' (@($packs | ForEach-Object { "$($_.ProductVersion), $($_.TypeAndModel)" } | Sort-Object -Unique) -join ', ')
  }
  $broker = Broker; Fact 'broker' $broker

  $found = @()
  if (Own-Broker) { $why = $null; try { Module 'RemoteDesktop' 'Sammlungen'; $found = @(Get-RDSessionCollection -ConnectionBroker $broker -ErrorAction Stop) } catch { $why = Why $_ } }
  Table 'collections' {
    if ($why) { throw $why }
    foreach ($c in $found) {
      Row @{ id = $c.CollectionName; title = $(if ($c.CollectionAlias -and -not $c.CollectionName) { $c.CollectionAlias } else { $c.CollectionName }); description = $c.CollectionDescription; kind = $(if ([string]$c.ResourceType -match 'RemoteApp') { 'RemoteApps' } else { 'Desktop' })
        hosts = @(Quiet { Get-RDSessionHost -CollectionName $c.CollectionName -ConnectionBroker $broker -ErrorAction Stop } | ForEach-Object { "$($_.SessionHost)$(if ([string]$_.NewConnectionAllowed -ne 'Yes') { ', gesperrt' })" })
        groups = @((Quiet { Get-RDSessionCollectionConfiguration -CollectionName $c.CollectionName -UserGroup -ConnectionBroker $broker -ErrorAction Stop }).UserGroup) }
    }
  }
  Table 'apps' {
    foreach ($a in @($found | ForEach-Object { Quiet { Get-RDRemoteApp -CollectionName $_.CollectionName -ConnectionBroker $broker -ErrorAction Stop } })) {
      if (-not $a) { continue }
      $shown = [bool]$a.ShowInWebAccess
      Row @{ id = "$($a.CollectionName)|$($a.Alias)"; title = $a.DisplayName; path = $a.FilePath; collection = $a.CollectionName; groups = @($a.UserGroups); alias = $a.Alias; shown = [int]$shown; web = $(if ($shown) { 'Sichtbar' } else { 'Versteckt' }); tone = $(if ($shown) { 'ok' } else { '' }) }
    }
  }
  # Profile auf dem Server selbst kennt der Agent schon samt Größe, siehe TerminalService.
  Table 'profiles' {
    foreach ($d in @(Disk-Files)) {
      $f = $d.file; $sid = if ("$($f.Directory.Name) $($f.Name)" -match 'S-1-5-21-\d+-\d+-\d+-\d+') { $Matches[0] } else { '' }
      $name = if ($sid) { Account $sid } else { '' }; $use = $false
      # Ein eingehängter Datenträger ist gesperrt.
      try { $h = [IO.File]::Open($f.FullName, 'Open', 'ReadWrite', 'None'); $h.Dispose() } catch { $use = $true }
      Row @{ id = $f.FullName; title = $(if ($name) { $name } else { ($f.BaseName -replace '^(Profile|ODFC)_', '') }); kind = $d.place.kind; size = [long]$f.Length; used = [math]::Min(100, [math]::Round(100 * $f.Length / $d.place.max, 1)); last = $f.LastWriteTime; path = $f.FullName; inUse = [int]$use; disk = 1
        state = $(if ($use) { 'In Benutzung' } elseif ($sid -and -not $name) { 'Konto gelöscht' } else { 'In Ordnung' }); tone = $(if ($use) { 'info' } elseif ($sid -and -not $name) { 'warn' } else { 'ok' }) }
    }
  }
}

$ops['drain.on'] = { $a = if ([string]$v.until -eq 'always') { '/drain' } else { '/drainuntilrestart' }; $out = & change.exe logon $a 2>&1; if ($LASTEXITCODE -ne 0) { throw (@($out) -join ' ') }; Say 'Neue Anmeldungen sind gesperrt.' }
$ops['drain.off'] = { $out = & change.exe logon /enable 2>&1; if ($LASTEXITCODE -ne 0) { throw (@($out) -join ' ') }; Say 'Neue Anmeldungen sind erlaubt.' }
$ops['limits'] = {
  $set = @{ active = 'MaxConnectionTime', 'fInheritMaxSessionTime'; disconnected = 'MaxDisconnectionTime', 'fInheritMaxDisconnectionTime'; idle = 'MaxIdleTime', 'fInheritMaxIdleTime' }
  foreach ($k in $set.Keys) { Set-ItemProperty -LiteralPath $tcp -Name $set[$k][0] -Value ([int]$v.$k * 60000) -Type DWord; Set-ItemProperty -LiteralPath $tcp -Name $set[$k][1] -Value 0 -Type DWord }
  Set-ItemProperty -LiteralPath $tcp -Name fDisableCdm -Value ([int](-not (On 'drives'))) -Type DWord
  Set-ItemProperty -LiteralPath $tcp -Name fDisableClip -Value ([int](-not (On 'clipboard'))) -Type DWord
  # Eine Sammlung hat eigene Regeln und überschreibt sonst, was hier steht.
  if (Own-Broker) {
    Module 'RemoteDesktop' 'Sammlungen'; $broker = Broker; $me = [Net.Dns]::GetHostEntry('').HostName
    foreach ($c in @(Quiet { Get-RDSessionCollection -ConnectionBroker $broker -ErrorAction Stop })) {
      if (@(Get-RDSessionHost -CollectionName $c.CollectionName -ConnectionBroker $broker | Where-Object { $_.SessionHost -eq $me }).Count) { Set-RDSessionCollectionConfiguration -CollectionName $c.CollectionName -DisconnectedSessionLimitMin ([int]$v.disconnected) -IdleSessionLimitMin ([int]$v.idle) -ActiveSessionLimitMin ([int]$v.active) -ConnectionBroker $broker; Say "Die Sammlung ‹$($c.CollectionName)› hat die Zeiten auch." }
    }
  }
  Say 'Gespeichert. Es gilt für neue Sitzungen und beim nächsten Verbinden.'
}
$ops['license'] = {
  $s = Setting
  $r = Invoke-CimMethod -InputObject $s -MethodName ChangeMode -Arguments @{ LicensingType = [uint32]$v.mode }
  if ($r.ReturnValue -ne 0) { throw 'Die Art der Lizenzen gibt eine Gruppenrichtlinie vor. Ändere sie dort.' }
  $r = Invoke-CimMethod -InputObject $s -MethodName SetSpecifiedLicenseServerList -Arguments @{ SpecifiedLSList = [string[]]@([string]$v.server) }
  if ($r.ReturnValue -ne 0) { throw 'Den Lizenzserver gibt eine Gruppenrichtlinie vor. Ändere ihn dort.' }
  Say 'Lizenzserver eingetragen.'
  if (-not (Test-Connection -ComputerName ([string]$v.server) -Count 1 -Quiet)) { Say 'Er antwortet gerade aber nicht auf einen Ping.' }
}
$ops['app.create'] = { Module 'RemoteDesktop' 'RemoteApps'; New-RDRemoteApp -CollectionName $v.collection -DisplayName $v.name -FilePath $v.path -ShowInWebAccess (On 'web') -ConnectionBroker (Broker); Say 'Programm veröffentlicht.' }
$ops['app.edit'] = { Module 'RemoteDesktop' 'RemoteApps'; Each { Set-RDRemoteApp -CollectionName $part[0] -Alias $part[1] -DisplayName $v.name -ShowInWebAccess (On 'web') -ConnectionBroker (Broker) }; Say 'Gespeichert.' }
$ops['app.delete'] = { Module 'RemoteDesktop' 'RemoteApps'; Each { Remove-RDRemoteApp -CollectionName $part[0] -Alias $part[1] -ConnectionBroker (Broker) -Force }; Say 'Nicht mehr veröffentlicht.' }
$ops['profile.delete'] = {
  Each {
    # Nur Dateien, die wirklich in einem der eingetragenen Ordner liegen.
    $f = @(Disk-Files | Where-Object { $_.file.FullName -eq $id }) | Select-Object -First 1
    if (-not $f) { throw 'Diesen Datenträger gibt es nicht mehr.' }
    Remove-Item -LiteralPath $f.file.FullName -Force
    if (-not @(Get-ChildItem -LiteralPath $f.file.DirectoryName -Force).Count -and $f.file.DirectoryName -ne $f.place.path.TrimEnd('\')) { Remove-Item -LiteralPath $f.file.DirectoryName -Force }
  }
  Say 'Profil gelöscht.'
}
