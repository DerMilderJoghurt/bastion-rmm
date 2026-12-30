# Wiederherstellungspunkt. Windows Server kennt keine.
if ((Get-CimInstance Win32_OperatingSystem).ProductType -ne 1) { Zeile 'Wiederherstellungspunkt' 'failed' 'Windows Server kennt keine Wiederherstellungspunkte.'; Fertig }
$pfad = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'
Enable-ComputerRestore -Drive "$env:SystemDrive\"
# Windows legt sonst höchstens einen am Tag an und meldet trotzdem keinen Fehler.
$alt = (Get-Item -LiteralPath $pfad).GetValue('SystemRestorePointCreationFrequency', $null)
$davor = @(Get-ComputerRestorePoint | ForEach-Object { $_.SequenceNumber })
try {
    New-ItemProperty -LiteralPath $pfad -Name 'SystemRestorePointCreationFrequency' -Value 0 -PropertyType DWord -Force | Out-Null
    Checkpoint-Computer -Description $(if ($text) { "Bastion: $text" } else { 'Bastion' }) -RestorePointType 'MODIFY_SETTINGS'
}
finally {
    if ($null -eq $alt) { Remove-ItemProperty -LiteralPath $pfad -Name 'SystemRestorePointCreationFrequency' -ErrorAction SilentlyContinue } else { New-ItemProperty -LiteralPath $pfad -Name 'SystemRestorePointCreationFrequency' -Value $alt -PropertyType DWord -Force | Out-Null }
}
$neu = @(Get-ComputerRestorePoint | Where-Object { $davor -notcontains $_.SequenceNumber } | Select-Object -Last 1)
if ($neu.Count) { Zeile 'Wiederherstellungspunkt' 'changed' "Nummer $($neu[0].SequenceNumber)"; Fertig 'Wiederherstellungspunkt angelegt' @{ nummer = [int]$neu[0].SequenceNumber } }
Zeile 'Wiederherstellungspunkt' 'failed' 'Windows hat keinen angelegt, vielleicht ist zu wenig Platz dafür frei.'
Fertig
