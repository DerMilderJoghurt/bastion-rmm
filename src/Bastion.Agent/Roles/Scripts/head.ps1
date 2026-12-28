# Gemeinsamer Anfang aller Skripte im Ordner Roles. Danach kommt das Skript des Dienstes: Es legt die Funktion „Read-Service“ an, die den Stand liest,
# und in $ops je Aktion einen Block. Windows PowerShell 5.1. Texte aus dem Auftrag stehen nur in $order, nie im Skript.
$order = ConvertFrom-Json $bastionText[1]
$ids = @($order.ids | ForEach-Object { [string]$_ })
$v = $order.values
$facts = @{}; $tables = @{}; $cut = @{}; $errors = @{}; $failed = @{}; $rows = $null; $answer = @{}; $said = @()
$ops = @{}
$limit = [int]$order.limit

# Macht aus Datum, Aufzählung und Adresse etwas, das in JSON überall gleich aussieht.
function Plain($x) {
  if ($null -eq $x -or $x -is [string] -or $x -is [bool] -or $x -is [int] -or $x -is [long] -or $x -is [double]) { return $x }
  if ($x -is [datetime]) { if ($x.Year -lt 1980 -or $x.Year -gt 9000) { return $null }; return [long]([DateTimeOffset]$x).ToUnixTimeMilliseconds() }
  if ($x -is [DateTimeOffset]) { return [long]$x.ToUnixTimeMilliseconds() }
  if ($x -is [enum] -or $x -is [Net.IPAddress] -or $x -is [guid] -or $x -is [version]) { return $x.ToString() }
  if ($x -is [uint32] -or $x -is [int16] -or $x -is [uint16] -or $x -is [byte] -or $x -is [uint64]) { return [long]$x }
  if ($x -is [single] -or $x -is [decimal]) { return [double]$x }
  if ($x -is [array] -or $x -is [Collections.IList]) { return (@($x | Where-Object { $null -ne $_ } | ForEach-Object { [string]$_ }) -join "`n") }
  return [string]$x
}
function Row([hashtable]$h) {
  $o = @{}
  foreach ($k in $h.Keys) { $p = Plain $h[$k]; if ($null -ne $p -and -not ($p -is [string] -and $p.Length -eq 0)) { $o[$k] = $p } }
  # Mit Komma, sonst nähme PowerShell die Zeile auseinander.
  return ,$o
}
function Fact([string]$name, $value) { $p = Plain $value; if ($null -ne $p) { $facts[$name] = $p } }
# Für PowerShell sind auch „ und “ Anführungszeichen und beenden einen Text. In Texten mit Werten stehen deshalb ‹ und ›.
function Quoted([string]$text) { $text.Replace([char]0x2039, [char]0x201E).Replace([char]0x203A, [char]0x201C) }
function Why($e) {
  $x = if ($e -is [Management.Automation.ErrorRecord]) { $e.Exception } else { $e }
  while ($x.InnerException -and ($x -is [Management.Automation.RuntimeException] -or $x -is [Reflection.TargetInvocationException])) { $x = $x.InnerException }
  return Quoted ([string]$x.Message).Trim()
}
# Eine Tabelle. Scheitert sie, kommen die übrigen trotzdem. Der Block läuft im selben Bereich wie diese Funktion, deshalb die eigenen Namen.
function Table([string]$tabKey, [scriptblock]$tabRead) {
  try {
    $tabRows = New-Object Collections.ArrayList
    $tabAll = 0
    foreach ($tabRow in (. $tabRead)) { if ($tabRow -isnot [hashtable]) { continue }; $tabAll++; if ($tabAll -le $limit) { [void]$tabRows.Add($tabRow) } }
    $tables[$tabKey] = $tabRows
    if ($tabAll -gt $limit) { $cut[$tabKey] = $tabAll }
  } catch { $errors[$tabKey] = Why $_ }
}
# Etwas, das fehlen darf.
function Quiet([scriptblock]$read) { try { . $read } catch { $null } }
# Angaben, deren Fehlen man sehen soll.
function Try-Fact([string]$factKey, [scriptblock]$factRead) { try { Fact $factKey (. $factRead) } catch { $errors[$factKey] = Why $_ } }
# Führt den Block für jede gewählte Zeile aus. $id ist die Kennung, $part ihre Teile.
function Each([scriptblock]$eachDo) {
  foreach ($eachId in $ids) { $id = $eachId; $part = $id.Split('|'); try { . $eachDo | Out-Null } catch { $failed[$eachId] = Why $_ } }
}
function Say([string]$text) { $script:said += (Quoted $text) }
function On([string]$name) { return [string]$v.$name -eq '1' }
function Lines([string]$text) { return @($text -split "[`r`n]+" | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
function List([string]$text) { return @($text -split '[,;\s]+' | Where-Object { $_ }) }
function Module([string]$name, [string]$what) {
  if (-not (Get-Module $name)) {
    if (-not (Get-Module -ListAvailable $name)) { throw "Auf dem Server fehlen die PowerShell-Befehle für $what. Sie gehören zu den Verwaltungstools der Rolle." }
    Import-Module $name -WarningAction SilentlyContinue
  }
}
function Days([int]$n) { if ($n -eq 1) { '1 Tag' } else { "$n Tage" } }
function Span($t) {
  if ($null -eq $t) { return $null }
  $t = [timespan]$t
  if ($t.TotalDays -gt 9000) { return 'Unbegrenzt' }
  if ($t.TotalDays -ge 1) { $h = $t.Hours; if ($h) { return "$(Days $t.Days) $h Std." }; return (Days $t.Days) }
  if ($t.TotalHours -ge 1) { if ($t.Minutes) { return "$($t.Hours) Std. $($t.Minutes) Min." }; return "$($t.Hours) Std." }
  if ($t.TotalMinutes -ge 1) { return "$($t.Minutes) Min." }
  return "$($t.Seconds) Sek."
}
