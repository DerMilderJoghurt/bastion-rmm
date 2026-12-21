#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$serviceName = 'BastionAgent'
if (Get-Service $serviceName -ErrorAction SilentlyContinue) {
    Stop-Service $serviceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $serviceName | Out-Null
}
Remove-Item (Join-Path $env:ProgramFiles 'BastionRMM') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:ProgramData 'BastionRMM') -Recurse -Force -ErrorAction SilentlyContinue
Write-Host 'Bastion Agent entfernt.'
