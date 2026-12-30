# Windows-Firewall einschalten und eigene Regeln. Regeln je Zeile: Name; Port; TCP oder UDP; erlaubte Adressen
$Block.Arten['profil'] = { param($Teile, $Alt) $w = @{ $Teile[2] = $Alt.wert }; Set-NetFirewallProfile -Name $Teile[1] @w }
$Block.Arten['regel'] = { param($Teile, $Alt) Get-NetFirewallRule -Name $Teile[1] -ErrorAction SilentlyContinue | Remove-NetFirewallRule }
function Profil([string]$Profil, [string]$Titel, [string]$Name, [string]$Soll) {
    $schluessel = "profil|$Profil|$Name|$Titel"; $ist = "$((Get-NetFirewallProfile -Name $Profil).$Name)"
    if ($ist -eq $Soll) { Behalte $schluessel; Zeile $Titel 'ok'; return }
    if ($Pruefen) { Zeile $Titel 'diff' "Ist: $ist"; return }
    try { Merke $schluessel @{ wert = $ist }; $w = @{ $Name = $Soll }; Set-NetFirewallProfile -Name $Profil @w; Zeile $Titel 'changed' "Vorher: $ist" } catch { Zeile $Titel 'failed' "$($_.Exception.Message)" }
}
if (-not $Zurueck) {
    foreach ($p in @(@('Domain', 'Domäne', $domaene), @('Private', 'Privat', $privat), @('Public', 'Öffentlich', $oeffentlich))) {
        if ($p[2] -ne $true) { continue }
        Profil $p[0] "Firewall $($p[1])" 'Enabled' 'True'
        if ($eingehend -eq $true) { Profil $p[0] "Eingehend blockieren, $($p[1])" 'DefaultInboundAction' 'Block' }
    }
    foreach ($z in Zeilen $regeln) {
        $name, $port, $art, $von = Teile $z 4
        if (-not $art) { $art = 'TCP' }; $art = $art.ToUpperInvariant()
        $adressen = @("$von" -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ }); if (-not $adressen.Count) { $adressen = @('Any') }
        if ($art -notin 'TCP', 'UDP' -or $port -notmatch '^\d{1,5}(-\d{1,5})?(\s*,\s*\d{1,5}(-\d{1,5})?)*$') { Zeile $name 'failed' 'Bitte so angeben: Name; 443; TCP; 192.168.1.0/24'; continue }
        $ports = @($port -split ',' | ForEach-Object { $_.Trim() })
        $kennung = 'Bastion-' + ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes("$name|$($ports -join ',')|$art|$($adressen -join ',')"))) -replace '-', '').Substring(0, 24)
        try {
            $da = Get-NetFirewallRule -Name $kennung -ErrorAction SilentlyContinue
            if ($da -and "$($da.Enabled)" -eq 'True') { Behalte "regel|$kennung|$name"; Zeile $name 'ok'; continue }
            if ($Pruefen) { Zeile $name 'diff' $(if ($da) { 'Ausgeschaltet' } else { 'Fehlt' }); continue }
            if ($da) { Behalte "regel|$kennung|$name"; Enable-NetFirewallRule -Name $kennung }
            else { Merke "regel|$kennung|$name" @{ neu = $true }; New-NetFirewallRule -Name $kennung -DisplayName $name -Group 'Bastion' -Direction Inbound -Action Allow -Protocol $art -LocalPort $ports -RemoteAddress $adressen | Out-Null }
            Zeile $name 'changed' "$art $($ports -join ', ')"
        }
        catch { Zeile $name 'failed' "$($_.Exception.Message)" }
    }
}
Stelle-Zurueck
Fertig
