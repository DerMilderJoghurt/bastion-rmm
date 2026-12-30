# Drucker je Zeile: Name; Adresse; Treiber. Adresse ist eine IP oder ein Name im Netz, oder \\server\drucker.
$Block.Arten['drucker'] = { param($Teile, $Alt) Get-Printer -Name $Teile[1] -ErrorAction SilentlyContinue | Remove-Printer; Get-PrinterPort -Name "Bastion_$($Teile[1])" -ErrorAction SilentlyContinue | Remove-PrinterPort -ErrorAction SilentlyContinue }
$Block.Arten['freigabe'] = { param($Teile, $Alt) [void](Programm 'rundll32.exe' @('printui.dll,PrintUIEntry', '/gd', "/n$($Teile[1])", '/q')) }
if (-not $Zurueck) {
    foreach ($z in Zeilen $drucker) {
        $name, $adresse, $treiber = Teile $z 3
        try {
            if ($name.StartsWith('\\')) { $adresse = $name }
            if ($adresse.StartsWith('\\')) {
                # Für alle Benutzer, sichtbar nach der nächsten Anmeldung.
                $da = Test-Path -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Control\Print\Connections\$($adresse -replace '\\', ',')"
                if ($da) { Behalte "freigabe|$adresse"; Zeile $adresse 'ok'; continue }
                if ($Pruefen) { Zeile $adresse 'diff' 'Fehlt'; continue }
                Merke "freigabe|$adresse" @{ neu = $true }
                [void](Programm 'rundll32.exe' @('printui.dll,PrintUIEntry', '/ga', "/n$adresse", '/q'))
                Zeile $adresse 'changed' 'Verbunden, sichtbar nach der nächsten Anmeldung'
                continue
            }
            if (-not $adresse) { Zeile $name 'failed' 'Die Adresse fehlt.'; continue }
            if (-not $treiber) { $treiber = 'Microsoft IPP Class Driver' }
            $ist = Get-Printer -Name $name -ErrorAction SilentlyContinue
            $port = if ($ist) { Get-PrinterPort -Name $ist.PortName -ErrorAction SilentlyContinue }
            if ($ist -and $ist.DriverName -eq $treiber -and $port.PrinterHostAddress -eq $adresse) { Behalte "drucker|$name"; Zeile $name 'ok'; continue }
            if ($Pruefen) { Zeile $name 'diff' $(if ($ist) { 'Adresse oder Treiber anders' } else { 'Fehlt' }); continue }
            if (-not (Get-PrinterDriver -Name $treiber -ErrorAction SilentlyContinue)) { Add-PrinterDriver -Name $treiber }
            $p = "Bastion_$name"; $da = Get-PrinterPort -Name $p -ErrorAction SilentlyContinue
            if ($da -and $da.PrinterHostAddress -ne $adresse) { $p = "Bastion_${name}_$adresse"; $da = Get-PrinterPort -Name $p -ErrorAction SilentlyContinue }
            if (-not $da) { Add-PrinterPort -Name $p -PrinterHostAddress $adresse }
            if ($ist) { Set-Printer -Name $name -PortName $p -DriverName $treiber; Behalte "drucker|$name" }
            else { Merke "drucker|$name" @{ neu = $true }; Add-Printer -Name $name -PortName $p -DriverName $treiber }
            Zeile $name 'changed' $(if ($ist) { 'Angepasst' } else { 'Angelegt' })
        }
        catch { Zeile $name 'failed' "$($_.Exception.Message)" }
    }
}
Stelle-Zurueck
Fertig
