# Gemeinsames Ende: erst die Aktion, dann den Stand neu lesen, dann alles in einer Zeile ausgeben. $broken ist gesetzt, wenn schon das Laden des Skripts scheiterte.
if (-not $broken -and $order.op) {
  $do = $ops[[string]$order.op]
  if (-not $do) { $broken = 'Diese Aktion kennt der Agent nicht.' } else { try { . $do | Out-Null } catch { $broken = Why $_ } }
}
$read = -not $broken -and -not $order.query -and -not ($ids.Count -gt 0 -and $failed.Count -eq $ids.Count)
if ($read) { try { . Read-Service | Out-Null } catch { $errors['*'] = Why $_; if (-not $order.op -and -not $tables.Count) { $broken = $errors['*'] } } }
$result = @{ facts = $facts; tables = $tables; cut = $cut; errors = $errors; failed = $failed; answer = $answer; said = @($said); read = $read }
if ($broken) { $result.broken = $broken }
if ($null -ne $rows) { $result.rows = @($rows) }
[Console]::Out.WriteLine('##BASTION##' + (ConvertTo-Json -InputObject $result -Depth 6 -Compress))
