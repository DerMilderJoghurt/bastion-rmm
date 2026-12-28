# Bastion Connect für Windows. Bastion trägt beim Abruf Adresse und Prüfsumme ein. Aufruf: siehe Bastion, Benutzermenü, „Bastion Connect“.
# Entfernen: Windows-Einstellungen, Apps. Meldungen ohne Umlaute: Mit curl.exe geladen kennt PowerShell die Kodierung nicht.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072
$bastionDir = Join-Path $env:TEMP ('bastion-connect-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $bastionDir | Out-Null
try {
    $bastionSetup = Join-Path $bastionDir 'Bastion-Connect-Setup.exe'
    Write-Host 'Bastion Connect @VERSION@ wird geladen ...'
    @DOWNLOAD@
    if ((Get-FileHash -Algorithm SHA256 -Path $bastionSetup).Hash -ne '@SHA256@') { throw 'Die heruntergeladene Datei ist nicht in Ordnung. Abbruch.' }
    Write-Host 'Bastion Connect wird installiert ...'
    # Eine frühere Version wird ersetzt, offene Verbindungen enden dabei. Eingetragene Server bleiben.
    $bastionAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if ($bastionAdmin) { $bastionRun = Start-Process -FilePath $bastionSetup -ArgumentList 'install', '--quiet' -Wait -PassThru -RedirectStandardOutput "$bastionDir\out.txt" }
    else { $bastionRun = Start-Process -FilePath $bastionSetup -ArgumentList 'install', '--quiet' -Wait -PassThru -Verb RunAs }
    if ($bastionRun.ExitCode -ne 0) {
        $bastionText = if (Test-Path "$bastionDir\out.txt") { (Get-Content -Raw -Encoding UTF8 "$bastionDir\out.txt") }
        throw "Die Installation ist fehlgeschlagen (Code $($bastionRun.ExitCode)). $bastionText"
    }
    Write-Host 'Fertig. Klicke in Bastion am Geraet auf den gewuenschten Punkt im Menue "VPN".'
}
finally {
    # Nicht mit Remove-Item: Steht in TEMP ein kurzer Name wie ERIKA~1.BEI, bricht es in Windows PowerShell 5.1 ab, auch mit "SilentlyContinue".
    foreach ($bastionTry in 1..3) { try { [IO.Directory]::Delete($bastionDir, $true); break } catch { Start-Sleep -Milliseconds 300 } }
}
