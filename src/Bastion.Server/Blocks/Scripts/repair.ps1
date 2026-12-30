# Windows reparieren: erst das Abbild, dann die Systemdateien, sonst holt sfc kaputte Teile.
$ergebnis = @{}
if ($pruefenPlatte -eq $true) {
    try { $r = Repair-Volume -DriveLetter $env:SystemDrive[0] -Scan; Zeile 'Dateisystem' $(if ("$r" -eq 'NoErrorsFound') { 'ok' } else { 'diff' }) $(if ("$r" -eq 'NoErrorsFound') { '' } else { "$r, beim nächsten Neustart mit chkdsk /f beheben" }) } catch { Zeile 'Dateisystem' 'failed' "$($_.Exception.Message)" }
}
if ($abbild -ne $false) {
    try {
        $h = Repair-WindowsImage -Online -CheckHealth
        if (-not $Pruefen) { $h = Repair-WindowsImage -Online -RestoreHealth -NoRestart }
        else { $h = Repair-WindowsImage -Online -ScanHealth }
        $gut = "$($h.ImageHealthState)" -eq 'Healthy'
        Zeile 'Windows-Abbild' $(if ($gut) { 'ok' } elseif ($Pruefen) { 'diff' } else { 'failed' }) $(if ($gut) { '' } else { "$($h.ImageHealthState)" })
        if ($h.RestartNeeded) { Zeile 'Neustart' 'info' 'Für die Reparatur ist ein Neustart nötig' }
    }
    catch { Zeile 'Windows-Abbild' 'failed' "$($_.Exception.Message)" }
}
if ($systemdateien -ne $false) {
    $aus = (& sfc.exe $(if ($Pruefen) { '/verifyonly' } else { '/scannow' }) 2>&1 | Out-String) -replace "`0", ''
    $log = Join-Path $env:SystemRoot 'Logs\CBS\CBS.log'; $rest = @()
    # sfc meldet kein brauchbares Ergebnis, was nicht ging, steht nur im Protokoll.
    if (Test-Path -LiteralPath $log) { $ab = (Get-Date).AddHours(-2); $rest = @(Select-String -LiteralPath $log -Pattern '\[SR\] Cannot (repair|verify)' -ErrorAction SilentlyContinue | Where-Object { $d = [datetime]::MinValue; -not [datetime]::TryParse($_.Line.Substring(0, [math]::Min(19, $_.Line.Length)), [ref]$d) -or $d -ge $ab } | ForEach-Object { if ($_.Line -match '\[SR\] Cannot (?:repair|verify)[^"]*"?([^"\],]+)') { $Matches[1].Trim() } } | Select-Object -Unique) }
    Zeile 'Systemdateien' $(if ($rest.Count) { if ($Pruefen) { 'diff' } else { 'failed' } } else { 'ok' }) $(if ($rest.Count) { "Nicht repariert: $(($rest | Select-Object -First 5) -join ', ')" } else { '' })
}
if ($updateDienst -eq $true -and -not $Pruefen) {
    # Zwischenspeicher von Windows Update neu anlegen, der alte bleibt einmal als .bak liegen.
    try {
        foreach ($d in 'wuauserv', 'bits', 'cryptsvc') { Stop-Service $d -Force -ErrorAction SilentlyContinue }
        foreach ($o in "$env:SystemRoot\SoftwareDistribution", "$env:SystemRoot\System32\catroot2") { if (Test-Path -LiteralPath $o) { if (Test-Path -LiteralPath "$o.bak") { Remove-Item -LiteralPath "$o.bak" -Recurse -Force }; Rename-Item -LiteralPath $o -NewName "$(Split-Path $o -Leaf).bak" } }
        Zeile 'Windows Update' 'changed' 'Zwischenspeicher neu angelegt'
    }
    catch { Zeile 'Windows Update' 'failed' "$($_.Exception.Message)" }
    finally { foreach ($d in 'cryptsvc', 'bits', 'wuauserv') { Start-Service $d -ErrorAction SilentlyContinue } }
}
Fertig
