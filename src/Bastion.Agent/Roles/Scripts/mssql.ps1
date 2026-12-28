# SQL Server ab 2012. Der Agent meldet sich mit dem Konto SYSTEM an. Was es im SQL Server nicht darf, fehlt im Stand, dann kommt nur, was
# Registrierung, Dienste und Dateien sagen. Namen aus dem Auftrag gelangen nur als Parameter oder über quoteName in einen Befehl.
$years = @{ '17' = '2025'; '16' = '2022'; '15' = '2019'; '14' = '2017'; '13' = '2016'; '12' = '2014'; '11' = '2012'; '10' = '2008' }
$base = 'HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server'

function instances {
  $names = Get-Item "$base\Instance Names\SQL" -ErrorAction SilentlyContinue
  if (-not $names) { return }
  foreach ($name in $names.GetValueNames()) {
    $id = $names.GetValue($name)
    $setup = Get-ItemProperty "$base\$id\Setup" -ErrorAction SilentlyContinue
    $server = Get-ItemProperty "$base\$id\MSSQLServer" -ErrorAction SilentlyContinue
    $net = Get-ItemProperty "$base\$id\MSSQLServer\SuperSocketNetLib" -ErrorAction SilentlyContinue
    $tcp = Get-ItemProperty "$base\$id\MSSQLServer\SuperSocketNetLib\Tcp\IPAll" -ErrorAction SilentlyContinue
    $default = $name -eq 'MSSQLSERVER'
    $service = Get-Service $(if ($default) { 'MSSQLSERVER' } else { 'MSSQL$' + $name }) -ErrorAction SilentlyContinue
    $agent = Get-Service $(if ($default) { 'SQLSERVERAGENT' } else { 'SQLAgent$' + $name }) -ErrorAction SilentlyContinue
    $version = "$(if ($setup.PatchLevel) { $setup.PatchLevel } else { $setup.Version })"
    $data = "$($server.DefaultData)"; if (-not $data -and $setup.SQLDataRoot) { $data = "$($setup.SQLDataRoot)\DATA" }
    [pscustomobject]@{
      id = $name; title = $(if ($default) { $env:COMPUTERNAME } else { "$env:COMPUTERNAME\$name" }); source = $(if ($default) { '.' } else { ".\$name" }); version = $version; edition = "$($setup.Edition)"
      running = "$($service.Status)" -eq 'Running'; agent = "$($agent.Status)" -eq 'Running'; hasAgent = $null -ne $agent; account = $(if ($default) { 'NT SERVICE\MSSQLSERVER' } else { 'NT SERVICE\MSSQL$' + $name })
      backupDir = "$($server.BackupDirectory)"; data = $data; port = "$(if ($tcp.TcpPort) { $tcp.TcpPort } else { $tcp.TcpDynamicPorts })"; encrypted = "$($net.ForceEncryption)" -eq '1'
    }
  }
}

# Hängt eine Zeile an eine Tabelle an.
function Open([string[]]$names) { foreach ($n in $names) { if (-not $tables.ContainsKey($n)) { $tables[$n] = New-Object Collections.ArrayList } } }
function Put([string]$name, [hashtable]$values) {
  Open $name
  if ($tables[$name].Count -ge $limit) { $cut[$name] = [math]::Max($limit, [int]$cut[$name]) + 1; return }
  [void]$tables[$name].Add((Row $values))
}

function connect($i, $user, $password) {
  $b = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
  $b['Data Source'] = $i.source; $b['Connect Timeout'] = 10; $b['Application Name'] = 'Bastion RMM'; $b['TrustServerCertificate'] = $true; $b['Pooling'] = $false
  if ($user) { $b['User ID'] = $user; $b['Password'] = $password } else { $b['Integrated Security'] = $true }
  $c = New-Object System.Data.SqlClient.SqlConnection $b.ConnectionString
  $c.Open()
  $c
}

function command($c, [string]$sql, [hashtable]$with, [int]$seconds) {
  $q = $c.CreateCommand(); $q.CommandText = $sql; $q.CommandTimeout = $seconds
  if ($with) { foreach ($k in $with.Keys) { [void]$q.Parameters.AddWithValue("@$k", $with[$k]) } }
  $q
}
function ask($c, [string]$sql, [hashtable]$with = $null, [int]$seconds = 40) {
  $r = (command $c $sql $with $seconds).ExecuteReader()
  try {
    while ($r.Read()) {
      $x = [ordered]@{}
      for ($n = 0; $n -lt $r.FieldCount; $n++) { $x[$r.GetName($n)] = $(if ($r.IsDBNull($n)) { $null } else { $r.GetValue($n) }) }
      [pscustomobject]$x
    }
  } finally { $r.Close() }
}
function Exec($c, [string]$sql, [hashtable]$with = $null, [int]$seconds = 60) { [void](command $c $sql $with $seconds).ExecuteNonQuery() }
function quoteName([string]$name) { '[' + $name.Replace(']', ']]') + ']' }
function quoteText([string]$text) { "N'" + $text.Replace("'", "''") + "'" }

# Aus Fehlern vom SQL Server wird ein Satz, mit dem man etwas anfangen kann.
function SqlWhy($err) {
  $e = $err.Exception
  while ($e -and $e -isnot [System.Data.SqlClient.SqlException]) { $e = $e.InnerException }
  if (-not $e) { return Why $err }
  $all = @($e.Errors | ForEach-Object { $_.Number })
  $text = (@($e.Errors | Where-Object { $_.Number -notin 3013, 3014 } | Select-Object -First 3 | ForEach-Object { $_.Message.Trim() }) -join ' ')
  if ($text -match '(?:Betriebssystemfehler|perating system error) (\d+)') {
    switch ($matches[1]) {
      '112' { return 'Der Datenträger am Ziel ist voll. Schaff dort Platz oder wähle ein anderes Ziel.' }
      '5' { return 'Der SQL Server darf in diesen Ordner nicht schreiben. Sein Dienstkonto braucht dort das Recht „Ändern“.' }
      '3' { return 'Den Zielordner gibt es nicht. Bei einem Netzwerkpfad muss auch das Dienstkonto vom SQL Server hinkommen.' }
      '53' { return 'Der andere Server ist nicht erreichbar.' }
    }
  }
  if ($all -contains 18456 -or $all -contains 4060) { return 'Der SQL Server lehnt die Anmeldung ab. Benutzer oder Kennwort stimmen nicht, oder das Konto darf dort nicht hinein.' }
  if (@($all | Where-Object { $_ -in 229, 262, 297, 300, 916, 15247 }).Count -gt 0) { return 'Dafür fehlt Bastion im SQL Server das Recht. Richte den Zugriff mit „Ansehen und bedienen“ ein.' }
  if ($all -contains -2) { return 'Der SQL Server hat nicht rechtzeitig geantwortet.' }
  if ($text.Length -gt 400) { $text = $text.Substring(0, 400) + ' …' }
  "Der SQL Server meldet: $text"
}

# Name des Systemkontos in der Sprache des Servers, zum Beispiel NT-AUTORITÄT\SYSTEM.
function systemName { (New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-18').Translate([System.Security.Principal.NTAccount]).Value }

# Der Befehl, der Bastion den Zugriff gibt. Ihn führt Bastion einmal mit einem fremden Konto aus, oder jemand im Management Studio.
function grantText([string]$name, [string]$level) {
  $q = quoteName $name; $t = quoteText $name
  $lines = @(
    'USE [master];'
    "IF SUSER_ID($t) IS NULL CREATE LOGIN $q FROM WINDOWS;"
    "GRANT VIEW SERVER STATE TO $q;"
    "GRANT VIEW ANY DEFINITION TO $q;"
    'USE [msdb];'
    "IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE sid = SUSER_SID($t)) CREATE USER $q FOR LOGIN $q;"
    "IF EXISTS (SELECT 1 FROM sys.database_principals WHERE sid = SUSER_SID($t) AND name = $t)"
    'BEGIN'
  )
  foreach ($x in 'backupset', 'backupmediafamily', 'sysjobs', 'sysjobhistory', 'sysjobactivity', 'syssessions', 'sysjobschedules', 'sysschedules', 'syscategories') { $lines += "  GRANT SELECT ON dbo.$x TO $q;" }
  $lines += 'END;', 'USE [master];'
  if ($level -eq 'manage') { $lines += "ALTER SERVER ROLE [sysadmin] ADD MEMBER $q;" }
  $lines -join "`r`n"
}

function gb($bytes) { [math]::Round($bytes / 1GB, 1).ToString([Globalization.CultureInfo]::GetCultureInfo('de-DE')) }
function mb($bytes) { if ($bytes -ge 1GB) { "$(gb $bytes) GB" } else { "$([math]::Round($bytes / 1MB)) MB" } }

$states = @{ ONLINE = 'Online'; OFFLINE = 'Offline'; RESTORING = 'Wird wiederhergestellt'; RECOVERING = 'Wird gestartet'; RECOVERY_PENDING = 'Startet nicht'; SUSPECT = 'Beschädigt'; EMERGENCY = 'Notbetrieb' }
$models = @{ FULL = 'Vollständig protokolliert'; SIMPLE = 'Einfach protokolliert'; BULK_LOGGED = 'Massenprotokolliert' }
$waits = @{ LOG_BACKUP = 'Sicherung des Protokolls'; ACTIVE_TRANSACTION = 'Eine offene Transaktion'; REPLICATION = 'Replikation'; AVAILABILITY_REPLICA = 'Partner in der Verfügbarkeitsgruppe'; ACTIVE_BACKUP_OR_RESTORE = 'Laufende Sicherung'; DATABASE_MIRRORING = 'Spiegelung' }

function readInstance($i) {
  $major = $i.version.Split('.')[0]
  $me = @{ id = $i.id; title = $i.title; product = "SQL Server $($years[$major]) $($i.edition)".Trim(); build = $i.version; port = $i.port; run = $i.running; agent = $i.agent; access = 'none'; can = 0; backupDir = $i.backupDir; express = $i.edition -like '*Express*'
    agentText = $(if (-not $i.hasAgent -or $i.edition -like '*Express*') { 'Gibt es in dieser Ausgabe nicht' } elseif ($i.agent) { 'Läuft' } else { 'Gestoppt' }) }
  if ($i.backupDir -match '^[A-Za-z]:') { $me.free = (Get-PSDrive $i.backupDir.Substring(0, 1) -ErrorAction SilentlyContinue).Free }
  if (-not $i.running) { $me.state = 'Gestoppt'; $me.tone = 'bad'; Put 'instances' $me; return }
  $me.state = 'Läuft'; $me.tone = 'ok'
  $c = $null
  try {
    $c = connect $i
    $s = ask $c "SELECT SUSER_SNAME() AS me, IS_SRVROLEMEMBER('sysadmin') AS admin, HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE') AS state, HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW ANY DEFINITION') AS def,
      CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(60)) AS version, CAST(SERVERPROPERTY('Edition') AS nvarchar(120)) AS edition, CAST(SERVERPROPERTY('EngineEdition') AS int) AS engine, CAST(SERVERPROPERTY('ProductUpdateLevel') AS nvarchar(40)) AS cu,
      CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int) AS windowsOnly, CAST(SERVERPROPERTY('IsHadrEnabled') AS int) AS hadr, CAST(SERVERPROPERTY('IsClustered') AS int) AS [clustered]"
  } catch {
    $me.accessText = 'Kein Zugriff'; $me.note = SqlWhy $_; Put 'instances' $me
    if ($c) { $c.Close() }
    fromFiles $i 'Der SQL Server lässt Bastion noch nicht hinein.'
    return
  }
  $can = $s.admin -eq 1; $see = $can -or ($s.state -eq 1 -and $s.def -eq 1)
  $me.build = $s.version; $me.account = $s.me; $me.can = $can; $me.express = $s.engine -eq 4
  $me.product = ("SQL Server $($years[$s.version.Split('.')[0]]) $($s.edition -replace ' \(64-bit\)', '')" + $(if ($s.cu) { ", $($s.cu)" })).Replace(' Edition', '')
  $me.login = $(if ($s.windowsOnly -eq 1) { 'Nur Windows' } else { 'Windows und SQL-Konten' })
  $me.cluster = $(if ($s.hadr -eq 1) { 'Verfügbarkeitsgruppen' } elseif ($s.clustered -eq 1) { 'Failover-Cluster' } else { 'Nicht eingerichtet' })
  if (-not $see) {
    $me.accessText = 'Kein Zugriff'; Put 'instances' $me; $c.Close()
    fromFiles $i 'Der SQL Server lässt Bastion noch nicht hinein.'
    return
  }
  $me.access = $(if ($can) { 'manage' } else { 'view' }); $me.accessText = $(if ($can) { 'Ansehen und bedienen' } else { 'Nur ansehen' })
  $row = $null
  try {
    $h = ask $c "SELECT o.sqlserver_start_time AS started, o.committed_kb AS used, (SELECT CAST(value_in_use AS bigint) FROM sys.configurations WHERE name = 'max server memory (MB)') AS most, o.physical_memory_kb AS total, (SELECT TOP 1 is_disabled FROM sys.sql_logins WHERE sid = 0x01) AS sa FROM sys.dm_os_sys_info o"
    $me.started = $h.started
    $me.memory = "$(gb ($h.used * 1KB)) GB" + $(if ($h.most -lt 2147483647) { " von höchstens $(gb ($h.most * 1MB)) GB" } else { ', ohne Grenze' })
    if ($null -ne $h.sa) { $me.sa = $(if ($h.sa) { 'Ausgeschaltet' } else { 'An' }) }
    if (-not $me.port) { $me.port = (ask $c "SELECT TOP 1 port FROM sys.dm_tcp_listener_states WHERE type = 0 AND is_ipv4 = 1 ORDER BY listener_id").port }
  } catch { $me.note = SqlWhy $_ }
  Put 'instances' $me
  try { readDatabases $c $i $can } catch { $errors['databases'] = SqlWhy $_ }
  try { readJobs $c $i $can } catch { $errors['jobs'] = SqlWhy $_ }
  try { readSessions $c $i $can } catch { $errors['sessions'] = SqlWhy $_ }
  try { readSettings $c $i $can $h $s } catch { $errors['settings'] = SqlWhy $_ }
  $c.Close()
}

# Ohne Zugriff: Name und Größe aus dem Datenordner.
function fromFiles($i, [string]$why) {
  $errors['jobs'] = $why; $errors['sessions'] = $why; $errors['settings'] = $why
  if (-not $i.data) { return }
  foreach ($f in Get-ChildItem $i.data -Filter *.mdf -ErrorAction SilentlyContinue) {
    if ($f.BaseName -in 'master', 'model', 'tempdb', 'MSDBData', 'model_replicatedmaster', 'model_msdbdata') { continue }
    $log = (Get-ChildItem $i.data -Filter "$($f.BaseName)*.ldf" -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
    Put 'databases' @{ id = "$($i.id)|$($f.BaseName)"; instance = $i.id; title = $f.BaseName; model = 'Aus den Dateien'; size = $f.Length + $log; logSize = $log; path = $f.FullName; can = 0; kind = 'Eigene'; locked = $why }
  }
}

function readDatabases($c, $i, $can) {
  $files = @{}
  foreach ($f in ask $c 'SELECT database_id AS id, type, CAST(size AS bigint) * 8192 AS size, physical_name AS path FROM sys.master_files') {
    if (-not $files[$f.id]) { $files[$f.id] = @{ all = 0; log = 0; path = @() } }
    $files[$f.id].all += $f.size; $files[$f.id].path += $f.path
    if ($f.type -eq 1) { $files[$f.id].log += $f.size }
  }
  $log = @{}; foreach ($x in ask $c "SELECT RTRIM(instance_name) AS name, cntr_value AS value FROM sys.dm_os_performance_counters WHERE counter_name = 'Percent Log Used'") { $log[$x.name] = $x.value }
  $users = @{}; foreach ($x in ask $c 'SELECT database_id AS id, COUNT(*) AS n FROM sys.dm_exec_sessions WHERE is_user_process = 1 GROUP BY database_id') { $users[[int]$x.id] = $x.n }
  $last = @{}
  try {
    foreach ($x in ask $c "SELECT b.name, b.type, b.finish, b.copy, b.snap, b.device FROM (SELECT s.database_name AS name, s.type, s.backup_finish_date AS finish, s.is_copy_only AS copy, s.is_snapshot AS snap, (SELECT MAX(m.device_type) FROM msdb.dbo.backupmediafamily m WHERE m.media_set_id = s.media_set_id) AS device,
      ROW_NUMBER() OVER (PARTITION BY s.database_name, CASE WHEN s.type = 'L' THEN 'L' ELSE 'D' END ORDER BY s.backup_finish_date DESC) AS n FROM msdb.dbo.backupset s WHERE s.server_name = @@SERVERNAME OR s.server_name IS NULL) b WHERE b.n = 1") { $last["$($x.name)|$(if ($x.type -eq 'L') { 'L' } else { 'D' })"] = $x }
  } catch { $errors['backup'] = SqlWhy $_ }
  foreach ($d in ask $c "SELECT d.database_id AS id, d.name, d.state_desc AS state, d.recovery_model_desc AS model, d.compatibility_level AS compat, d.collation_name AS collation, d.create_date AS created, SUSER_SNAME(d.owner_sid) AS owner, d.log_reuse_wait_desc AS wait, d.is_read_only AS ro, d.source_database_id AS snap,
      CASE WHEN d.state = 0 THEN DATABASEPROPERTYEX(d.name, 'LastGoodCheckDbTime') END AS checked, CAST(SERVERPROPERTY('ProductMajorVersion') AS int) AS major FROM sys.databases d WHERE d.name <> 'tempdb' ORDER BY d.name") {
    if ($d.snap) { continue }
    $f = $files[$d.id]; $system = $d.id -le 4; $online = $d.state -eq 'ONLINE'
    $b = $last["$($d.name)|D"]; $l = $last["$($d.name)|L"]
    $x = @{ id = "$($i.id)|$($d.name)"; instance = $i.id; title = $d.name; model = $(if ($d.ro) { "$($models[$d.model]), schreibgeschützt" } else { $models[$d.model] }); size = $f.all; logSize = $f.log; path = $f.path; owner = $d.owner; created = $d.created; compat = "$($d.compat)"; collation = $d.collation
      online = $online; system = $system; kind = $(if ($system) { 'System' } else { 'Eigene' }); full = $d.model -ne 'SIMPLE'; can = $can; users = [int]$users[[int]$d.id]; backupDir = $i.backupDir; state = $states[$d.state]; tone = $(if ($online) { 'ok' } elseif ($d.state -in 'RESTORING', 'RECOVERING') { 'warn' } else { 'bad' }) }
    if ($online -and $log.ContainsKey($d.name)) { $x.log = $log[$d.name] }
    if ($waits[$d.wait]) { $x.wait = $waits[$d.wait] }
    if ($b) {
      $x.backup = $b.finish
      $x.backupBy = $(if ($b.type -eq 'I') { 'Nur Änderungen' } else { 'Vollständig' }) + $(if ($b.snap) { ', als Abbild (VSS)' } elseif ($b.device -eq 7) { ', durch ein anderes Programm' } elseif ($b.copy) { ', Kopie' })
    }
    if ($l -and $d.model -ne 'SIMPLE') { $x.logBackup = $l.finish }
    if ($d.checked -is [datetime] -and $d.checked.Year -gt 1980) { $x.check = $d.checked } elseif ($d.checked -is [datetime]) { $x.neverChecked = 1 }
    Put 'databases' $x
  }
}

function sqlTime([int]$day, [int]$time) {
  if ($day -lt 19900101) { return }
  try { [datetime]::ParseExact(('{0:00000000}{1:000000}' -f $day, $time), 'yyyyMMddHHmmss', [Globalization.CultureInfo]::InvariantCulture) } catch { }
}
# Dauer eines Laufs steht als Zahl HHMMSS da.
function runSeconds([int]$d) { [math]::Floor($d / 10000) * 3600 + [math]::Floor($d / 100) % 100 * 60 + $d % 100 }

function scheduleText($x) {
  if (-not $x.on) { return 'Zeitplan aus' }
  $at = '{0:00}:{1:00}' -f [math]::Floor($x.start / 10000), ([math]::Floor($x.start / 100) % 100)
  $time = "um $at"
  if ($x.sub -ne 1 -and $x.sub -ne 0) {
    $one = @{ 2 = 'Jede Sekunde'; 4 = 'Jede Minute'; 8 = 'Jede Stunde' }[[int]$x.sub]; $many = @{ 2 = 'Sekunden'; 4 = 'Minuten'; 8 = 'Stunden' }[[int]$x.sub]
    $time = $(if ($x.every -eq 1) { $one } else { "Alle $($x.every) $many" }) + $(if ($x.start -gt 0) { " ab $at" })
  }
  switch ([int]$x.type) {
    1 { "Einmal $time" }
    4 { if ($x.sub -notin 0, 1) { $time } elseif ($x.interval -eq 1) { "Täglich $time" } else { "Alle $($x.interval) Tage $time" } }
    8 {
      $names = @(); $n = 1; foreach ($d in 'Sonntags', 'Montags', 'Dienstags', 'Mittwochs', 'Donnerstags', 'Freitags', 'Samstags') { if ($x.interval -band $n) { $names += $d }; $n *= 2 }
      ($names -join ', ') + $(if ($x.recur -gt 1) { ", alle $($x.recur) Wochen" }) + ", $time"
    }
    16 { "Monatlich am $($x.interval). $time" }
    32 { "Monatlich an einem bestimmten Wochentag $time" }
    64 { 'Beim Start vom SQL Server-Agent' }
    128 { 'Wenn der Server ruht' }
  }
}

function readJobs($c, $i, $can) {
  if ($i.edition -like '*Express*') { Open 'jobs'; return }
  $plans = @{}
  foreach ($x in ask $c 'SELECT j.job_id AS id, s.enabled AS [on], s.freq_type AS type, s.freq_interval AS interval, s.freq_subday_type AS sub, s.freq_subday_interval AS every, s.freq_recurrence_factor AS recur, s.active_start_time AS start FROM msdb.dbo.sysjobschedules j JOIN msdb.dbo.sysschedules s ON s.schedule_id = j.schedule_id') {
    $k = "$($x.id)"; if (-not $plans[$k]) { $plans[$k] = @() }; $plans[$k] += scheduleText $x
  }
  Open 'jobs'
  foreach ($j in ask $c "SELECT j.job_id AS id, j.name, j.enabled AS [on], c.name AS category, SUSER_SNAME(j.owner_sid) AS owner, h.run_status AS result, h.run_date AS day, h.run_time AS time, h.run_duration AS lasted, a.start_execution_date AS began, a.stop_execution_date AS ended, a.next_scheduled_run_date AS next, a.last_executed_step_id AS step,
      (SELECT COUNT(*) FROM msdb.dbo.sysjobhistory f WHERE f.job_id = j.job_id AND f.step_id = 0 AND f.run_status = 0 AND f.instance_id > ISNULL((SELECT MAX(g.instance_id) FROM msdb.dbo.sysjobhistory g WHERE g.job_id = j.job_id AND g.step_id = 0 AND g.run_status = 1), 0)) AS fails
      FROM msdb.dbo.sysjobs j LEFT JOIN msdb.dbo.syscategories c ON c.category_id = j.category_id LEFT JOIN msdb.dbo.sysjobhistory h ON h.instance_id = (SELECT MAX(x.instance_id) FROM msdb.dbo.sysjobhistory x WHERE x.job_id = j.job_id AND x.step_id = 0)
      LEFT JOIN msdb.dbo.sysjobactivity a ON a.job_id = j.job_id AND a.session_id = (SELECT MAX(session_id) FROM msdb.dbo.syssessions) ORDER BY j.name") {
    $running = $i.agent -and $j.began -and -not $j.ended
    $x = @{ id = "$($i.id)|$($j.id)"; instance = $i.id; title = $j.name; category = $(if ("$($j.category)" -match '^\[') { '' } else { $j.category }); enabled = $j.on -eq 1; on = $(if ($j.on -eq 1) { 'An' } else { 'Aus' }); running = $running; can = $can; owner = $j.owner; fails = $j.fails; schedule = $(if ($plans["$($j.id)"]) { @($plans["$($j.id)"]) -join "`n" } else { 'Nur von Hand' })
      last = sqlTime $j.day $j.time; next = $(if ($j.on -eq 1) { $j.next }); result = $j.result }
    if ($null -ne $j.lasted) { $x.duration = Span ([timespan]::FromSeconds((runSeconds $j.lasted))) }
    if ($running) { $x.state = 'Läuft seit ' + (Span ((Get-Date) - $j.began)); $x.tone = 'info'; $x.last = $j.began }
    elseif ($null -eq $j.result) { $x.state = 'Noch nie gelaufen'; $x.tone = 'outline' }
    elseif ($j.result -eq 1) { $x.state = 'Erfolgreich'; $x.tone = 'ok' }
    elseif ($j.result -eq 3) { $x.state = 'Abgebrochen'; $x.tone = 'warn' }
    else {
      $x.state = 'Fehlgeschlagen'; $x.tone = 'bad'
      $m = ask $c 'SELECT TOP 1 step_id AS step, step_name AS name, message FROM msdb.dbo.sysjobhistory WHERE job_id = @id AND run_status = 0 AND step_id > 0 ORDER BY instance_id DESC' @{ id = $j.id }
      if ($m) { $x.step = Quoted "$($m.step), ‹$($m.name)›"; $x.message = $m.message }
    }
    Put 'jobs' $x
  }
}

function readSessions($c, $i, $can) {
  Open 'sessions'
  $list = @(ask $c "SELECT s.session_id AS id, s.login_time AS login, s.host_name AS host, s.login_name AS [user], s.program_name AS program, DB_NAME(s.database_id) AS db, s.status, s.cpu_time / 1000 AS cpu, s.last_request_end_time AS idle, r.start_time AS began, r.blocking_session_id AS blocker, r.wait_type AS wait, r.command, r.open_transaction_count AS [open], (SELECT COUNT(*) FROM sys.dm_tran_session_transactions t WHERE t.session_id = s.session_id) AS trans
    FROM sys.dm_exec_sessions s LEFT JOIN sys.dm_exec_requests r ON r.session_id = s.session_id WHERE s.is_user_process = 1 AND s.session_id <> @@SPID ORDER BY s.session_id")
  $holds = @{}; foreach ($x in $list) { if ($x.blocker -gt 0) { $holds[[int]$x.blocker] = 1 + [int]$holds[[int]$x.blocker] } }
  foreach ($x in $list) {
    $program = "$($x.program)"; if ($program -like 'SQLAgent*') { $program = 'SQL Server-Agent' }
    $r = @{ id = "$($i.id)|$($x.id)|$($x.login.Ticks)"; instance = $i.id; title = [int]$x.id; device = $x.host; user = $x.user; program = $program; database = $x.db; since = $(if ($x.began) { $x.began } else { $x.idle }); command = $x.command; cpu = [long]$x.cpu; open = [long]$x.trans; can = $can; wait = $x.wait }
    if ($x.blocker -gt 0) { $r.blockedBy = [int]$x.blocker; $r.state = "Wartet auf Nr. $($x.blocker)"; $r.tone = 'warn' }
    elseif ($holds[[int]$x.id]) { $r.state = $(if ($holds[[int]$x.id] -eq 1) { 'Hält eine andere auf' } else { "Hält $($holds[[int]$x.id]) andere auf" }); $r.tone = 'bad' }
    elseif ($x.began) { $r.state = 'Arbeitet'; $r.tone = 'info' }
    else { $r.state = 'Ruht'; $r.tone = 'outline' }
    if ($holds[[int]$x.id]) { $r.blocks = $holds[[int]$x.id] }
    Put 'sessions' $r
  }
}

$known = @(
  ,@('max server memory (MB)', 'Arbeitsspeicher höchstens (MB)', 'Der Rest bleibt für Windows. Ohne Grenze nimmt sich der SQL Server fast alles.')
  ,@('max degree of parallelism', 'Prozessorkerne je Abfrage', '0 überlässt es dem SQL Server.')
  ,@('cost threshold for parallelism', 'Schwelle für mehrere Kerne', 'Ab welchem Aufwand der SQL Server eine Abfrage aufteilt. Ab Werk 5, heute üblich sind 50.')
  ,@('backup compression default', 'Sicherungen immer komprimieren', 'Vorgabe für alle Programme, die hier sichern.')
  ,@('optimize for ad hoc workloads', 'Einmalige Abfragen nicht merken', 'Spart Speicher, wenn ein Programm viele verschiedene Abfragen schickt.')
  ,@('xp_cmdshell', 'xp_cmdshell', 'Erlaubt Befehle in Windows aus dem SQL Server heraus. Beliebt bei Angreifern, sollte aus sein.')
)

function readSettings($c, $i, $can, $h, $s) {
  Open 'settings'
  $values = @{}; foreach ($x in ask $c 'SELECT name, CAST(value_in_use AS bigint) AS value FROM sys.configurations') { $values[$x.name] = $x.value }
  foreach ($k in $known) {
    if (-not $values.ContainsKey($k[0])) { continue }
    $v = $values[$k[0]]
    $x = @{ id = "$($i.id)|$($k[0])"; instance = $i.id; title = $k[1]; text = $k[2]; value = "$v"; shown = "$v"; edit = 1; can = $can; tone = 'outline' }
    if ($k[0] -in 'backup compression default', 'optimize for ad hoc workloads', 'xp_cmdshell') { $x.shown = $(if ($v -eq 1) { 'An' } else { 'Aus' }) }
    switch ($k[0]) {
      'max server memory (MB)' {
        $total = [math]::Floor($h.total / 1024); $advice = [math]::Floor(($total - [math]::Max(4096, $total * 0.1)) / 1024)
        if ($v -ge 2147483647) { $x.shown = 'Ohne Grenze'; $x.tone = 'warn' }
        if ($advice -ge 1) { $x.advice = "$($advice * 1024) MB ($advice GB)" }
      }
      'cost threshold for parallelism' { if ($v -lt 20) { $x.advice = '50' } }
      'xp_cmdshell' { if ($v -eq 1) { $x.tone = 'bad'; $x.advice = 'Aus' } else { $x.tone = 'ok'; $x.edit = 0 } }
    }
    Put 'settings' $x
  }
  $admins = @(ask $c "SELECT p.type FROM sys.server_role_members m JOIN sys.server_principals p ON p.principal_id = m.member_principal_id WHERE m.role_principal_id = SUSER_ID('sysadmin') AND p.is_disabled = 0")
  $sql = @($admins | Where-Object { $_.type -eq 'S' }).Count
  Put 'settings' @{ id = "$($i.id)|admins"; instance = $i.id; title = 'Konten mit Vollzugriff'; text = 'Mitglieder der Rolle sysadmin, Gruppen zählen als eines.'; shown = "$($admins.Count)" + $(if ($sql) { ", davon $sql im SQL Server angelegt" }); edit = 0; tone = 'outline' }
  Put 'settings' @{ id = "$($i.id)|sa"; instance = $i.id; title = 'Konto „sa“'; text = 'Jeder Angreifer kennt diesen Namen. Am besten ausschalten.'; shown = $(if ($h.sa) { 'Ausgeschaltet' } elseif ($s.windowsOnly -eq 1) { 'An, aber gesperrt durch „Nur Windows“' } else { 'An' }); edit = 0; tone = $(if ($h.sa -or $s.windowsOnly -eq 1) { 'ok' } else { 'warn' }) }
  Put 'settings' @{ id = "$($i.id)|tls"; instance = $i.id; title = 'Verschlüsselte Verbindung'; text = 'Ohne Zwang können Programme auch unverschlüsselt verbinden.'; shown = $(if ($i.encrypted) { 'Wird erzwungen' } else { 'Wird nicht erzwungen' }); edit = 0; tone = $(if ($i.encrypted) { 'ok' } else { 'outline' }) }
}

# ---- Aufträge ----

function instanceOf([string]$id) {
  $name = $id.Split('|')[0]
  $i = @(instances | Where-Object { $_.id -eq $name })
  if ($i.Count -ne 1) { throw 'Diese Instanz gibt es nicht mehr.' }
  if (-not $i[0].running) { throw 'Der SQL Server läuft gerade nicht.' }
  $i[0]
}
function rest([string]$id, [int]$part = 1) { $p = $id.Split([char[]]'|', $part + 1); if ($p.Count -le $part) { throw 'Der Auftrag ist unvollständig.' }; $p[$part] }

# Eine Datenbank, die es wirklich gibt.
function database($c, [string]$id, [switch]$own) {
  $d = ask $c 'SELECT name, database_id AS id, state_desc AS state, CAST(SERVERPROPERTY(''EngineEdition'') AS int) AS engine FROM sys.databases WHERE name = @n' @{ n = rest $id }
  if (-not $d) { throw 'Diese Datenbank gibt es nicht mehr.' }
  if ($own -and $d.id -le 4) { throw 'Das ist eine Datenbank vom SQL Server selbst.' }
  $d
}
function job($c, [string]$id) {
  $j = ask $c 'SELECT job_id AS id, name FROM msdb.dbo.sysjobs WHERE job_id = @id' @{ id = [guid](rest $id) }
  if (-not $j) { throw 'Diesen Job gibt es nicht mehr.' }
  $j
}

# Anmelden mit einem Windows-Konto nur für diesen einen Vorgang. Das Kennwort steht nur im Speicher dieses Prozesses.
function asWindowsUser([string]$user, [string]$password, [scriptblock]$what) {
  Add-Type -Namespace Bastion -Name Logon -MemberDefinition @'
[DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool LogonUserW(string user, string domain, string password, int type, int provider, out IntPtr token);
[DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
'@
  $domain = '.'; $name = $user
  if ($user.Contains('\')) { $domain, $name = $user.Split([char[]]'\', 2) } elseif ($user.Contains('@')) { $domain = $null }
  $token = [IntPtr]::Zero
  if (-not [Bastion.Logon]::LogonUserW($name, $domain, $password, 8, 0, [ref]$token)) {
    $code = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
    throw $(switch ($code) { 1326 { 'Benutzer oder Kennwort stimmen nicht.' } 1385 { 'Dieses Konto darf sich auf diesem Server nicht anmelden.' } 1909 { 'Dieses Konto ist gesperrt.' } default { "Windows lehnt die Anmeldung ab (Fehler $code)." } })
  }
  $context = [System.Security.Principal.WindowsIdentity]::Impersonate($token)
  try { & $what } finally { $context.Undo(); [void][Bastion.Logon]::CloseHandle($token) }
}

function grant($i, $v) {
  $name = systemName
  $apply = {
    $c = connect $i $(if ($v.login -eq 'sql') { $v.user }) $v.password
    try {
      if ((ask $c "SELECT IS_SRVROLEMEMBER('sysadmin') AS a").a -ne 1) { throw 'Dieses Konto hat keinen Vollzugriff (sysadmin). Damit lässt sich der Zugriff nicht einrichten.' }
      Exec $c (grantText $name $v.level)
    } finally { $c.Close() }
  }
  if ($v.login -eq 'sql') { & $apply } else { asWindowsUser $v.user $v.password $apply }
  'Der Zugriff ist eingerichtet. Das Kennwort ist wieder vergessen.'
}

# Ordner, in den der SQL Server mit seinem eigenen Dienstkonto schreibt. Einen fehlenden legt Bastion an und gibt nur diesem Konto Rechte.
function target($i, [string]$folder) {
  $folder = $folder.TrimEnd('\')
  if ($folder.Length -eq 2) { $folder += '\' }
  if ($folder -match '^[A-Za-z]:\\' -and -not (Test-Path -LiteralPath $folder)) {
    [void](New-Item -ItemType Directory -Path $folder -Force)
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($w in @((New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-18'), 'FullControl'), @((New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-32-544'), 'FullControl'), @((New-Object System.Security.Principal.NTAccount $i.account), 'Modify')) {
      $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule $w[0], $w[1], 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    }
    Set-Acl -LiteralPath $folder -AclObject $acl
  }
  $folder
}

function backup($i, $c, $id, $v) {
  $d = database $c $id
  if ($d.state -ne 'ONLINE') { throw 'Diese Datenbank ist nicht online.' }
  $folder = target $i $v.folder
  $safe = $d.name; foreach ($x in [IO.Path]::GetInvalidFileNameChars()) { $safe = $safe.Replace($x, '-') }
  $file = $folder.TrimEnd('\', '/') + $(if ($folder.Contains('/')) { '/' } else { '\' }) + ($safe -replace '[%'']', '-') + '_' + (Get-Date -Format 'yyyy-MM-dd_HHmmss') + '.bak'
  $with = 'CHECKSUM, NOFORMAT, NOINIT, STATS = 10'
  if ($v.copy -eq '1') { $with += ', COPY_ONLY' }
  # Die Express-Ausgabe kann nicht komprimieren.
  if ($v.compress -eq '1' -and $d.engine -ne 4) { $with += ', COMPRESSION' }
  Exec $c "BACKUP DATABASE $(quoteName $d.name) TO DISK = @file WITH $with, NAME = @name" @{ file = $file; name = "$($d.name), Bastion RMM" } 0
  if ($v.verify -eq '1') {
    try { Exec $c 'RESTORE VERIFYONLY FROM DISK = @file WITH CHECKSUM' @{ file = $file } 0 } catch { throw "Die Sicherung ist geschrieben, die Prüfung danach meldet aber einen Fehler. $(SqlWhy $_)" }
  }
  $size = [long](ask $c 'SELECT TOP 1 compressed_backup_size AS size FROM msdb.dbo.backupset WHERE database_name = @n ORDER BY backup_set_id DESC' @{ n = $d.name }).size
  "Gesichert nach $file ($(mb $size))" + $(if ($v.verify -eq '1') { ' und überprüft.' } else { '.' })
}

function checkDb($c, $id) {
  $d = database $c $id
  $found = New-Object System.Collections.ArrayList
  $handler = [System.Data.SqlClient.SqlInfoMessageEventHandler] { param($from, $e) foreach ($x in $e.Errors) { if ($x.Class -gt 10) { [void]$found.Add($x.Message) } } }
  $c.FireInfoMessageEventOnUserErrors = $true; $c.add_InfoMessage($handler)
  try { Exec $c "DBCC CHECKDB ($(quoteName $d.name)) WITH NO_INFOMSGS, ALL_ERRORMSGS" $null 0 } finally { $c.remove_InfoMessage($handler); $c.FireInfoMessageEventOnUserErrors = $false }
  if ($found.Count -gt 0) { throw ("Es gibt $($found.Count) Meldungen über Schäden. Sichere die Datenbank nicht über alte, gute Sicherungen. " + (@($found | Select-Object -First 3) -join ' ')) }
  'Keine Schäden gefunden.'
}

function setting($c, $id, [string]$value) {
  $name = rest $id
  $k = @($known | Where-Object { $_[0] -eq $name })
  if ($k.Count -ne 1) { throw 'Diese Einstellung ändert Bastion nicht.' }
  $n = 0L
  if (-not [long]::TryParse($value, [ref]$n)) { throw 'Bitte eine ganze Zahl.' }
  if ($name -eq 'xp_cmdshell' -and $n -ne 0) { throw 'Bastion schaltet xp_cmdshell nur aus.' }
  if ($name -eq 'max server memory (MB)' -and $n -lt 1024) { throw 'Mit weniger als 1024 MB startet der SQL Server unter Umständen nicht mehr.' }
  $before = (ask $c "SELECT CAST(value_in_use AS int) AS v FROM sys.configurations WHERE name = 'show advanced options'").v
  if ($before -ne 1) { Exec $c "EXEC sp_configure 'show advanced options', 1; RECONFIGURE;" }
  try { Exec $c 'EXEC sp_configure @name, @value; RECONFIGURE;' @{ name = $name; value = [int]$n } } finally { if ($before -ne 1) { Exec $c "EXEC sp_configure 'show advanced options', 0; RECONFIGURE;" } }
  'Gespeichert, der Wert gilt sofort.'
}

# Ein Auftrag je Zeile: Instanz suchen, verbinden, ausführen. Fehler vom SQL Server werden verständlich.
function forEachRow([scriptblock]$what) {
  Each {
    try {
      $i = instanceOf $id
      $c = connect $i
      try { $text = . $what } finally { $c.Close() }
    } catch { throw (SqlWhy $_) }
    if ($ids.Count -eq 1) { Say $text }
  }
}
function ofOne([scriptblock]$what) {
  try {
    $i = instanceOf $ids[0]
    $c = connect $i
    try { . $what } finally { $c.Close() }
  } catch { throw (SqlWhy $_) }
}

$ops['access.grant'] = { try { Say (grant (instanceOf $ids[0]) $v) } catch { throw (SqlWhy $_) } }
$ops['access.command'] = { $answer['Befehl'] = grantText (systemName) $v.level; Say 'Führe diesen Befehl mit einem Konto aus, das Vollzugriff hat. Frag danach hier neu ab.' }
$ops['access.revoke'] = {
  forEachRow {
    $me = (ask $c 'SELECT SUSER_SNAME() AS n').n; $q = quoteName $me
    if (-not (ask $c "SELECT 1 AS x FROM sys.server_role_members WHERE role_principal_id = SUSER_ID('sysadmin') AND member_principal_id = SUSER_ID(@n)" @{ n = $me })) { throw 'Bastion hat den Zugriff nicht über sein eigenes Konto, sondern über eine Gruppe, meist die Administratoren. Nimm dort das Systemkonto heraus oder ändere die Gruppe im SQL Server.' }
    # Sich selbst kann ein Konto keine Rechte nehmen, der SQL Server übergeht das ohne Meldung. Deshalb als „sa“, und die Rolle zuletzt.
    Exec $c "DECLARE @sa sysname = SUSER_SNAME(0x01); EXECUTE AS LOGIN = @sa; REVOKE VIEW SERVER STATE FROM $q; REVOKE VIEW ANY DEFINITION FROM $q; REVERT; ALTER SERVER ROLE [sysadmin] DROP MEMBER $q;"
    'Der Zugriff ist entzogen.'
  }
}
$ops['backup.all'] = {
  ofOne {
    $names = @(ask $c 'SELECT name FROM sys.databases WHERE database_id > 4 AND state = 0 AND source_database_id IS NULL ORDER BY name')
    if (-not $names.Count) { throw 'Es gibt keine eigene Datenbank, die online ist.' }
    $bad = @()
    foreach ($n in $names) { try { [void](backup $i $c "$($i.id)|$($n.name)" $v) } catch { $bad += "$($n.name): $(SqlWhy $_)" } }
    if ($bad.Count) { throw "$($names.Count - $bad.Count) von $($names.Count) Datenbanken gesichert. Nicht gesichert: $($bad -join ' ')" }
    Say $(if ($names.Count -eq 1) { "Eine Datenbank gesichert nach $($v.folder)." } else { "$($names.Count) Datenbanken gesichert nach $($v.folder)." })
  }
}
$ops['db.backup'] = { forEachRow { backup $i $c $id $v } }
$ops['db.check'] = { forEachRow { checkDb $c $id } }
$ops['db.sessions'] = {
  ofOne {
    $d = database $c $ids[0]
    $script:rows = @(ask $c 'SELECT host_name AS host, login_name AS [user], program_name AS program, COUNT(*) AS n, MAX(last_request_end_time) AS last FROM sys.dm_exec_sessions WHERE is_user_process = 1 AND database_id = @id AND session_id <> @@SPID GROUP BY host_name, login_name, program_name ORDER BY COUNT(*) DESC' @{ id = $d.id } |
      ForEach-Object { Row @{ title = $_.host; user = $_.user; program = $_.program; count = $_.n; last = $_.last } })
    Say $(if ($rows.Count) { "Mit ‹$($d.name)› verbunden:" } else { "Mit ‹$($d.name)› ist gerade niemand verbunden." })
  }
}
$ops['db.shrink'] = {
  forEachRow {
    $d = database $c $id -own; $q = quoteName $d.name
    $sizes = 'SELECT name, CAST(size AS bigint) * 8192 AS size FROM sys.master_files WHERE database_id = @id AND type = 1'
    $files = @(ask $c $sizes @{ id = $d.id }); $before = ($files | Measure-Object size -Sum).Sum
    foreach ($f in $files) { Exec $c "USE $q; DBCC SHRINKFILE ($(quoteText $f.name), $([int]$v.target)) WITH NO_INFOMSGS; USE [master];" $null 280 }
    $after = (ask $c $sizes @{ id = $d.id } | Measure-Object size -Sum).Sum
    if ($after -ge $before) { throw 'Das Protokoll ließ sich nicht verkleinern. Entweder ist es schon so klein, oder der belegte Teil liegt am Ende der Datei. Dann sichere zuerst das Protokoll und versuche es noch einmal.' }
    "Das Protokoll ist jetzt $(mb $after) groß, vorher waren es $(mb $before)."
  }
}
$ops['db.online'] = { forEachRow { $d = database $c $id -own; Exec $c "ALTER DATABASE $(quoteName $d.name) SET ONLINE;" $null 280; 'Die Datenbank ist wieder online.' } }
$ops['db.offline'] = { forEachRow { $d = database $c $id -own; Exec $c "ALTER DATABASE $(quoteName $d.name) SET OFFLINE WITH ROLLBACK IMMEDIATE;" $null 280; 'Die Datenbank ist offline.' } }
$ops['job.start'] = {
  forEachRow {
    $j = job $c $id
    if (-not $i.agent) { throw 'Der SQL Server-Agent läuft nicht. Ohne ihn starten keine Jobs.' }
    Exec $c 'EXEC msdb.dbo.sp_start_job @job_id = @id' @{ id = $j.id }; Start-Sleep -Milliseconds 1200; 'Der Job ist gestartet.'
  }
}
$ops['job.stop'] = { forEachRow { $j = job $c $id; Exec $c 'EXEC msdb.dbo.sp_stop_job @job_id = @id' @{ id = $j.id }; Start-Sleep -Milliseconds 1200; 'Der Job ist angehalten.' } }
$ops['job.on'] = { forEachRow { $j = job $c $id; Exec $c 'EXEC msdb.dbo.sp_update_job @job_id = @id, @enabled = 1' @{ id = $j.id }; 'Der Job ist eingeschaltet.' } }
$ops['job.off'] = { forEachRow { $j = job $c $id; Exec $c 'EXEC msdb.dbo.sp_update_job @job_id = @id, @enabled = 0' @{ id = $j.id }; 'Der Job ist ausgeschaltet.' } }
$ops['job.history'] = {
  ofOne {
    $j = job $c $ids[0]
    $results = @{ 0 = 'Fehlgeschlagen'; 1 = 'Erfolgreich'; 2 = 'Neuer Versuch'; 3 = 'Abgebrochen'; 4 = 'Läuft' }; $tones = @{ 0 = 'bad'; 1 = 'ok'; 2 = 'warn'; 3 = 'warn'; 4 = 'info' }
    $script:rows = @(ask $c 'SELECT TOP 100 step_id AS step, step_name AS name, run_status AS result, run_date AS day, run_time AS time, run_duration AS lasted, message FROM msdb.dbo.sysjobhistory WHERE job_id = @id ORDER BY instance_id DESC' @{ id = $j.id } | ForEach-Object {
      Row @{ title = sqlTime $_.day $_.time; step = $(if ($_.step -eq 0) { 'Ganzer Job' } else { "$($_.step), $($_.name)" }); result = $results[[int]$_.result]; tone = $tones[[int]$_.result]; duration = Span ([timespan]::FromSeconds((runSeconds $_.lasted))); message = $_.message } })
    Say $(if ($rows.Count) { "Die letzten Läufe von ‹$($j.name)›:" } else { "‹$($j.name)› ist noch nie gelaufen." })
  }
}
$ops['session.kill'] = {
  forEachRow {
    $n = [int]$part[1]; $login = [long]$part[2]
    # Nummern vergibt der SQL Server neu. Erst die Anmeldezeit dazu macht sie eindeutig.
    $s = ask $c 'SELECT login_time AS login FROM sys.dm_exec_sessions WHERE session_id = @n AND is_user_process = 1' @{ n = $n }
    if (-not $s -or $s.login.Ticks -ne $login) { throw 'Diese Sitzung gibt es nicht mehr.' }
    Exec $c "KILL $n;"; 'Die Sitzung ist beendet.'
  }
}
$ops['setting.set'] = { forEachRow { setting $c $id $v.value } }

function Read-Service { Open 'instances', 'databases', 'jobs', 'sessions', 'settings'; foreach ($i in instances) { readInstance $i } }
