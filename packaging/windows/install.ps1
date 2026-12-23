#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installiert den Bastion Agent als Windows-Dienst.
.EXAMPLE
    .\install.ps1 -ServerUrl https://rmm.example.de -EnrollmentToken TOKEN
.EXAMPLE
    .\install.ps1 -ServerUrl https://rmm.example.de -EnrollmentToken TOKEN -ServerCertificateThumbprint AB12...
    Fingerabdruck nur bei selbstsigniertem Server-Zertifikat angeben.
#>
param(
    [Parameter(Mandatory)] [string] $ServerUrl,
    [Parameter(Mandatory)] [string] $EnrollmentToken,
    [string] $ServerCertificateThumbprint = ''
)
$ErrorActionPreference = 'Stop'

$serviceName = 'BastionAgent'
$description = 'Agent für Bastion RMM'
$installDir  = Join-Path $env:ProgramFiles 'BastionRMM'
$dataDir     = Join-Path $env:ProgramData 'BastionRMM'

if (Get-Service $serviceName -ErrorAction SilentlyContinue) {
    Stop-Service $serviceName -Force -ErrorAction SilentlyContinue
}
# Ohne Dienst sind das Reste einer früheren Deinstallation.
else { Remove-Item $installDir, $dataDir -Recurse -Force -ErrorAction SilentlyContinue }
Remove-Item (Join-Path $dataDir 'previous.json') -Force -ErrorAction SilentlyContinue

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'bastion-agent.exe') $installDir -Force
$settings = Join-Path $PSScriptRoot 'appsettings.json'
if (Test-Path $settings) { Copy-Item $settings $installDir -Force }

# Datenverzeichnis nur für SYSTEM und Administratoren
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
icacls $dataDir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null

@{ Bastion = @{ ServerUrl = $ServerUrl; EnrollmentToken = $EnrollmentToken; ServerCertificateThumbprint = $ServerCertificateThumbprint } } |
    ConvertTo-Json | Set-Content -Path (Join-Path $dataDir 'config.json') -Encoding UTF8

$exe = Join-Path $installDir 'bastion-agent.exe'
if (-not (Get-Service $serviceName -ErrorAction SilentlyContinue)) {
    New-Service -Name $serviceName -BinaryPathName "`"$exe`"" -DisplayName 'Bastion RMM Agent' `
        -Description $description -StartupType Automatic | Out-Null
    # Bei Absturz nach 10 Sekunden neu starten
    sc.exe failure $serviceName reset= 86400 actions= restart/10000/restart/10000/restart/60000 | Out-Null
}
# Auch bei bestehendem Dienst setzen, damit eine falsch kodierte Beschreibung aus älteren Versionen korrigiert wird.
Set-Service -Name $serviceName -Description $description
Start-Service $serviceName
Write-Host 'Bastion Agent installiert und gestartet.'
