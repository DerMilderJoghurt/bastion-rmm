# Verschlüsselt erst, wenn der Wiederherstellungsschlüssel nachweislich in Bastion gespeichert ist. $bekannt nennt die Kennungen, die der Server hat.
if ($Zurueck) { Fertig 'Die Verschlüsselung bleibt, wie sie ist.' }
if (-not (Get-Command Get-BitLockerVolume -ErrorAction SilentlyContinue)) { Zeile 'BitLocker' 'info' 'Diese Ausgabe von Windows hat kein BitLocker'; Fertig }
$da = @(Zeilen $bekannt | ForEach-Object { $_.Trim('{', '}').ToUpperInvariant() })
$laufwerke = @(Get-BitLockerVolume | Where-Object { $_.VolumeType -eq 'OperatingSystem' -or $datenlaufwerke -eq $true -and $_.VolumeType -eq 'Data' -and (Get-Volume -DriveLetter $_.MountPoint[0] -ErrorAction SilentlyContinue).DriveType -eq 'Fixed' })
$tpm = Get-Tpm -ErrorAction SilentlyContinue
$sys = $laufwerke | Where-Object { $_.VolumeType -eq 'OperatingSystem' } | Select-Object -First 1
foreach ($v in @($sys) + @($laufwerke | Where-Object { $_.VolumeType -ne 'OperatingSystem' })) {
    if (-not $v) { continue }
    $name = "BitLocker $($v.MountPoint)"
    try {
        $keys = @($v.KeyProtector | Where-Object { $_.KeyProtectorType -eq 'RecoveryPassword' })
        $sicher = @($keys | Where-Object { $da -contains $_.KeyProtectorId.Trim('{', '}').ToUpperInvariant() }).Count -gt 0
        if ($v.ProtectionStatus -eq 'On' -and $sicher) { Zeile $name 'ok' $(if ($v.EncryptionPercentage -lt 100) { "Verschlüsselt gerade, $($v.EncryptionPercentage) %" } else { '' }); continue }
        if ($v.VolumeStatus -eq 'EncryptionInProgress') { Zeile $name 'ok' "Verschlüsselt gerade, $($v.EncryptionPercentage) %"; continue }
        if ($v.VolumeStatus -eq 'DecryptionInProgress') { Zeile $name 'failed' 'Das Laufwerk wird gerade entschlüsselt.'; continue }
        if ($Pruefen) { Zeile $name 'diff' $(if ($v.ProtectionStatus -eq 'On') { 'Der Schlüssel fehlt in Bastion' } else { 'Nicht verschlüsselt' }); continue }
        $system = $v.VolumeType -eq 'OperatingSystem'
        if ($system -and -not ($tpm.TpmPresent -and $tpm.TpmReady)) { Zeile $name 'failed' 'Ohne bereites TPM verschlüsselt Bastion das Systemlaufwerk nicht.'; continue }
        if (-not $system -and $sys.ProtectionStatus -ne 'On') { Zeile $name 'diff' 'Folgt, sobald das Systemlaufwerk verschlüsselt ist'; continue }
        if (-not $keys.Count) { Add-BitLockerKeyProtector -MountPoint $v.MountPoint -RecoveryPasswordProtector -WarningAction SilentlyContinue | Out-Null; $sicher = $false }
        if (-not $sicher) { Zeile $name 'diff' 'Schlüssel angelegt. Verschlüsselt wird, sobald er in Bastion gespeichert ist.'; continue }
        if ($v.VolumeStatus -eq 'FullyEncrypted' -and $v.ProtectionStatus -ne 'On') { Resume-BitLocker -MountPoint $v.MountPoint | Out-Null; Zeile $name 'changed' 'Schutz wieder eingeschaltet'; continue }
        $wie = @{ MountPoint = $v.MountPoint; EncryptionMethod = $(if ($verfahren -eq 'XTS-AES 256') { 'XtsAes256' } else { 'XtsAes128' }); SkipHardwareTest = $true; ErrorAction = 'Stop' }
        if ($nurBelegt -ne $false) { $wie.UsedSpaceOnly = $true }
        if ($system) { Enable-BitLocker @wie -TpmProtector -WarningAction SilentlyContinue | Out-Null }
        else {
            # Datenlaufwerke haben schon einen Schlüssel, danach öffnet sie das Systemlaufwerk von selbst.
            [void](Programm 'manage-bde.exe' (@('-on', $v.MountPoint, '-SkipHardwareTest', '-EncryptionMethod', $(if ($verfahren -eq 'XTS-AES 256') { 'xts_aes256' } else { 'xts_aes128' })) + $(if ($nurBelegt -ne $false) { @('-UsedSpaceOnly') } else { @() })))
            Enable-BitLockerAutoUnlock -MountPoint $v.MountPoint | Out-Null
        }
        Zeile $name 'changed' 'Verschlüsselung gestartet'
    }
    catch { Zeile $name 'failed' "$($_.Exception.Message)" }
}
if (-not $laufwerke.Count) { Zeile 'BitLocker' 'info' 'Kein passendes Laufwerk' }
Fertig
