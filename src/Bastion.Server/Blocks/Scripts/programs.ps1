# Unerwünschte Programme, je Zeile ein Name, * steht für beliebigen Text.
if ($Zurueck) { Fertig 'Deinstallierte Programme kommen nicht zurück.' }
$orte = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
function Finde([string]$Muster) {
    @(Get-ItemProperty $orte -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -and $_.SystemComponent -ne 1 -and $_.DisplayName -like $Muster })
}
$ausser = @(Zeilen $ausnahmen)
foreach ($m in Zeilen $programme) {
    if (($m -replace '[*?\s]', '').Length -lt 3) { Zeile $m 'failed' 'Der Name ist zu kurz, mindestens drei Zeichen.'; continue }
    $treffer = @(Finde $m | Where-Object { $n = $_.DisplayName; -not @($ausser | Where-Object { $n -like $_ }).Count })
    $apps = @(Get-AppxPackage -AllUsers -ErrorAction SilentlyContinue | Where-Object { $_.Name -like $m -and -not $_.NonRemovable })
    if (-not $treffer.Count -and -not $apps.Count) { Zeile $m 'ok' 'Nicht installiert'; continue }
    foreach ($p in $treffer) {
        $name = "$($p.DisplayName)"
        if ($Pruefen) { Zeile $name 'diff' "Installiert, Version $($p.DisplayVersion)"; continue }
        try {
            $datei = $null; $mit = $null
            if ($p.PSChildName -match '^\{[0-9A-Fa-f-]{36}\}$' -and ($p.WindowsInstaller -eq 1 -or "$($p.UninstallString)" -match 'msiexec')) { $datei = 'msiexec.exe'; $mit = "/x $($p.PSChildName) /qn /norestart" }
            elseif ($p.QuietUninstallString) {
                if ($p.QuietUninstallString -match '^\s*"([^"]+)"\s*(.*)$' -or $p.QuietUninstallString -match '^\s*(.+?\.exe)\s*(.*)$') { $datei = $Matches[1]; $mit = $Matches[2] }
            }
            elseif ($p.UninstallString -match '^\s*"?([^"]*unins\d{3}\.exe)') { $datei = $Matches[1]; $mit = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' }
            if (-not $datei) { Zeile $name 'failed' 'Dafür ist kein Weg ohne Fenster bekannt.'; continue }
            $start = @{ FilePath = $datei; PassThru = $true; WindowStyle = 'Hidden' }; if ($mit) { $start.ArgumentList = $mit }
            $lauf = Start-Process @start
            if (-not $lauf.WaitForExit(900000)) { $lauf.Kill(); Zeile $name 'failed' 'Die Deinstallation wurde nach 15 Minuten nicht fertig.'; continue }
            Start-Sleep -Seconds 3
            if (@(Get-ItemProperty -LiteralPath $p.PSPath -ErrorAction SilentlyContinue).Count) { Zeile $name 'failed' "Noch da, Rückgabewert $($lauf.ExitCode)" } else { Zeile $name 'changed' 'Deinstalliert' }
        }
        catch { Zeile $name 'failed' "$($_.Exception.Message)" }
    }
    foreach ($a in $apps) {
        if ($Pruefen) { Zeile $a.Name 'diff' "Installiert, Version $($a.Version)"; continue }
        try {
            Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -eq $a.Name } | ForEach-Object { Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName | Out-Null }
            Remove-AppxPackage -Package $a.PackageFullName -AllUsers; Zeile $a.Name 'changed' 'Deinstalliert'
        }
        catch { Zeile $a.Name 'failed' "$($_.Exception.Message)" }
    }
}
Fertig
