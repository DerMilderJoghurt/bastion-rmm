# Trennt das Gerät vom Netz, nur der Agent darf noch hinaus. $modus revert hebt es auf, eine geplante Aufgabe tut es nach $minuten von selbst.
$ordner = Join-Path $env:ProgramData 'Bastion\Isolierung'; $sicherung = Join-Path $ordner 'vorher.wfw'; $rueck = Join-Path $ordner 'aufheben.ps1'; $aufgabe = 'Bastion Isolierung aufheben'
$isoliert = Test-Path -LiteralPath $sicherung
if ($Zurueck) {
    if (-not $isoliert) { Zeile 'Isolierung' 'ok' 'Das Gerät ist nicht isoliert'; Fertig }
    & $rueck; if (Test-Path -LiteralPath $sicherung) { Zeile 'Isolierung' 'failed' 'Die Firewall ließ sich nicht zurückstellen.' } else { Zeile 'Isolierung' 'changed' 'Aufgehoben' }
    Fertig
}
if ($Pruefen) { Zeile 'Isolierung' $(if ($isoliert) { 'ok' } else { 'diff' }) $(if ($isoliert) { 'Aktiv' } else { 'Nicht aktiv' }); Fertig }
$minuten = if ($minuten) { [math]::Max(5, [int]$minuten) } else { 240 }
$dienst = Get-CimInstance Win32_Service -Filter "Name='BastionAgent'"
$agent = if ($dienst -and $dienst.PathName -match '^\s*"([^"]+)"' -or $dienst -and $dienst.PathName -match '^\s*(\S+\.exe)') { $Matches[1] }
if (-not $agent -or -not (Test-Path -LiteralPath $agent)) { Zeile 'Isolierung' 'failed' 'Der Agent ist nicht zu finden. Ohne ihn wäre das Gerät nicht mehr erreichbar.'; Fertig }
if ((Get-Service mpssvc).Status -ne 'Running') { Zeile 'Isolierung' 'failed' 'Die Windows-Firewall läuft nicht.'; Fertig }
New-Item -ItemType Directory -Force $ordner | Out-Null
[void](Programm 'icacls.exe' @($ordner, '/inheritance:r', '/grant', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F'))
if (-not $isoliert) { [void](Programm 'netsh.exe' @('advfirewall', 'export', $sicherung)) }
$text = @"
`$s = '$($sicherung -replace "'", "''")'
netsh.exe advfirewall import `$s | Out-Null
if (`$LASTEXITCODE -eq 0) { Remove-Item -LiteralPath `$s -Force; Unregister-ScheduledTask -TaskName '$aufgabe' -Confirm:`$false -ErrorAction SilentlyContinue }
"@
[IO.File]::WriteAllText($rueck, $text, (New-Object Text.UTF8Encoding($true)))
# Erst der Rückweg, dann die Sperre. Die Aufgabe holt einen verpassten Zeitpunkt nach dem Einschalten nach.
$bis = (Get-Date).AddMinutes($minuten)
$a = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$rueck`""
Register-ScheduledTask -TaskName $aufgabe -Action $a -Trigger (New-ScheduledTaskTrigger -Once -At $bis) -Settings (New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries) -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
try {
    Get-NetFirewallRule -PolicyStore PersistentStore -Enabled True -ErrorAction SilentlyContinue | Disable-NetFirewallRule
    $neu = @{ Group = 'Bastion Isolierung'; Profile = 'Any'; Action = 'Allow'; Direction = 'Outbound' }
    $exen = @($agent) + @(Get-ChildItem -LiteralPath (Split-Path $agent) -Filter '*.exe' -Recurse -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }) | Select-Object -Unique
    foreach ($e in $exen) { New-NetFirewallRule @neu -DisplayName "Bastion Agent $(Split-Path $e -Leaf)" -Program $e | Out-Null }
    New-NetFirewallRule @neu -DisplayName 'Bastion DNS' -Protocol UDP -RemotePort 53 -Program "$env:SystemRoot\System32\svchost.exe" -Service Dnscache | Out-Null
    New-NetFirewallRule @neu -DisplayName 'Bastion DNS (TCP)' -Protocol TCP -RemotePort 53 -Program "$env:SystemRoot\System32\svchost.exe" -Service Dnscache | Out-Null
    New-NetFirewallRule @neu -DisplayName 'Bastion DHCP' -Protocol UDP -LocalPort 68 -RemotePort 67 | Out-Null
    Set-NetFirewallProfile -All -Enabled True -DefaultInboundAction Block -DefaultOutboundAction Block -AllowInboundRules True
    Zeile 'Isolierung' 'changed' "Bis $($bis.ToString('dd.MM.yyyy HH:mm'))"
    if (@(Get-NetFirewallRule -PolicyStore RSOP -ErrorAction SilentlyContinue).Count) { Zeile 'Gruppenrichtlinie' 'info' 'Regeln aus Gruppenrichtlinien gelten weiter' }
    if ($nachricht) { try { msg.exe * /time:0 $nachricht } catch { } }
}
catch { $f = "$($_.Exception.Message)"; & $rueck; Zeile 'Isolierung' 'failed' $f }
Fertig
