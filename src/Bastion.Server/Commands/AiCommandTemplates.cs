using Bastion.Shared.Contracts;

namespace Bastion.Server.Commands;

/// <summary>Mitgelieferte Vorlage für einen KI-Befehl. Übernommen ist sie ein eigener Befehl, ohne KI-Freigabe.</summary>
public sealed record AiCommandTemplate(string Key, string Name, string Description, bool Changes, string Windows, string Linux = "", string Mac = "", string WindowsShell = ScriptShells.PowerShell, int Seconds = ScriptResultDto.DefaultSeconds)
{
    private const string Cmd = ScriptShells.Cmd;

    public AiCommandInput Input(Func<string, string> say) => new(say(Name), say(Description), WindowsShell, Windows, Linux, Mac, Changes, Seconds, false);

    public static readonly IReadOnlyList<AiCommandTemplate> List =
    [
        new("overview", "Systemüberblick", "Betriebssystem, Modell, Laufzeit, Prozessor und Arbeitsspeicher.", false,
            """
            $os = Get-CimInstance Win32_OperatingSystem
            $cs = Get-CimInstance Win32_ComputerSystem
            $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
            [pscustomobject]@{
                Computer     = $env:COMPUTERNAME
                System       = "$($os.Caption) $($os.Version)"
                Model        = "$($cs.Manufacturer) $($cs.Model)"
                LastBoot     = $os.LastBootUpTime
                Uptime       = ((Get-Date) - $os.LastBootUpTime).ToString('d\.hh\:mm')
                Processor    = $cpu.Name.Trim()
                CpuLoad      = "$($cpu.LoadPercentage) %"
                MemoryGB     = [math]::Round($os.TotalVisibleMemorySize / 1MB, 1)
                MemoryFreeGB = [math]::Round($os.FreePhysicalMemory / 1MB, 1)
            } | Format-List
            """,
            """
            hostnamectl 2>/dev/null || uname -a
            echo; uptime
            echo; grep -m1 'model name' /proc/cpuinfo; echo "CPUs: $(nproc)"
            echo; free -h
            """,
            """
            hostname; sw_vers; uname -m
            echo; uptime
            echo; sysctl -n machdep.cpu.brand_string; sysctl hw.ncpu hw.memsize
            echo; top -l 1 -n 0 | head -n 12
            """),
        new("disks", "Freier Speicherplatz", "Alle Laufwerke mit Größe und freiem Platz.", false,
            """
            Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | Select-Object DeviceID, VolumeName, FileSystem,
                @{ n = 'SizeGB'; e = { [math]::Round($_.Size / 1GB, 1) } },
                @{ n = 'FreeGB'; e = { [math]::Round($_.FreeSpace / 1GB, 1) } },
                @{ n = 'FreePercent'; e = { if ($_.Size) { [math]::Round($_.FreeSpace * 100 / $_.Size, 1) } } } | Format-Table -AutoSize
            """,
            """
            df -hT -x tmpfs -x devtmpfs -x squashfs -x overlay
            echo; echo "Inodes"; df -hi -x tmpfs -x devtmpfs -x squashfs -x overlay
            """,
            "df -h"),
        new("folders", "Größte Ordner", "Zeigt, wo der Speicherplatz hin ist. Dauert auf vollen Laufwerken einige Minuten.", false,
            """
            Get-ChildItem "$env:SystemDrive\" -Directory -Force -ErrorAction SilentlyContinue |
                Where-Object { -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } | ForEach-Object {
                    $sum = (Get-ChildItem -LiteralPath $_.FullName -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
                    [pscustomobject]@{ Folder = $_.FullName; SizeGB = [math]::Round($sum / 1GB, 2) }
                } | Sort-Object SizeGB -Descending | Select-Object -First 20 | Format-Table -AutoSize
            """,
            "du -xh --max-depth=2 / 2>/dev/null | sort -rh | head -n 30",
            "du -xh -d 2 / 2>/dev/null | sort -rh | head -n 30", Seconds: 900),
        new("network", "Netzwerkeinstellungen", "Adressen, Routen und DNS-Server.", false,
            """
            ipconfig /all
            route print -4
            """,
            """
            ip -br address
            echo; ip route
            echo; cat /etc/resolv.conf
            """,
            """
            ifconfig
            echo; netstat -rn -f inet
            echo; scutil --dns | head -n 40
            """, Cmd),
        new("ports", "Offene Ports", "Welche Programme auf Verbindungen warten.", false,
            """
            Get-NetTCPConnection -State Listen | Sort-Object LocalPort | Select-Object LocalAddress, LocalPort, OwningProcess,
                @{ n = 'Process'; e = { (Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName } } | Format-Table -AutoSize
            """,
            "ss -tulpn",
            "lsof -nP -iTCP -sTCP:LISTEN"),
        new("internet", "Internet und Namensauflösung prüfen", "Ping ins Internet, DNS-Abfrage und eine Verbindung über HTTPS.", false,
            """
            ping.exe -n 4 9.9.9.9
            Resolve-DnsName example.com -Type A | Format-Table Name, Type, IPAddress -AutoSize
            Test-NetConnection example.com -Port 443 -WarningAction SilentlyContinue | Select-Object ComputerName, RemoteAddress, SourceAddress, TcpTestSucceeded | Format-List
            """,
            """
            ping -c 4 9.9.9.9
            echo; getent hosts example.com || echo "DNS: no answer"
            echo; curl -sS -m 15 -o /dev/null -w 'HTTPS %{http_code}, %{time_total} s\n' https://example.com
            """,
            """
            ping -c 4 9.9.9.9
            echo; dscacheutil -q host -a name example.com
            echo; curl -sS -m 15 -o /dev/null -w 'HTTPS %{http_code}, %{time_total} s\n' https://example.com
            """),
        new("errors", "Fehler der letzten 24 Stunden", "Kritische Einträge und Fehler aus dem Protokoll des Systems, auf dem Mac aus der letzten Stunde.", false,
            """
            Get-WinEvent -FilterHashtable @{ LogName = 'System', 'Application'; Level = 1, 2; StartTime = (Get-Date).AddHours(-24) } -MaxEvents 100 -ErrorAction SilentlyContinue |
                ForEach-Object { '{0:yyyy-MM-dd HH:mm:ss}  {1}  {2}  {3}' -f $_.TimeCreated, $_.ProviderName, $_.Id, ($_.Message -split "`r?`n")[0] }
            """,
            "journalctl -p err --since '24 hours ago' --no-pager -n 100",
            "log show --last 1h --style compact --predicate 'messageType == fault' | tail -n 100", Seconds: 180),
        new("processes", "Prozesse mit hoher Last", "Die Prozesse mit dem größten Verbrauch an CPU und Arbeitsspeicher.", false,
            """
            Get-CimInstance Win32_PerfFormattedData_PerfProc_Process | Where-Object { $_.Name -notin '_Total', 'Idle' } | Sort-Object PercentProcessorTime -Descending |
                Select-Object -First 15 Name, IDProcess, PercentProcessorTime, @{ n = 'MemoryMB'; e = { [math]::Round($_.WorkingSetPrivate / 1MB) } } | Format-Table -AutoSize
            Get-Process | Sort-Object WorkingSet64 -Descending | Select-Object -First 15 ProcessName, Id, @{ n = 'MemoryMB'; e = { [math]::Round($_.WorkingSet64 / 1MB) } } | Format-Table -AutoSize
            """,
            """
            ps -eo pid,user,%cpu,%mem,etime,args --sort=-%cpu | cut -c1-200 | head -n 16
            echo; ps -eo pid,user,%cpu,%mem,etime,args --sort=-%mem | cut -c1-200 | head -n 16
            """,
            """
            ps -Aro pid,user,%cpu,%mem,etime,comm | head -n 16
            echo; ps -Amo pid,user,%cpu,%mem,etime,comm | head -n 16
            """),
        new("services", "Dienste, die nicht laufen", "Dienste, die von selbst starten sollten und stehen oder gescheitert sind.", false,
            """
            Get-CimInstance Win32_Service -Filter "StartMode='Auto' AND State<>'Running'" | Select-Object Name, DisplayName, State, ExitCode | Format-Table -AutoSize
            """,
            "systemctl --failed --no-pager",
            "launchctl list | awk 'NR == 1 || ($2 != 0 && $2 != \"-\")'"),
        new("users", "Angemeldete Benutzer", "Wer gerade angemeldet ist und seit wann.", false,
            """
            quser 2>&1 | ForEach-Object { "$_" }
            $global:LASTEXITCODE = 0
            """,
            """
            who
            echo; last -n 10 2>/dev/null
            exit 0
            """,
            """
            who
            echo; last -n 10
            """),
        new("health", "Zustand der Laufwerke", "Was Festplatten und SSDs selbst über ihren Zustand melden.", false,
            """
            Get-PhysicalDisk | Select-Object FriendlyName, SerialNumber, MediaType, BusType, HealthStatus, OperationalStatus, @{ n = 'SizeGB'; e = { [math]::Round($_.Size / 1GB) } } | Format-Table -AutoSize
            Get-PhysicalDisk | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue | Select-Object DeviceId, Temperature, Wear, PowerOnHours, ReadErrorsTotal, WriteErrorsTotal | Format-Table -AutoSize
            """,
            """
            lsblk -o NAME,MODEL,SIZE,ROTA,STATE,MOUNTPOINT
            if ! command -v smartctl >/dev/null; then echo; echo "smartctl (smartmontools) is not installed"; exit 0; fi
            for d in $(lsblk -dno NAME,TYPE | awk '$2 == "disk" { print $1 }'); do echo; echo "== $d"; smartctl -H -A "/dev/$d"; done
            exit 0
            """,
            """
            diskutil list
            echo; diskutil info -all | grep -E 'Device Node|Media Name|SMART Status'
            """),
        new("defender", "Status von Microsoft Defender", "Echtzeitschutz, Stand der Signaturen und die letzten Funde.", false,
            """
            Get-MpComputerStatus | Select-Object AMRunningMode, AntivirusEnabled, RealTimeProtectionEnabled, IsTamperProtected, AntivirusSignatureLastUpdated, QuickScanEndTime, FullScanEndTime | Format-List
            Get-MpThreatDetection -ErrorAction SilentlyContinue | Sort-Object InitialDetectionTime -Descending | Select-Object -First 10 InitialDetectionTime, ThreatID, ActionSuccess, @{ n = 'Files'; e = { $_.Resources -join '; ' } } | Format-List
            """),
        new("policies", "Gruppenrichtlinien des Computers", "Welche Gruppenrichtlinien auf diesem Computer gelten.", false, "gpresult /r /scope computer", WindowsShell: Cmd, Seconds: 120),
        new("certificates", "Zertifikate des Computers", "Eigene Zertifikate mit Ablaufdatum, das nächste zuerst.", false,
            """
            Get-ChildItem Cert:\LocalMachine\My | Sort-Object NotAfter | Select-Object NotAfter, Subject, Issuer, Thumbprint | Format-List
            """,
            """
            found=0
            for f in /etc/letsencrypt/live/*/cert.pem /etc/ssl/certs/ssl-cert-*.pem /etc/pki/tls/certs/localhost.crt; do
                [ -f "$f" ] || continue
                found=1; echo "== $f"; openssl x509 -in "$f" -noout -subject -enddate
            done
            [ $found = 1 ] || echo "No certificates in the usual folders"
            """),
        new("time", "Uhrzeit und Zeitserver", "Ob die Uhr stimmt und woher das Gerät die Zeit bekommt.", false,
            """
            echo %date% %time%
            w32tm /query /status
            w32tm /query /peers
            """,
            "timedatectl",
            """
            date
            systemsetup -getusingnetworktime
            systemsetup -getnetworktimeserver
            """, Cmd),
        new("dnsflush", "DNS-Cache leeren", "Hilft, wenn ein Name noch auf die alte Adresse zeigt.", true,
            "ipconfig /flushdns",
            """
            if command -v resolvectl >/dev/null; then resolvectl flush-caches && echo "OK"
            else echo "systemd-resolved is not in use, there is no cache to flush"; fi
            """,
            """
            dscacheutil -flushcache
            killall -HUP mDNSResponder
            echo "OK"
            """, Cmd),
        new("spooler", "Druckwarteschlange leeren", "Löscht alle wartenden Druckaufträge und startet den Druckdienst neu.", true,
            """
            Stop-Service Spooler -Force
            Remove-Item "$env:SystemRoot\System32\spool\PRINTERS\*" -Force -ErrorAction SilentlyContinue
            Start-Service Spooler
            Get-Service Spooler | Format-Table Name, Status -AutoSize
            """,
            """
            cancel -a
            systemctl restart cups && systemctl is-active cups
            """,
            """
            cancel -a
            launchctl kickstart -k system/org.cups.cupsd && echo "OK"
            """),
        new("timesync", "Uhrzeit neu abgleichen", "Stellt die Uhr sofort nach dem Zeitserver.", true,
            """
            w32tm /resync /force
            echo %date% %time%
            """,
            """
            timedatectl set-ntp true
            if command -v chronyc >/dev/null; then chronyc makestep; else systemctl restart systemd-timesyncd; fi
            sleep 3; timedatectl
            """,
            "sntp -sS time.apple.com; date", Cmd),
        new("gpupdate", "Gruppenrichtlinien neu laden", "Holt die Richtlinien des Computers sofort vom Domänencontroller.", true, "gpupdate /target:computer /force", WindowsShell: Cmd, Seconds: 300),
        new("temp", "Temporäre Dateien aufräumen", "Löscht temporäre Dateien, die älter als sieben Tage sind.", true,
            """
            $old = (Get-Date).AddDays(-7)
            $before = (Get-PSDrive $env:SystemDrive[0]).Free
            Get-ChildItem "$env:SystemRoot\Temp" -Recurse -File -Force -ErrorAction SilentlyContinue | Where-Object LastWriteTime -lt $old | Remove-Item -Force -ErrorAction SilentlyContinue
            'Freed: {0:N1} MB' -f (((Get-PSDrive $env:SystemDrive[0]).Free - $before) / 1MB)
            """,
            """
            df -h / | tail -n 1
            find /tmp /var/tmp -xdev -type f -mtime +7 -not -path '*/systemd-private-*' -delete 2>/dev/null
            df -h / | tail -n 1
            """, Seconds: 600),
        new("repair", "Systemdateien prüfen und reparieren", "Führt DISM und SFC aus. Das dauert oft eine halbe Stunde.", true,
            """
            DISM /Online /Cleanup-Image /RestoreHealth
            sfc /scannow
            """, WindowsShell: Cmd, Seconds: 3600),
    ];

    /// <summary>Für diese Fassungen gibt es ein Skript.</summary>
    public static IEnumerable<string> Platforms(AiCommandInput input) => new[] { ("windows", input.Windows), ("linux", input.Linux), ("macos", input.Mac) }.Where(p => !string.IsNullOrEmpty(p.Item2)).Select(p => p.Item1);
}
