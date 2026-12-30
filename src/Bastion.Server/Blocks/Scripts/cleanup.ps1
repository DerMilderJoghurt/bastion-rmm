# Aufräumen. $modus check zeigt nur, wie viel frei würde.
function Groesse([string[]]$Pfade) { $n = [int64]0; foreach ($p in $Pfade) { if (Test-Path -LiteralPath $p) { Get-ChildItem -LiteralPath $p -Recurse -Force -File -Attributes !ReparsePoint -ErrorAction SilentlyContinue | ForEach-Object { $n += $_.Length } } }; $n }
function Mb([int64]$n) { if ($n -ge 1GB) { '{0:N1} GB' -f ($n / 1GB) } else { '{0:N0} MB' -f ($n / 1MB) } }
$frei = @{ summe = [int64]0 }
function Leere([string]$Titel, [string[]]$Pfade, [int]$Tage) {
    $grenze = (Get-Date).AddDays(-$Tage); $weg = [int64]0; $rest = 0
    foreach ($p in $Pfade) {
        if (-not (Test-Path -LiteralPath $p)) { continue }
        # Verknüpfungen in andere Ordner nie verfolgen.
        $dateien = @(Get-ChildItem -LiteralPath $p -Recurse -Force -File -Attributes !ReparsePoint -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -lt $grenze })
        foreach ($d in $dateien) { if ($Pruefen) { $weg += $d.Length } else { try { $n = $d.Length; Remove-Item -LiteralPath $d.FullName -Force -ErrorAction Stop; $weg += $n } catch { $rest++ } } }
        if (-not $Pruefen) {
            Get-ChildItem -LiteralPath $p -Recurse -Force -Directory -Attributes !ReparsePoint -ErrorAction SilentlyContinue | Sort-Object { $_.FullName.Length } -Descending | Where-Object { $_.LastWriteTime -lt $grenze -and -not @(Get-ChildItem -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue).Count } | Remove-Item -Force -ErrorAction SilentlyContinue
        }
    }
    $frei.summe += $weg
    Zeile $Titel 'info' "$(Mb $weg)$(if ($rest) { ", $rest Dateien gerade in Benutzung" })"
}
$profile_ = @(Get-CimInstance Win32_UserProfile | Where-Object { -not $_.Special -and $_.LocalPath })
$vorher = (Get-PSDrive ($env:SystemDrive[0])).Free
if ($temp -ne $false) { Leere 'Temporäre Dateien' (@("$env:SystemRoot\Temp") + @($profile_ | ForEach-Object { "$($_.LocalPath)\AppData\Local\Temp" })) 2 }
if ($papierkorb -eq $true) {
    $n = [int64]0; foreach ($l in Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3') { $n += Groesse @("$($l.DeviceID)\`$Recycle.Bin") }
    if (-not $Pruefen) { foreach ($l in Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3') { Get-ChildItem -LiteralPath "$($l.DeviceID)\`$Recycle.Bin" -Force -ErrorAction SilentlyContinue | Get-ChildItem -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'desktop.ini' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue } }
    $frei.summe += $n; Zeile 'Papierkorb' 'info' (Mb $n)
}
if ($updates -eq $true) {
    $ordner = "$env:SystemRoot\SoftwareDistribution\Download"
    if (-not $Pruefen) { $lief = (Get-Service wuauserv).Status -eq 'Running'; Stop-Service wuauserv -Force -ErrorAction SilentlyContinue }
    Leere 'Heruntergeladene Updates' @($ordner) 7
    if (-not $Pruefen -and $lief) { Start-Service wuauserv -ErrorAction SilentlyContinue }
    Leere 'Zwischenspeicher der Übermittlung' @("$env:SystemRoot\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache") 7
    if (-not $Pruefen) {
        $davor = (Get-PSDrive ($env:SystemDrive[0])).Free
        try { [void](Programm 'dism.exe' @('/Online', '/Cleanup-Image', '/StartComponentCleanup', '/Quiet', '/NoRestart')); $n = [math]::Max(0, (Get-PSDrive ($env:SystemDrive[0])).Free - $davor); $frei.summe += $n; Zeile 'Ersetzte Systemdateien' 'info' (Mb $n) } catch { Zeile 'Ersetzte Systemdateien' 'failed' "$($_.Exception.Message)" }
    }
    else { Zeile 'Ersetzte Systemdateien' 'info' 'Wie viel, zeigt Windows erst beim Aufräumen' }
}
if ($abbilder -eq $true) { Leere 'Speicherabbilder und Fehlerberichte' @("$env:SystemRoot\Minidump", "$env:SystemRoot\LiveKernelReports", "$env:ProgramData\Microsoft\Windows\WER\ReportQueue", "$env:ProgramData\Microsoft\Windows\WER\ReportArchive") 7 }
if ($windowsAlt -eq $true -and (Test-Path -LiteralPath "$env:SystemDrive\Windows.old")) {
    $n = Groesse @("$env:SystemDrive\Windows.old")
    if ($Pruefen) { $frei.summe += $n; Zeile 'Vorherige Windows-Installation' 'info' (Mb $n) }
    else {
        try {
            $alt = "$env:SystemDrive\Windows.old"
            takeown.exe /F $alt /R /A /D Y *> $null; if ($LASTEXITCODE -ne 0) { takeown.exe /F $alt /R /A /D J *> $null }
            icacls.exe $alt /grant '*S-1-5-32-544:F' /T /C /Q *> $null
            cmd.exe /c "rd /s /q `"$alt`"" *> $null
            if (Test-Path -LiteralPath $alt) { Zeile 'Vorherige Windows-Installation' 'failed' 'Der Ordner ließ sich nicht ganz löschen.' } else { $frei.summe += $n; Zeile 'Vorherige Windows-Installation' 'info' (Mb $n) }
        }
        catch { Zeile 'Vorherige Windows-Installation' 'failed' "$($_.Exception.Message)" }
    }
}
if ($alteProfile -eq $true) {
    $tage = if ($profilTage) { [int]$profilTage } else { 180 }; $grenze = (Get-Date).AddDays(-$tage)
    $behalten = @(Zeilen $profileBehalten | ForEach-Object { $_.ToLowerInvariant() })
    foreach ($p in $profile_) {
        # Nie ein geladenes Profil und nie eins, dessen letzte Nutzung Windows nicht kennt.
        $name = Split-Path $p.LocalPath -Leaf
        if ($p.Loaded -or -not $p.LastUseTime -or $p.LastUseTime -ge $grenze -or $behalten -contains $name.ToLowerInvariant() -or $p.SID -match '-500$') { continue }
        # Virenscanner und Suche verändern LastUseTime. Zählt deshalb auch der Ordner der letzten Anmeldung.
        $ntuser = Get-Item -LiteralPath "$($p.LocalPath)\NTUSER.DAT" -Force -ErrorAction SilentlyContinue
        if ($ntuser -and $ntuser.LastWriteTime -ge $grenze) { continue }
        $n = Groesse @($p.LocalPath)
        if ($Pruefen) { $frei.summe += $n; Zeile "Profil $name" 'info' "$(Mb $n), zuletzt $($p.LastUseTime.ToString('dd.MM.yyyy'))"; continue }
        try { Remove-CimInstance -InputObject $p; $frei.summe += $n; Zeile "Profil $name" 'info' "$(Mb $n), gelöscht" } catch { Zeile "Profil $name" 'failed' "$($_.Exception.Message)" }
    }
}
$jetzt = (Get-PSDrive ($env:SystemDrive[0])).Free
$satz = if ($Pruefen) { "$(Mb $frei.summe) würden frei" } else { "$(Mb ([math]::Max($frei.summe, $jetzt - $vorher))) frei gemacht" }
if (@($Block.Zeilen | Where-Object { $_.state -eq 'failed' }).Count) { $satz = "$satz, nicht alles ging" }
Fertig $satz @{ freiMb = [math]::Round($frei.summe / 1MB); plattefreiMb = [math]::Round($jetzt / 1MB) }
