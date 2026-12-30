# Name nach Muster und Beitritt zur Domäne. Platzhalter, die nur der Server kennt, sind schon ersetzt.
$cs = Get-CimInstance Win32_ComputerSystem; $soll = ''
if ($muster) {
    $sn = ("$((Get-CimInstance Win32_BIOS).SerialNumber)" -replace '[^A-Za-z0-9]', '')
    if ($sn -match '^(ToBeFilledByOEM|DefaultString|SystemSerialNumber|None|0+)$') { $sn = '' }
    $art = if ($cs.PCSystemType -eq 2) { 'NB' } elseif ((Get-CimInstance Win32_OperatingSystem).ProductType -ne 1) { 'SRV' } else { 'PC' }
    $soll = [regex]::Replace($muster, '\{(Seriennummer|Art)(?::(\d+))?\}', { param($m) $w = if ($m.Groups[1].Value -eq 'Art') { $art } else { $sn }; if ($m.Groups[2].Success -and $w.Length -gt [int]$m.Groups[2].Value) { $w.Substring($w.Length - [int]$m.Groups[2].Value) } else { $w } })
    if ($muster -match '\{Seriennummer' -and -not $sn) { Zeile 'Name' 'failed' 'Dieses Gerät hat keine brauchbare Seriennummer.'; Fertig }
    $soll = ($soll -replace 'ä', 'ae' -replace 'ö', 'oe' -replace 'ü', 'ue' -replace 'ß', 'ss' -replace '[^A-Za-z0-9-]', '-' -replace '-{2,}', '-').Trim('-').ToUpperInvariant()
    if ($soll.Length -eq 0 -or $soll.Length -gt 15 -or $soll -match '^\d+$') { Zeile 'Name' 'failed' "„$soll“ geht nicht: 1 bis 15 Zeichen, nicht nur Ziffern."; Fertig }
}
$umbenennen = $soll -and $soll -ne $env:COMPUTERNAME
$beitreten = $domaene -and -not ($cs.PartOfDomain -and $cs.Domain -eq $domaene)
if ($muster) { if (-not $umbenennen) { Zeile 'Name' 'ok' $env:COMPUTERNAME } elseif ($Pruefen) { Zeile 'Name' 'diff' "Künftig $soll" } }
if ($domaene) { if (-not $beitreten) { Zeile 'Domäne' 'ok' $cs.Domain } elseif ($Pruefen) { Zeile 'Domäne' 'diff' "Ist: $($cs.Domain)" } }
if (-not $Pruefen -and ($umbenennen -or $beitreten)) {
    if ($domaene -and $cs.DomainRole -ge 4) { Zeile 'Domäne' 'failed' 'Ein Domänencontroller lässt sich so nicht ändern.'; Fertig }
    $konto = if ($benutzer) { New-Object Management.Automation.PSCredential($benutzer, (ConvertTo-SecureString "$kennwort" -AsPlainText -Force)) }
    try {
        if ($beitreten) {
            if (-not $konto) { Zeile 'Domäne' 'failed' 'Für den Beitritt fehlen Benutzer und Kennwort.'; Fertig }
            $w = @{ DomainName = $domaene; Credential = $konto; Force = $true; WarningAction = 'SilentlyContinue' }
            if ($ou) { $w.OUPath = $ou }
            if ($umbenennen) { $w.NewName = $soll; $w.Options = 'JoinWithNewName', 'AccountCreate' }
            Add-Computer @w
            Zeile 'Domäne' 'changed' "Beigetreten, vorher $($cs.Domain)"
            if ($umbenennen) { Zeile 'Name' 'changed' "Künftig $soll" }
        }
        else {
            $w = @{ NewName = $soll; Force = $true; WarningAction = 'SilentlyContinue' }; if ($konto -and $cs.PartOfDomain) { $w.DomainCredential = $konto }
            Rename-Computer @w
            Zeile 'Name' 'changed' "Künftig $soll"
        }
        if ($neustart -eq $true) { [void](Programm 'shutdown.exe' @('/r', '/t', '60', '/c', 'Bastion: Der neue Name gilt nach dem Neustart.')); Zeile 'Neustart' 'info' 'In einer Minute' } else { Zeile 'Neustart' 'info' 'Gilt nach dem nächsten Neustart' }
    }
    catch { Zeile $(if ($beitreten) { 'Domäne' } else { 'Name' }) 'failed' "$($_.Exception.Message)" }
}
Fertig
