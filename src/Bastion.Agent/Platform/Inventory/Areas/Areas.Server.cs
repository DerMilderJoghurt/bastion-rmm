using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>Serverdienste von Windows. Alles liest das Konto SYSTEM mit seinen eigenen Rechten, Zugangsdaten fragt und speichert Bastion dafür nicht.</summary>
internal static partial class Areas
{
    // ---- SQL-Server ----
    /// <summary>Ohne Leserecht in SQL kommen Name und Größe aus den Dateien im Datenordner.</summary>
    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? Sql()
    {
        using var names = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL");
        if (names is null || names.GetValueNames().Length == 0) return null;
        return Script("""
            $root = 'HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server'
            $names = Get-Item "$root\Instance Names\SQL"
            foreach ($name in $names.GetValueNames()) {
              $id = $names.GetValue($name)
              $setup = Get-ItemProperty "$root\$id\Setup" -ErrorAction SilentlyContinue
              $version = "$($setup.Version)"
              $major = $version.Split('.')[0]
              $year = @{ '17' = '2025'; '16' = '2022'; '15' = '2019'; '14' = '2017'; '13' = '2016'; '12' = '2014'; '11' = '2012'; '10' = '2008' }[$major]
              $label = ("SQL Server $year $($setup.Edition)").Trim() + " ($version)"
              $service = if ($name -eq 'MSSQLSERVER') { 'MSSQLSERVER' } else { 'MSSQL$' + $name }
              $server = if ($name -eq 'MSSQLSERVER') { $env:COMPUTERNAME } else { "$env:COMPUTERNAME\$name" }
              $source = if ($name -eq 'MSSQLSERVER') { '.' } else { ".\$name" }
              if ((Get-Service $service -ErrorAction SilentlyContinue).Status -ne 'Running') { add @{ title = '(alle)'; instance = $server; state = 'Dienst läuft nicht'; tone = 'bad'; version = $label }; continue }
              $done = 0; $why = $null
              try {
                $c = New-Object System.Data.SqlClient.SqlConnection "Data Source=$source;Integrated Security=SSPI;Connect Timeout=8;Application Name=Bastion RMM;TrustServerCertificate=True"
                $c.Open()
                $q = $c.CreateCommand(); $q.CommandTimeout = 30
                $q.CommandText = @"
            SELECT d.name, d.state_desc, d.recovery_model_desc,
              (SELECT SUM(CAST(f.size AS bigint)) * 8192 FROM sys.master_files f WHERE f.database_id = d.database_id AND f.type <> 1) AS data,
              (SELECT SUM(CAST(f.size AS bigint)) * 8192 FROM sys.master_files f WHERE f.database_id = d.database_id AND f.type = 1) AS logs
            FROM sys.databases d WHERE d.database_id > 4 ORDER BY d.name
            "@
                $r = $q.ExecuteReader(); $list = @()
                while ($r.Read()) { $list += @{ title = "$($r['name'])"; instance = $server; state = $(if ("$($r['state_desc'])" -eq 'ONLINE') { 'Online' } else { "$($r['state_desc'])" }); tone = $(if ("$($r['state_desc'])" -eq 'ONLINE') { 'ok' } else { 'bad' })
                    size = $(if ($r['data'] -is [DBNull]) { $null } else { [long]$r['data'] }); logs = $(if ($r['logs'] -is [DBNull]) { $null } else { [long]$r['logs'] }); version = $label; note = "Wiederherstellungsmodell: $($r['recovery_model_desc'])" } }
                $r.Close()
                $last = @{}
                try {
                  $q.CommandText = "SELECT database_name, MAX(backup_finish_date) AS last FROM msdb.dbo.backupset GROUP BY database_name"
                  $r = $q.ExecuteReader(); while ($r.Read()) { $last["$($r['database_name'])"] = ms $r['last'] }; $r.Close()
                } catch { }
                $c.Close()
                foreach ($d in $list) { $d.backup = $last[$d.title]; add $d; $done++ }
                if ($list.Count -gt 0 -and -not ($list | Where-Object { $_.size })) { $why = 'Die Größe darf das Konto SYSTEM in diesem SQL-Server nicht lesen.' ; foreach ($x in $rows) { if ($x.instance -eq $server) { $x.note = $why } } }
              } catch { $why = "Der SQL-Server lässt das Konto SYSTEM nicht hinein ($($_.Exception.InnerException.Message))." }
              if ($done -eq 0) {
                $folder = "$((Get-ItemProperty "$root\$id\MSSQLServer" -ErrorAction SilentlyContinue).DefaultData)"
                if (-not $folder) { $folder = Join-Path "$($setup.SQLDataRoot)" 'DATA' }
                if ($why) {
                  Get-ChildItem $folder -Filter *.mdf -ErrorAction SilentlyContinue | Where-Object { $_.BaseName -notin 'master', 'model', 'tempdb', 'MSDBData', 'model_replicatedmaster', 'model_msdbdata' } | ForEach-Object {
                    $log = Get-ChildItem $folder -Filter "$($_.BaseName)*.ldf" -ErrorAction SilentlyContinue | Measure-Object Length -Sum
                    add @{ title = $_.BaseName; instance = $server; size = $_.Length; logs = $log.Sum; state = 'Aus den Dateien'; tone = 'info'; version = $label; note = $why }; $done++
                  }
                }
                if ($done -eq 0) { add @{ title = '(keine eigene Datenbank)'; instance = $server; state = 'Läuft'; tone = 'ok'; version = $label; note = $why } }
              }
            }
            """);
    }

    // ---- IIS ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? Websites()
    {
        var inetsrv = Path.Combine(Environment.SystemDirectory, "inetsrv");
        if (Read(Path.Combine(inetsrv, "config", "applicationHost.config")) is not { Length: > 0 } config) return null;
        var states = Regex.Matches(SystemTool.Run(Path.Combine(inetsrv, "appcmd.exe"), "list", "site", "/xml"), "SITE\\.ID=\"(\\d+)\"[^>]*?state=\"(\\w+)\"").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        return ParseSites(config, states, Certificates());
    }

    /// <summary>Welches Zertifikat Windows an welcher Adresse zeigt („0.0.0.0:443“ oder „www.example.com:443“).</summary>
    [SupportedOSPlatform("windows")]
    private static Dictionary<string, (string Name, DateTime Until)> Certificates()
    {
        var found = new Dictionary<string, (string, DateTime)>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in new[] { "SslBindingInfo", "SslSniBindingInfo" })
        {
            using var root = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\HTTP\Parameters\{part}");
            foreach (var address in root?.GetSubKeyNames() ?? [])
            {
                using var entry = root!.OpenSubKey(address);
                if (entry?.GetValue("SslCertHash") is not byte[] { Length: > 0 } hash) continue;
                foreach (var name in new[] { entry.Text("SslCertStoreName") ?? "MY", "WebHosting" }.Distinct())
                    try
                    {
                        using var store = new X509Store(name, StoreLocation.LocalMachine);
                        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                        if (store.Certificates.Find(X509FindType.FindByThumbprint, Convert.ToHexString(hash), false) is not [var c, ..]) continue;
                        found[address] = (c.GetNameInfo(X509NameType.DnsName, false) is { Length: > 0 } dns ? dns : c.Subject, c.NotAfter);
                        break;
                    }
                    catch (System.Security.Cryptography.CryptographicException) { }
            }
        }
        return found;
    }

    internal static List<AreaRow> ParseSites(string config, IReadOnlyDictionary<string, string> states, IReadOnlyDictionary<string, (string Name, DateTime Until)> certificates)
    {
        var rows = new List<AreaRow>();
        foreach (var site in XDocument.Parse(config).Descendants("sites").Elements("site"))
        {
            var hosts = new List<string>();
            (string Name, DateTime Until)? cert = null;
            foreach (var b in site.Descendants("binding"))
            {
                var (protocol, info) = ((string?)b.Attribute("protocol") ?? "", (string?)b.Attribute("bindingInformation") ?? "");
                // „*:443:www.example.com“, bei IPv6 „[::1]:80:“.
                if (protocol is not ("http" or "https")) { hosts.Add($"{protocol}: {info}"); continue; }
                if (Regex.Match(info, @"^(.*):(\d+):(.*)$") is not { Success: true } m) continue;
                var (ip, port, host) = (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
                hosts.Add($"{protocol}://{(host.Length > 0 ? host : ip == "*" ? "*" : ip)}{(port == (protocol == "https" ? "443" : "80") ? "" : ":" + port)}");
                if (protocol != "https") continue;
                foreach (var key in new[] { $"{host}:{port}", $"{(ip == "*" ? "0.0.0.0" : ip)}:{port}" })
                    if (certificates.TryGetValue(key, out var c)) { if (cert is null || c.Until < cert.Value.Until) cert = c; break; }
            }
            var app = site.Elements("application").FirstOrDefault(a => (string?)a.Attribute("path") == "/");
            var state = states.GetValueOrDefault((string?)site.Attribute("id") ?? "");
            var days = cert is { } x ? (x.Until - DateTime.Now).TotalDays : 1000;
            rows.Add(new(("title", (string?)site.Attribute("name")), ("state", days < 0 ? "Zertifikat abgelaufen" : days < 30 ? $"Zertifikat läuft ab, noch {Days(days)}" : state switch { "Started" => "Läuft", "Stopped" => "Gestoppt", null => "Unbekannt", _ => state }),
                ("tone", days < 0 ? "bad" : days < 30 ? "warn" : state == "Started" ? "ok" : state == "Stopped" ? "warn" : null), ("hosts", string.Join('\n', hosts)), ("cert", cert?.Name), ("expires", cert?.Until), ("path", (string?)app?.Elements("virtualDirectory").FirstOrDefault()?.Attribute("physicalPath")), ("pool", (string?)app?.Attribute("applicationPool") ?? "DefaultAppPool")));
        }
        return rows;
    }

    // ---- DHCP und DNS ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? Dhcp() => !HasService("DHCPServer") ? null : Script("""
        if (-not (Get-Command Get-DhcpServerv4Scope -ErrorAction SilentlyContinue)) { throw 'Die PowerShell-Befehle für DHCP fehlen auf diesem Server.' }
        $stats = @{}; Get-DhcpServerv4ScopeStatistics | ForEach-Object { $stats["$($_.ScopeId)"] = $_ }
        Get-DhcpServerv4Scope | ForEach-Object {
          $s = $stats["$($_.ScopeId)"]; $p = [math]::Round($s.PercentageInUse)
          $l = $_.LeaseDuration
          add @{ title = $(if ($_.Name) { $_.Name } else { "$($_.ScopeId)" }); range = "$($_.StartRange) bis $($_.EndRange)"; state = "$p %"; tone = $(if ($p -ge 95) { 'bad' } elseif ($p -ge 80) { 'warn' } else { 'ok' }); used = [long]$s.InUse; free = [long]$s.Free
            active = $(if ("$($_.State)" -like 'Active*') { 'Ja' } else { 'Nein' }); lease = $(if ($l.TotalDays -gt 3650) { 'Unbegrenzt' } elseif ($l.TotalDays -ge 1) { "$([math]::Round($l.TotalDays, 1)) Tage" } else { "$([math]::Round($l.TotalHours, 1)) Stunden" }) }
        }
        """);

    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? Dns() => !HasService("DNS") ? null : Script("""
        if (-not (Get-Command Get-DnsServerZone -ErrorAction SilentlyContinue)) { throw 'Die PowerShell-Befehle für DNS fehlen auf diesem Server.' }
        Get-DnsServerZone | Where-Object { -not $_.IsAutoCreated -and $_.ZoneName -ne 'TrustAnchors' } | ForEach-Object {
          $kind = switch ("$($_.ZoneType)") { 'Primary' { 'Primär' } 'Secondary' { 'Sekundär' } 'Forwarder' { 'Weiterleitung' } 'Stub' { 'Stub' } default { "$($_.ZoneType)" } }
          if ($_.IsReverseLookupZone) { $kind += ', rückwärts' }
          $bad = $_.IsPaused -or $_.IsShutdown
          add @{ title = $_.ZoneName; kind = $kind; ad = [bool]$_.IsDsIntegrated; dynamic = $(switch ("$($_.DynamicUpdate)") { 'Secure' { 'Nur gesicherte' } 'NonsecureAndSecure' { 'Auch ungesicherte' } 'None' { 'Keine' } default { $null } })
            state = $(if ($_.IsPaused) { 'Angehalten' } elseif ($_.IsShutdown) { 'Nicht geladen' } else { 'Aktiv' }); tone = $(if ($bad) { 'bad' } else { 'ok' }) }
        }
        """);

    // ---- Exchange ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? Exchange()
    {
        using var setup = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\ExchangeServer\v15\Setup");
        if (setup?.GetValue("MsiProductMajor") is not int) return null;
        int V(string name) => setup.GetValue(name) is int v ? v : 0;
        var version = ExchangeName(V("MsiProductMajor"), V("MsiProductMinor"), V("MsiBuildMajor"), V("MsiBuildMinor"));
        var rows = new List<AreaRow> { new(("title", Environment.MachineName), ("kind", "Server"), ("state", "Installiert"), ("tone", "ok"), ("version", version)) };
        if (!HasService("MSExchangeIS")) return rows;
        rows.AddRange(Script("""
            Add-PSSnapin Microsoft.Exchange.Management.PowerShell.SnapIn
            function bytes($s) { if ($s -and $s.Value) { [long]$s.Value.ToBytes() } elseif ($s) { [long]$s.ToBytes() } }
            foreach ($db in @(Get-MailboxDatabase -Server $env:COMPUTERNAME -Status)) {
              add @{ title = $db.Name; kind = 'Datenbank'; size = (bytes $db.DatabaseSize); state = $(if ($db.Mounted) { 'Eingebunden' } else { 'Nicht eingebunden' }); tone = $(if ($db.Mounted) { 'ok' } else { 'bad' }) }
              if (-not $db.Mounted) { continue }
              Get-MailboxStatistics -Database $db.Name | Where-Object { -not $_.DisconnectReason -and $_.DisplayName -notlike 'SystemMailbox*' -and $_.DisplayName -notlike 'HealthMailbox*' } | ForEach-Object {
                add @{ title = $_.DisplayName; kind = 'Postfach'; size = (bytes $_.TotalItemSize); items = [long]$_.ItemCount; store = $db.Name; last = (ms $_.LastLogonTime)
                  state = $(switch ("$($_.StorageLimitStatus)") { 'IssueWarning' { 'Fast voll' } 'ProhibitSend' { 'Voll, kein Senden' } 'MailboxDisabled' { 'Voll, gesperrt' } default { 'In Ordnung' } })
                  tone = $(switch ("$($_.StorageLimitStatus)") { 'IssueWarning' { 'warn' } 'ProhibitSend' { 'bad' } 'MailboxDisabled' { 'bad' } default { 'ok' } }) }
              }
            }
            """, 600));
        return rows;
    }

    internal static string ExchangeName(int major, int minor, int build, int revision)
        => (major, minor) switch { (15, 0) => "Exchange 2013", (15, 1) => "Exchange 2016", (15, 2) when build >= 2562 => "Exchange SE", (15, 2) => "Exchange 2019", _ => "Exchange" } + $" ({major}.{minor}.{build}.{revision})";

    // ---- Active Directory ----
    [SupportedOSPlatform("windows")]
    private static bool IsController => Actions.LocalUserActions.IsDomainController();

    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? Domain() => !IsController ? null : Script("""
        Add-Type -AssemblyName System.DirectoryServices
        $me = [System.DirectoryServices.ActiveDirectory.DomainController]::GetDomainController((New-Object System.DirectoryServices.ActiveDirectory.DirectoryContext('DirectoryServer', $env:COMPUTERNAME)))
        $d = $me.Domain; $f = $me.Forest
        add @{ title = 'Domäne'; state = $d.Name; tone = 'info'; note = "Gesamtstruktur $($f.Name), Funktionsebene $($d.DomainMode)" }
        $count = 0
        foreach ($r in @(@('PDC-Emulator', $d.PdcRoleOwner), @('RID-Master', $d.RidRoleOwner), @('Infrastrukturmaster', $d.InfrastructureRoleOwner), @('Schemamaster', $f.SchemaRoleOwner), @('Domänennamenmaster', $f.NamingRoleOwner))) {
          $mine = "$($r[1])" -eq $me.Name
          add @{ title = $r[0]; state = $(if ($mine) { 'Dieser Server' } else { 'Anderer Server' }); tone = $(if ($mine) { 'ok' } else { $null }); note = "$($r[1])" }
        }
        add @{ title = 'Globaler Katalog'; state = $(if ($me.IsGlobalCatalog()) { 'Ja' } else { 'Nein' }); note = "Standort $($me.SiteName)" }
        $peers = @($me.GetAllReplicationNeighbors())
        foreach ($g in ($peers | Group-Object SourceServer)) {
          $fails = @($g.Group | Where-Object { $_.ConsecutiveFailureCount -gt 0 })
          $last = ($g.Group | Sort-Object LastSuccessfulSync | Select-Object -First 1).LastSuccessfulSync
          add @{ title = "Replikation von $($g.Name)"; state = $(if ($fails) { 'Fehlgeschlagen' } else { 'In Ordnung' }); tone = $(if ($fails) { 'bad' } else { 'ok' }); last = (ms $last)
            note = $(if ($fails) { "$($fails[0].PartitionName): $($fails[0].LastSyncMessage) ($($fails[0].ConsecutiveFailureCount) Mal hintereinander)" } else { "$($g.Count) Partitionen" }) }
        }
        if (-not $peers) { add @{ title = 'Replikation'; state = 'Kein Partner'; tone = 'info'; note = 'Dieser Server ist der einzige Domänencontroller oder hat keine Verbindung zu einem anderen.' } }
        """);

    /// <summary>Jeder Domänencontroller wüsste dasselbe, deshalb nur der mit der Rolle PDC-Emulator.</summary>
    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? Stale()
    {
        if (!IsController) return null;
        var rows = Script("""
            Add-Type -AssemblyName System.DirectoryServices
            $me = [System.DirectoryServices.ActiveDirectory.DomainController]::GetDomainController((New-Object System.DirectoryServices.ActiveDirectory.DirectoryContext('DirectoryServer', $env:COMPUTERNAME)))
            if ($me.Name -ne "$($me.Domain.PdcRoleOwner)") { add @{ title = '-' } } else {
              $limit = (Get-Date).AddDays(-90); $ticks = $limit.ToFileTimeUtc(); $born = $limit.ToUniversalTime().ToString('yyyyMMddHHmmss.0Z')
              $s = New-Object System.DirectoryServices.DirectorySearcher([ADSI]"LDAP://$env:COMPUTERNAME/$(([ADSI]"LDAP://$env:COMPUTERNAME/RootDSE").defaultNamingContext)")
              $s.PageSize = 500
              $s.Filter = "(&(|(&(objectCategory=person)(objectClass=user))(objectCategory=computer))(!(userAccountControl:1.2.840.113556.1.4.803:=2))(whenCreated<=$born)(|(lastLogonTimestamp<=$ticks)(!(lastLogonTimestamp=*))))"
              'sAMAccountName', 'lastLogonTimestamp', 'whenCreated', 'distinguishedName', 'objectClass' | ForEach-Object { [void]$s.PropertiesToLoad.Add($_) }
              foreach ($r in $s.FindAll()) {
                $p = $r.Properties; $last = $null
                if ($p['lastlogontimestamp'].Count -gt 0) { $last = [DateTime]::FromFileTimeUtc([long]$p['lastlogontimestamp'][0]) }
                $days = if ($last) { [int]((Get-Date) - $last).TotalDays } else { $null }
                add @{ title = "$($p['samaccountname'][0])".TrimEnd('$'); kind = $(if ($p['objectclass'] -contains 'computer') { 'Computer' } else { 'Benutzer' }); last = $(if ($last) { ms $last }); created = (ms $p['whencreated'][0])
                  state = $(if ($null -eq $days) { 'Nie angemeldet' } else { "$days Tage" }); tone = $(if ($null -eq $days -or $days -gt 365) { 'bad' } else { 'warn' }); path = "$($p['distinguishedname'][0])" }
              }
            }
            """, 180);
        return rows is [var only] && only.Text("title") == "-" ? null : rows;
    }

    // ---- Lizenzen ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? Licenses()
    {
        var rows = new List<AreaRow>();
        foreach (var l in WindowsSystem.Licenses("55c92734-d682-4d71-983e-d6ec3f16059f"))
        {
            // Testversionen haben „TIMEBASED_EVAL“ in der Beschreibung.
            if (l.Description?.Contains("EVAL", StringComparison.OrdinalIgnoreCase) != true) continue;
            var until = DateTimeOffset.UtcNow.AddMinutes(l.GraceMinutes);
            var days = l.GraceMinutes / 1440.0;
            rows.Add(new(("title", "Windows, Testversion"), ("kind", "Testversion"), ("until", l.GraceMinutes > 0 ? until : null), ("state", l.GraceMinutes <= 0 ? "Abgelaufen, schaltet sich stündlich ab" : $"Noch {Days(days)}"), ("tone", days < 14 ? "bad" : days < 45 ? "warn" : "info")));
        }
        // Remotedesktop ohne Lizenzserver: 120 Tage Kulanz.
        if (HasService("TermServLicensing") || HasKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Terminal Server\RCM\GracePeriod"))
        {
            rows.AddRange(Script("""
                $t = Get-WmiObject -Namespace root\cimv2\TerminalServices -Class Win32_TerminalServiceSetting -ErrorAction SilentlyContinue
                if ($t -and $t.TerminalServerMode -eq 1) {
                  $mode = switch ($t.LicensingType) { 2 { 'Pro Gerät' } 4 { 'Pro Benutzer' } default { 'Nicht festgelegt' } }
                  $servers = @($t.GetSpecifiedLicenseServerList().SpecifiedLSList) -ne $null
                  $days = $null; try { $days = ($t.GetGracePeriodDays()).DaysLeft } catch { }
                  if ($t.LicensingType -in 2, 4 -and $servers) { add @{ title = 'Remotedesktop, Lizenzierung'; kind = $mode; state = 'Lizenzserver eingetragen'; tone = 'ok' } }
                  elseif ($null -ne $days) { add @{ title = 'Remotedesktop, Kulanzzeit'; kind = $mode; state = $(if ($days -gt 0) { "Noch $days Tage" } else { 'Abgelaufen' }); tone = $(if ($days -lt 14) { 'bad' } else { 'warn' }); until = $(if ($days -gt 0) { ms (Get-Date).AddDays($days) }) } }
                }
                if (Get-Service TermServLicensing -ErrorAction SilentlyContinue) {
                  Get-WmiObject Win32_TSLicenseKeyPack -ErrorAction SilentlyContinue | Where-Object { $_.KeyPackType -notin 0, 1, 4 -or $_.TotalLicenses -lt 100000 -and $_.KeyPackType -ne 4 } | ForEach-Object {
                    $until = $null; try { $until = [System.Management.ManagementDateTimeConverter]::ToDateTime($_.ExpirationDate) } catch { }
                    $left = if ($until -and $until.Year -lt 2036) { [int]($until - (Get-Date)).TotalDays } else { $null }
                    $full = $_.TotalLicenses -gt 0 -and $_.IssuedLicenses -ge $_.TotalLicenses
                    add @{ title = "RDS-Lizenzen, $($_.ProductVersion)"; kind = "$($_.TypeAndModel)"; total = [long]$_.TotalLicenses; used = [long]$_.IssuedLicenses; until = $(if ($null -ne $left) { ms $until })
                      state = $(if ($null -ne $left -and $left -lt 0) { 'Abgelaufen' } elseif ($full) { 'Alle vergeben' } elseif ($null -ne $left -and $left -lt 60) { "Noch $left Tage" } else { 'Gültig' }); tone = $(if ($null -ne $left -and $left -lt 0) { 'bad' } elseif ($full -or ($null -ne $left -and $left -lt 60)) { 'warn' } else { 'ok' }) }
                  }
                }
                """));
        }
        return rows.Count > 0 ? rows : HasService("TermServLicensing") ? [] : null;
    }

    [SupportedOSPlatform("windows")]
    private static bool HasKey(string path) => Registry.LocalMachine.OpenSubKey(path) is { } key && Closed(key);
}
