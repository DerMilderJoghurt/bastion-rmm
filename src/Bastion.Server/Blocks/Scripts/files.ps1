# Dateien verteilen. $quellen: je Zeile „Prüfsumme;Größe;Weg am Server;Name“. $nachbarn: Adressen von Geräten am selben Standort, die die Dateien schon haben.
$Block.Arten['datei'] = {
    param($Teile, $Alt)
    # Nur was Bastion selbst angelegt hat und seitdem niemand geändert hat, verschwindet wieder.
    if (-not $Alt.neu -or -not (Test-Path -LiteralPath $Teile[1])) { return }
    if ((Get-FileHash -LiteralPath $Teile[1] -Algorithm SHA256).Hash -eq $Alt.sha) { Remove-Item -LiteralPath $Teile[1] -Force }
}
if ($Zurueck) { Stelle-Zurueck; foreach ($s in (Gemerkt)) { if ($s -like 'zip:*') { Vergiss $s } }; Fertig }

$wohin = if ($desktop) { [Environment]::GetFolderPath('CommonDesktopDirectory') } else { [Environment]::ExpandEnvironmentVariables("$ziel").Trim().TrimEnd('\') }
if ($wohin -notmatch '^[A-Za-z]:\\.+' ) { Zeile 'Ordner am Gerät' 'failed' "Das ist kein vollständiger Pfad: $wohin"; Fertig }
$zwischen = Join-Path $env:ProgramData 'Bastion\Dateien'
$verzeichnis = Join-Path $env:ProgramData 'BastionRMM'
foreach ($o in $verzeichnis, (Join-Path $env:ProgramData 'Bastion\Agent'), (Join-Path $env:ProgramFiles 'Bastion RMM Agent'), (Join-Path $env:ProgramFiles 'BastionAgent')) { if (Test-Path -LiteralPath (Join-Path $o 'state.json')) { $verzeichnis = $o; break } }

function Lies([string]$Datei, [string]$Feld) {
    try { $j = Get-Content -LiteralPath (Join-Path $verzeichnis $Datei) -Raw -Encoding UTF8 | ConvertFrom-Json; if ($j.Bastion) { "$($j.Bastion.$Feld)" } else { "$($j.$Feld)" } } catch { '' }
}
$server = (Lies 'state.json' 'ServerUrl').TrimEnd('/'); if (-not $server) { $server = (Lies 'config.json' 'ServerUrl').TrimEnd('/') }
$abdruck = (Lies 'config.json' 'ServerCertificateThumbprint') -replace '[^0-9A-Fa-f]', ''

Add-Type -TypeDefinition @'
using System; using System.IO; using System.Net; using System.Net.Security; using System.Security.Cryptography; using System.Security.Cryptography.X509Certificates;
public static class BastionLaden
{
    public static void Hole(string url, string ziel, string abdruck)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        for (int versuch = 0; ; versuch++)
        {
            long da = File.Exists(ziel) ? new FileInfo(ziel).Length : 0;
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.Timeout = 30000; r.ReadWriteTimeout = 120000; r.AllowAutoRedirect = true;
            if (r.Proxy != null) r.Proxy.Credentials = CredentialCache.DefaultCredentials;
            if (da > 0) r.AddRange(da);
            if (abdruck.Length > 0) r.ServerCertificateValidationCallback = (s, c, k, e) => { if (e == SslPolicyErrors.None) return true; using (var sha = SHA256.Create()) return c != null && BitConverter.ToString(sha.ComputeHash(c.GetRawCertData())).Replace("-", "").Equals(abdruck, StringComparison.OrdinalIgnoreCase); };
            try
            {
                using (var a = (HttpWebResponse)r.GetResponse()) using (var q = a.GetResponseStream())
                using (var f = new FileStream(ziel, a.StatusCode == HttpStatusCode.PartialContent ? FileMode.Append : FileMode.Create, FileAccess.Write)) q.CopyTo(f, 1 << 16);
                return;
            }
            catch (WebException e)
            {
                var a = e.Response as HttpWebResponse;
                // Schon ganz da.
                if (a != null && (int)a.StatusCode == 416) return;
                int warte = 5;
                if (a != null && (int)a.StatusCode == 503) { int.TryParse(a.Headers["Retry-After"], out warte); if (versuch > 200) throw; }
                else if (a != null || versuch > 8) throw;
                System.Threading.Thread.Sleep(Math.Max(2, Math.Min(warte, 60)) * 1000);
            }
            catch (IOException) { if (versuch > 8) throw; System.Threading.Thread.Sleep(5000); }
        }
    }
}
'@

function Summe([string]$Pfad) { (Get-FileHash -LiteralPath $Pfad -Algorithm SHA256).Hash }

# Holt eine Datei in den Zwischenspeicher, erst von Nachbarn, dann vom Server.
function Hole([string]$Sha, [long]$Groesse, [string]$Weg) {
    $da = Join-Path $zwischen $Sha
    if ((Test-Path -LiteralPath $da) -and (Summe $da) -eq $Sha) { return $da }
    if (-not (Test-Path -LiteralPath $zwischen)) { New-Item -ItemType Directory -Path $zwischen -Force | Out-Null; & icacls.exe $zwischen /inheritance:r /grant '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null }
    $platz = (New-Object IO.DriveInfo($env:SystemDrive)).AvailableFreeSpace
    if ($platz - $Groesse -lt 1GB) { throw 'Auf dem Gerät ist nicht genug Platz frei.' }
    $teil = "$da.teil"
    foreach ($n in (Zeilen $nachbarn)) {
        try { Remove-Item -LiteralPath $teil -Force -ErrorAction SilentlyContinue; [BastionLaden]::Hole("$n/$Sha", $teil, ''); if ((Summe $teil) -eq $Sha) { Move-Item -LiteralPath $teil -Destination $da -Force; $script:vomNachbarn++; return $da } }
        catch { }
    }
    Remove-Item -LiteralPath $teil -Force -ErrorAction SilentlyContinue
    if (-not $server) { throw 'Die Adresse des Servers steht nicht in den Dateien des Agents.' }
    [BastionLaden]::Hole("$server$Weg", $teil, $abdruck)
    if ((Summe $teil) -ne $Sha) { Remove-Item -LiteralPath $teil -Force; throw 'Die Prüfsumme stimmt nicht, die Datei wurde verworfen.' }
    Move-Item -LiteralPath $teil -Destination $da -Force
    $da
}

function Lege([string]$Von, [string]$Nach, [string]$Titel) {
    $soll = Summe $Von; $gibt = Test-Path -LiteralPath $Nach
    if ($gibt -and (Summe $Nach) -eq $soll) { Behalte "datei|$Nach"; Zeile $Titel 'ok' $Nach; return }
    if ($gibt -and $vorhanden -eq 'Behalten') { Behalte "datei|$Nach"; Zeile $Titel 'info' 'Es gibt schon eine andere Datei, sie bleibt.'; return }
    if (-not $gibt) { Merke "datei|$Nach" @{ neu = $true; sha = $soll } } else { Behalte "datei|$Nach" }
    $ordner = Split-Path $Nach -Parent
    if (-not (Test-Path -LiteralPath $ordner)) { New-Item -ItemType Directory -Path $ordner -Force | Out-Null }
    Copy-Item -LiteralPath $Von -Destination $Nach -Force
    Zeile $Titel 'changed' $Nach
}

$vomNachbarn = 0; $geladen = @()
foreach ($z in (Zeilen $quellen)) {
    $t = $z -split ';', 4; $sha = $t[0].ToUpperInvariant(); $name = $t[3]; $zip = $entpacken -and $name -like '*.zip'
    try {
        if ($Pruefen) {
            $nach = Join-Path $wohin $name
            if ($zip) { if ((Test-Path -LiteralPath $MerkPfad) -and (Get-Item -LiteralPath $MerkPfad).GetValue("zip:$sha")) { Zeile $name 'ok' } else { Zeile $name 'diff' 'Noch nicht entpackt' } }
            elseif (-not (Test-Path -LiteralPath $nach)) { Zeile $name 'diff' 'Fehlt' }
            elseif ((Summe $nach) -ne $sha -and $vorhanden -ne 'Behalten') { Zeile $name 'diff' 'Andere Fassung' }
            else { Zeile $name 'ok' $nach }
            continue
        }
        if (-not $zip -and (Test-Path -LiteralPath (Join-Path $wohin $name)) -and (Summe (Join-Path $wohin $name)) -eq $sha) { Behalte "datei|$(Join-Path $wohin $name)"; Zeile $name 'ok' (Join-Path $wohin $name); continue }
        $da = Hole $sha ([long]$t[1]) $t[2]; $geladen += $sha
        if (-not $zip) { Lege $da (Join-Path $wohin $name) $name; continue }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $aus = Join-Path $zwischen "$sha.aus"; Remove-Item -LiteralPath $aus -Recurse -Force -ErrorAction SilentlyContinue
        # ExtractToDirectory lässt keine Pfade nach außen zu.
        [IO.Compression.ZipFile]::ExtractToDirectory($da, $aus)
        $zahl = 0; $vorher = $Block.Zeilen.Count
        foreach ($f in Get-ChildItem -LiteralPath $aus -Recurse -File -Force) { Lege $f.FullName (Join-Path $wohin $f.FullName.Substring($aus.Length + 1)) $f.Name; $zahl++ }
        $eigene = @($Block.Zeilen.GetRange($vorher, $Block.Zeilen.Count - $vorher)); $Block.Zeilen.RemoveRange($vorher, $Block.Zeilen.Count - $vorher)
        $neu = @($eigene | Where-Object { $_.state -eq 'changed' }).Count
        Zeile $name $(if ($neu) { 'changed' } else { 'ok' }) "$zahl Dateien, $neu davon neu"
        if (-not (Test-Path -LiteralPath $MerkPfad)) { New-Item -Path $MerkPfad -Force | Out-Null }
        New-ItemProperty -LiteralPath $MerkPfad -Name "zip:$sha" -Value 1 -PropertyType DWord -Force | Out-Null
        Remove-Item -LiteralPath $aus -Recurse -Force -ErrorAction SilentlyContinue
    }
    catch { Zeile $name 'failed' "$($_.Exception.Message)" }
}
Stelle-Zurueck

if (-not $Pruefen -and $danach -and -not @($Block.Zeilen | Where-Object { $_.state -eq 'failed' }).Count -and @($Block.Zeilen | Where-Object { $_.state -eq 'changed' }).Count) {
    $datei = Join-Path $env:TEMP "bastion-$([Guid]::NewGuid().ToString('N')).cmd"
    [IO.File]::WriteAllText($datei, "@echo off`r`nchcp 65001 >nul`r`ncd /d `"$wohin`"`r`n$($danach -replace "`r?`n", "`r`n")`r`n", (New-Object Text.UTF8Encoding($false)))
    $aus = & cmd.exe /d /c $datei 2>&1 | Out-String; $code = $LASTEXITCODE
    Remove-Item -LiteralPath $datei -Force -ErrorAction SilentlyContinue
    if ($aus.Length -gt 400) { $aus = $aus.Substring($aus.Length - 400) }
    Zeile 'Befehl danach' $(if ($code -eq 0) { 'changed' } else { 'failed' }) "$($aus.Trim()) ($code)"
}

# Im Standort weiterreichen: eine Stunde lang bekommen Nachbarn die Dateien von hier. Eine geplante Aufgabe, damit es nach dem Skript weitergeht.
$werte = @{ nachbar = $vomNachbarn }
if (-not $Pruefen -and $weiterreichen -and $geladen.Count -and -not $vomNachbarn) {
    try {
        $wort = [Guid]::NewGuid().ToString('N'); $port = 47130
        $code = @"
`$ende = (Get-Date).AddMinutes(60); `$h = New-Object Net.HttpListener; `$h.Prefixes.Add('http://+:$port/$wort/'); `$h.Start()
netsh advfirewall firewall add rule name="Bastion Dateien weiterreichen" dir=in action=allow protocol=TCP localport=$port remoteip=localsubnet | Out-Null
try { while ((Get-Date) -lt `$ende) {
  `$w = `$h.BeginGetContext(`$null, `$null); while (-not `$w.AsyncWaitHandle.WaitOne(5000)) { if ((Get-Date) -ge `$ende) { return } }
  `$c = `$h.EndGetContext(`$w); `$n = `$c.Request.Url.Segments[-1]
  try { `$p = Join-Path '$zwischen' `$n; if (`$n -match '^[0-9A-Fa-f]{64}`$' -and (Test-Path -LiteralPath `$p)) { `$f = [IO.File]::OpenRead(`$p); `$c.Response.ContentLength64 = `$f.Length; `$f.CopyTo(`$c.Response.OutputStream); `$f.Close() } else { `$c.Response.StatusCode = 404 }; `$c.Response.Close() } catch { try { `$c.Response.Abort() } catch { } }
} } finally { `$h.Stop(); netsh advfirewall firewall delete rule name="Bastion Dateien weiterreichen" | Out-Null; schtasks.exe /delete /tn 'Bastion Dateien weiterreichen' /f | Out-Null }
"@
        & schtasks.exe /end /tn 'Bastion Dateien weiterreichen' 2>&1 | Out-Null
        $aktion = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand $([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code)))"
        Register-ScheduledTask -TaskName 'Bastion Dateien weiterreichen' -Action $aktion -Principal (New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -RunLevel Highest) -Settings (New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes 70) -AllowStartIfOnBatteries) -Force | Out-Null
        Start-ScheduledTask -TaskName 'Bastion Dateien weiterreichen'
        $ip = @(Get-NetIPConfiguration -ErrorAction SilentlyContinue | Where-Object { $_.IPv4DefaultGateway } | ForEach-Object { $_.IPv4Address.IPAddress })[0]
        if ($ip) { $werte['anbieten'] = "http://${ip}:$port/$wort"; $werte['hat'] = @($geladen) }
    }
    catch { Zeile 'Im Standort weiterreichen' 'info' "$($_.Exception.Message)" }
}
# Was eine Woche niemand mehr brauchte, belegt keinen Platz.
Get-ChildItem -LiteralPath $zwischen -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin $geladen -and $_.LastWriteTime -lt (Get-Date).AddDays(-7) } | Remove-Item -Force -ErrorAction SilentlyContinue
if (-not $weiterreichen) { foreach ($s in $geladen) { Remove-Item -LiteralPath (Join-Path $zwischen $s) -Force -ErrorAction SilentlyContinue } }
Fertig '' $werte
