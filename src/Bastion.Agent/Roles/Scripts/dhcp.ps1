Module 'DhcpServer' 'den DHCP-Server'

function Mac($id) { if ($id) { ([string]$id).ToUpperInvariant().Replace(':', '-') } }
function Bits($mask) { $n = 0; foreach ($b in ([Net.IPAddress]$mask).GetAddressBytes()) { while ($b) { $n += $b -band 1; $b = $b -shr 1 } }; $n }
function Number($ip) { $b = ([Net.IPAddress]$ip).GetAddressBytes(); [long]$b[0] * 16777216 + [long]$b[1] * 65536 + [long]$b[2] * 256 + $b[3] }
function Address([long]$n) { '{0}.{1}.{2}.{3}' -f [math]::Floor($n / 16777216), ([math]::Floor($n / 65536) % 256), ([math]::Floor($n / 256) % 256), ($n % 256) }
function Ranges([string]$text) {
  foreach ($line in Lines $text) {
    $p = @($line -split '\s*[-–]\s*' | Where-Object { $_ })
    $ip = $null
    if ($p.Count -gt 2 -or @($p | Where-Object { -not [Net.IPAddress]::TryParse($_, [ref]$ip) }).Count) { throw "‹$line› ist keine Adresse und kein Bereich, zum Beispiel 192.0.2.10 - 192.0.2.20." }
    [pscustomobject]@{ From = $p[0]; To = $p[$p.Count - 1] }
  }
}
function Option-Values($scope) { if ($scope) { @(Get-DhcpServerv4OptionValue -ScopeId $scope -ErrorAction SilentlyContinue) } else { @(Get-DhcpServerv4OptionValue -ErrorAction SilentlyContinue) } }

function Read-Service {
  $setting = Quiet { Get-DhcpServerSetting }
  if ($setting) { Fact 'authorized' $setting.IsAuthorized; Fact 'joined' $setting.IsDomainJoined; Fact 'conflictTries' $setting.ConflictDetectionAttempts }
  Try-Fact 'bindings' { @(Get-DhcpServerv4Binding | Where-Object { $_.BindingState } | ForEach-Object { "$($_.IPAddress) ($($_.InterfaceAlias))" }) }
  $s = Quiet { Get-DhcpServerv4Statistics }
  if ($s) {
    Fact 'started' $s.ServerStartTime; Fact 'requests' $s.Requests; Fact 'acks' $s.Acks; Fact 'naks' $s.Naks; Fact 'declines' $s.Declines; Fact 'discovers' $s.Discovers; Fact 'offers' $s.Offers
    Fact 'total' $s.TotalAddresses; Fact 'inUse' $s.AddressesInUse; Fact 'free' $s.AddressesAvailable; Fact 'percent' ([math]::Round([double]$s.PercentageInUse, 1))
  }
  $d = Quiet { Get-DhcpServerv4DnsSetting }
  if ($d) { Fact 'dnsUpdate' ([string]$d.DynamicUpdates); Fact 'nameProtection' $d.NameProtection }
  $db = Quiet { Get-DhcpServerDatabase }
  if ($db) {
    Fact 'backupPath' $db.BackupPath; Fact 'backupEvery' $db.BackupInterval; Fact 'log' $db.LoggingEnabled
    $file = Quiet { Get-ChildItem -LiteralPath $db.BackupPath -Recurse -File | Sort-Object LastWriteTime -Descending | Select-Object -First 1 }
    if ($file) { Fact 'backup' $file.LastWriteTime }
  }
  $a = Quiet { Get-DhcpServerAuditLog }
  if ($a) { Fact 'audit' $a.Enable; Fact 'auditPath' $a.Path }
  $f = Quiet { Get-DhcpServerv4FilterList }
  if ($f) { Fact 'allowList' $f.Allow; Fact 'denyList' $f.Deny }

  $scopes = @(Get-DhcpServerv4Scope)
  $stats = @{}; foreach ($x in @(Quiet { Get-DhcpServerv4ScopeStatistics })) { if ($x) { $stats[[string]$x.ScopeId] = $x } }
  $relations = @(Quiet { Get-DhcpServerv4Failover } | Where-Object { $_ })
  $server = Quiet { Option-Values $null }
  $options = @{}; $names = @{}
  foreach ($x in $scopes) { $k = [string]$x.ScopeId; $options[$k] = @(Quiet { Option-Values $k }); $names[$k] = if ($x.Name) { [string]$x.Name } else { $k } }

  Table 'scopes' {
    foreach ($x in $scopes) {
      $k = [string]$x.ScopeId; $st = $stats[$k]; $own = $options[$k]
      $value = { param($n) $o = @($own | Where-Object { $_.OptionId -eq $n }); if (-not $o.Count) { $o = @($server | Where-Object { $_.OptionId -eq $n }) }; if ($o.Count) { @($o[0].Value) -join ', ' } }
      $on = [string]$x.State -like 'Active*'
      $rel = @($relations | Where-Object { @($_.ScopeId | ForEach-Object { [string]$_ }) -contains $k })
      $hours = [math]::Round(([timespan]$x.LeaseDuration).TotalHours)
      Row @{
        id = $k; title = $names[$k]; net = "$k/$(Bits $x.SubnetMask)"; range = "$($x.StartRange) - $($x.EndRange)"; start = [string]$x.StartRange; end = [string]$x.EndRange
        used = $(if ($st) { [math]::Round([double]$st.PercentageInUse, 1) }); free = $(if ($st) { [long]$st.AddressesFree }); inUse = $(if ($st) { [long]$st.AddressesInUse })
        lease = (Span $x.LeaseDuration); leaseHours = $(if ($hours -gt 100000) { 0 } else { $hours })
        state = $(if ($on) { 'Aktiv' } else { 'Ausgeschaltet' }); on = [int]$on; tone = $(if ($on) { 'ok' } else { 'info' })
        router = (& $value 3); dns = (& $value 6); domain = (& $value 15); description = $x.Description
        failover = $(if ($rel.Count) { "$($rel[0].Name) mit $($rel[0].PartnerServer)" })
        exclude = @(Quiet { Get-DhcpServerv4ExclusionRange -ScopeId $k } | Where-Object { $_ } | ForEach-Object { if ([string]$_.StartRange -eq [string]$_.EndRange) { [string]$_.StartRange } else { "$($_.StartRange) - $($_.EndRange)" } })
      }
    }
  }
  $script:bad = 0
  Table 'leases' {
    foreach ($x in $scopes) {
      $k = [string]$x.ScopeId
      foreach ($l in @(Get-DhcpServerv4Lease -ScopeId $k -AllLeases -ErrorAction SilentlyContinue)) {
        $state = [string]$l.AddressState
        if ($state -eq 'Expired' -or $state -eq 'Offered') { continue }
        $type = if ($state -like 'Declined*') { 'bad' } elseif ($state -like '*Reservation*') { 'reserved' } else { 'lease' }
        if ($type -eq 'bad') { $script:bad++ }
        Row @{
          id = [string]$l.IPAddress; title = [string]$l.IPAddress; name = $(if ($type -ne 'bad') { $l.HostName }); mac = (Mac $l.ClientId); expires = $(if ($type -ne 'reserved') { $l.LeaseExpiryTime }); scope = $names[$k]; scopeId = $k; type = $type; description = $l.Description
          kind = $(switch ($type) { 'bad' { 'Doppelt vergeben' } 'reserved' { 'Reservierung' } default { 'Lease' } }); tone = $(switch ($type) { 'bad' { 'bad' } 'reserved' { 'info' } default { 'ok' } })
        }
      }
    }
  }
  if (-not $errors['leases']) { Fact 'conflicts' $script:bad }
  Table 'reservations' {
    foreach ($x in $scopes) {
      $k = [string]$x.ScopeId
      $active = @{}; foreach ($l in @($tables['leases'])) { if ($l -and $l.type -eq 'reserved' -and $l.scopeId -eq $k) { $active[$l.id] = $true } }
      foreach ($r in @(Get-DhcpServerv4Reservation -ScopeId $k -ErrorAction SilentlyContinue)) {
        $used = Quiet { [string](Get-DhcpServerv4Lease -IPAddress $r.IPAddress -ErrorAction Stop).AddressState -like 'Active*' }
        Row @{ id = [string]$r.IPAddress; title = [string]$r.IPAddress; name = $r.Name; mac = (Mac $r.ClientId); scope = $names[$k]; scopeId = $k; description = $r.Description; state = $(if ($used) { 'In Benutzung' } else { 'Nicht benutzt' }); tone = $(if ($used) { 'ok' } else { 'info' }) }
      }
    }
  }
  Table 'options' {
    $show = { param($o, $k, $where) if ($o.OptionId -ne 51) { Row @{ id = (@($k, $o.OptionId, $o.VendorClass, $o.UserClass, $o.PolicyName) -join '|'); title = $o.Name; number = $o.OptionId; value = @($o.Value); where = $where; scopeId = $k } } }
    foreach ($o in $server) { & $show $o '' 'Ganzer Server' }
    foreach ($x in $scopes) { $k = [string]$x.ScopeId; foreach ($o in $options[$k]) { if ($o) { & $show $o $k $names[$k] } } }
  }
  Table 'filters' {
    foreach ($x in @(Get-DhcpServerv4Filter)) { $deny = [string]$x.List -eq 'Deny'; Row @{ id = (Mac $x.MacAddress); title = (Mac $x.MacAddress); type = [string]$x.List; list = $(if ($deny) { 'Gesperrt' } else { 'Erlaubt' }); tone = $(if ($deny) { '' } else { 'ok' }); description = $x.Description } }
  }
  Table 'failover' {
    foreach ($x in $relations) {
      $ok = [string]$x.State -eq 'Normal'
      Row @{
        id = $x.Name; title = $x.Name; partner = $x.PartnerServer; mode = $(if ([string]$x.Mode -eq 'LoadBalance') { "Lastverteilung ($($x.LoadBalancePercent) %)" } else { 'Bereitschaft' }); tone = $(if ($ok) { 'ok' } else { 'bad' })
        state = $(switch ([string]$x.State) { 'Normal' { 'In Ordnung' } 'CommunicationInterrupted' { 'Verbindung unterbrochen' } 'PartnerDown' { 'Partner ausgefallen' } 'Recover' { 'Holt auf' } 'RecoverWait' { 'Holt auf' } 'RecoverDone' { 'Holt auf' } 'Startup' { 'Startet' } default { [string]$x.State } })
        scopes = @($x.ScopeId | ForEach-Object { $n = $names[[string]$_]; if ($n) { $n } else { [string]$_ } })
      }
    }
  }
}

function Scope-Options([string]$k) {
  foreach ($o in @(@(3, 'router'), @(6, 'dns'), @(15, 'domain'))) {
    $want = [string]$v.($o[1]); $have = Quiet { @((Get-DhcpServerv4OptionValue -ScopeId $k -OptionId $o[0] -ErrorAction Stop).Value) -join ',' }
    # Steht im Fenster nur, was vom Server kommt, soll es auch dabei bleiben.
    $general = Quiet { @((Get-DhcpServerv4OptionValue -OptionId $o[0] -ErrorAction Stop).Value) -join ',' }
    $want = $want -replace '\s', ''
    if (-not $want) { if ($have) { Remove-DhcpServerv4OptionValue -ScopeId $k -OptionId $o[0] } }
    elseif ($want -ne $have -and ($have -or $want -ne $general)) { Set-DhcpServerv4OptionValue -ScopeId $k -OptionId $o[0] -Value @($want -split ',') -Force }
  }
}
function Scope-Exclusions([string]$k) {
  $want = @(Ranges ([string]$v.exclude) | ForEach-Object { "$($_.From) $($_.To)" })
  $have = @(Get-DhcpServerv4ExclusionRange -ScopeId $k -ErrorAction SilentlyContinue | Where-Object { $_ } | ForEach-Object { "$($_.StartRange) $($_.EndRange)" })
  foreach ($x in $have) { if ($want -notcontains $x) { $p = $x.Split(' '); Remove-DhcpServerv4ExclusionRange -ScopeId $k -StartRange $p[0] -EndRange $p[1] } }
  foreach ($x in $want) { if ($have -notcontains $x) { $p = $x.Split(' '); Add-DhcpServerv4ExclusionRange -ScopeId $k -StartRange $p[0] -EndRange $p[1] } }
}
function Lease-Time { $h = [int]$v.lease; if ($h -le 0) { [timespan]::MaxValue } else { [timespan]::FromHours($h) } }

$ops['scope.create'] = {
  $first = Number $v.start; $last = Number $v.end; $size = [long][math]::Pow(2, 32 - [int]$v.prefix)
  if ($last -lt $first) { throw 'Die letzte Adresse liegt vor der ersten.' }
  $net = $first - $first % $size
  if ($last -ge $net + $size - 1 -or $first -eq $net) { throw "Diese Adressen passen nicht in ein Netz mit /$($v.prefix). Es geht von $(Address ($net + 1)) bis $(Address ($net + $size - 2))." }
  $k = Address $net
  if (Quiet { Get-DhcpServerv4Scope -ScopeId $k -ErrorAction Stop }) { throw "Für das Netz $k gibt es schon einen Bereich." }
  [void]@(Ranges ([string]$v.exclude))
  Add-DhcpServerv4Scope -Name $v.name -StartRange $v.start -EndRange $v.end -SubnetMask (Address (4294967296 - $size)) -LeaseDuration (Lease-Time) -Description ([string]$v.description) -State InActive
  # Erst einschalten, wenn alles stimmt. Sonst gäbe er schon Adressen ohne Router aus.
  try { Scope-Options $k; Scope-Exclusions $k; Set-DhcpServerv4Scope -ScopeId $k -State Active }
  catch { $e = Why $_; Remove-DhcpServerv4Scope -ScopeId $k -Force; throw "Der Bereich ist nicht angelegt: $e" }
  Say "Bereich ‹$($v.name)› angelegt."
}
$ops['scope.edit'] = {
  $k = $ids[0]; $s = Get-DhcpServerv4Scope -ScopeId $k
  if ((Number $v.end) -lt (Number $v.start)) { throw 'Die letzte Adresse liegt vor der ersten.' }
  [void]@(Ranges ([string]$v.exclude))
  $set = @{ ScopeId = $k; Name = $v.name; Description = [string]$v.description; LeaseDuration = (Lease-Time) }
  if ([string]$s.StartRange -ne $v.start -or [string]$s.EndRange -ne $v.end) { $set.StartRange = $v.start; $set.EndRange = $v.end }
  Set-DhcpServerv4Scope @set
  Scope-Options $k; Scope-Exclusions $k
  Say "Bereich ‹$($v.name)› geändert."
}
$ops['scope.check'] = {
  $first = Number $v.start; $last = Number $v.end
  if ($last -lt $first) { throw 'Die letzte Adresse liegt vor der ersten.' }
  if ($last - $first -ge 4096) { throw 'Das sind zu viele Adressen auf einmal. Höchstens 4.096 gehen.' }
  $skip = @(Ranges ([string]$v.exclude) | ForEach-Object { , @((Number $_.From), (Number $_.To)) })
  $known = @{}; foreach ($s in @(Get-DhcpServerv4Scope)) { foreach ($l in @(Get-DhcpServerv4Lease -ScopeId $s.ScopeId -ErrorAction SilentlyContinue)) { if ($l) { $known[[string]$l.IPAddress] = [string]$l.HostName } } }
  $all = @(for ($n = $first; $n -le $last; $n++) { $out = $false; foreach ($r in $skip) { if ($n -ge $r[0] -and $n -le $r[1]) { $out = $true } }; if (-not $out) { Address $n } })
  $found = @()
  for ($i = 0; $i -lt $all.Count; $i += 128) {
    $tasks = @{}
    foreach ($ip in $all[$i..([math]::Min($i + 127, $all.Count - 1))]) { $tasks[$ip] = (New-Object Net.NetworkInformation.Ping).SendPingAsync($ip, 700) }
    try { [void][Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($tasks.Values), 5000) } catch { }
    foreach ($ip in $tasks.Keys) { $t = $tasks[$ip]; if ($t.Status -eq 'RanToCompletion' -and [string]$t.Result.Status -eq 'Success') { $found += $ip } }
  }
  $script:rows = @($found | Sort-Object { Number $_ } | ForEach-Object {
      $ip = $_; $near = Quiet { Get-NetNeighbor -IPAddress $ip -ErrorAction Stop | Select-Object -First 1 }
      $name = if ($known[$ip]) { $known[$ip] } else { Quiet { [Net.Dns]::GetHostEntry($ip).HostName } }
      Row @{ id = $ip; title = $ip; name = $name; mac = (Mac $near.LinkLayerAddress); state = $(if ($known.ContainsKey($ip)) { 'Von diesem Server' } else { 'Fest eingestellt oder anderer Server' }); tone = $(if ($known.ContainsKey($ip)) { 'ok' } else { 'warn' }) }
    })
  $strange = @($script:rows | Where-Object { $_.tone -eq 'warn' }).Count
  $answer.checked = $all.Count; $answer.found = $found.Count; $answer.strange = $strange
  if (-not $strange) { Say "$($all.Count) Adressen geprüft, keine ist fremd belegt." }
  else { Say "$($all.Count) Adressen geprüft. $strange davon benutzt schon ein Gerät, das sie nicht von diesem Server hat. Nimm sie unter ‹Nicht vergeben› auf." }
}
$ops['scope.on'] = { Each { Set-DhcpServerv4Scope -ScopeId $id -State Active }; Say 'Der Bereich gibt wieder Adressen aus.' }
$ops['scope.off'] = { Each { Set-DhcpServerv4Scope -ScopeId $id -State InActive }; Say 'Aus dem Bereich kommen keine neuen Adressen mehr.' }
$ops['scope.delete'] = {
  Each {
    $rel = @(Quiet { Get-DhcpServerv4Failover -ScopeId $id -ErrorAction Stop } | Where-Object { $_ })
    if ($rel.Count) { throw "Der Bereich gehört zur Failover-Beziehung ‹$($rel[0].Name)›. Nimm ihn dort zuerst heraus." }
    Remove-DhcpServerv4Scope -ScopeId $id -Force
  }
  Say 'Bereich gelöscht.'
}
function Lease([string]$ip) { $l = Get-DhcpServerv4Lease -IPAddress $ip -ErrorAction SilentlyContinue; if (-not $l) { throw "Die Adresse $ip ist nicht mehr vergeben." }; $l }
$ops['lease.reserve'] = {
  Each {
    $l = Lease $id
    $set = @{ ScopeId = $l.ScopeId; IPAddress = $id; ClientId = $l.ClientId; Description = [string]$v.description }
    if ($l.HostName) { $set.Name = $l.HostName } else { $set.Name = $id }
    Add-DhcpServerv4Reservation @set
  }
  Say 'Reserviert.'
}
$ops['lease.free'] = { Each { Remove-DhcpServerv4Lease -IPAddress $id }; Say 'Die Adresse ist wieder frei.' }
$ops['lease.delete'] = { Each { Remove-DhcpServerv4Lease -IPAddress $id }; Say 'Lease gelöscht.' }
$ops['mac.block'] = {
  Each {
    $mac = [string](Mac (Lease $id).ClientId)
    if ($mac -notmatch '^([0-9A-F]{2}-){5}[0-9A-F]{2}$') { throw "$id hat keine gewöhnliche MAC-Adresse und lässt sich so nicht sperren." }
    if (-not (Quiet { Get-DhcpServerv4Filter | Where-Object { (Mac $_.MacAddress) -eq $mac } })) { Add-DhcpServerv4Filter -MacAddress $mac -List Deny -Description ([string]$v.description) }
  }
  if (-not (Get-DhcpServerv4FilterList).Deny) { Set-DhcpServerv4FilterList -Deny $true }
  Say 'Gesperrt.'
}
$ops['reservation.create'] = {
  $ip = [string]$v.ip
  if (-not $ip) { $ip = [string](Get-DhcpServerv4FreeIPAddress -ScopeId $v.scope); if (-not $ip) { throw 'In diesem Bereich ist keine Adresse mehr frei.' } }
  Add-DhcpServerv4Reservation -ScopeId $v.scope -IPAddress $ip -ClientId $v.mac -Name $v.name -Description ([string]$v.description)
  Say "$ip ist für ‹$($v.name)› reserviert."
}
$ops['reservation.edit'] = {
  Set-DhcpServerv4Reservation -IPAddress $ids[0] -ClientId $v.mac -Name $v.name -Description ([string]$v.description)
  Say 'Reservierung geändert.'
}
$ops['reservation.delete'] = { Each { Remove-DhcpServerv4Reservation -IPAddress $id }; Say 'Reservierung gelöscht.' }
function Put-Option($scope, [int]$number, [string]$text, $rest) {
  $set = @{ OptionId = $number; Value = @(Lines $text); Force = $true }
  if ($scope) { $set.ScopeId = $scope }
  if ($rest) { if ($rest[0]) { $set.VendorClass = $rest[0] }; if ($rest[1]) { $set.UserClass = $rest[1] }; if ($rest[2]) { $set.PolicyName = $rest[2] } }
  if (-not $rest -and -not (Quiet { Get-DhcpServerv4OptionDefinition -OptionId $number -ErrorAction Stop })) { throw "Die Option $number kennt der Server nicht. Sie muss in der DHCP-Verwaltung erst angelegt werden." }
  Set-DhcpServerv4OptionValue @set
}
$ops['option.set'] = { Put-Option ([string]$v.scope) ([int]$v.number) ([string]$v.value) $null; Say "Option $($v.number) gesetzt." }
$ops['option.edit'] = { $p = $ids[0].Split('|'); Put-Option $p[0] ([int]$p[1]) ([string]$v.value) @($p[2], $p[3], $p[4]); Say "Option $($p[1]) geändert." }
$ops['option.delete'] = {
  Each {
    $set = @{ OptionId = [int]$part[1] }
    if ($part[0]) { $set.ScopeId = $part[0] }; if ($part[2]) { $set.VendorClass = $part[2] }; if ($part[3]) { $set.UserClass = $part[3] }; if ($part[4]) { $set.PolicyName = $part[4] }
    Remove-DhcpServerv4OptionValue @set
  }
  Say 'Option entfernt.'
}
$ops['filter.add'] = {
  Add-DhcpServerv4Filter -MacAddress $v.mac -List $v.list -Description ([string]$v.description) -Force
  if ($v.list -eq 'Deny' -and -not (Get-DhcpServerv4FilterList).Deny) { Set-DhcpServerv4FilterList -Deny $true }
  if ($v.list -eq 'Allow' -and -not (Get-DhcpServerv4FilterList).Allow) { Say 'Eingetragen. Die Liste „Erlaubt“ ist auf dem Server noch ausgeschaltet und gilt deshalb nicht.' } else { Say 'Eingetragen.' }
}
$ops['filter.delete'] = { Each { Remove-DhcpServerv4Filter -MacAddress $id }; Say 'Aus der Liste genommen.' }
$ops['failover.sync'] = { Each { Invoke-DhcpServerv4FailoverReplication -Name $id -Force }; Say 'Abgeglichen.' }
$ops['backup'] = { $path = (Get-DhcpServerDatabase).BackupPath; Backup-DhcpServer -Path $path; Say "Gesichert nach $path." }
