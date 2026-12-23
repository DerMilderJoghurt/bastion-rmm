#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$serviceName = 'BastionAgent'
if (Get-Service $serviceName -ErrorAction SilentlyContinue) {
    # Merker: Der Dienst meldet sich beim Beenden in Bastion ab.
    $data = Join-Path $env:ProgramData 'BastionRMM'
    if (Test-Path $data) { New-Item (Join-Path $data 'uninstalling') -ItemType File -Force -ErrorAction SilentlyContinue | Out-Null }
    Stop-Service $serviceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $serviceName | Out-Null
}
Remove-Item 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\BastionRMM Agent' -Recurse -Force -ErrorAction SilentlyContinue
# Zuordnung der Bastion-Links, aber nicht die von „Bastion Connect“
$links = 'HKLM:\SOFTWARE\Classes\bastion-connect'
$key = Get-Item "$links\shell\open\command" -ErrorAction SilentlyContinue
$command = if ($key) { $key.GetValue('') } else { '' }
if ($command -like '*\bastion-agent.exe*') { Remove-Item $links -Recurse -Force -ErrorAction SilentlyContinue }
Remove-Item (Join-Path $env:ProgramFiles 'BastionRMM') -Recurse -Force -ErrorAction SilentlyContinue
# Nur die Zugangsdaten bleiben, lesbar nur für SYSTEM und Administratoren: Nach einer Neuinstallation bekommt das Gerät damit seinen Eintrag in Bastion zurück.
$data = Join-Path $env:ProgramData 'BastionRMM'
if (Test-Path $data) {
    $state = Join-Path $data 'state.json'
    if (Test-Path $state) { Move-Item $state (Join-Path $data 'previous.json') -Force }
    Get-ChildItem $data -Force | Where-Object { $_.Name -ne 'previous.json' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    if (-not (Get-ChildItem $data -Force)) { Remove-Item $data -Force -ErrorAction SilentlyContinue }
}
Write-Host 'Bastion Agent entfernt.'
