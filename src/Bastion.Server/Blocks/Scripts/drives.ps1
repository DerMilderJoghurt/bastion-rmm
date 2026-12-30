# Netzlaufwerke je Zeile: Buchstabe; \\server\freigabe; Beschriftung. Verbunden wird bei jeder Anmeldung mit dem Konto des Benutzers.
$ordner = Join-Path $env:ProgramData 'Bastion\Laufwerke'
$datei = Join-Path $ordner "$baustein.ps1"
$run = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
$name = "Bastion Laufwerke $baustein"
$liste = @(foreach ($z in Zeilen $laufwerke) { $b, $ziel, $text = Teile $z 3; [pscustomobject]@{ b = ($b -replace '[^A-Za-z]', '').ToUpperInvariant(); ziel = $ziel; text = $text } })
function Zitat([string]$t) { "'" + ($t -replace "'", "''") + "'" }
$Block.Arten['laufwerke'] = { param($Teile, $Alt) Remove-Item -LiteralPath $datei -Force -ErrorAction SilentlyContinue }
if (-not $Zurueck) {
    $falsch = @($liste | Where-Object { $_.b.Length -ne 1 -or -not $_.ziel.StartsWith('\\') })
    foreach ($f in $falsch) { Zeile "$($f.b): $($f.ziel)" 'failed' 'Bitte so angeben: P; \\server\freigabe' }
    $gut = @($liste | Where-Object { $falsch -notcontains $_ })
    $skript = @('$ErrorActionPreference = ''SilentlyContinue''')
    foreach ($l in $gut) {
        $skript += "`$l = Get-CimInstance Win32_LogicalDisk -Filter `"DeviceID='$($l.b):'`""
        $skript += "if (`$l -and `$l.DriveType -eq 4 -and `$l.ProviderName -ne $(Zitat $l.ziel)) { net.exe use '$($l.b):' /delete /y | Out-Null; `$l = `$null }"
        $skript += "if (-not `$l) { net.exe use '$($l.b):' $(Zitat $l.ziel) /persistent:no | Out-Null }"
        if ($l.text) { $skript += "(New-Object -ComObject Shell.Application).NameSpace('$($l.b):').Self.Name = $(Zitat $l.text)" }
    }
    $inhalt = ($skript -join "`r`n") + "`r`n"
    $befehl = "powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$datei`""
    $gleich = (Test-Path -LiteralPath $datei) -and [IO.File]::ReadAllText($datei) -ceq $inhalt
    if ($gut.Count) {
        if (-not $gleich -and -not $Pruefen) {
            # Nur Administratoren dürfen ändern, was bei jedem Benutzer läuft.
            New-Item -ItemType Directory -Force $ordner | Out-Null
            [void](Programm 'icacls.exe' @($ordner, '/inheritance:r', '/grant', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F', '*S-1-5-32-545:(OI)(CI)RX'))
            Merke 'laufwerke|Netzlaufwerke' @{ neu = $true }
            [IO.File]::WriteAllText($datei, $inhalt, (New-Object Text.UTF8Encoding($true)))
        }
        Behalte 'laufwerke|Netzlaufwerke'
        Registrierung 'Bei der Anmeldung verbinden' $run $name $befehl 'String'
        foreach ($l in $gut) { Zeile "$($l.b): $($l.ziel)" $(if ($gleich) { 'ok' } elseif ($Pruefen) { 'diff' } else { 'changed' }) $(if ($gleich) { '' } elseif ($Pruefen) { 'Fehlt' } else { 'Wird bei der Anmeldung verbunden' }) }
        if (-not $gleich -and -not $Pruefen) {
            # Wer schon angemeldet ist, bekommt sie gleich.
            try {
                $a = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$datei`""
                Register-ScheduledTask -TaskName $name -Action $a -Principal (New-ScheduledTaskPrincipal -GroupId 'S-1-5-32-545') -Force | Out-Null
                Start-ScheduledTask -TaskName $name; Start-Sleep -Seconds 5; Unregister-ScheduledTask -TaskName $name -Confirm:$false
            }
            catch { Zeile 'Angemeldete Benutzer' 'info' 'Laufwerke erscheinen nach der nächsten Anmeldung' }
        }
    }
}
Stelle-Zurueck
Fertig
