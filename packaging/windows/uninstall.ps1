#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$serviceName = 'BastionAgent'
if (Get-Service $serviceName -ErrorAction SilentlyContinue) {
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
Remove-Item (Join-Path $env:ProgramData 'BastionRMM') -Recurse -Force -ErrorAction SilentlyContinue
Write-Host 'Bastion Agent entfernt.'
