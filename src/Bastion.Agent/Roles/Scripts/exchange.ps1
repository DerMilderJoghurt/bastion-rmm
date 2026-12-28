# Exchange 2016, 2019 und SE. Die Befehle laufen auf dem Server selbst mit dem Konto SYSTEM, das Computerkonto ist Mitglied im „Exchange Trusted Subsystem“.
# Inhalte von Postfächern fragt das Skript nirgends ab.
$setup = Quiet { Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\ExchangeServer\v15\Setup' }
$root = $setup.MsiInstallPath
$me = $env:COMPUTERNAME
function connect {
  if (Get-Command Get-ExchangeServer -ErrorAction SilentlyContinue) { return }
  try { Add-PSSnapin Microsoft.Exchange.Management.PowerShell.SnapIn } catch { throw "Die Verwaltungsbefehle von Exchange ließen sich nicht laden. $(Why $_)" }
}
# Größen kommen als „1.5 GB (1,610,612,736 bytes)“, „Unlimited“ oder leer.
function size($x) { if ("$x" -match '\(([^()]*?)\s*[Bb]ytes\)') { [long]($matches[1] -replace '\D', '') } }

$volumes = $null
function volume([string]$path) {
  if ($null -eq $script:volumes) { $script:volumes = @(Quiet { Get-CimInstance Win32_Volume -Filter 'DriveType=3' | Where-Object { $_.Name -and $_.Name -notlike '\\?\*' } }) }
  $script:volumes | Where-Object { $_ -and $path.StartsWith($_.Name, [StringComparison]::OrdinalIgnoreCase) } | Sort-Object { $_.Name.Length } -Descending | Select-Object -First 1
}
function queueFolder {
  $path = Quiet { ([xml](Get-Content -LiteralPath (Join-Path $root 'Bin\EdgeTransport.exe.config'))).configuration.appSettings.add | Where-Object { $_.key -eq 'QueueDatabasePath' } | Select-Object -First 1 -ExpandProperty value }
  if ($path) { $path } else { Join-Path $root 'TransportRoles\data\Queue' }
}

$parts = [ordered]@{
  ServerWideOffline = 'Ganzer Server|Schaltet alle Komponenten auf einmal'; HubTransport = 'Transport|Verteilt Mails im Haus und nach außen'; FrontendTransport = 'Transport nach außen|Nimmt Mails aus dem Internet an'; Monitoring = 'Überwachung|Prüft Exchange laufend selbst'
  RecoveryActionsEnabled = 'Selbstheilung|Startet hängende Dienste neu'; OwaProxy = 'Outlook im Web|Postfach im Browser'; EcpProxy = 'Verwaltung im Browser|Exchange Admin Center'; EwsProxy = 'Webdienste|Kalender, Mac und andere Programme'; ActiveSyncProxy = 'ActiveSync|Handys und Tablets'
  MapiProxy = 'MAPI über HTTP|Outlook am PC'; RpcProxy = 'Outlook Anywhere|Älteres Outlook'; OabProxy = 'Adressbuch|Adressbuch für Outlook ohne Verbindung'; AutoDiscoverProxy = 'AutoDiscover|Richtet Outlook und Handys ein'; PushNotificationsProxy = 'Push-Meldungen|Meldungen an Apps'
  UMCallRouter = 'Telefonie|Anrufbeantworter, nur bis Exchange 2016'; EdgeTransport = 'Edge-Transport|Nur auf Edge-Servern'; HighAvailability = 'Hochverfügbarkeit|Schaltet Datenbanken zwischen Servern um'; SharedCache = 'Zwischenspeicher|Beschleunigt Zugriffe'
}
$requesters = @{ Maintenance = 'Wartung'; HealthAPI = 'Selbstheilung'; Functional = 'Exchange selbst, meist nach einem Update'; Sidelined = 'Ausgelagert'; Deployment = 'Installation' }

function readServer {
  $s = Get-ExchangeServer $me
  $states = @(Get-ServerComponentState $me)
  $exe = Quiet { Get-Item -LiteralPath (Join-Path $root 'Bin\ExSetup.exe') }
  $build = if ($exe) { $exe.VersionInfo.FileVersion } else { "$($setup.MsiProductMajor).$($setup.MsiProductMinor).$($setup.MsiBuildMajor).$($setup.MsiBuildMinor)" }
  $n = $build.Split('.') | ForEach-Object { [int]$_ }
  $name = if ($n[1] -eq 0) { 'Exchange 2013' } elseif ($n[1] -eq 1) { 'Exchange 2016' } elseif ($n[2] -ge 2562) { 'Exchange SE' } else { 'Exchange 2019' }
  $group = Quiet { [string](Get-MailboxServer $me).DatabaseAvailabilityGroup }
  $off = @($states | Where-Object { [string]$_.Component -in 'ServerWideOffline', 'HubTransport' -and [string]$_.State -ne 'Active' }).Count -gt 0
  $x = @{ id = $me; title = $me; product = "$name$(if ([string]$s.Edition) { " $($s.Edition)" })"; build = $build; role = ("$($s.ServerRole)" -replace 'Mailbox', 'Postfach'); mode = $(if ($group) { "Verfügbarkeitsgruppe $group" } else { 'Einzelner Server' }); maintenance = $off; can = $true
    state = $(if ($off) { 'Wartungsmodus' } else { 'In Betrieb' }); tone = $(if ($off) { 'warn' } else { 'ok' }) }
  if ($exe) { $x.updated = $exe.LastWriteTime }
  $x.address = Quiet { $u = @(Get-OwaVirtualDirectory -Server $me -ADPropertiesOnly | Where-Object { $_.ExternalUrl } | ForEach-Object { ([uri][string]$_.ExternalUrl).Host })[0]; if ($u) { $u } else { ([uri][string](Get-ClientAccessService $me).AutoDiscoverServiceInternalUri).Host } }
  $x.free = Quiet { (volume (queueFolder)).FreeSpace }
  $x.protection = Quiet {
    [void][Reflection.Assembly]::LoadFrom("$env:windir\System32\inetsrv\Microsoft.Web.Administration.dll")
    $m = New-Object Microsoft.Web.Administration.ServerManager
    $t = [int]$m.GetApplicationHostConfiguration().GetSection('system.webServer/security/authentication/windowsAuthentication', 'Default Web Site/EWS').GetChildElement('extendedProtection')['tokenChecking']
    @('Aus', 'Möglich, nicht erzwungen', 'Erzwungen')[$t]
  }
  try {
    $today = (Get-Date).Date
    $x.mailsIn = @(Get-MessageTrackingLog -Server $me -Start $today -EventId RECEIVE -ResultSize 50000 | Where-Object { [string]$_.Source -eq 'SMTP' }).Count
    $x.failed = @(Get-MessageTrackingLog -Server $me -Start $today -EventId FAIL -ResultSize 50000).Count
  } catch { $errors.mailsIn = Why $_ }
  $script:componentRows = foreach ($c in $states) {
    $key = [string]$c.Component; $active = [string]$c.State -eq 'Active'
    # Was Bastion nicht kennt, zählt nur, wenn es aus ist.
    if (-not $parts[$key] -and $active) { continue }
    $title, $text = $(if ($parts[$key]) { $parts[$key].Split('|') } else { $key, $null })
    $by = @($c.LocalStates | Where-Object { $_ -and [string]$_.State -ne 'Active' } | ForEach-Object { $r = [string]$_.Requester; if ($requesters[$r]) { $requesters[$r] } else { $r } } | Select-Object -Unique) -join ', '
    Row @{ id = $key; title = $title; text = $text; state = $(if ($active) { 'Aktiv' } elseif ([string]$c.State -eq 'Draining') { 'Wird geleert' } else { 'Aus' }); tone = $(if ($active) { 'ok' } elseif ($key -in 'ForwardSyncDaemon', 'ProvisioningRps', 'EdgeTransport', 'UMCallRouter') { 'outline' } else { 'bad' }); by = $(if (-not $active) { $by }) }
  }
  Row $x
}

$copyStates = @{ Healthy = 'In Ordnung'; Mounted = 'Aktiv'; Suspended = 'Angehalten'; FailedAndSuspended = 'Gescheitert und angehalten'; Failed = 'Gescheitert'; Seeding = 'Wird kopiert'; Dismounted = 'Getrennt'; DisconnectedAndHealthy = 'Ohne Verbindung'; Resynchronizing = 'Gleicht ab'; Initializing = 'Startet'; ServiceDown = 'Server nicht erreichbar' }
function readDatabases {
  $script:quota = @{}
  $counts = @{}; foreach ($g in @($script:mailboxes | Group-Object { [string]$_.Database })) { $counts[$g.Name] = $g.Count }
  foreach ($d in Get-MailboxDatabase -Server $me -Status) {
    $script:quota[$d.Name] = size $d.ProhibitSendQuota
    $path = [string]$d.EdbFilePath; $mounted = [bool]$d.Mounted
    $x = @{ id = [string]$d.Guid; title = $d.Name; path = $path; mounted = $mounted; can = $true; state = $(if ($mounted) { 'Eingebunden' } else { 'Getrennt' }); tone = $(if ($mounted) { 'ok' } else { 'bad' }); size = size $d.DatabaseSize; empty = size $d.AvailableNewMailboxSpace; mailboxes = [int]$counts[$d.Name]; circular = $d.CircularLoggingEnabled }
    $last = @(@{ at = $d.LastFullBackup; kind = 'Vollständig' + $(if ($d.SnapshotLastFullBackup) { ', als Abbild (VSS)' }) }, @{ at = $d.LastIncrementalBackup; kind = 'Nur Änderungen' }, @{ at = $d.LastCopyBackup; kind = 'Kopie' }) | Where-Object { $_.at } | Sort-Object { [datetime]$_.at } -Descending | Select-Object -First 1
    if ($d.BackupInProgress) { $x.backupKind = 'Läuft gerade' } elseif ($last) { $x.backupKind = $last.kind }
    if ($last) { $x.backup = [datetime]$last.at }
    $x.free = Quiet { (volume $path).FreeSpace }
    Quiet { $n = 0; $all = 0L; foreach ($f in (New-Object IO.DirectoryInfo ([string]$d.LogFolderPath)).EnumerateFiles('*.log')) { $n++; $all += $f.Length }; $x.logs = $n; $x.logSize = $all }
    if (@($d.DatabaseCopies).Count -gt 1) {
      $bad = $false
      $x.copies = @(Quiet { Get-MailboxDatabaseCopyStatus $d.Name } | Where-Object { $_ } | ForEach-Object { $t = [string]$_.Status; if ($t -notin 'Healthy', 'Mounted') { $bad = $true }; "$($_.MailboxServer): $(if ($copyStates[$t]) { $copyStates[$t] } else { $t })" + $(if ([int]$_.CopyQueueLength -gt 10) { ", $($_.CopyQueueLength) Protokolle fehlen noch" }) })
      if ($bad -and $mounted) { $x.state = 'Eine Kopie hat Probleme'; $x.tone = 'warn' }
    }
    Row $x
  }
}

$kinds = @{ UserMailbox = 'Benutzer'; SharedMailbox = 'Freigegeben'; RoomMailbox = 'Raum'; EquipmentMailbox = 'Gerät'; LinkedMailbox = 'Verknüpft'; DiscoveryMailbox = 'System'; GroupMailbox = 'Gruppe'; TeamMailbox = 'Team'; LegacyMailbox = 'Alt' }
function readMailboxes {
  $own = @(Get-AcceptedDomain | ForEach-Object { ([string]$_.DomainName).TrimStart('*', '.') })
  $stats = @{}; foreach ($t in Get-MailboxStatistics -Server $me) { $stats[[string]$t.MailboxGuid] = $t }
  foreach ($m in $script:mailboxes) {
    $t = $stats[[string]$m.ExchangeGuid]
    $limit = if ($m.UseDatabaseQuotaDefaults) { $script:quota[[string]$m.Database] } else { size $m.ProhibitSendQuota }
    $used = if ($t) { size $t.TotalItemSize }
    $x = @{ id = [string]$m.Guid; title = $m.DisplayName; mail = [string]$m.PrimarySmtpAddress; kind = $(if ($kinds[[string]$m.RecipientTypeDetails]) { $kinds[[string]$m.RecipientTypeDetails] } else { [string]$m.RecipientTypeDetails }); database = [string]$m.Database; size = $used; items = $t.ItemCount; last = $t.LastLogonTime; limit = $limit; limitGb = $(if (-not $m.UseDatabaseQuotaDefaults -and $limit) { [math]::Round($limit / 1GB) } else { 0 }); can = $true
      state = 'In Ordnung'; tone = 'ok'; archive = $(if ([string]$m.ArchiveState -eq 'Local') { 'Auf diesem Server' } elseif ([string]$m.ArchiveState -like 'Hosted*') { 'In der Cloud' }) }
    if ($limit -and $null -ne $used) {
      $x.used = [math]::Round(100 * $used / $limit, 1)
      if ($used -ge $limit) { $x.state = 'Voll, kann nichts senden'; $x.tone = 'bad' } elseif ($x.used -ge 90) { $x.state = 'Fast voll'; $x.tone = 'warn' }
    }
    $target = if ($m.ForwardingSmtpAddress) { ([string]$m.ForwardingSmtpAddress) -replace '^smtp:', '' } elseif ($m.ForwardingAddress) { ([string]$m.ForwardingAddress).Split('/')[-1] }
    if ($target) {
      $x.forward = $target + $(if ($m.DeliverToMailboxAndForward) { ' (bleibt auch hier)' })
      if ($target.Contains('@')) { $domain = $target.Split('@')[-1]; $x.outside = -not @($own | Where-Object { $domain -eq $_ -or $domain.EndsWith(".$_", [StringComparison]::OrdinalIgnoreCase) }).Count }
    }
    if (-not $t) { $x.state = 'Noch nie benutzt'; $x.tone = 'outline' }
    Row $x
  }
}

$queueStates = @{ Ready = @('Bereit', 'ok'); Active = @('Sendet', 'info'); Connecting = @('Verbindet', 'info'); Retry = @('Wartet auf neuen Versuch', 'bad'); Suspended = @('Angehalten', 'warn') }
$queueKinds = @{ DnsConnectorDelivery = 'Ins Internet'; SmartHostConnectorDelivery = 'Über einen Smarthost'; SmtpDeliveryToMailbox = 'In Postfächer'; MapiDelivery = 'In Postfächer'; ShadowRedundancy = 'Sicherheitskopien'; Undefined = 'Wird verteilt'; Unreachable = 'Kein Weg zum Ziel' }
function readQueues {
  foreach ($q in Get-Queue -Server $me -ResultSize 500) {
    $key = [string]$q.Identity; $kind = [string]$q.DeliveryType; $count = [int]$q.MessageCount; $state = [string]$q.Status
    $title = if ($key -like '*\Submission') { 'Eingang' } elseif ($key -like '*\Poison') { 'Verdächtige Mails' } elseif ($key -like '*\Unreachable') { 'Unzustellbar, kein Weg' } else { [string]$q.NextHopDomain }
    $x = @{ id = $key; title = $title; kind = $(if ($queueKinds[$kind]) { $queueKinds[$kind] } elseif ($kind -like 'SmtpRelay*') { 'Zu einem anderen Exchange' } else { $kind }); count = $count; next = $q.NextRetryTime; error = [string]$q.LastError; suspended = $state -eq 'Suspended'; retry = $state -eq 'Retry' -or $key -like '*\Unreachable'; can = $kind -ne 'ShadowRedundancy' }
    $x.state, $x.tone = $(if ($queueStates[$state]) { $queueStates[$state] } else { @($state, 'outline') })
    if ($count -gt 0 -and $kind -ne 'ShadowRedundancy') { $x.oldest = Quiet { @(Get-Message -Queue $key -ResultSize 1 -SortOrder '+DateReceived')[0].DateReceived } }
    if ($count -gt 0 -and $key -like '*\Poison') { $x.tone = 'bad' }
    Row $x
  }
}

function Read-Service {
  connect
  $script:componentRows = @(); $script:quota = @{}
  Table 'server' { readServer }
  if (-not $errors.server) { Table 'components' { $script:componentRows } } else { $errors.components = $errors.server }
  $script:mailboxes = $null
  try { $script:mailboxes = @(Get-Mailbox -Server $me -ResultSize Unlimited -WarningAction SilentlyContinue) } catch { $errors.mailboxes = Why $_ }
  Table 'databases' { readDatabases }
  if (-not $errors.mailboxes) { Table 'mailboxes' { readMailboxes } }
  Table 'queues' { readQueues }
}

function waiting { ($(Get-Queue -Server $me -ResultSize 500) | Where-Object { [string]$_.DeliveryType -ne 'ShadowRedundancy' -and [string]$_.Identity -notlike '*\Poison' } | Measure-Object MessageCount -Sum).Sum }
function inGroup { [bool](Quiet { [string](Get-MailboxServer $me).DatabaseAvailabilityGroup }) }

$ops['maintenance.on'] = {
  connect
  Set-ServerComponentState $me -Component HubTransport -State Draining -Requester Maintenance
  $left = 0
  for ($n = 0; $n -lt 24; $n++) { $left = [int](waiting); if ($left -eq 0) { break }; Start-Sleep -Seconds 5 }
  if (inGroup) {
    Suspend-ClusterNode $me | Out-Null
    Set-MailboxServer $me -DatabaseCopyActivationDisabledAndMoveNow $true
    Set-MailboxServer $me -DatabaseCopyAutoActivationPolicy Blocked
  }
  Set-ServerComponentState $me -Component ServerWideOffline -State Inactive -Requester Maintenance
  Say $(if ($left) { "Der Wartungsmodus ist an. In den Warteschlangen liegen noch $left Mails, sie gehen nach der Wartung weiter." } else { 'Der Wartungsmodus ist an, die Warteschlangen sind leer.' })
}
$ops['maintenance.off'] = {
  connect
  Set-ServerComponentState $me -Component ServerWideOffline -State Active -Requester Maintenance
  if (inGroup) {
    Resume-ClusterNode $me | Out-Null
    Set-MailboxServer $me -DatabaseCopyActivationDisabledAndMoveNow $false
    Set-MailboxServer $me -DatabaseCopyAutoActivationPolicy Unrestricted
  }
  Set-ServerComponentState $me -Component HubTransport -State Active -Requester Maintenance
  # Nimmt den Transport sonst erst nach einigen Minuten wieder auf.
  Restart-Service MSExchangeTransport, MSExchangeFrontEndTransport -WarningAction SilentlyContinue
  $still = @(Get-ServerComponentState $me | Where-Object { [string]$_.Component -in 'ServerWideOffline', 'HubTransport', 'FrontendTransport' -and [string]$_.State -ne 'Active' } | ForEach-Object { [string]$_.Component })
  if ($still.Count) { throw "Noch nicht aktiv: $($still -join ', '). Etwas anderes als Bastion hält sie an, siehe ‹Komponenten›." }
  Say 'Der Wartungsmodus ist aus, der Server arbeitet wieder.'
}
$ops['db.mount'] = { connect; Each { Mount-Database ([guid]$id).ToString() -Confirm:$false }; Say 'Eingebunden.' }
$ops['db.dismount'] = { connect; Each { Dismount-Database ([guid]$id).ToString() -Confirm:$false }; Say 'Getrennt.' }
$ops['mailbox.quota'] = {
  connect
  $gb = [int]$v.gb
  Each {
    $box = ([guid]$id).ToString()
    if ($gb -eq 0) { Set-Mailbox $box -UseDatabaseQuotaDefaults $true -WarningAction SilentlyContinue }
    else { Set-Mailbox $box -UseDatabaseQuotaDefaults $false -IssueWarningQuota "$([math]::Floor($gb * 921.6))MB" -ProhibitSendQuota "$($gb * 1024)MB" -ProhibitSendReceiveQuota "$([math]::Floor($gb * 1126.4))MB" -WarningAction SilentlyContinue }
  }
  Say $(if ($gb) { "Die Grenze ist jetzt $gb GB. Exchange übernimmt sie nach bis zu zwei Stunden." } else { 'Es gilt wieder die Grenze der Datenbank.' })
}
$ops['queue.retry'] = { connect; Each { Retry-Queue $id -Confirm:$false }; Start-Sleep -Seconds 2; Say 'Exchange versucht es gerade noch einmal.' }
$ops['queue.suspend'] = { connect; Each { Suspend-Queue $id -Confirm:$false }; Say 'Angehalten.' }
$ops['queue.resume'] = { connect; Each { Resume-Queue $id -Confirm:$false }; Say 'Die Warteschlange läuft wieder.' }

function short($list) { $all = @($list | ForEach-Object { [string]$_ } | Where-Object { $_ }); if ($all.Count -gt 5) { ($all[0..4] -join "`n") + "`nund $($all.Count - 5) weitere" } else { $all -join "`n" } }
$ops['queue.mails'] = {
  connect
  $script:rows = @(Get-Message -Queue $ids[0] -ResultSize 200 -IncludeRecipientInfo | ForEach-Object { Row @{ title = $_.DateReceived; from = [string]$_.FromAddress; to = short @($_.Recipients | ForEach-Object { ([string]$_).Split(';')[0] }); subject = $_.Subject; size = size $_.Size; error = [string]$_.LastError } })
  Say $(if ($rows.Count) { 'In dieser Warteschlange warten:' } else { 'Hier wartet keine Mail mehr.' })
}
$ops['mail.trace'] = {
  connect
  $ask = @{ Server = $me; Start = (Get-Date).AddHours(-[int]$v.hours); ResultSize = 20000 }
  # Exchange sucht nur ganze Adressen. Nach einer Domäne filtert das Skript selbst.
  if ($v.from -and -not ([string]$v.from).StartsWith('@')) { $ask.Sender = [string]$v.from }
  if ($v.to -and -not ([string]$v.to).StartsWith('@')) { $ask.Recipients = [string]$v.to }
  if ($v.subject) { $ask.MessageSubject = [string]$v.subject }
  $mails = [ordered]@{}; $all = 0
  foreach ($e in Get-MessageTrackingLog @ask) {
    $all++
    if ([string]$e.Source -in 'STOREDRIVER' -and [string]$e.EventId -in 'SUBMIT', 'NOTIFYMAPI') { continue }
    if ($v.from -and ([string]$v.from).StartsWith('@') -and -not ([string]$e.Sender).EndsWith([string]$v.from, [StringComparison]::OrdinalIgnoreCase)) { continue }
    if ($v.to -and ([string]$v.to).StartsWith('@') -and -not @($e.Recipients | Where-Object { ([string]$_).EndsWith([string]$v.to, [StringComparison]::OrdinalIgnoreCase) }).Count) { continue }
    $key = [string]$e.MessageId; if (-not $key) { continue }
    if (-not $mails.Contains($key)) { $mails[$key] = @{ first = $e.Timestamp; from = [string]$e.Sender; subject = $e.MessageSubject; to = New-Object Collections.ArrayList; way = New-Object Collections.ArrayList; size = $e.TotalBytes; ok = $false; fail = $false; wait = $false } }
    $m = $mails[$key]
    foreach ($r in $e.Recipients) { if ($r -and -not $m.to.Contains([string]$r)) { [void]$m.to.Add([string]$r) } }
    $at = $e.Timestamp.ToString('HH:mm:ss')
    $status = (@($e.RecipientStatus) | ForEach-Object { [string]$_ } | Where-Object { $_ } | Select-Object -First 1) -replace '^.*LED=([^}\]]+).*$', '$1'
    switch ([string]$e.EventId) {
      'RECEIVE' { if ([string]$e.Source -eq 'SMTP') { [void]$m.way.Add("$at Angenommen von $(if ($e.ClientHostname) { $e.ClientHostname } else { $e.ClientIp })") } }
      'DELIVER' { $m.ok = $true; [void]$m.way.Add("$at Im Postfach") }
      'SEND' { if ([string]$e.Source -eq 'SMTP') { $m.ok = $true; [void]$m.way.Add("$at Übergeben an $(if ($e.ServerHostname) { $e.ServerHostname } else { $e.ServerIp })") } }
      'FAIL' { $m.fail = $true; [void]$m.way.Add("$at Abgewiesen$(if ($status) { ": $status" })") }
      'DEFER' { $m.wait = $true; [void]$m.way.Add("$at Zurückgestellt$(if ($status) { ": $status" })") }
      'EXPAND' { [void]$m.way.Add("$at Verteiler aufgelöst: $($e.RelatedRecipientAddress)") }
      'REDIRECT' { [void]$m.way.Add("$at Umgeleitet an $(short $e.Recipients)") }
    }
  }
  $script:rows = @($mails.Values | Sort-Object { $_.first } -Descending | Select-Object -First 500 | ForEach-Object {
    $state = if ($_.fail) { 'Abgewiesen', 'bad' } elseif ($_.ok) { 'Zugestellt', 'ok' } elseif ($_.wait) { 'Wartet', 'warn' } else { 'Unterwegs', 'info' }
    Row @{ title = $_.first; from = $_.from; to = short $_.to; subject = $_.subject; state = $state[0]; tone = $state[1]; way = short $_.way; size = $_.size } })
  Say $(if (-not $mails.Count) { 'Keine Mail gefunden, die dazu passt.' } elseif ($mails.Count -gt 500) { "$($mails.Count) Mails gefunden, die neuesten 500 stehen hier." } elseif ($mails.Count -eq 1) { 'Eine Mail gefunden.' } else { "$($mails.Count) Mails gefunden." })
  if ($all -ge 20000) { Say 'Es gibt noch mehr. Grenze die Suche ein, um alles zu sehen.' }
}
