Module 'DnsServer' 'den DNS-Server'

$system = Quiet { Get-CimInstance Win32_ComputerSystem }
$controller = $system -and [int]$system.DomainRole -ge 4
$domain = if ($controller) { ([string]$system.Domain).ToLowerInvariant() } else { '' }

function Target($r) {
  $d = $r.RecordData
  switch ([string]$r.RecordType) {
    'A' { [string]$d.IPv4Address } 'AAAA' { [string]$d.IPv6Address } 'CNAME' { [string]$d.HostNameAlias } 'PTR' { [string]$d.PtrDomainName } 'NS' { [string]$d.NameServer }
    'MX' { [string]$d.MailExchange } 'TXT' { [string]$d.DescriptiveText } 'SRV' { "$($d.DomainName):$($d.Port)" } 'SOA' { [string]$d.PrimaryServer } default { '' }
  }
}
function Seconds([long]$n) { if ($n -le 0) { '0 Sek.' } elseif ($n % 86400 -eq 0) { Days ($n / 86400) } elseif ($n % 3600 -eq 0) { "$($n / 3600) Std." } elseif ($n -ge 60 -and $n % 60 -eq 0) { "$($n / 60) Min." } else { "$n Sek." } }
function Own-Zone([string]$name) { $n = $name.ToLowerInvariant(); $domain -and ($n -eq $domain -or $n -eq "_msdcs.$domain" -or $domain.EndsWith(".$n")) }
# Diese Einträge legt der Anmeldedienst der Domäne selbst an und prüft sie regelmäßig.
function From-Directory([string]$zone, [string]$name, [string]$type) {
  if (-not (Own-Zone $zone)) { return $false }
  return $zone -like '_msdcs.*' -or $name -match '(^|\.)_(ldap|kerberos|kpasswd|gc|msdcs|sites|tcp|udp)' -or $name -match '^(DomainDnsZones|ForestDnsZones|gc)(\.|$)' -or ($name -eq '@' -and ($type -eq 'A' -or $type -eq 'AAAA' -or $type -eq 'NS'))
}
function Ask([string]$server, [string]$name, [string]$type) {
  $clock = [Diagnostics.Stopwatch]::StartNew()
  try { $r = @(Resolve-DnsName -Name $name -Type $type -Server $server -DnsOnly -QuickTimeout -ErrorAction Stop); $bad = $null } catch { $r = @(); $bad = Why $_ }
  [pscustomobject]@{ Ms = [int]$clock.ElapsedMilliseconds; Answers = $r; Error = $bad }
}

function Read-Service {
  Fact 'controller' $controller
  $sc = Quiet { Get-DnsServerScavenging }
  if ($sc) { Fact 'scavenging' $sc.ScavengingState; Fact 'scavengeDays' ([math]::Round(([timespan]$sc.ScavengingInterval).TotalDays, 1)); Fact 'scavenged' $sc.LastScavengeTime }
  $rec = Quiet { Get-DnsServerRecursion }
  if ($rec) { Fact 'recursion' $rec.Enable }
  $st = Quiet { Get-DnsServerStatistics }
  if ($st) { Fact 'started' $st.TimeStatistics.ServerStartTime; Fact 'queries' $st.Query2Statistics.TotalQueries }
  $dg = Quiet { Get-DnsServerDiagnostics }
  if ($dg) { Fact 'queryLog' ([bool]($dg.EnableLoggingToFile -and $dg.Queries)) }
  Try-Fact 'addresses' { @((Get-DnsServerSetting).ListeningIPAddress | ForEach-Object { [string]$_ } | Where-Object { $_ -notlike 'fe80*' }) }

  $zones = @(Get-DnsServerZone | Where-Object { -not $_.IsAutoCreated -and $_.ZoneName -ne 'TrustAnchors' })
  $count = @{}; $script:stale = 0; $aging = @{}
  foreach ($z in $zones) { if ([string]$z.ZoneType -eq 'Primary') { $aging[$z.ZoneName] = Quiet { Get-DnsServerZoneAging -Name $z.ZoneName } } }
  Table 'records' {
    $left = $limit
    foreach ($z in $zones) {
      if ([string]$z.ZoneType -eq 'Forwarder') { continue }
      $name = $z.ZoneName
      $all = @(try { Get-DnsServerResourceRecord -ZoneName $name -ErrorAction Stop } catch { $errors["records:$name"] = Why $_ })
      $count[$name] = $all.Count
      $a = $aging[$name]
      $old = if ($a -and $a.AgingEnabled) { (Get-Date) - [timespan]$a.RefreshInterval - [timespan]$a.NoRefreshInterval } else { $null }
      foreach ($r in $all) {
        # Gezählt wird alles, gelesen nur so viel, wie auch gespeichert wird.
        if ($left -le 0) { @{ }; continue }
        $left--
        $type = [string]$r.RecordType; $data = Target $r; $time = $r.TimeStamp
        $dead = $time -and $old -and $time -lt $old
        if ($dead) { $script:stale++ }
        $lock = if ($type -eq 'SOA') { 'Dieser Eintrag gehört zur Zone selbst.' } elseif ([string]$z.ZoneType -ne 'Primary') { 'Diese Zone ist nur eine Kopie. Geändert wird sie auf dem anderen Server.' } elseif (From-Directory $name $r.HostName $type) { 'Diesen Eintrag pflegt das Active Directory selbst.' } else { $null }
        Row @{
          id = "$name|$($r.HostName)|$type|$data"; title = $(if ($r.HostName -eq '@') { "$name (Zone selbst)" } else { $r.HostName }); type = $type; text = $data; zone = $name; age = $time; locked = $lock
          data = $(if ($type -eq 'MX') { "$data (Priorität $($r.RecordData.Preference))" } elseif ($type -eq 'SRV') { "$data (Priorität $($r.RecordData.Priority))" } else { $data })
          priority = $(if ($type -eq 'MX') { [long]$r.RecordData.Preference } elseif ($type -eq 'SRV') { [long]$r.RecordData.Priority })
          ttl = (Seconds ([long]([timespan]$r.TimeToLive).TotalSeconds)); ttlSeconds = [long]([timespan]$r.TimeToLive).TotalSeconds
          state = $(if ($dead) { 'Veraltet' } elseif ($time) { 'Dynamisch' } else { 'Fest' }); tone = $(if ($dead) { 'warn' } elseif ($time) { 'ok' } else { 'info' })
        }
      }
    }
  }
  Fact 'stale' $script:stale
  Table 'zones' {
    foreach ($z in $zones) {
      $type = [string]$z.ZoneType; $a = $aging[$z.ZoneName]; $on = -not $z.IsPaused -and -not $z.IsShutdown
      Row @{
        id = $z.ZoneName; title = $z.ZoneName; type = $type; records = $count[$z.ZoneName]; on = [int]$on; own = [int](Own-Zone $z.ZoneName); agingOn = $(if ($a) { [int][bool]$a.AgingEnabled })
        kind = $(if ($type -eq 'Primary') { if ($z.IsReverseLookupZone) { 'Adresse zu Name' } else { 'Eigene Zone' } } elseif ($type -eq 'Secondary') { 'Kopie' } elseif ($type -eq 'Stub') { 'Verweis' } else { 'Weiterleitung' })
        ad = $(if ($z.IsDsIntegrated) { switch ([string]$z.ReplicationScope) { 'Forest' { 'Ja, ganze Gesamtstruktur' } 'Domain' { 'Ja, ganze Domäne' } 'Legacy' { 'Ja, alte Ablage' } default { 'Ja' } } } else { 'Nein' })
        dynamic = $(if ($type -eq 'Primary') { switch ([string]$z.DynamicUpdate) { 'Secure' { 'Nur sichere' } 'NonsecureAndSecure' { 'Alle, auch unsichere' } default { 'Keine' } } })
        aging = $(if ($a) { if ($a.AgingEnabled) { "Nach $([int]([timespan]$a.RefreshInterval + [timespan]$a.NoRefreshInterval).TotalDays) Tagen" } else { 'Aus' } }); masters = @($z.MasterServers | ForEach-Object { [string]$_ })
        state = $(if ($z.IsShutdown) { 'Nicht geladen' } elseif ($z.IsPaused) { 'Angehalten' } else { 'Läuft' }); tone = $(if ($z.IsShutdown) { 'bad' } elseif ($z.IsPaused) { 'warn' } else { 'ok' })
      }
    }
  }
  Table 'forwarders' {
    $f = Get-DnsServerForwarder; $n = 0
    Fact 'rootHints' $f.UseRootHint
    foreach ($ip in @($f.IPAddress | Where-Object { $_ })) {
      $n++; $t = Ask ([string]$ip) '.' 'NS'
      Row @{ id = [string]$ip; title = [string]$ip; order = $n; time = $(if (-not $t.Error) { "$($t.Ms) ms" }); state = $(if ($t.Error) { 'Keine Antwort' } elseif ($t.Ms -gt 500) { 'Langsam' } else { 'Antwortet' }); tone = $(if ($t.Error) { 'bad' } elseif ($t.Ms -gt 500) { 'warn' } else { 'ok' }) }
    }
  }
  Table 'cache' {
    $n = 0
    foreach ($r in @(Show-DnsServerCache -ErrorAction SilentlyContinue | Where-Object { [string]$_.RecordType -match '^(A|AAAA|CNAME|MX|TXT|SRV|PTR)$' } | Select-Object -First 500)) {
      $n++; Row @{ id = "$n"; title = $r.HostName; type = [string]$r.RecordType; data = (Target $r); ttl = (Span $r.TimeToLive) }
    }
  }
}

function Find-Record([string]$key) {
  $p = $key.Split('|'); $data = ($p[3..($p.Count - 1)]) -join '|'
  if (From-Directory $p[0] $p[1] $p[2]) { throw 'Diesen Eintrag pflegt das Active Directory selbst. Er kommt nach dem Löschen von allein wieder oder fehlt der Domäne.' }
  $r = @(Get-DnsServerResourceRecord -ZoneName $p[0] -Name $p[1] -RRType $p[2] -ErrorAction SilentlyContinue | Where-Object { (Target $_) -eq $data }) | Select-Object -First 1
  if (-not $r) { throw "Den Eintrag ‹$($p[1])› gibt es nicht mehr." }
  $r
}
function Need-Ip([string]$text, [string]$family) { $ip = $null; if (-not [Net.IPAddress]::TryParse($text, [ref]$ip) -or [string]$ip.AddressFamily -ne $family) { throw $(if ($family -eq 'InterNetwork') { 'Das Ziel muss eine IPv4-Adresse sein.' } else { 'Das Ziel muss eine IPv6-Adresse sein.' }) }; $ip }

$ops['test'] = {
  $servers = @([pscustomobject]@{ Name = 'Dieser Server'; Ip = '127.0.0.1' }) + @((Get-DnsServerForwarder).IPAddress | Where-Object { $_ } | ForEach-Object { [pscustomobject]@{ Name = "Weiterleitung $_"; Ip = [string]$_ } })
  $script:rows = @(foreach ($s in $servers) {
      $t = Ask $s.Ip $v.name $v.type
      $found = @($t.Answers | Where-Object { [string]$_.Section -eq 'Answer' } | ForEach-Object {
          $x = $_; switch ([string]$x.Type) { 'A' { $x.IPAddress } 'AAAA' { $x.IPAddress } 'MX' { "$($x.NameExchange) (Priorität $($x.Preference))" } 'TXT' { @($x.Strings) -join ' ' } 'SRV' { "$($x.NameTarget):$($x.Port)" } default { $x.NameHost } }
        } | Where-Object { $_ })
      $text = if ($found.Count) { $found } elseif ($t.Error) { $t.Error } else { 'Es gibt keinen Eintrag dieser Art.' }
      Row @{ id = $s.Ip; title = $s.Name; answer = $text; time = "$($t.Ms) ms"; state = $(if ($found.Count) { 'Gefunden' } else { 'Nicht gefunden' }); tone = $(if ($found.Count) { 'ok' } else { 'warn' }) }
    })
  $good = @($script:rows | Where-Object { $_.tone -eq 'ok' }).Count
  if ($script:rows[0].tone -eq 'ok') { Say 'Dieser Server kennt den Namen.' } elseif ($good) { Say 'Dieser Server findet den Namen nicht, eine Weiterleitung aber schon.' } else { Say 'Niemand kennt diesen Namen.' }
}
$ops['scavenging'] = {
  if (On 'on') {
    $t = [timespan]::FromDays([int]$v.days)
    $set = @{ ScavengingState = $true; ScavengingInterval = $t; RefreshInterval = $t; NoRefreshInterval = $t }
    Set-DnsServerScavenging @set
    if (On 'zones') {
      foreach ($z in @(Get-DnsServerZone | Where-Object { -not $_.IsAutoCreated -and [string]$_.ZoneType -eq 'Primary' -and $_.ZoneName -ne 'TrustAnchors' })) { Set-DnsServerZoneAging -Name $z.ZoneName -Aging $true -RefreshInterval $t -NoRefreshInterval $t }
    }
    Say 'Der Server räumt ab jetzt von selbst auf.'
  } else { Set-DnsServerScavenging -ScavengingState $false; Say 'Der Server löscht keine alten Einträge mehr von selbst.' }
}
$ops['scavenge'] = { Start-DnsServerScavenging -Force; Start-Sleep -Seconds 3; Say 'Das Aufräumen läuft auf dem Server.' }
$ops['zone.create'] = {
  $name = ([string]$v.name).Trim('.')
  if (Quiet { Get-DnsServerZone -Name $name -ErrorAction Stop }) { throw "Die Zone ‹$name› gibt es schon." }
  $ad = On 'ad'
  if ($ad -and -not $controller) { throw 'Im Active Directory speichern geht nur auf einem Domänencontroller.' }
  $masters = List ([string]$v.masters)
  if ($v.kind -eq 'Primary') { if ($ad) { Add-DnsServerPrimaryZone -Name $name -ReplicationScope Domain -DynamicUpdate Secure } else { Add-DnsServerPrimaryZone -Name $name -ZoneFile "$name.dns" -DynamicUpdate None } }
  elseif ($v.kind -eq 'Secondary') { Add-DnsServerSecondaryZone -Name $name -ZoneFile "$name.dns" -MasterServers $masters }
  else { if ($ad) { Add-DnsServerConditionalForwarderZone -Name $name -MasterServers $masters -ReplicationScope Domain } else { Add-DnsServerConditionalForwarderZone -Name $name -MasterServers $masters } }
  Say "Zone ‹$name› angelegt."
}
$ops['zone.pause'] = { Each { if (Own-Zone $id) { throw 'Diese Zone braucht die Domäne.' }; Suspend-DnsServerZone -Name $id -Force }; Say 'Zone angehalten.' }
$ops['zone.resume'] = { Each { Resume-DnsServerZone -Name $id -Force }; Say 'Die Zone antwortet wieder.' }
$ops['zone.aging'] = {
  Each { if (On 'on') { $t = [timespan]::FromDays([int]$v.days); Set-DnsServerZoneAging -Name $id -Aging $true -RefreshInterval $t -NoRefreshInterval $t } else { Set-DnsServerZoneAging -Name $id -Aging $false } }
  if ((On 'on') -and -not (Get-DnsServerScavenging).ScavengingState) { Say 'Gespeichert. Gelöscht wird erst, wenn auch „Aufräumen“ für den ganzen Server eingeschaltet ist.' } else { Say 'Gespeichert.' }
}
$ops['zone.delete'] = { Each { if (Own-Zone $id) { throw 'Ohne diese Zone funktioniert die Domäne nicht mehr.' }; Remove-DnsServerZone -Name $id -Force }; Say 'Zone gelöscht.' }
$ops['record.create'] = {
  $zone = [string]$v.zone; $name = ([string]$v.name).Trim('.'); $to = [string]$v.data; $type = [string]$v.type
  if (-not $name) { $name = '@' }
  if ($name.EndsWith(".$zone")) { $name = $name.Substring(0, $name.Length - $zone.Length - 1) }
  $set = @{ ZoneName = $zone; Name = $name }
  if ($v.ttl) { $set.TimeToLive = [timespan]::FromSeconds([int]$v.ttl) }
  switch ($type) {
    'A' { $set.A = $true; $set.IPv4Address = Need-Ip $to 'InterNetwork' }
    'AAAA' { $set.AAAA = $true; $set.IPv6Address = Need-Ip $to 'InterNetworkV6' }
    'CNAME' { $set.CName = $true; $set.HostNameAlias = $to }
    'MX' { $set.MX = $true; $set.MailExchange = $to; $set.Preference = [int]$v.priority }
    'TXT' { $set.Txt = $true; $set.DescriptiveText = $to }
    'SRV' { $set.Srv = $true; $set.DomainName = $to; $set.Priority = [int]$v.priority; $set.Weight = [int]$v.weight; $set.Port = [int]$v.port }
    'PTR' { $set.Ptr = $true; $set.PtrDomainName = $to }
    'NS' { $set.NS = $true; $set.NameServer = $to }
  }
  $no = $null
  Add-DnsServerResourceRecord @set
  if ((On 'ptr') -and ($type -eq 'A' -or $type -eq 'AAAA')) {
    $full = if ($name -eq '@') { "$zone." } else { "$name.$zone." }
    try {
      $b = ([Net.IPAddress]$to).GetAddressBytes(); [array]::Reverse($b)
      $back = if ($type -eq 'A') { ($b -join '.') + '.in-addr.arpa' } else { (@($b | ForEach-Object { '{0:x}.{1:x}' -f ($_ -band 15), ($_ -shr 4) }) -join '.') + '.ip6.arpa' }
      $z = @(Get-DnsServerZone | Where-Object { $_.IsReverseLookupZone -and [string]$_.ZoneType -eq 'Primary' -and $back.EndsWith(".$($_.ZoneName)") } | Sort-Object { $_.ZoneName.Length } -Descending) | Select-Object -First 1
      if (-not $z) { throw 'die passende Zone fehlt auf diesem Server' }
      Add-DnsServerResourceRecordPtr -ZoneName $z.ZoneName -Name $back.Substring(0, $back.Length - $z.ZoneName.Length - 1) -PtrDomainName $full
    } catch { $no = Why $_ }
  }
  if ($no) { Say "Eintrag angelegt, aber nicht rückwärts: $no." } else { Say 'Eintrag angelegt.' }
}
$ops['record.edit'] = {
  $old = Find-Record $ids[0]; $new = Find-Record $ids[0]; $zone = $ids[0].Split('|')[0]; $to = [string]$v.data; $d = $new.RecordData
  switch ([string]$old.RecordType) {
    'A' { $d.IPv4Address = Need-Ip $to 'InterNetwork' } 'AAAA' { $d.IPv6Address = Need-Ip $to 'InterNetworkV6' } 'CNAME' { $d.HostNameAlias = $to } 'PTR' { $d.PtrDomainName = $to } 'NS' { $d.NameServer = $to }
    'MX' { $d.MailExchange = $to; if ($v.priority) { $d.Preference = [uint16]$v.priority } } 'TXT' { $d.DescriptiveText = $to } default { throw 'Diese Art lässt sich hier nicht ändern.' }
  }
  $new.TimeToLive = [timespan]::FromSeconds([int]$v.ttl)
  Set-DnsServerResourceRecord -ZoneName $zone -OldInputObject $old -NewInputObject $new
  Say 'Eintrag geändert.'
}
$ops['record.delete'] = { Each { $r = Find-Record $id; Remove-DnsServerResourceRecord -ZoneName $part[0] -InputObject $r -Force }; Say 'Gelöscht.' }
$ops['forwarder.add'] = {
  if (@((Get-DnsServerForwarder).IPAddress | ForEach-Object { [string]$_ }) -contains [string]$v.ip) { throw 'Diese Weiterleitung gibt es schon.' }
  Add-DnsServerForwarder -IPAddress $v.ip; Say 'Weiterleitung eingetragen.'
}
$ops['forwarder.delete'] = { Each { Remove-DnsServerForwarder -IPAddress $id -Force }; Say 'Weiterleitung entfernt.' }
$ops['cache.clear'] = { Clear-DnsServerCache -Force; Say 'Der Zwischenspeicher ist leer.' }
