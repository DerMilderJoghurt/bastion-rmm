#Requires -Version 5.1
<#
.SYNOPSIS
    Entfernt den Bastion Agent restlos: Dienst, Programm, Daten, Logs, Zusatzprogramme und Registrierung.
.DESCRIPTION
    Läuft auch, wenn der Agent kaputt oder schon halb entfernt ist. In einer PowerShell als Administrator starten.
    Ende mit 0 = alles weg, 1 = etwas ist geblieben (steht in der Ausgabe), 2 = nicht ausgeführt.
.PARAMETER Quiet
    Ohne Rückfrage, für unbeaufsichtigte Läufe.
.PARAMETER ResultFile
    Dorthin schreibt das Skript, was sich außer dem Agent selbst nicht entfernen ließ. Daraus meldet der Agent das Ergebnis.
#>
param([switch] $Quiet, [string] $ResultFile)

function Remove-BastionAgent([switch] $Quiet, [string] $ResultFile) {
    $ErrorActionPreference = 'SilentlyContinue'
    $ProgressPreference = 'SilentlyContinue'
    $service = 'BastionAgent'
    $guard = 'BastionAgentGuard'
    $program = Join-Path $env:ProgramFiles 'BastionRMM'
    # In einer 32-Bit-PowerShell zeigt ProgramFiles auf den falschen Ordner.
    if ($env:ProgramW6432) { $program = Join-Path $env:ProgramW6432 'BastionRMM' }
    $data = Join-Path $env:ProgramData 'BastionRMM'
    $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
    $problems = @()

    $me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Write-Host 'Bitte in einer PowerShell als Administrator starten.' -ForegroundColor Red
        return 2
    }
    if (-not $Quiet) {
        $answer = $null
        try { $answer = Read-Host "Bastion Agent auf '$env:COMPUTERNAME' restlos entfernen? [j/N]" -ErrorAction Stop }
        catch { Write-Host 'Hier kann niemand antworten. Ohne Rückfrage geht es mit -Quiet.' -ForegroundColor Red; return 2 }
        if ($answer -notmatch '^[jy]') { Write-Host 'Abgebrochen.'; return 2 }
    }

    # ---- Dienste und Prozesse ----
    # Merker: Der Dienst meldet sich beim Beenden in Bastion ab und legt den Wächter nicht neu an.
    if ((Get-Service $service) -and (Test-Path -LiteralPath $data)) { New-Item (Join-Path $data 'uninstalling') -ItemType File -Force | Out-Null }
    # Zuerst die geplante Aufgabe und der Wächter, sonst starten sie den Agent wieder.
    & schtasks.exe /delete /tn $guard /f 2>&1 | Out-Null
    if (Get-Service $guard) {
        & sc.exe stop $guard | Out-Null
        for ($i = 0; $i -lt 20 -and (Get-Service $guard).Status -ne 'Stopped'; $i++) { Start-Sleep 1 }
        & sc.exe delete $guard | Out-Null
    }
    if (Get-Service $service) {
        # Nicht Stop-Service, das wartet auf einen hängenden Dienst ohne Ende.
        & sc.exe stop $service | Out-Null
        for ($i = 0; $i -lt 45 -and (Get-Service $service).Status -ne 'Stopped'; $i++) { Start-Sleep 1 }
        & sc.exe delete $service | Out-Null
    }
    foreach ($task in 'BastionAgentRestart', 'BastionAgentCleanup') { & schtasks.exe /delete /tn $task /f 2>&1 | Out-Null }
    $all = @(Get-CimInstance Win32_Process)
    # Läuft das Skript in der Shell von Bastion, gehören die Prozesse darüber zum Agent. Sie enden von selbst.
    $keep = @()
    for ($id = $PID; $id -and $keep -notcontains $id; $id = ($all | Where-Object ProcessId -eq $id).ParentProcessId) { $keep += $id }
    $all | Where-Object { $_.ExecutablePath -and $keep -notcontains $_.ProcessId -and ($_.ExecutablePath.StartsWith("$program\", 'OrdinalIgnoreCase') -or $_.ExecutablePath.StartsWith("$data\", 'OrdinalIgnoreCase')) } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force }

    # ---- RustDesk: Was Bastion installiert hat, geht mit. Ein übernommenes bleibt, nur das Passwort von Bastion gilt nicht mehr. ----
    $state = Get-Content -LiteralPath (Join-Path $data 'rustdesk.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $key = $machine.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RustDesk')
    $folder = if ($key) { $key.GetValue('InstallLocation') }
    if (-not $folder) { $folder = Join-Path (Split-Path $program) 'RustDesk' }
    $rustdesk = Join-Path $folder 'RustDesk.exe'
    if ($state -and (Test-Path -LiteralPath $rustdesk)) {
        $run = {
            param($seconds, $list)
            # Leere Werte brauchen eigene Anführungszeichen, sonst fallen sie weg.
            $out = [IO.Path]::GetTempFileName()
            $p = Start-Process -FilePath $rustdesk -ArgumentList ($list | ForEach-Object { '"' + $_ + '"' }) -PassThru -WindowStyle Hidden -RedirectStandardOutput $out
            if ($p -and -not $p.WaitForExit($seconds * 1000)) { $p.Kill() }
            Get-Content -LiteralPath $out | Select-Object -Last 1
            Remove-Item -LiteralPath $out -Force
        }
        if ($state.Installed) {
            Write-Host 'RustDesk wird entfernt, Bastion hatte es installiert.'
            & $run 180 @('--uninstall') | Out-Null
            for ($i = 0; $i -lt 60 -and (Test-Path -LiteralPath $rustdesk); $i++) { Start-Sleep 1 }
            if (Test-Path -LiteralPath $rustdesk) { $problems += 'RustDesk ließ sich nicht entfernen' }
        }
        else {
            $replaced = (& $run 30 @('--password', [guid]::NewGuid().ToString('N'))) -eq 'Done!'
            foreach ($option in 'custom-rendezvous-server', 'key', 'relay-server', 'api-server', 'approve-mode', 'verification-method') {
                $value = [string] $state.Before.$option
                if ($option -eq 'approve-mode' -and -not $replaced) { $value = 'click' }
                & $run 30 @('--option', $option, $value) | Out-Null
            }
            Write-Host 'RustDesk bleibt, das Passwort von Bastion gilt nicht mehr.'
        }
    }

    # ---- Paketquellen von Bastion samt Zugangsdaten aus Chocolatey ----
    $root = if ($env:ChocolateyInstall) { $env:ChocolateyInstall } else { Join-Path $env:ProgramData 'chocolatey' }
    $choco = Join-Path $root 'bin\choco.exe'
    $config = Join-Path $root 'config\chocolatey.config'
    if ((Test-Path -LiteralPath $choco) -and (Test-Path -LiteralPath $config)) {
        ([xml](Get-Content -LiteralPath $config -Raw -Encoding UTF8)).SelectNodes('//source') | Where-Object { $_.id -like 'bastion-*' } |
            ForEach-Object { & $choco source remove "--name=$($_.id)" | Out-Null }
    }

    # ---- Registrierung ----
    $machine.DeleteSubKeyTree('SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\BastionRMM Agent', $false)
    foreach ($source in 'BastionAgent', 'bastion-agent', 'Bastion.Agent') { $machine.DeleteSubKeyTree("SYSTEM\CurrentControlSet\Services\EventLog\Application\$source", $false) }
    # Zuordnung der Bastion-Links, aber nicht die von „Bastion Connect“
    $links = $machine.OpenSubKey('SOFTWARE\Classes\bastion-connect\shell\open\command', $true)
    if ($links -and "$($links.GetValue(''))" -like '*\bastion-agent.exe*') {
        $connect = Join-Path (Split-Path $program) 'Bastion Connect\bastion-connect.exe'
        if (Test-Path -LiteralPath $connect) { $links.SetValue('', "`"$connect`" open `"%1`"") }
        else { $links.Close(); $machine.DeleteSubKeyTree('SOFTWARE\Classes\bastion-connect', $false) }
    }

    # ---- Verknüpfungen auf dem Desktop und im Startmenü, nur die vom Agent angelegten ----
    $shortcuts = Get-Content -LiteralPath (Join-Path $program 'tools\connect\shortcuts.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($file in $shortcuts.files) { if ($file -like '*.lnk') { Remove-Item -LiteralPath $file -Force } }

    # ---- Dateien ----
    $profiles = @(Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList' | ForEach-Object { $_.GetValue('ProfileImagePath') } | Where-Object { $_ })
    foreach ($temp in @("$env:windir\Temp", "$env:windir\SystemTemp", $env:TEMP) + @($profiles | ForEach-Object { "$_\AppData\Local\Temp" }) | Select-Object -Unique) {
        foreach ($name in 'bastion-agent', 'bastion-agent-previous', 'bastion-agent.new', 'bastion-guard') { Remove-Item -LiteralPath "$temp\.net\$name" -Recurse -Force }
        Get-ChildItem -LiteralPath $temp -Force | Where-Object {
            $_.Name -in 'bastion-agent', 'bastion-agent.zip' -or $_.Name -match '^bastion-agent-[0-9a-f]{32}$' -or
            # Das Skript einer gerade laufenden Deinstallation löscht sich selbst.
            ($_.Name -like 'bastion-uninstall-*' -and $_.CreationTime -lt (Get-Date).AddHours(-1))
        } | Remove-Item -Recurse -Force
    }
    foreach ($user in $profiles) {
        $settings = "$user\AppData\Roaming\Bastion"
        Remove-Item -LiteralPath "$settings\agent-window.json", "$settings\agent-window-search.json" -Force
        if ((Test-Path -LiteralPath $settings) -and -not (Get-ChildItem -LiteralPath $settings -Force)) { Remove-Item -LiteralPath $settings -Force }
    }
    # Beendete Programme geben ihre Dateien erst nach einem Moment frei.
    for ($i = 0; $i -lt 10; $i++) {
        foreach ($path in $program, $data) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force } }
        if (-not ((Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $data))) { break }
        Start-Sleep 1
    }

    # ---- Ergebnis ----
    if ($ResultFile) { [IO.File]::WriteAllLines($ResultFile, [string[]] $problems) }
    foreach ($path in $program, $data) { if (Test-Path -LiteralPath $path) { $problems += $path } }
    foreach ($name in $service, $guard) { if (Get-Service $name) { $problems += "Dienst $name (verschwindet nach einem Neustart)" } }
    if ($problems) {
        # Mit -ResultFile kümmert sich der Agent um den Rest und meldet selbst, was daraus wird.
        Write-Host $(if ($ResultFile) { 'Das ließ sich noch nicht entfernen:' } else { 'Nicht alles ließ sich entfernen. Meist hilft ein Neustart und danach ein zweiter Lauf:' }) -ForegroundColor Yellow
        $problems | ForEach-Object { Write-Host "  $_" }
        return 1
    }
    Write-Host 'Bastion Agent restlos entfernt.'
    return 0
}

$bastionResult = Remove-BastionAgent -Quiet:$Quiet -ResultFile $ResultFile | Select-Object -Last 1
# Über „iwr | iex“ schlösse exit das Fenster und damit die Meldung.
if ($PSCommandPath) { exit $bastionResult }
