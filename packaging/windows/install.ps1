#Requires -Version 5.1
<#
.SYNOPSIS
    Installiert den Bastion Agent als Windows-Dienst.
.DESCRIPTION
    Ist der Agent schon für diesen Server eingerichtet, bleibt er unverändert. Geht etwas schief, läuft ein vorhandener Agent weiter.
    Ende mit: 0 = Agent läuft, 1 = falscher Aufruf oder unerwarteter Fehler, 2 = keine Administratorrechte,
    3 = Gerät nicht unterstützt, 4 = Server nicht erreichbar, 5 = Token ungültig, abgelaufen oder aufgebraucht,
    6 = Agent-Paket nicht geladen oder beschädigt, 7 = Installation gescheitert (ein vorhandener Agent läuft weiter),
    8 = installiert, aber noch nicht mit dem Server verbunden.
.PARAMETER ServerCertificateThumbprint
    Fingerabdruck, nur bei selbstsigniertem Server-Zertifikat angeben.
.PARAMETER Force
    Auch einen Agent neu installieren, der schon eingerichtet ist.
.EXAMPLE
    .\install.ps1 -ServerUrl https://rmm.example.de -EnrollmentToken TOKEN
#>
param(
    # Der Server füllt diese Werte aus. Im Agent-Paket sind sie leer und kommen aus dem Aufruf.
    [string] $ServerUrl = '',
    [string] $EnrollmentToken = '',
    [string] $ServerCertificateThumbprint = '',
    [string] $Source = '',
    # „Das ist mein Computer“: Der Agent trägt ihn nach der Anmeldung bei dem Benutzer ein, der den Befehl erzeugt hat.
    [string] $OwnComputer = '',
    [switch] $Force
)

function Install-BastionAgent([string] $ServerUrl, [string] $EnrollmentToken, [string] $Thumbprint, [string] $Source, [string] $Folder, [bool] $Own, [switch] $Force) {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $service = 'BastionAgent'
    $guard = 'BastionAgentGuard'
    # In einer 32-Bit-PowerShell zeigt ProgramFiles auf den falschen Ordner.
    $program = Join-Path $(if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }) 'BastionRMM'
    $data = Join-Path $env:ProgramData 'BastionRMM'
    $exe = Join-Path $program 'bastion-agent.exe'
    $new = Join-Path $program 'bastion-agent-setup.exe'
    $old = Join-Path $program 'bastion-agent-setup-old.exe'
    $state = Join-Path $data 'state.json'
    $config = Join-Path $data 'config.json'
    $settings = Join-Path $program 'appsettings.json'
    $work = $null; $backup = $null; $files = $null; $version = $null; $moving = $false
    $existed = $false; $swapped = $false; $stopped = $false

    # Bricht mit einem Fehlercode ab. Aufgeräumt wird unten.
    function Stop-Setup([int] $Code, [string] $Message) {
        $e = New-Object InvalidOperationException $Message
        $e.Data['Code'] = $Code
        throw $e
    }

    # ---- Dienst ----
    function Get-AgentService { Get-Service $service -ErrorAction SilentlyContinue }
    function Test-Running { $s = Get-AgentService; [bool] ($s -and $s.Status -eq 'Running') }
    function Start-Agent {
        # Ein Agent, der gleich wieder abstürzt, zählt nicht.
        for ($i = 0; $i -lt 3; $i++) {
            try { Start-Service $service -WarningAction SilentlyContinue } catch { Write-Verbose "$_" }
            Start-Sleep 3
            if (Test-Running) { return $true }
        }
        return $false
    }
    function Stop-Agent {
        # Zuerst der Wächter, sonst startet er den Agent wieder. Zurück kommt er mit dem Agent, der legt ihn selbst an.
        if (Get-Service $guard -ErrorAction SilentlyContinue) {
            & sc.exe stop $guard | Out-Null
            for ($i = 0; $i -lt 20 -and (Get-Service $guard -ErrorAction SilentlyContinue).Status -ne 'Stopped'; $i++) { Start-Sleep 1 }
        }
        # Nicht Stop-Service, das wartet auf einen hängenden Dienst ohne Ende.
        & sc.exe stop $service | Out-Null
        for ($i = 0; $i -lt 45; $i++) { $s = Get-AgentService; if (-not $s -or $s.Status -eq 'Stopped') { break }; Start-Sleep 1 }
        Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith("$program\", 'OrdinalIgnoreCase') } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    }
    # Beendete Programme geben ihre Dateien erst nach einem Moment frei.
    function Move-Program([string] $From, [string] $To) {
        for ($i = 0; ; $i++) {
            try { Move-Item -LiteralPath $From -Destination $To -Force; return }
            catch { if ($i -ge 9) { throw }; Start-Sleep 1 }
        }
    }

    # ---- Vorhandener Agent ----
    function Read-Json([string] $Path) { try { Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $null } }
    function Get-Address([string] $Url) { try { ([uri] $Url).AbsoluteUri.TrimEnd('/').ToLowerInvariant() } catch { $Url } }
    function Get-Hex([string] $Text) { ($Text -replace '[^0-9A-Fa-f]').ToUpperInvariant() }
    # Angemeldet am selben Server? Vor der Anmeldung gibt es die Datei nicht.
    function Test-SameServer { $s = Read-Json $state; [bool] ($s -and (@($s.ServerUrl) + @($s.Addresses) | Where-Object { $_ } | Where-Object { (Get-Address $_) -eq (Get-Address $ServerUrl) })) }
    # Der Kunde oder Standort des alten Agents wurde gelöscht. Mit seinen Zugangsdaten würde er sich gleich wieder deinstallieren.
    function Test-Forgotten {
        if (-not (Test-SameServer)) { return $false }
        $s = Read-Json $state
        $url = "$($ServerUrl.TrimEnd('/'))/api/agent/reinstall"
        $request = @{ Uri = $url; Method = 'Post'; UseBasicParsing = $true; TimeoutSec = 60; Headers = @{ 'X-Bastion-Agent-Id' = "$($s.AgentId)"; 'X-Bastion-Agent-Secret' = "$($s.AgentSecret)" } }
        try {
            $proxy = [Net.WebRequest]::GetSystemWebProxy().GetProxy([uri] $url)
            if ($proxy -and $proxy.Authority -ne ([uri] $url).Authority) { $request.Proxy = $proxy; $request.ProxyUseDefaultCredentials = $true }
            $answer = "$((Invoke-WebRequest @request).Content)".Trim()
        }
        catch { return $false } # nicht erreichbar oder älterer Server: weiter wie bisher
        if ($answer -eq 'busy') { Stop-Setup 7 'Der bisherige Agent deinstalliert sich gerade. Bitte in ein paar Minuten noch einmal versuchen.' }
        return $answer -eq 'removed'
    }
    function Test-Installed {
        if (-not ((Get-AgentService) -and (Test-Path -LiteralPath $exe) -and (Test-SameServer))) { return $false }
        $c = Read-Json $config
        if ((Get-Hex "$($c.Bastion.ServerCertificateThumbprint)") -ne (Get-Hex $Thumbprint)) { return $false }
        if (Test-Running) { Write-Host 'Der Bastion Agent ist schon installiert und läuft. Nichts zu tun.'; return $true }
        Write-Host 'Der Bastion Agent ist schon installiert, läuft aber nicht. Er wird gestartet ...'
        if (Start-Agent) { Write-Host 'Der Bastion Agent läuft wieder.'; return $true }
        Write-Host 'Er startet nicht und wird deshalb neu installiert.'
        return $false
    }
    # Mit dem Dienst enden auch die Shells von Bastion, und mit ihnen dieses Skript.
    function Test-InsideAgent {
        $all = @{}
        Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | ForEach-Object { $all[[int] $_.ProcessId] = $_ }
        $seen = @()
        for ($id = $PID; $id -and $all[[int] $id] -and $seen -notcontains $id; $id = $all[[int] $id].ParentProcessId) {
            if ("$($all[[int] $id].ExecutablePath)".StartsWith("$program\", 'OrdinalIgnoreCase')) { return $true }
            $seen += $id
        }
        return $false
    }

    # ---- Paket vom Server ----
    function Get-FromServer([string] $Url, [string] $Target, [int] $Code, [string] $What) {
        $request = @{ Uri = $Url; UseBasicParsing = $true; TimeoutSec = 120 }
        if ($Target) { $request.OutFile = $Target }
        # Proxy des angemeldeten Benutzers, mit seiner Windows-Anmeldung
        try {
            $proxy = [Net.WebRequest]::GetSystemWebProxy().GetProxy([uri] $Url)
            if ($proxy -and $proxy.Authority -ne ([uri] $Url).Authority) { $request.Proxy = $proxy; $request.ProxyUseDefaultCredentials = $true }
        }
        catch { Write-Verbose "$_" }
        foreach ($wait in 5, 15, 30, 60, 0) {
            try { return Invoke-WebRequest @request }
            catch {
                $problem = $_.Exception.Message
                $status = try { [int] $_.Exception.Response.StatusCode } catch { 0 }
                if ($status -eq 404 -and -not $Target) { Stop-Setup 5 'Der Server kennt das Installations-Token nicht (mehr). Bitte in Bastion ein neues erzeugen.' }
                if ($status -eq 407) { Stop-Setup $Code "$What Der Proxy verlangt eine Anmeldung und nimmt die von Windows nicht an." }
                if (-not $wait -or $status -in 400, 401, 403, 404, 410) { Stop-Setup $Code "$What $problem" }
                Write-Host "$problem Neuer Versuch in $wait Sekunden ..."
                Start-Sleep $wait
            }
        }
    }
    function Get-Package {
        $answer = Get-FromServer "$Source.list" '' 4 'Der Server ist nicht erreichbar.'
        $lines = @("$($answer.Content)" -split '\r?\n')
        switch ($lines[0]) {
            'active' { }
            'expired' { Stop-Setup 5 'Das Installations-Token ist abgelaufen. Bitte in Bastion ein neues erzeugen.' }
            'revoked' { Stop-Setup 5 'Das Installations-Token wurde widerrufen. Bitte in Bastion ein neues erzeugen.' }
            'exhausted' { Stop-Setup 5 'Mit dem Installations-Token sind schon so viele Geräte angemeldet, wie es erlaubt. Bitte in Bastion ein neues erzeugen.' }
            default { Stop-Setup 4 'Unter der Adresse antwortet nicht Bastion, sondern vermutlich ein Proxy oder eine Anmeldeseite.' }
        }
        $packages = @{}
        foreach ($line in $lines) { $part = $line -split ' '; if ($part.Count -eq 3) { $packages[$part[0]] = $part } }
        $arch = if ('ARM64' -in $env:PROCESSOR_ARCHITECTURE, $env:PROCESSOR_ARCHITEW6432 -and $packages['arm64']) { 'arm64' } else { 'x64' }
        if (-not $packages[$arch]) { Stop-Setup 3 "Für $arch liegt kein Agent-Paket auf dem Server." }
        Write-Host "Lade den Agent ($arch) ..."
        $zip = Join-Path $work 'agent.zip'
        Get-FromServer $packages[$arch][1] $zip 6 'Das Agent-Paket ließ sich nicht laden.' | Out-Null
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash -ne $packages[$arch][2]) { Stop-Setup 6 'Die Prüfsumme des Agent-Pakets stimmt nicht.' }
        $target = Join-Path $work 'agent'
        try { Expand-Archive -LiteralPath $zip -DestinationPath $target -Force } catch { Stop-Setup 6 "Das Agent-Paket ließ sich nicht entpacken. $($_.Exception.Message)" }
        return $target
    }

    # Gibt es die Aufgabe nicht, meldet schtasks das als Fehler. Mit „Stop“ bräche das die Installation ab.
    function Remove-Task($name) { & { $ErrorActionPreference = 'Continue'; & schtasks.exe /delete /tn $name /f 2>&1 | Out-Null } }

    # ---- Zurück auf den vorherigen Stand ----
    function Restore-Agent {
        if (-not $existed) {
            & sc.exe stop $service | Out-Null
            Stop-Agent
            & sc.exe delete $service | Out-Null
            & sc.exe delete $guard | Out-Null
            Remove-Task $guard
            Start-Sleep 1
            Remove-Item -LiteralPath $program, $data -Recurse -Force -ErrorAction SilentlyContinue
            return
        }
        Write-Host 'Der vorherige Agent kommt zurück ...'
        if (Test-Running) { Stop-Agent }
        try {
            if (Test-Path -LiteralPath $old) { Move-Program $old $exe }
            foreach ($file in $settings, $config, $state) {
                $copy = Join-Path $backup (Split-Path $file -Leaf)
                if (Test-Path -LiteralPath $copy) { Copy-Item -LiteralPath $copy -Destination $file -Force }
                else { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
            }
        }
        catch { Write-Host "Nicht alles ließ sich zurückholen: $($_.Exception.Message)" -ForegroundColor Red }
    }

    # Eine zweite Verbindung mit den Zugangsdaten des Agents zeigt, ob der Server ihn wirklich annimmt.
    function Wait-Server {
        Write-Host 'Warte auf die Verbindung zum Server ...'
        $script:bastionProblem = ''
        $until = (Get-Date).AddSeconds(120)
        while ($true) {
            if (Test-Path -LiteralPath $state) {
                $answer = "$(& { $ErrorActionPreference = 'Continue'; & $exe trial-connection 2>$null } | Where-Object { "$_" -like 'trial:*' } | Select-Object -Last 1)"
                if ($answer -eq 'trial:ok') { return 0 }
                $script:bastionProblem = $answer -replace '^trial:error '
            }
            else {
                $line = Get-ChildItem (Join-Path $data 'log\agent-*.log') -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -Last 1 |
                    Get-Content -Encoding UTF8 -ErrorAction SilentlyContinue | Where-Object { $_ -like '*Verbindung fehlgeschlagen: *' } | Select-Object -Last 1
                $script:bastionProblem = "$line" -replace '^.*Verbindung fehlgeschlagen: '
                if ($script:bastionProblem -like '*Enrollment-Token*abgelehnt*') { return 5 }
            }
            if ((Get-Date) -ge $until) { return 8 }
            Start-Sleep 3
        }
    }

    try {
        if (-not $ServerUrl -or -not $EnrollmentToken) { Stop-Setup 1 'Aufruf: .\install.ps1 -ServerUrl <Adresse> -EnrollmentToken <Token> [-ServerCertificateThumbprint <Fingerabdruck>] [-Force]' }
        if (-not [Environment]::Is64BitOperatingSystem) { Stop-Setup 3 'Der Agent braucht ein 64-Bit-Windows, auf diesem Gerät läuft ein 32-Bit-Windows.' }
        $me = [Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()
        if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            if (-not $Source -or -not [Environment]::UserInteractive) { Stop-Setup 2 'Bitte in einer PowerShell als Administrator starten.' }
            # Per Benutzerkontensteuerung in einem neuen Fenster, das Skript kommt dort noch einmal vom Server.
            $url = $Source.Replace("'", "''")
            $command = "[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072; [Net.WebRequest]::DefaultWebProxy.Credentials = [Net.CredentialCache]::DefaultNetworkCredentials; & ([scriptblock]::Create((iwr -useb '$url.ps1').Content))$(if ($Force) { ' -Force' })"
            try { Start-Process powershell.exe -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-NoExit', '-Command', $command) }
            catch { Stop-Setup 2 'Ohne Administratorrechte geht es nicht.' }
            Write-Host 'Administratorrechte fehlen. Die Installation läuft in einem neuen Fenster weiter.'
            return 2
        }
        $fresh = Test-Forgotten
        if ($fresh) { Write-Host 'Der bisherige Eintrag dieses Geräts ist in Bastion gelöscht. Der Agent wird neu angemeldet.' }
        if (-not $Force -and -not $fresh -and (Test-Installed)) {
            if ($Own) { Write-Host 'Zu deinen Computern fügst du ihn in Bastion hinzu: oben rechts dein Profil, „Bastion Connect“, „Diesen Computer hinzufügen“.' }
            return 0
        }
        if (Test-InsideAgent) { Stop-Setup 7 'Aus der Shell von Bastion heraus geht das nicht, sie endet mit dem Agent. Bitte direkt am Gerät ausführen.' }

        # Alles, was schiefgehen kann, passiert neben dem laufenden Agent: laden, kopieren, prüfen, probeweise starten.
        $work = Join-Path ([IO.Path]::GetTempPath()) ('bastion-agent-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $work | Out-Null
        $files = if ($Source) { Get-Package } else { $Folder }
        if (-not $files -or -not (Test-Path -LiteralPath (Join-Path $files 'bastion-agent.exe'))) { Stop-Setup 6 'Das Programm bastion-agent.exe fehlt neben diesem Skript.' }

        $existed = [bool] (Get-AgentService)
        # Ohne Dienst sind das Reste einer früheren Deinstallation. Die Aufgabe dazu löschte sie sonst beim nächsten Neustart.
        Remove-Task 'BastionAgentCleanup'
        if (-not $existed) { Remove-Item -LiteralPath $program, $data -Recurse -Force -ErrorAction SilentlyContinue }
        New-Item -ItemType Directory -Force -Path $program | Out-Null
        Remove-Item -LiteralPath $new, $old -Force -ErrorAction SilentlyContinue
        Copy-Item -LiteralPath (Join-Path $files 'bastion-agent.exe') -Destination $new -Force
        $version = "$(& $new version | Select-Object -Last 1)".Trim()
        if ($version -notmatch '^\d+\.\d+') { Stop-Setup 7 'Das Programm startet auf diesem Gerät nicht. Möglicherweise blockiert es ein Virenscanner.' }

        # Datenordner nur für SYSTEM und Administratoren
        New-Item -ItemType Directory -Force -Path $data | Out-Null
        & icacls.exe $data /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
        $backup = Join-Path $data 'setup-backup'
        Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Force -Path $backup | Out-Null
        foreach ($file in $settings, $config, $state) { if (Test-Path -LiteralPath $file) { Copy-Item -LiteralPath $file -Destination $backup -Force } }
        $moving = (Test-Path -LiteralPath $state) -and ($fresh -or -not (Test-SameServer))

        # Erst jetzt steht der Agent kurz still.
        $swapped = $true
        if ($existed) { $stopped = $true; Stop-Agent }
        if (Test-Path -LiteralPath $exe) { Move-Program $exe $old }
        Move-Program $new $exe
        $file = Join-Path $files 'appsettings.json'
        if (Test-Path -LiteralPath $file) { Copy-Item -LiteralPath $file -Destination $settings -Force }
        # Zugangsdaten eines anderen Servers gelten hier nicht. Ohne sie meldet sich der Agent neu an.
        if ($moving) { Remove-Item -LiteralPath $state -Force }
        $values = @{ ServerUrl = $ServerUrl; EnrollmentToken = $EnrollmentToken; ServerCertificateThumbprint = $Thumbprint }
        if ($Own) { $values.OwnComputer = $true }
        @{ Bastion = $values } | ConvertTo-Json | Set-Content -LiteralPath $config -Encoding UTF8

        $description = 'Agent für Bastion RMM'
        if (-not $existed) {
            New-Service -Name $service -BinaryPathName "`"$exe`"" -DisplayName 'Bastion RMM Agent' -Description $description -StartupType Automatic | Out-Null
            # Bei Absturz nach 10 Sekunden neu starten
            & sc.exe failure $service reset= 86400 actions= restart/10000/restart/10000/restart/60000 | Out-Null
        }
        # Auch bei bestehendem Dienst, falls ihn jemand abgeschaltet oder eine ältere Version die Beschreibung falsch kodiert hat.
        Set-Service -Name $service -Description $description -StartupType Automatic
        if (-not (Start-Agent)) { Stop-Setup 7 'Der Dienst startet nicht.' }
        $stopped = $false

        $result = Wait-Server
        # Beim Wechsel zu einem anderen Server bleibt der Agent sonst ganz ohne Verbindung.
        if ($result -eq 0 -or -not $moving) { $swapped = $false }
        if ($result -eq 5) { Stop-Setup 5 'Der Server hat das Installations-Token abgelehnt. Bitte in Bastion ein neues erzeugen.' }
        if ($result -ne 0) { Stop-Setup 8 "Der Agent $version hat sich in zwei Minuten nicht mit $ServerUrl verbunden. $script:bastionProblem Log: $data\log" }
        Write-Host "Fertig. Der Bastion Agent $version ist mit $ServerUrl verbunden." -ForegroundColor Green
        return 0
    }
    catch {
        $code = $_.Exception.Data['Code']
        # Ohne eigenen Code: unerwartet, ab dem Kopieren aber in jedem Fall eine gescheiterte Installation.
        if (-not $code) { $code = if ($version -or $files) { 7 } else { 1 } }
        Write-Host "Fehler ${code}: $($_.Exception.Message)" -ForegroundColor Red
        return $code
    }
    finally {
        # Läuft auch nach Strg+C. Ohne bestätigte Installation kommt der vorherige Stand zurück, und der Dienst bleibt nie aus.
        if ($swapped) { Restore-Agent; $stopped = $existed }
        if ($stopped -and -not (Test-Running)) {
            if (Start-Agent) { Write-Host 'Der vorherige Agent läuft wieder.' } else { Write-Host 'Der vorherige Agent startet nicht.' -ForegroundColor Red }
        }
        # Nicht mit Remove-Item: Steht in TEMP ein kurzer Name wie ERIKA~1.BEI, bricht es in Windows PowerShell 5.1 ab, auch mit „SilentlyContinue“.
        foreach ($path in @($new, $old, $backup, $work) | Where-Object { $_ }) {
            try { if ([IO.Directory]::Exists($path)) { [IO.Directory]::Delete($path, $true) } elseif ([IO.File]::Exists($path)) { [IO.File]::Delete($path) } } catch { }
        }
    }
}

$bastionResult = Install-BastionAgent -ServerUrl $ServerUrl -EnrollmentToken $EnrollmentToken -Thumbprint $ServerCertificateThumbprint -Source $Source -Folder $PSScriptRoot -Own ([bool] $OwnComputer) -Force:$Force | Where-Object { $_ -is [int] } | Select-Object -Last 1
# Über „iwr | iex“ schlösse exit das Fenster und damit die Meldung. Der Code steht dort in $LASTEXITCODE.
if ($PSCommandPath) { exit $bastionResult } else { $global:LASTEXITCODE = $bastionResult }
