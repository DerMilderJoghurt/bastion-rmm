# Steht vor jedem Baustein für Windows. Eingaben sind schon als Variablen da, was leer ist, fehlt.
#   $baustein: unter diesem Namen stehen die alten Werte   $aufraeumen: was die Vorgabe nicht mehr nennt, kommt zurück
#   $modus: check = nur nachsehen, apply = herstellen, revert = alles zurückstellen
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not $modus) { $modus = 'apply' }
$Pruefen = $modus -eq 'check'
$Zurueck = $modus -eq 'revert'
$MerkPfad = "HKLM:\SOFTWARE\Bastion\Vorgaben\$baustein"
$Block = @{ Zeilen = New-Object System.Collections.ArrayList; Benutzt = @{}; Arten = @{}; Werte = @{} }

function Zeile([string]$Name, [string]$Zustand, [string]$Text = '') { [void]$Block.Zeilen.Add([pscustomobject]@{ name = $Name; state = $Zustand; text = ($Text -replace '\s+', ' ').Trim() }) }
function Zeilen([string]$Text) { @("$Text" -split "`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') }) }
function Teile([string]$Text, [int]$Zahl) { $t = @($Text -split ';' | ForEach-Object { $_.Trim() }); while ($t.Count -lt $Zahl) { $t += '' }; , $t }

# ---- Alte Werte ----
# Gemerkt wird nur der Stand vor Bastion, spätere Änderungen überschreiben ihn nicht.
function Merke([string]$Schluessel, $Wert) {
    $Block.Benutzt[$Schluessel] = $true
    if (-not (Test-Path -LiteralPath $MerkPfad)) { New-Item -Path $MerkPfad -Force | Out-Null }
    if ($null -eq (Get-Item -LiteralPath $MerkPfad).GetValue($Schluessel, $null)) { New-ItemProperty -LiteralPath $MerkPfad -Name $Schluessel -Value (ConvertTo-Json -InputObject $Wert -Compress -Depth 6) -PropertyType String -Force | Out-Null }
}
function Behalte([string]$Schluessel) { $Block.Benutzt[$Schluessel] = $true }
function Gemerkt { if (Test-Path -LiteralPath $MerkPfad) { @((Get-Item -LiteralPath $MerkPfad).GetValueNames()) } else { @() } }
function Vergiss([string]$Schluessel) { $k = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SOFTWARE\Bastion\Vorgaben\$baustein", $true); if ($k) { $k.DeleteValue($Schluessel, $false); $k.Close() } }

$Block.Arten['reg'] = {
    param($Teile, $Alt)
    $pfad = $Teile[1]; $name = $Teile[2]
    if ($Alt.da) {
        if (-not (Test-Path -LiteralPath $pfad)) { New-Item -Path $pfad -Force | Out-Null }
        $wert = $Alt.wert
        if ($Alt.typ -eq 'Binary') { $wert = [byte[]]@($wert) } elseif ($Alt.typ -eq 'MultiString') { $wert = [string[]]@($wert) }
        New-ItemProperty -LiteralPath $pfad -Name $name -Value $wert -PropertyType $Alt.typ -Force | Out-Null
    }
    elseif (Test-Path -LiteralPath $pfad) { Remove-ItemProperty -LiteralPath $pfad -Name $name -Force -ErrorAction SilentlyContinue }
}

# Stellt zurück, was diese Vorgabe früher gesetzt hat und jetzt nicht mehr will.
function Stelle-Zurueck {
    if ($Pruefen -or -not $Zurueck -and $aufraeumen -ne $true) { return }
    foreach ($s in Gemerkt) {
        if ($Block.Benutzt.ContainsKey($s) -or $s -notlike '*|*') { continue }
        $teile = $s -split '\|'
        try {
            $alt = ConvertFrom-Json (Get-Item -LiteralPath $MerkPfad).GetValue($s)
            & $Block.Arten[$teile[0]] $teile $alt
            Vergiss $s
            Zeile $teile[-1] 'changed' 'Zurückgestellt'
        }
        catch { Zeile $teile[-1] 'failed' "$($_.Exception.Message)" }
    }
}

# ---- Ein Wert der Registrierung ----
function Registrierung([string]$Titel, [string]$Pfad, [string]$Name, $Soll, [string]$Typ = 'DWord') {
    $schluessel = "reg|$Pfad|$Name"
    $ist = $null; $artIst = $Typ
    if (Test-Path -LiteralPath $Pfad) {
        $k = Get-Item -LiteralPath $Pfad
        $ist = $k.GetValue($Name, $null, 'DoNotExpandEnvironmentNames')
        if ($null -ne $ist) { $artIst = "$($k.GetValueKind($Name))" }
    }
    if ($null -ne $ist -and "$ist" -ceq "$Soll") { Behalte $schluessel; Zeile $Titel 'ok'; return }
    if ($Pruefen) { Zeile $Titel 'diff' $(if ($null -eq $ist) { 'Nicht gesetzt' } else { "Ist: $ist" }); return }
    try {
        Merke $schluessel @{ da = ($null -ne $ist); typ = $artIst; wert = $ist }
        if (-not (Test-Path -LiteralPath $Pfad)) { New-Item -Path $Pfad -Force | Out-Null }
        New-ItemProperty -LiteralPath $Pfad -Name $Name -Value $Soll -PropertyType $Typ -Force | Out-Null
        Zeile $Titel 'changed' $(if ($null -eq $ist) { 'Gesetzt' } else { "Vorher: $ist" })
    }
    catch { Zeile $Titel 'failed' "$($_.Exception.Message)" }
}

# Führt etwas aus, wenn es nicht schon so ist. $Ist liefert $true, wenn alles stimmt.
function Zustand([string]$Titel, [scriptblock]$Ist, [scriptblock]$Tun, [string]$Abweichung = '') {
    try {
        if (& $Ist) { Zeile $Titel 'ok'; return }
        if ($Pruefen) { Zeile $Titel 'diff' $Abweichung; return }
        & $Tun | Out-Null
        if (& $Ist) { Zeile $Titel 'changed' } else { Zeile $Titel 'failed' 'Die Änderung hat nicht gegriffen.' }
    }
    catch { Zeile $Titel 'failed' "$($_.Exception.Message)" }
}

function Programm([string]$Datei, [string[]]$Mit) {
    $aus = & $Datei @Mit 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path $Datei -Leaf): $($aus.Trim()) ($LASTEXITCODE)" }
    $aus
}

function Fertig([string]$Satz = '', $Werte = $null) {
    $z = @($Block.Zeilen)
    $schlecht = @($z | Where-Object { $_.state -eq 'failed' }); $anders = @($z | Where-Object { $_.state -eq 'diff' }); $neu = @($z | Where-Object { $_.state -eq 'changed' })
    function Namen($x) { (@($x | ForEach-Object { $_.name } | Select-Object -Unique -First 5) -join ', ') + $(if (@($x).Count -gt 5) { ' …' } else { '' }) }
    $status = 'ok'; $code = 0
    if ($schlecht.Count) { $status = 'error'; $code = 1; if (-not $Satz) { $Satz = "Fehlgeschlagen: $(Namen $schlecht)" } }
    elseif ($anders.Count) { $status = 'warn'; $code = 2; if (-not $Satz) { $Satz = "Abweichung: $(Namen $anders)" } }
    elseif (-not $Satz) { $Satz = if ($neu.Count) { "Geändert: $(Namen $neu)" } else { 'Alles wie vorgegeben' } }
    $o = [ordered]@{ rows = $z }
    if ($Werte) { foreach ($k in $Werte.Keys) { $o[$k] = $Werte[$k] } }
    Write-Output (ConvertTo-Json -InputObject ([ordered]@{ status = $status; summary = $Satz; output = $o }) -Compress -Depth 6)
    exit $code
}
trap { Zeile 'Ablauf' 'failed' "$($_.Exception.Message)"; Fertig }
