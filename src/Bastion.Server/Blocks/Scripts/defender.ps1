# Microsoft Defender. Ist ein anderer Virenscanner aktiv, gibt es hier nichts vorzugeben.
$stand = try { Get-MpComputerStatus } catch { $null }
if (-not $stand -or $stand.AMRunningMode -in 'Not running', 'Passive Mode') { Zeile 'Microsoft Defender' 'info' 'Ein anderer Virenscanner schützt dieses Gerät'; Fertig }
$Block.Arten['mp'] = { param($Teile, $Alt) $w = @{ $Teile[1] = $Alt.wert }; Set-MpPreference @w }
$Block.Arten['ausnahme'] = { param($Teile, $Alt) $w = @{ $Teile[1] = $Teile[2] }; Remove-MpPreference @w }
$jetzt = Get-MpPreference
function Einstellung([string]$Titel, [string]$Name, $Soll) {
    $schluessel = "mp|$Name|$Titel"; $ist = $jetzt.$Name
    if ("$ist" -eq "$Soll") { Behalte $schluessel; Zeile $Titel 'ok'; return }
    if ($Pruefen) { Zeile $Titel 'diff' "Ist: $ist"; return }
    try {
        $alt = if ($ist -is [bool]) { $ist } else { [int]$ist }
        Merke $schluessel @{ wert = $alt }
        $w = @{ $Name = $Soll }; Set-MpPreference @w
        # Der Manipulationsschutz lehnt Änderungen ohne Fehler ab.
        if ("$((Get-MpPreference).$Name)" -eq "$Soll") { Zeile $Titel 'changed' "Vorher: $ist" } else { Zeile $Titel 'failed' 'Windows hat die Änderung nicht übernommen, vielleicht wegen des Manipulationsschutzes.' }
    }
    catch { Zeile $Titel 'failed' "$($_.Exception.Message)" }
}
if (-not $Zurueck) {
    if ($echtzeit -eq $true) { Einstellung 'Echtzeitschutz' 'DisableRealtimeMonitoring' $false; Einstellung 'Verhalten überwachen' 'DisableBehaviorMonitoring' $false }
    if ($cloud -eq $true) { Einstellung 'Schutz über die Cloud' 'MAPSReporting' 2 }
    if ($proben -and $proben -ne 'Nicht vorgeben') { Einstellung 'Beispiele senden' 'SubmitSamplesConsent' $(switch ($proben) { 'Nie' { 2 } 'Alle' { 3 } default { 1 } }) }
    if ($pua -eq $true) { Einstellung 'Unerwünschte Apps blockieren' 'PUAProtection' 1 }
    if ($netzschutz -eq $true) { Einstellung 'Netzwerkschutz' 'EnableNetworkProtection' 1 }
    if ($usb -eq $true) { Einstellung 'Wechseldatenträger prüfen' 'DisableRemovableDriveScanning' $false }
    foreach ($a in @(@('ExclusionPath', $pfade, 'Ausnahme Pfad'), @('ExclusionProcess', $programme, 'Ausnahme Programm'), @('ExclusionExtension', $endungen, 'Ausnahme Endung'))) {
        foreach ($w in Zeilen $a[1]) {
            $titel = "$($a[2]): $w"; $da = @($jetzt.$($a[0])) -contains $w
            if ($da) { Behalte "ausnahme|$($a[0])|$w"; Zeile $titel 'ok'; continue }
            if ($Pruefen) { Zeile $titel 'diff' 'Fehlt'; continue }
            try { Merke "ausnahme|$($a[0])|$w" @{ neu = $true }; $n = @{ $a[0] = $w }; Add-MpPreference @n; Zeile $titel 'changed' 'Eingetragen' } catch { Zeile $titel 'failed' "$($_.Exception.Message)" }
        }
    }
}
Stelle-Zurueck
Fertig
