# Energiesparen, Bildschirmsperre, Schnellstart, Sperrbildschirm und Standardprogramme.
$plan = 'SCHEME_CURRENT'
$energie = @(
    @('Bildschirm aus (Netzbetrieb)', $bildschirmNetz, 'SUB_VIDEO', 'VIDEOIDLE', 'AC'), @('Bildschirm aus (Akku)', $bildschirmAkku, 'SUB_VIDEO', 'VIDEOIDLE', 'DC'),
    @('Energiesparen (Netzbetrieb)', $standbyNetz, 'SUB_SLEEP', 'STANDBYIDLE', 'AC'), @('Energiesparen (Akku)', $standbyAkku, 'SUB_SLEEP', 'STANDBYIDLE', 'DC')
)
function Lies-Energie($Gruppe, $Wert, $Art) {
    # Die Beschriftung hängt von der Sprache ab, die Reihenfolge nicht: zuletzt Netz, dann Akku.
    $zahlen = @(powercfg.exe /query $plan $Gruppe $Wert | Select-String -Pattern ':\s*0x([0-9a-fA-F]+)\s*$' | ForEach-Object { [Convert]::ToInt64($_.Matches[0].Groups[1].Value, 16) })
    if ($zahlen.Count -lt 2) { return $null }
    if ($Art -eq 'AC') { $zahlen[-2] } else { $zahlen[-1] }
}
function Setze-Energie($Gruppe, $Wert, $Art, $Sekunden) {
    [void](Programm 'powercfg.exe' @($(if ($Art -eq 'AC') { '/setacvalueindex' } else { '/setdcvalueindex' }), $plan, $Gruppe, $Wert, "$Sekunden"))
    [void](Programm 'powercfg.exe' @('/setactive', $plan))
}
$Block.Arten['energie'] = { param($Teile, $Alt) Setze-Energie $Teile[1] $Teile[2] $Teile[3] $Alt.wert }
if (-not $Zurueck) {
    foreach ($e in $energie) {
        $titel, $minuten, $gruppe, $wert, $art = $e
        if ($null -eq $minuten) { continue }
        $schluessel = "energie|$gruppe|$wert|$art|$titel"; $soll = [int64]$minuten * 60
        try {
            $ist = Lies-Energie $gruppe $wert $art
            if ($null -eq $ist) { Zeile $titel 'info' 'Gibt es auf diesem Gerät nicht'; continue }
            if ($ist -eq $soll) { Behalte $schluessel; Zeile $titel 'ok'; continue }
            if ($Pruefen) { Zeile $titel 'diff' "Ist: $([math]::Round($ist / 60)) Minuten"; continue }
            Merke $schluessel @{ wert = $ist }
            Setze-Energie $gruppe $wert $art $soll
            Zeile $titel 'changed' "Vorher: $([math]::Round($ist / 60)) Minuten"
        }
        catch { Zeile $titel 'failed' "$($_.Exception.Message)" }
    }
    $system = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
    if ($null -ne $sperreNach) { Registrierung 'Bildschirmsperre' $system 'InactivityTimeoutSecs' ([int]$sperreNach * 60) }
    if ($schnellstart -and $schnellstart -ne 'Nicht vorgeben') { Registrierung 'Schnellstart' 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' 'HiberbootEnabled' $(if ($schnellstart -eq 'Aus') { 0 } else { 1 }) }
    if ($letzterBenutzer -and $letzterBenutzer -ne 'Nicht vorgeben') { Registrierung 'Letzter Benutzer bei der Anmeldung' $system 'dontdisplaylastusername' $(if ($letzterBenutzer -eq 'Ausblenden') { 1 } else { 0 }) }
    if ($werbung -eq $true) {
        Registrierung 'Vorschläge und Werbung' 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableWindowsConsumerFeatures' 1
        Registrierung 'Vorschläge im Sperrbildschirm' 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableSoftLanding' 1
    }
    # Windows übernimmt die Datei nur bei neuen Benutzern, in einer Domäne bei jeder Anmeldung. Vorhandene Wahl eines Benutzers schützt es selbst.
    if ($standardBrowser -and $standardBrowser -ne 'Nicht vorgeben' -or $standardPdf -and $standardPdf -ne 'Nicht vorgeben') {
        $ids = @{ 'Microsoft Edge' = @('MSEdgeHTM', 'MSEdgePDF', 'Microsoft Edge'); 'Google Chrome' = @('ChromeHTML', 'ChromeHTML', 'Google Chrome'); 'Mozilla Firefox' = @('FirefoxHTML-308046B0AF4A39CB', 'FirefoxPDF-308046B0AF4A39CB', 'Firefox') ; 'Adobe Acrobat' = @('', 'Acrobat.Document.DC', 'Adobe Acrobat') }
        $eintraege = @()
        if ($standardBrowser -and $ids.ContainsKey($standardBrowser)) { $b = $ids[$standardBrowser]; foreach ($x in '.htm', '.html', 'http', 'https') { $eintraege += "  <Association Identifier=`"$x`" ProgId=`"$($b[0])`" ApplicationName=`"$($b[2])`" />" } }
        if ($standardPdf -and $ids.ContainsKey($standardPdf)) { $b = $ids[$standardPdf]; $eintraege += "  <Association Identifier=`".pdf`" ProgId=`"$($b[1])`" ApplicationName=`"$($b[2])`" />" }
        $xml = "<?xml version=`"1.0`" encoding=`"UTF-8`"?>`r`n<DefaultAssociations>`r`n$($eintraege -join "`r`n")`r`n</DefaultAssociations>"
        $datei = Join-Path $env:ProgramData 'Bastion\standardprogramme.xml'
        if (-not $Pruefen) { New-Item -ItemType Directory -Force (Split-Path $datei) | Out-Null; [IO.File]::WriteAllText($datei, $xml, (New-Object Text.UTF8Encoding($false))) }
        Registrierung 'Standardprogramme' 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' 'DefaultAssociationsConfiguration' $datei 'String'
    }
}
Stelle-Zurueck
Fertig
