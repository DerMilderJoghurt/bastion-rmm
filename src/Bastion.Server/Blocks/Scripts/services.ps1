# Dienste, die laufen müssen, je Zeile der kurze Name. Mit „!“ davor muss der Dienst aus sein.
$Block.Arten['dienst'] = {
    param($Teile, $Alt)
    if ($Alt.verzoegert) { [void](Programm 'sc.exe' @('config', $Teile[1], 'start=', 'delayed-auto')) } else { Set-Service -Name $Teile[1] -StartupType $Alt.start }
    if ($Alt.lief -and (Get-Service $Teile[1]).Status -ne 'Running') { Start-Service $Teile[1] } elseif (-not $Alt.lief) { Stop-Service $Teile[1] -Force }
}
if (-not $Zurueck) {
    foreach ($z in Zeilen $dienste) {
        $aus = $z.StartsWith('!'); $name = $z.TrimStart('!').Trim(); $schluessel = "dienst|$name"
        $d = Get-CimInstance Win32_Service -Filter "Name='$($name -replace "'", "''" -replace '\\', '\\')'"
        if (-not $d) { Zeile $name $(if ($aus) { 'ok' } else { 'info' }) 'Gibt es auf diesem Gerät nicht'; continue }
        $titel = "$($d.DisplayName)"; $laeuft = $d.State -eq 'Running'
        $gut = if ($aus) { -not $laeuft -and $d.StartMode -eq 'Disabled' } else { $laeuft -and ($autostart -ne $true -or $d.StartMode -eq 'Auto') }
        if ($gut) { Behalte $schluessel; Zeile $titel 'ok'; continue }
        if ($Pruefen) { Zeile $titel 'diff' $(if ($aus) { 'Läuft oder startet von selbst' } elseif ($laeuft) { 'Startet nicht von selbst' } else { 'Läuft nicht' }); continue }
        try {
            Merke $schluessel @{ lief = $laeuft; start = $(switch ($d.StartMode) { 'Auto' { 'Automatic' } 'Disabled' { 'Disabled' } default { 'Manual' } }); verzoegert = [bool]$d.DelayedAutoStart }
            if ($aus) { Set-Service -Name $d.Name -StartupType Disabled; if ($laeuft) { Stop-Service -Name $d.Name -Force } }
            else {
                if ($d.StartMode -eq 'Disabled' -or $autostart -eq $true -and $d.StartMode -ne 'Auto') { Set-Service -Name $d.Name -StartupType $(if ($autostart -eq $true) { 'Automatic' } else { 'Manual' }) }
                if (-not $laeuft) { Start-Service -Name $d.Name; (Get-Service $d.Name).WaitForStatus('Running', [timespan]::FromSeconds(60)) }
            }
            Zeile $titel 'changed' $(if ($aus) { 'Beendet' } elseif ($laeuft) { 'Startet jetzt von selbst' } else { 'Gestartet' })
        }
        catch { Zeile $titel 'failed' "$($_.Exception.Message)" }
    }
}
Stelle-Zurueck
Fertig
