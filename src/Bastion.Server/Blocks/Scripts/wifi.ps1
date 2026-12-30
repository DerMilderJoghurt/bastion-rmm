# WLAN-Profil für alle Benutzer.
function X([string]$t) { [Security.SecurityElement]::Escape($t) }
$Block.Arten['wlan'] = { param($Teile, $Alt) [void](Programm 'netsh.exe' @('wlan', 'delete', 'profile', "name=$($Teile[1])")) }
if (-not $Zurueck) {
    if (-not (Get-Service WlanSvc -ErrorAction SilentlyContinue) -or (Get-Service WlanSvc).Status -ne 'Running') { Zeile $ssid 'info' 'Dieses Gerät hat kein WLAN'; Fertig }
    netsh.exe wlan show profile "name=$ssid" *> $null; $da = $LASTEXITCODE -eq 0
    # Der Schlüssel lässt sich nicht vergleichen, ohne ihn auszulesen. Ob er neu ist, zeigt seine Prüfsumme.
    $sha = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes("$env:COMPUTERNAME|$ssid|$sicherheit|$schluessel|$verborgen"))) -replace '-', ''
    $gemerktSha = if (Test-Path -LiteralPath $MerkPfad) { (Get-Item -LiteralPath $MerkPfad).GetValue('stand') }
    if ($da -and $gemerktSha -eq $sha) { Behalte "wlan|$ssid"; Behalte 'stand'; Zeile $ssid 'ok' }
    elseif ($Pruefen) { Zeile $ssid 'diff' $(if ($da) { 'Nicht von Bastion eingerichtet' } else { 'Fehlt' }) }
    else {
        $art = switch ("$sicherheit") { 'WPA3' { 'WPA3SAE' } 'Offen' { 'open' } default { 'WPA2PSK' } }
        $schutz = if ($art -eq 'open') { '<encryption>none</encryption><useOneX>false</useOneX></authEncryption>' } else { "<encryption>AES</encryption><useOneX>false</useOneX></authEncryption><sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>$(X $schluessel)</keyMaterial></sharedKey>" }
        $xml = "<?xml version=`"1.0`"?><WLANProfile xmlns=`"http://www.microsoft.com/networking/WLAN/profile/v1`"><name>$(X $ssid)</name><SSIDConfig><SSID><name>$(X $ssid)</name></SSID><nonBroadcast>$(if ($verborgen -eq $true) { 'true' } else { 'false' })</nonBroadcast></SSIDConfig><connectionType>ESS</connectionType><connectionMode>auto</connectionMode><MSM><security><authEncryption><authentication>$art</authentication>$schutz</security></MSM></WLANProfile>"
        $ordner = Join-Path $env:SystemRoot 'Temp\' ; $datei = Join-Path $ordner "bastion-$([guid]::NewGuid().ToString('N')).xml"
        try {
            # Erst leer anlegen und sperren, dann den Schlüssel hineinschreiben.
            [IO.File]::WriteAllText($datei, ''); [void](Programm 'icacls.exe' @($datei, '/inheritance:r', '/grant', '*S-1-5-18:F'))
            [IO.File]::WriteAllText($datei, $xml, (New-Object Text.UTF8Encoding($false)))
            if (-not $da) { Merke "wlan|$ssid" @{ neu = $true } } else { Behalte "wlan|$ssid" }
            [void](Programm 'netsh.exe' @('wlan', 'add', 'profile', "filename=$datei", 'user=all'))
            if (-not (Test-Path -LiteralPath $MerkPfad)) { New-Item -Path $MerkPfad -Force | Out-Null }
            New-ItemProperty -LiteralPath $MerkPfad -Name 'stand' -Value $sha -Force | Out-Null; Behalte 'stand'
            Zeile $ssid 'changed' 'Eingerichtet'
        }
        catch { Zeile $ssid 'failed' "$($_.Exception.Message)" }
        finally { Remove-Item -LiteralPath $datei -Force -ErrorAction SilentlyContinue }
    }
}
Stelle-Zurueck
if ($Zurueck) { Vergiss 'stand' }
Fertig
