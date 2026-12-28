namespace Bastion.Agent.ActiveDirectory;

/// <summary>
/// PowerShell-Skripte zum Lesen des Verzeichnisses (Windows PowerShell 5.1). Große Listen kommen zeilenweise statt als JSON, das ist um ein Vielfaches schneller.
/// Kennwörter, BitLocker- und LAPS-Werte fragt keins davon ab. Zum Ändern siehe <see cref="AdChangeScripts"/>.
/// </summary>
internal static class AdScripts
{
    /// <summary>Trennt mehrere Werte eines Attributs.</summary>
    public const char ValueSeparator = '\u001f';

    /// <summary>Gemeinsamer Anfang: Wurzel des Verzeichnisses auf diesem Server, nie auf einem anderen.</summary>
    public const string Head = """
        Add-Type -AssemblyName System.DirectoryServices
        $me = $env:COMPUTERNAME
        $rootDse = [ADSI]"LDAP://$me/RootDSE"
        $nc = "$($rootDse.defaultNamingContext)"
        $cfg = "$($rootDse.configurationNamingContext)"
        if (-not $nc) { throw 'Das Verzeichnis auf diesem Server antwortet nicht. Läuft der Dienst „Active Directory-Domänendienste“?' }
        # Zeiten aus dem Verzeichnis sind UTC, sagen das aber nicht dazu.
        function utc($d) { if ("$($d.Kind)" -eq 'Unspecified') { [DateTime]::SpecifyKind($d, 'Utc') } else { $d.ToUniversalTime() } }
        # Immer „else { $null }“: Sonst schreibt ConvertTo-Json in Windows PowerShell 5.1 {} statt null.
        function iso($d) { if ($d -and $d.Year -gt 1980 -and $d.Year -lt 9000) { (utc $d).ToString('o') } else { $null } }
        function finder($base, $filter, $props) {
          $s = New-Object System.DirectoryServices.DirectorySearcher([ADSI]"LDAP://$me/$("$base".Replace('/', '\/'))")
          $s.PageSize = 1000; $s.Filter = $filter; $s.ReferralChasing = 'None'
          foreach ($n in $props) { [void]$s.PropertiesToLoad.Add($n) }
          $s
        }

        """;

    /// <summary>Attribute je Zeile in dieser Reihenfolge, siehe <see cref="AdObjectList"/>.</summary>
    public static readonly string[] ObjectProperties =
    [
        "objectguid", "distinguishedname", "objectclass", "name", "samaccountname", "displayname", "userprincipalname", "description", "mail", "useraccountcontrol",
        "msds-user-account-control-computed", "objectsid", "memberof", "primarygroupid", "whencreated", "lastlogontimestamp", "lastlogon", "pwdlastset", "msds-userpasswordexpirytimecomputed",
        "accountexpires", "lockouttime", "grouptype", "operatingsystem", "dnshostname", "department", "gplink", "gpoptions", "showinadvancedviewonly", "iscriticalsystemobject",
        "msds-supportedencryptiontypes", "serviceprincipalname",
    ];

    /// <summary>Je Objekt eine Zeile „O“ mit Tabulatoren, dazu „K“ für jeden Computer mit BitLocker-Schlüssel und zuerst „R“ mit der Wurzel.</summary>
    public static readonly string Objects = Head + $$"""
        $props = '{{string.Join(",", ObjectProperties)}}'.Split(',')
        $out = [Console]::Out
        $out.WriteLine("R`t$nc")
        $filter = '(|(&(objectCategory=person)(|(objectClass=user)(objectClass=contact)))(objectCategory=computer)(objectCategory=group)(objectClass=msDS-GroupManagedServiceAccount)(objectClass=msDS-ManagedServiceAccount)(objectClass=foreignSecurityPrincipal)(objectClass=organizationalUnit)(objectClass=container)(objectClass=builtinDomain)(objectClass=lostAndFound)(objectClass=domainDNS))'
        $found = (finder $nc $filter $props).FindAll()
        $sep = [string][char]31
        $line = New-Object System.Text.StringBuilder
        $limit = [int]$env:BASTION_ARG_MAX
        $count = 0
        foreach ($r in $found) {
          $count++
          if ($count -gt $limit) { continue }
          $p = $r.Properties
          [void]$line.Clear(); [void]$line.Append('O')
          foreach ($n in $props) {
            [void]$line.Append("`t")
            $v = $p[$n]
            if ($v.Count -eq 0) { continue }
            if ($n -eq 'serviceprincipalname') { [void]$line.Append('1'); continue }
            $x = $v[0]
            if ($x -is [byte[]]) { [void]$line.Append([Convert]::ToBase64String($x)) }
            elseif ($x -is [DateTime]) { [void]$line.Append((utc $x).ToFileTimeUtc()) }
            else {
              $t = if ($v.Count -eq 1) { [string]$x } else { [string]::Join($sep, @($v)) }
              [void]$line.Append($t.Replace("`t", ' ').Replace("`r", '').Replace("`n", ' '))
            }
          }
          $out.WriteLine($line.ToString())
        }
        $found.Dispose()
        $out.WriteLine("T`t$count")
        # Nur wo ein Schlüssel liegt. Den Schlüssel selbst fragt Bastion hier nicht ab.
        try {
          $keys = (finder $nc '(objectClass=msFVE-RecoveryInformation)' @('distinguishedname')).FindAll()
          foreach ($r in $keys) { $out.WriteLine("K`t$($r.Properties['distinguishedname'][0])") }
          $keys.Dispose()
        } catch { }
        """;

    public const string Base = Head + """
        $hints = New-Object System.Collections.ArrayList
        function part($what, $code) { try { & $code } catch { [void]$hints.Add("${what}: $($_.Exception.Message)") } }
        $ctl = [System.DirectoryServices.ActiveDirectory.DomainController]::GetDomainController((New-Object System.DirectoryServices.ActiveDirectory.DirectoryContext('DirectoryServer', $me)))
        $dom = $ctl.Domain; $for = $ctl.Forest
        $o = [ordered]@{
          domain = "$($dom.Name)"; netbios = ''; baseDn = $nc; forest = "$($for.Name)"; server = "$($ctl.Name)"; site = $null; level = $null; forestLevel = $null
          controllers = @(); roles = @{}; bin = $null; keepDays = $null; staleDays = $null; krbtgtChanged = $null; suffixes = @(); rules = @(); services = @{}; locks = @(); readOnly = $false
        }
        part 'Standort' { $o.site = "$($ctl.SiteName)" }
        part 'Funktionsebene' { $o.level = [int]"$($rootDse.domainFunctionality)"; $o.forestLevel = [int]"$($rootDse.forestFunctionality)" }
        part 'Name der Domäne' { $o.netbios = "$((finder "CN=Partitions,$cfg" "(&(objectClass=crossRef)(nCName=$nc))" @('netbiosname')).FindOne().Properties['netbiosname'][0])" }
        part 'Betriebsmasterrollen' {
          $o.roles = @{ pdc = "$($dom.PdcRoleOwner)"; rid = "$($dom.RidRoleOwner)"; infra = "$($dom.InfrastructureRoleOwner)"; schema = "$($for.SchemaRoleOwner)"; naming = "$($for.NamingRoleOwner)" }
        }
        part 'Domänencontroller' {
          $rows = foreach ($r in (finder $nc '(&(objectCategory=computer)(|(userAccountControl:1.2.840.113556.1.4.803:=8192)(userAccountControl:1.2.840.113556.1.4.803:=67108864)))' @('dnshostname', 'operatingsystem', 'useraccountcontrol', 'name')).FindAll()) {
            $p = $r.Properties
            $name = if ($p['dnshostname'].Count) { "$($p['dnshostname'][0])" } else { "$($p['name'][0])" }
            $up = $false; $ip = $null
            try {
              $c = New-Object System.Net.Sockets.TcpClient
              $w = $c.BeginConnect($name, 389, $null, $null)
              if ($w.AsyncWaitHandle.WaitOne(2500)) { $c.EndConnect($w); $up = $true; $ip = "$($c.Client.RemoteEndPoint.Address)" }
              $c.Close()
            } catch { }
            $site = $null; $gc = $false
            try {
              $srv = (finder "CN=Sites,$cfg" "(&(objectClass=server)(cn=$("$($p['name'][0])")))" @('distinguishedname')).FindOne()
              if ($srv) {
                $sdn = "$($srv.Properties['distinguishedname'][0])"
                $site = ($sdn -split ',CN=Servers,')[1] -replace '^CN=([^,]+),.*$', '$1'
                $nt = (finder $sdn '(|(objectClass=nTDSDSA)(objectClass=nTDSDSARO))' @('options')).FindOne()
                if ($nt -and $nt.Properties['options'].Count) { $gc = ([int]$nt.Properties['options'][0] -band 1) -ne 0 }
              }
            } catch { }
            [pscustomobject]@{ name = $name; site = $site; os = $(if ($p['operatingsystem'].Count) { "$($p['operatingsystem'][0])" } else { $null }); catalog = $gc; readOnly = (([int]$p['useraccountcontrol'][0]) -band 67108864) -ne 0; reachable = $up; address = $ip }
          }
          $o.controllers = @($rows)
          $o.readOnly = [bool](@($rows | Where-Object { $_.name -eq $o.server -and $_.readOnly }).Count)
        }
        part 'Aufbewahrung' {
          $ds = [ADSI]"LDAP://$me/CN=Directory Service,CN=Windows NT,CN=Services,$cfg"
          $stale = "$($ds.tombstoneLifetime)"; $keep = "$($ds.'msDS-deletedObjectLifetime')"
          $o.staleDays = if ($stale) { [int]$stale } else { 60 }
          $o.keepDays = if ($keep) { [int]$keep } else { $o.staleDays }
        }
        part 'Papierkorb' {
          $on = (finder "CN=Partitions,$cfg" '(objectClass=crossRefContainer)' @('msds-enabledfeature')).FindOne().Properties['msds-enabledfeature']
          $o.bin = [bool](@($on | Where-Object { "$_" -like 'CN=Recycle Bin Feature,*' }).Count)
        }
        part 'krbtgt' {
          $k = (finder $nc '(samAccountName=krbtgt)' @('pwdlastset')).FindOne()
          if ($k -and $k.Properties['pwdlastset'].Count) { $o.krbtgtChanged = iso ([DateTime]::FromFileTimeUtc([long]$k.Properties['pwdlastset'][0])) }
        }
        part 'Endungen' {
          $extra = @((finder "CN=Partitions,$cfg" '(objectClass=crossRefContainer)' @('upnsuffixes')).FindOne().Properties['upnsuffixes'] | ForEach-Object { "$_" })
          $o.suffixes = @(@("$($dom.Name)") + $extra | Select-Object -Unique)
        }
        part 'Kennwortregeln' {
          $d = [ADSI]"LDAP://$me/$nc"
          function span($v) { if ($null -eq $v -or $v -eq [long]::MinValue) { 0 } else { [math]::Abs([double]$v) / 600000000 } }
          $r = (finder $nc '(objectClass=domainDNS)' @('minpwdlength', 'pwdproperties', 'maxpwdage', 'minpwdage', 'pwdhistorylength', 'lockoutthreshold', 'lockoutduration', 'lockoutobservationwindow'))
          $r.SearchScope = 'Base'; $p = $r.FindOne().Properties
          $rules = New-Object System.Collections.ArrayList
          [void]$rules.Add([pscustomobject]@{ id = ''; name = 'Regel der Domäne'; minLength = [int]$p['minpwdlength'][0]; complex = (([int]$p['pwdproperties'][0]) -band 1) -ne 0; maxDays = [int]((span $p['maxpwdage'][0]) / 1440); minDays = [int]((span $p['minpwdage'][0]) / 1440)
            history = [int]$p['pwdhistorylength'][0]; lockAfter = [int]$p['lockoutthreshold'][0]; lockMinutes = [int](span $p['lockoutduration'][0]); windowMinutes = [int](span $p['lockoutobservationwindow'][0]) })
          foreach ($x in (finder "CN=Password Settings Container,CN=System,$nc" '(objectClass=msDS-PasswordSettings)' @('objectguid', 'name', 'msds-minimumpasswordlength', 'msds-passwordcomplexityenabled', 'msds-maximumpasswordage', 'msds-minimumpasswordage', 'msds-passwordhistorylength', 'msds-lockoutthreshold', 'msds-lockoutduration', 'msds-lockoutobservationwindow', 'msds-passwordsettingsprecedence', 'msds-psoappliesto')).FindAll()) {
            $p = $x.Properties; $ids = @(); $names = @()
            foreach ($t in $p['msds-psoappliesto']) { try { $e = [ADSI]"LDAP://$me/$("$t".Replace('/', '\/'))"; $ids += ([Guid][byte[]]$e.objectGUID.Value).ToString('N'); $names += "$($e.name)" } catch { } }
            [void]$rules.Add([pscustomobject]@{ id = ([Guid][byte[]]$p['objectguid'][0]).ToString('N'); name = "$($p['name'][0])"; minLength = [int]$p['msds-minimumpasswordlength'][0]; complex = [bool]$p['msds-passwordcomplexityenabled'][0]
              maxDays = [int]((span $p['msds-maximumpasswordage'][0]) / 1440); minDays = [int]((span $p['msds-minimumpasswordage'][0]) / 1440); history = [int]$p['msds-passwordhistorylength'][0]; lockAfter = [int]$p['msds-lockoutthreshold'][0]
              lockMinutes = [int](span $p['msds-lockoutduration'][0]); windowMinutes = [int](span $p['msds-lockoutobservationwindow'][0]); order = [int]$p['msds-passwordsettingsprecedence'][0]; for = @($ids); forNames = @($names) })
          }
          $o.rules = @($rules)
        }
        part 'Dienste' {
          $s = @{}
          foreach ($n in 'NTDS', 'DNS', 'Kdc', 'Netlogon', 'DFSR', 'ADWS', 'W32Time') { $x = Get-Service $n -ErrorAction SilentlyContinue; if ($x) { $s[$n] = "$($x.Status)".ToLowerInvariant() } }
          $o.services = $s
        }
        # Sperren meldet der Domänencontroller mit der Rolle PDC-Emulator. Dieser Server kennt sonst nur, was er selbst gesperrt hat.
        $seen = @{}
        foreach ($where in @($me, "$($o.roles['pdc'])") | Select-Object -Unique) {
          if (-not $where) { continue }
          if ($where -ne $me -and $where.Split('.')[0] -eq $me) { continue }
          try {
            $q = @{ FilterHashtable = @{ LogName = 'Security'; Id = 4740; StartTime = (Get-Date).AddDays(-14) }; MaxEvents = 400; ErrorAction = 'Stop' }
            if ($where -ne $me) { $q.ComputerName = $where }
            foreach ($e in Get-WinEvent @q) {
              $sam = "$($e.Properties[0].Value)"
              if ($sam -and (-not $seen[$sam] -or $seen[$sam].when -lt $e.TimeCreated)) { $seen[$sam] = @{ when = $e.TimeCreated; device = "$($e.Properties[1].Value)".Trim('\') } }
            }
          } catch { }
        }
        $o.locks = @($seen.GetEnumerator() | ForEach-Object { [pscustomobject]@{ sam = $_.Key; device = $_.Value.device; at = (iso $_.Value.when) } })
        $o.hints = @($hints)
        [pscustomobject]$o | ConvertTo-Json -Depth 6 -Compress
        """;

    /// <summary>Jeder Domänencontroller kennt nur seine eigenen Partner, deshalb alle fragen, die antworten.</summary>
    public const string Replication = Head + """
        Import-Module ActiveDirectory -Verbose:$false
        $rows = New-Object System.Collections.ArrayList
        $all = @(Get-ADDomainController -Filter * -Server $me | Select-Object -First 25 -ExpandProperty HostName)
        $errors = @()
        foreach ($dc in $all) {
          if ($dc.Split('.')[0] -ne $me) {
            $up = $false
            try { $c = New-Object System.Net.Sockets.TcpClient; $w = $c.BeginConnect($dc, 9389, $null, $null); $up = $w.AsyncWaitHandle.WaitOne(2500) -and $c.Connected; $c.Close() } catch { }
            if (-not $up) { continue }
          }
          try {
            foreach ($m in Get-ADReplicationPartnerMetadata -Target $dc -Scope Server -Partition * -PartnerType Inbound) {
              $from = if ("$($m.Partner)" -match '^CN=NTDS Settings,CN=([^,]+),') { $Matches[1] } else { "$($m.Partner)" }
              [void]$rows.Add([pscustomobject]@{ from = $from; to = $dc.Split('.')[0]; partition = "$($m.Partition)"; lastSuccess = (iso $m.LastReplicationSuccess); lastAttempt = (iso $m.LastReplicationAttempt); result = [int]$m.LastReplicationResult; failures = [int]$m.ConsecutiveReplicationFailures })
            }
          } catch { $errors += "$($dc.Split('.')[0]): $($_.Exception.Message)" }
        }
        [pscustomobject]@{ base = $nc; config = $cfg; links = @($rows); error = $(if ($errors -and -not $rows.Count) { $errors -join ' ' } else { $null }) } | ConvertTo-Json -Depth 4 -Compress
        """;

    public const string Policies = Head + """
        $names = @{}
        function who($sid) {
          $k = "$sid"
          if (-not $names.ContainsKey($k)) { $n = $k; try { $n = $sid.Translate([Security.Principal.NTAccount]).Value } catch { }; $names[$k] = $n }
          $names[$k]
        }
        $domain = ($nc -replace '(?i)^DC=', '') -replace '(?i),DC=', '.'
        $wmi = @{}
        foreach ($r in (finder "CN=System,$nc" '(objectClass=msWMI-Som)' @('mswmi-id', 'mswmi-name', 'mswmi-parm2')).FindAll()) { $p = $r.Properties; $wmi["$($p['mswmi-id'][0])".ToLowerInvariant()] = @("$($p['mswmi-name'][0])", "$($p['mswmi-parm2'][0])") }
        $others = @()
        foreach ($r in (finder $nc '(&(objectCategory=computer)(userAccountControl:1.2.840.113556.1.4.803:=8192))' @('name', 'dnshostname')).FindAll()) {
          $n = "$($r.Properties['name'][0])"
          if ($n -eq $me -or $others.Count -ge 10) { continue }
          try { $c = New-Object System.Net.Sockets.TcpClient; $w = $c.BeginConnect($n, 445, $null, $null); if ($w.AsyncWaitHandle.WaitOne(2000) -and $c.Connected) { $others += $n }; $c.Close() } catch { }
        }
        function version($server, $id) {
          $f = "\\$server\SYSVOL\$domain\Policies\$id\GPT.INI"
          if (-not [IO.File]::Exists($f)) { return $null }
          foreach ($l in [IO.File]::ReadAllLines($f)) { if ($l -match '^\s*Version\s*=\s*(\d+)') { return [int64]$Matches[1] } }
          0
        }
        $apply = [Guid]'edacfd8f-ffb3-11d1-b41d-00a0c968f939'
        $domSid = (New-Object Security.Principal.SecurityIdentifier([byte[]]([ADSI]"LDAP://$me/$nc").objectSid.Value, 0)).Value
        $readers = @('S-1-5-11', 'S-1-1-0', "$domSid-515")
        $list = foreach ($r in (finder "CN=Policies,CN=System,$nc" '(objectClass=groupPolicyContainer)' @('name', 'displayname', 'flags', 'versionnumber', 'whenchanged', 'whencreated', 'gpcwqlfilter', 'description')).FindAll()) {
          $p = $r.Properties; $id = "$($p['name'][0])"
          $for = @(); $reads = $false
          try {
            foreach ($a in $r.GetDirectoryEntry().ObjectSecurity.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
              if ($a.ObjectType -eq $apply -and ($a.ActiveDirectoryRights -band [System.DirectoryServices.ActiveDirectoryRights]::ExtendedRight)) { $for += [pscustomobject]@{ sid = "$($a.IdentityReference)"; name = (who $a.IdentityReference); deny = ("$($a.AccessControlType)" -eq 'Deny') } }
              elseif ("$($a.AccessControlType)" -eq 'Allow' -and $a.ObjectType -eq [Guid]::Empty -and ($a.ActiveDirectoryRights -band [System.DirectoryServices.ActiveDirectoryRights]::ReadProperty) -and $readers -contains "$($a.IdentityReference)") { $reads = $true }
            }
          } catch { $reads = $true }
          $v = if ($p['versionnumber'].Count) { [int64]$p['versionnumber'][0] } else { 0 }
          $flags = if ($p['flags'].Count) { [int]$p['flags'][0] } else { 0 }
          $w = $null; if ($p['gpcwqlfilter'].Count -and "$($p['gpcwqlfilter'][0])" -match ';(\{[^}]+\});') { $w = $wmi[$Matches[1].ToLowerInvariant()] }
          $behind = @(); foreach ($d in $others) { try { $x = version $d $id; if ($null -eq $x -or $x -ne $v) { $behind += $d } } catch { } }
          [pscustomobject]@{ id = $id; name = $(if ($p['displayname'].Count) { "$($p['displayname'][0])" } else { $id }); flags = $flags; version = $v; files = (version $me $id); changed = (iso $p['whenchanged'][0]); created = (iso $p['whencreated'][0])
            for = @($for); reads = $reads; wmi = $(if ($w) { $w[0] } else { $null }); query = $(if ($w) { $w[1] } else { $null }); behind = @($behind); text = $(if ($p['description'].Count) { "$($p['description'][0])" } else { $null }) }
        }
        $places = @()
        foreach ($r in (finder $nc '(gPLink=*)' @('distinguishedname', 'name', 'gplink')).FindAll()) { $p = $r.Properties; $places += [pscustomobject]@{ path = "$($p['distinguishedname'][0])"; name = "$($p['name'][0])"; link = "$($p['gplink'][0])"; site = $false } }
        foreach ($r in (finder "CN=Sites,$cfg" '(&(objectClass=site)(gPLink=*))' @('distinguishedname', 'name', 'gplink')).FindAll()) { $p = $r.Properties; $places += [pscustomobject]@{ path = "$($p['distinguishedname'][0])"; name = "$($p['name'][0])"; link = "$($p['gplink'][0])"; site = $true } }
        [pscustomobject]@{ domain = $domain; items = @($list); places = @($places) } | ConvertTo-Json -Depth 6 -Compress
        """;

    public const string Deleted = Head + """
        Import-Module ActiveDirectory -Verbose:$false
        $all = @(Get-ADObject -Server $me -IncludeDeletedObjects -ResultPageSize 500 -LDAPFilter '(&(isDeleted=TRUE)(!(isRecycled=TRUE))(|(objectClass=user)(objectClass=group)(objectClass=contact)(objectClass=organizationalUnit)))' -Properties 'msDS-LastKnownRDN', lastKnownParent, whenChanged, sAMAccountName, objectClass | Sort-Object whenChanged -Descending)
        $rows = foreach ($x in $all | Select-Object -First 2000) {
          $from = "$($x.lastKnownParent)"
          [pscustomobject]@{ id = $x.ObjectGUID.ToString('N'); kind = "$($x.objectClass)"; name = $(if ($x.'msDS-LastKnownRDN') { "$($x.'msDS-LastKnownRDN')" } else { "$($x.Name)".Split("`n")[0] }); sam = "$($x.sAMAccountName)"; at = (iso $x.whenChanged); from = $from; fromGone = ($from -match '\\0ADEL:') }
        }
        [pscustomobject]@{ items = @($rows); total = $all.Count } | ConvertTo-Json -Depth 3 -Compress
        """;

    /// <summary>Alle Attribute eines Objekts. Zu jedem kommt aus dem Schema, ob es mehrere Werte hat und ob es sich ändern lässt.</summary>
    public const string Detail = Head + """
        Import-Module ActiveDirectory -Verbose:$false
        $o = Get-ADObject -Server $me -Identity ([Guid]$env:BASTION_ARG_ID) -Properties *
        $prot = Get-ADObject -Server $me -Identity $o.ObjectGUID -Properties ProtectedFromAccidentalDeletion, managedBy
        $schema = @{}
        foreach ($r in (finder "$($rootDse.schemaNamingContext)" '(objectClass=attributeSchema)' @('ldapdisplayname', 'attributesyntax', 'issinglevalued', 'systemonly', 'linkid', 'systemflags')).FindAll()) {
          $p = $r.Properties
          $schema["$($p['ldapdisplayname'][0])"] = @("$($p['attributesyntax'][0])", [bool]$p['issinglevalued'][0], ($p['systemonly'].Count -and [bool]$p['systemonly'][0]), ($p['linkid'].Count -gt 0), $(if ($p['systemflags'].Count) { [int]$p['systemflags'][0] } else { 0 }))
        }
        $e = [ADSI]"LDAP://$me/<GUID=$($o.ObjectGUID.ToString())>"
        $e.RefreshCache(@('allowedAttributes'))
        $names = @($e.Properties['allowedAttributes'] | ForEach-Object { "$_" })
        $rows = New-Object System.Collections.ArrayList
        foreach ($n in (@($names) + @($o.PropertyNames) | Sort-Object -Unique)) {
          $s = $schema[$n]; if (-not $s) { continue }
          $v = $o[$n]; $values = @()
          foreach ($x in $v) {
            if ($null -eq $x) { continue }
            if ($values.Count -ge 1500) { break }
            if ($x -is [byte[]]) { $values += "bytes:$(if ($x.Length -le 64) { [Convert]::ToBase64String($x) } else { $x.Length })" }
            elseif ($x -is [DateTime]) { $values += "time:$(iso $x)" }
            elseif ($x -is [System.DirectoryServices.ActiveDirectorySecurity]) { $values += 'bytes:0' }
            else { $values += "$x" }
          }
          [void]$rows.Add([pscustomobject]@{ name = $n; syntax = $s[0]; single = $s[1]; fixed = ($s[2] -or ($s[4] -band 4) -ne 0); link = $s[3]; values = @($values) })
        }
        $boss = $null
        $chief = if ($o.manager) { "$($o.manager)" } else { "$($prot.managedBy)" }
        if ($chief) { try { $m = Get-ADObject -Server $me -Identity $chief; $boss = @($m.ObjectGUID.ToString('N'), "$($m.Name)") } catch { } }
        [pscustomobject]@{ id = $o.ObjectGUID.ToString('N'); dn = "$($o.DistinguishedName)"; cls = "$($o.ObjectClass)"; sid = "$($o.objectSid)"; isProtected = [bool]$prot.ProtectedFromAccidentalDeletion
          created = (iso $o.whenCreated); changed = (iso $o.whenChanged); boss = $boss; attributes = @($rows) } | ConvertTo-Json -Depth 5 -Compress
        """;

    /// <summary>Bericht über eine Gruppenrichtlinie, wie ihn auch die Gruppenrichtlinienverwaltung zeigt.</summary>
    public const string PolicyReport = """
        if (-not (Get-Module -ListAvailable GroupPolicy)) { throw 'Auf dem Server fehlt die Gruppenrichtlinienverwaltung (Feature GPMC).' }
        Import-Module GroupPolicy -Verbose:$false
        Get-GPOReport -Guid ([Guid]$env:BASTION_ARG_ID) -ReportType Xml -Server $env:COMPUTERNAME
        """;
}
