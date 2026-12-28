if (-not (Get-Service CertSvc -ErrorAction SilentlyContinue)) { throw 'Die Zertifizierungsstelle ist hier nicht eingerichtet.' }
$base = 'HKLM:\SYSTEM\CurrentControlSet\Services\CertSvc\Configuration'
$caName = [string](Get-ItemProperty -LiteralPath $base).Active
$conf = Get-ItemProperty -LiteralPath "$base\$caName"
$config = "$env:COMPUTERNAME\$caName"
$enterprise = [int]$conf.CAType -in 0, 1

# Alles aus der Datenbank kommt über die Schnittstelle von Windows. Die Ausgabe von certutil hängt von der Sprache des Servers ab.
function Entries([int]$disposition, [string[]]$columns, [hashtable]$from) {
  $view = New-Object -ComObject CertificateAuthority.View
  $view.OpenConnection($config); $view.SetResultColumnCount($columns.Count)
  foreach ($c in $columns) { $view.SetResultColumn($view.GetColumnIndex($false, $c)) }
  $view.SetRestriction($view.GetColumnIndex($false, 'Request.Disposition'), 1, 0, $disposition)
  if ($from) { foreach ($c in $from.Keys) { $view.SetRestriction($view.GetColumnIndex($false, $c), 8, 0, [datetime]$from[$c]) } }
  $line = $view.OpenView()
  while ($line.Next() -ne -1) {
    $one = @{}; $cell = $line.EnumCertViewColumn(); $at = 0
    while ($cell.Next() -ne -1) { $one[$columns[$at]] = $cell.GetValue(0); $at++ }
    $one
  }
}
function Serial([string]$hex) { $h = ($hex -replace '[^0-9a-fA-F]', '').ToLowerInvariant(); if ($h.Length % 2) { $h = "0$h" }; ($h -replace '(..)(?!$)', '$1:') }
function Tool([string[]]$with, [string]$what) { $out = & certutil.exe @with 2>&1; if ($LASTEXITCODE -ne 0) { throw "$what Meldung von Windows: $((@($out | ForEach-Object { "$_".Trim() } | Where-Object { $_ }) | Select-Object -Last 1))" } }
# Die ersten Felder einer Sperrliste: Version, Verfahren, Aussteller, gültig ab, gültig bis. Eine fertige Funktion dafür hat Windows PowerShell nicht.
function Crl-Times([byte[]]$b) {
  $script:p = 0
  function Head { $tag = $b[$script:p]; $n = [int]$b[$script:p + 1]; $script:p += 2; if ($n -band 0x80) { $k = $n -band 0x7f; $n = 0; for ($i = 0; $i -lt $k; $i++) { $n = $n * 256 + $b[$script:p]; $script:p++ } }; $tag, $n }
  [void](Head); [void](Head); $t = Head; if ($t[0] -eq 2) { $script:p += $t[1]; $t = Head }
  $script:p += $t[1]; $t = Head; $script:p += $t[1]
  foreach ($x in 1, 2) {
    $t = Head; $text = [Text.Encoding]::ASCII.GetString($b, $script:p, $t[1]); $script:p += $t[1]
    if ($t[0] -ne 0x17 -and $t[0] -ne 0x18) { return }
    [datetime]::ParseExact($text, $(if ($t[0] -eq 0x17) { 'yyMMddHHmmssZ' } else { 'yyyyMMddHHmmssZ' }), [Globalization.CultureInfo]::InvariantCulture, 'AssumeUniversal')
  }
}
$anyone = 'S-1-1-0', 'S-1-5-11', 'S-1-5-32-545'
function Is-Low([string]$sid) { $sid -in $anyone -or $sid -match '^S-1-5-21-.*-(513|515)$' }
$logon = '1.3.6.1.5.5.7.3.2', '1.3.6.1.5.2.3.4', '1.3.6.1.4.1.311.20.2.2', '2.5.29.37.0'
$uses = @{ '1.3.6.1.5.5.7.3.1' = 'Server'; '1.3.6.1.5.5.7.3.2' = 'Anmeldung'; '1.3.6.1.5.5.7.3.3' = 'Programme signieren'; '1.3.6.1.5.5.7.3.4' = 'E-Mail'; '1.3.6.1.4.1.311.10.3.4' = 'Dateien verschlüsseln (EFS)'; '1.3.6.1.4.1.311.20.2.2' = 'Smartcard'; '1.3.6.1.5.2.3.4' = 'Anmeldung (Kerberos)'; '1.3.6.1.5.2.3.5' = 'Domänencontroller'; '1.3.6.1.4.1.311.20.2.1' = 'Zertifikate für andere beantragen'; '2.5.29.37.0' = 'Alles'; '1.3.6.1.5.5.7.3.9' = 'Online-Responder' }
# Vorlagen stehen im Active Directory. In der Datenbank der Stelle steht bei neueren nur ihre Kennung.
function Templates {
  $root = New-Object DirectoryServices.DirectoryEntry 'LDAP://RootDSE'
  $s = New-Object DirectoryServices.DirectorySearcher (New-Object DirectoryServices.DirectoryEntry "LDAP://CN=Certificate Templates,CN=Public Key Services,CN=Services,$([string]$root.Properties['configurationNamingContext'][0])")
  $s.Filter = '(objectClass=pKICertificateTemplate)'; $s.PageSize = 500; $s.SecurityMasks = 'Dacl'
  foreach ($c in 'cn', 'displayName', 'pKIExtendedKeyUsage', 'pKIExpirationPeriod', 'msPKI-Certificate-Name-Flag', 'msPKI-Enrollment-Flag', 'msPKI-RA-Signature', 'msPKI-Cert-Template-OID', 'nTSecurityDescriptor') { [void]$s.PropertiesToLoad.Add($c) }
  foreach ($r in $s.FindAll()) {
    $q = $r.Properties; $get = { param($n) if ($q[$n].Count) { $q[$n][0] } }
    $who = @(); $low = $false; $auto = $false; $edit = $false
    $raw = & $get 'ntsecuritydescriptor'
    if ($raw) {
      $sd = New-Object DirectoryServices.ActiveDirectorySecurity; $sd.SetSecurityDescriptorBinaryForm($raw)
      foreach ($a in $sd.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ("$($a.AccessControlType)" -ne 'Allow') { continue }
        $sid = $a.IdentityReference.Value; $rights = [int]$a.ActiveDirectoryRights
        $enroll = ($rights -band 0x100) -and "$($a.ObjectType)" -in '0e10c968-78fb-11d2-90d4-00c04f79dc55', '00000000-0000-0000-0000-000000000000'
        if (($rights -band 0x100) -and "$($a.ObjectType)" -eq 'a05b8cc2-17bc-4802-a710-e7c15ab866a2') { $auto = $true }
        if ($enroll) { $name = Quiet { $a.IdentityReference.Translate([Security.Principal.NTAccount]).Value }; $who += $(if ($name) { $name } else { $sid }); if (Is-Low $sid) { $low = $true } }
        # WriteDacl, WriteOwner, GenericWrite auf alle Felder: Wer das darf, macht jede Vorlage gefährlich.
        if ((Is-Low $sid) -and (($rights -band 0xC0000) -or (($rights -band 0x20) -and "$($a.ObjectType)" -eq '00000000-0000-0000-0000-000000000000'))) { $edit = $true }
      }
    }
    $days = 0; $time = & $get 'pkiexpirationperiod'; if ($time) { $days = [math]::Round(-[BitConverter]::ToInt64([byte[]]$time, 0) / 864e9) }
    $eku = @($q['pkiextendedkeyusage'] | ForEach-Object { "$_" }); $nameFlag = [int64](& $get 'mspki-certificate-name-flag'); $flag = [int64](& $get 'mspki-enrollment-flag')
    @{ name = "$(& $get 'cn')"; title = "$(& $get 'displayname')"; oid = "$(& $get 'mspki-cert-template-oid')"; eku = $eku; days = $days; own = [bool]($nameFlag -band 1); held = [bool]($flag -band 2); auto = $auto -and [bool]($flag -band 0x20); signed = [int](& $get 'mspki-ra-signature'); who = @($who | Sort-Object -Unique); low = $low; edit = $edit }
  }
}
function Judge($t) {
  $login = -not $t.eku.Count -or @($t.eku | Where-Object { $_ -in $logon }).Count; $free = $t.low -and -not $t.held -and $t.signed -eq 0
  if ($t.edit) { return 'Gefährlich', 'bad', 'Normale Benutzer dürfen diese Vorlage ändern.' }
  if ($free -and $t.own -and $login) { return 'Gefährlich', 'bad', 'Jeder Benutzer der Domäne kann damit ein Zertifikat auf einen fremden Namen bekommen, auch auf den eines Administrators.' }
  if ($free -and (-not $t.eku.Count -or $t.eku -contains '2.5.29.37.0' -or $t.eku -contains '1.3.6.1.4.1.311.20.2.1')) { return 'Gefährlich', 'bad', 'Jeder Benutzer der Domäne bekommt damit ein Zertifikat, das sich für alles benutzen lässt.' }
  if ($free -and $t.own) { return 'Prüfen', 'warn', 'Den Namen im Zertifikat bestimmt der Antragsteller selbst.' }
  return 'Unauffällig', 'ok', ''
}

function Read-Service {
  Fact 'name' $caName
  Fact 'kind' $(switch ([int]$conf.CAType) { 0 { 'Stammzertifizierungsstelle im Active Directory' } 1 { 'Untergeordnete Stelle im Active Directory' } 3 { 'Eigenständige Stammzertifizierungsstelle' } 4 { 'Eigenständige untergeordnete Stelle' } default { 'Unbekannt' } })
  Fact 'enterprise' $enterprise
  $thumb = ("$(@($conf.CACertHash)[-1])" -replace '[^0-9a-fA-F]', '')
  Try-Fact 'until' { $script:cert = Get-Item -LiteralPath "Cert:\LocalMachine\My\$thumb"; $script:cert.NotAfter }
  if ($script:cert) { Fact 'algorithm' "$($script:cert.PublicKey.Oid.FriendlyName) $($script:cert.PublicKey.Key.KeySize), $($script:cert.SignatureAlgorithm.FriendlyName)" }
  Fact 'crlUrls' (@($conf.CRLPublicationURLs | ForEach-Object { if ("$_" -match '^\d+:(http\S+)') { $Matches[1] } }) -join "`n")
  Fact 'backup' (Quiet { $raw = (Get-ItemProperty -LiteralPath $base).DBLastFullBackup; if ($raw) { [datetime]::FromFileTimeUtc([BitConverter]::ToInt64([byte[]]$raw, 0)) } })
  $known = @(); if ($enterprise) { try { $known = @(Templates) } catch { $errors['templates'] = Why $_ } }
  $byId = @{}; foreach ($t in $known) { $byId[$t.name] = $t; if ($t.oid) { $byId[$t.oid] = $t } }
  $offered = @(); if ($enterprise) { try { Module 'ADCSAdministration' 'die Zertifizierungsstelle'; $offered = @(Get-CATemplate | ForEach-Object { [string]$_.Name }) } catch { $errors['templates'] = Why $_ } }
  function Label([string]$x) { $t = $byId[$x]; if ($t) { if ($t.title) { $t.title } else { $t.name } } else { $x } }
  $count = @{}; $now = Get-Date
  Table 'issued' {
    foreach ($e in @(Entries 20 @('RequestID', 'CommonName', 'SerialNumber', 'CertificateTemplate', 'Request.RequesterName', 'NotBefore', 'NotAfter', 'DistinguishedName') @{ NotAfter = $now.AddDays(-14) })) {
      $x = [string]$e['CertificateTemplate']; $t = $byId[$x]; $count[$x] = 1 + [int]$count[$x]; $until = [datetime]$e['NotAfter']; $left = [int][math]::Floor(($until - $now).TotalDays); $auto = $t -and $t.auto
      $name = if ($e['CommonName']) { [string]$e['CommonName'] } elseif ($e['DistinguishedName']) { [string]$e['DistinguishedName'] } else { "$($e['Request.RequesterName'])" }
      Row @{ id = [string]$e['SerialNumber']; title = $name; serial = (Serial $e['SerialNumber']); template = (Label $x); requester = $e['Request.RequesterName']; from = $e['NotBefore']; until = $until; request = $e['RequestID']; renew = $(if ($auto) { 'Ja, von selbst' } else { 'Nein' })
        device = $(if ($name -match '^[A-Za-z0-9-]+(\.[A-Za-z0-9.-]+)?$') { $name.Split('.')[0] }); state = $(if ($left -lt 0) { 'Abgelaufen' } elseif ($left -lt 30) { "Noch $(Days $left)" } else { 'Gültig' }); tone = $(if ($left -lt 0) { if ($auto) { '' } else { 'warn' } } elseif ($left -lt 30 -and -not $auto) { 'warn' } elseif ($left -lt 30) { 'info' } else { 'ok' }) }
    }
  }
  Table 'requests' {
    $columns = 'RequestID', 'Request.CommonName', 'Request.RequesterName', 'Request.SubmittedWhen', 'CertificateTemplate', 'Request.DispositionMessage', 'Request.DistinguishedName'
    foreach ($kind in @(@(9, 'Wartet auf dich', 'warn'), @(30, 'Gescheitert', ''), @(31, 'Abgelehnt', ''))) {
      foreach ($e in @(Entries $kind[0] $columns $(if ($kind[0] -ne 9) { @{ 'Request.SubmittedWhen' = $now.AddDays(-30) } }))) {
        $name = if ($e['Request.CommonName']) { [string]$e['Request.CommonName'] } elseif ($e['Request.DistinguishedName']) { [string]$e['Request.DistinguishedName'] } else { [string]$e['Request.RequesterName'] }
        $odd = $name -like '*`**'
        Row @{ id = [string]$e['RequestID']; title = $name; request = $e['RequestID']; template = (Label ([string]$e['CertificateTemplate'])); requester = $e['Request.RequesterName']; at = $e['Request.SubmittedWhen']; message = $e['Request.DispositionMessage']; open = [int]($kind[0] -eq 9); state = $kind[1]; tone = $kind[2]; check = $(if ($kind[0] -ne 9) { '' } elseif ($odd) { 'Gilt für alle Namen darunter' } else { 'Unauffällig' }) }
      }
    }
  }
  Table 'revoked' {
    foreach ($e in @(Entries 21 @('RequestID', 'CommonName', 'SerialNumber', 'CertificateTemplate', 'Request.RequesterName', 'NotAfter', 'Request.RevokedWhen', 'Request.RevokedReason') @{ NotAfter = $now })) {
      $why = [int]$e['Request.RevokedReason']
      Row @{ id = [string]$e['SerialNumber']; title = $(if ($e['CommonName']) { $e['CommonName'] } else { $e['Request.RequesterName'] }); serial = (Serial $e['SerialNumber']); template = (Label ([string]$e['CertificateTemplate'])); at = $e['Request.RevokedWhen']; until = $e['NotAfter']; hold = [int]($why -eq 6)
        reason = $(switch ($why) { 1 { 'Schlüssel in falschen Händen' } 2 { 'Stelle nicht mehr vertrauenswürdig' } 3 { 'Gehört nicht mehr dazu' } 4 { 'Ersetzt' } 5 { 'Nicht mehr gebraucht' } 6 { 'Vorläufig gesperrt' } default { 'Ohne Angabe' } }) }
    }
  }
  if (-not $errors['templates']) {
    Table 'templates' {
      foreach ($t in $known) {
        $on = $t.name -in $offered; $j = Judge $t
        Row @{ id = $t.name; title = (Label $t.name); name = $t.name; on = [int]$on; offered = $(if ($on) { 'Ja' } else { 'Nein' }); purpose = $(if ($t.eku.Count) { @($t.eku | ForEach-Object { if ($uses[$_]) { $uses[$_] } else { $_ } }) } else { 'Alles' }); who = $t.who; issued = ([int]$count[$t.name] + $(if ($t.oid) { [int]$count[$t.oid] } else { 0 }))
          validity = $(if ($t.days -ge 700 -and $t.days % 365 -lt 3) { "$([math]::Round($t.days / 365)) Jahre" } elseif ($t.days -ge 360 -and $t.days -le 370) { '1 Jahr' } elseif ($t.days) { Days $t.days }); state = $j[0]; why = $j[2]
          # Nicht angebotene Vorlagen sind harmlos, solange sie niemand anbietet.
          tone = $(if ($on -or $j[1] -eq 'ok') { $j[1] } else { '' }) }
      }
    }
  }
  Table 'crls' {
    foreach ($f in @(Get-ChildItem -Path (Join-Path $env:SystemRoot 'System32/CertSrv/CertEnroll') -Filter '*.crl' -ErrorAction Stop)) {
      $t = @(Crl-Times ([IO.File]::ReadAllBytes($f.FullName))); $until = if ($t.Count -gt 1) { $t[1] }; $hours = if ($until) { ($until - $now).TotalHours } else { 0 }; $delta = $f.BaseName.EndsWith('+')
      Row @{ id = $f.Name; title = $f.BaseName; kind = $(if ($delta) { 'Nur Änderungen' } else { 'Vollständig' }); from = $t[0]; until = $until; path = $f.FullName; state = $(if (-not $until) { 'Ohne Ablauf' } elseif ($hours -lt 0) { 'Abgelaufen' } elseif ($hours -lt 48) { "Noch $([int][math]::Floor($hours)) Stunden" } else { 'Gültig' }); tone = $(if (-not $until) { '' } elseif ($hours -lt 0) { 'bad' } elseif ($hours -lt 48 -and -not $delta) { 'warn' } else { 'ok' }) }
    }
  }
}

function Publish { Tool @('-config', $config, '-CRL') 'Die Sperrliste ließ sich nicht veröffentlichen.' }
$ops['cert.revoke'] = {
  Each { if ($id -notmatch '^[0-9a-fA-F]+$') { throw 'Diese Seriennummer ist ungültig.' }; Tool @('-config', $config, '-revoke', $id, [string]$v.reason) 'Das Sperren ging nicht.' }
  if ((On 'publish') -and $failed.Count -lt $ids.Count) { Publish; Say 'Gesperrt, die Sperrliste ist neu veröffentlicht.' } else { Say 'Gesperrt.' }
}
$ops['cert.unrevoke'] = {
  Each { if ($id -notmatch '^[0-9a-fA-F]+$') { throw 'Diese Seriennummer ist ungültig.' }; Tool @('-config', $config, '-revoke', $id, '-1') 'Das Aufheben ging nicht.' }
  if ((On 'publish') -and $failed.Count -lt $ids.Count) { Publish }; Say 'Die Sperrung ist aufgehoben.'
}
$ops['request.issue'] = { Each { Tool @('-config', $config, '-resubmit', "$([int]$id)") 'Das Ausstellen ging nicht.' }; Say 'Ausgestellt.' }
$ops['request.deny'] = { Each { Tool @('-config', $config, '-deny', "$([int]$id)") 'Das Ablehnen ging nicht.' }; Say 'Abgelehnt.' }
$ops['template.offer'] = { Module 'ADCSAdministration' 'die Zertifizierungsstelle'; Each { Add-CATemplate -Name $id -Force }; Say 'Die Stelle bietet die Vorlage jetzt an.' }
$ops['template.remove'] = { Module 'ADCSAdministration' 'die Zertifizierungsstelle'; Each { Remove-CATemplate -Name $id -Force }; Say 'Die Stelle bietet die Vorlage nicht mehr an.' }
$ops['crl.publish'] = { Publish; Say 'Die Sperrliste ist neu veröffentlicht.' }
$ops['ca.cert'] = {
  $c = Get-Item -LiteralPath "Cert:\LocalMachine\My\$("$(@($conf.CACertHash)[-1])" -replace '[^0-9a-fA-F]', '')"
  $answer['Name'] = $c.Subject; $answer['Gültig bis'] = $c.NotAfter.ToString('dd.MM.yyyy'); $answer['Fingerabdruck'] = $c.Thumbprint; $answer['file'] = "$caName.cer"
  # RawData ist nur der öffentliche Teil.
  $answer['content'] = "-----BEGIN CERTIFICATE-----`n$([Convert]::ToBase64String($c.RawData, 'InsertLineBreaks').Replace("`r", ''))`n-----END CERTIFICATE-----`n"
}
