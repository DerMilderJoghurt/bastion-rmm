using Bastion.Shared.Contracts;

namespace Bastion.Agent.ActiveDirectory;

/// <summary>
/// PowerShell-Skripte zum Ändern des Verzeichnisses. Vor jeder Änderung prüft der Server selbst, ob ein Objekt Macht über die ganze Domäne hat:
/// Der gespeicherte Stand in Bastion könnte Stunden alt sein. Eine Zeile je Objekt als JSON, damit eins, das scheitert, die übrigen nicht aufhält.
/// </summary>
internal static class AdChangeScripts
{
    private const string Head = AdScripts.Head + """
        try { Import-Module ActiveDirectory -Verbose:$false } catch { throw 'Das Modul ActiveDirectory fehlt.' }
        $PSDefaultParameterValues = @{ '*-AD*:Server' = $me }
        $d = if ($env:BASTION_ARG_DATA) { $env:BASTION_ARG_DATA | ConvertFrom-Json } else { $null }
        $ids = @("$env:BASTION_ARG_IDS".Split(',') | Where-Object { $_ })
        $mayAdmin = $env:BASTION_ARG_ADMIN -eq '1'
        function has($n) { $null -ne $d -and $null -ne $d.PSObject.Properties[$n] -and $null -ne $d.$n }
        function esc($v) { "$v".Replace('\', '\5c').Replace('(', '\28').Replace(')', '\29').Replace('*', '\2a') }
        function base($dn, $filter, $props) { $s = finder $dn $filter $props; $s.SearchScope = 'Base'; $s.FindOne() }
        function say($id, $name, $err, $note) { [Console]::Out.WriteLine(([pscustomobject]@{ id = "$id"; name = "$name"; error = $err; note = $note } | ConvertTo-Json -Compress)) }
        # Meldungen, mit denen man sonst wenig anfangen kann.
        function plain($e) {
          $t = $e.Exception.GetType().Name; $m = "$($e.Exception.Message)".Trim()
          if ($t -eq 'ADPasswordComplexityException') { return 'Das Kennwort erfüllt die Regel der Domäne nicht: zu kurz, zu einfach oder schon einmal benutzt.' }
          if ($t -eq 'ADIdentityNotFoundException') { return 'Das gibt es im Verzeichnis nicht mehr. Bitte neu laden.' }
          if ($t -eq 'ADIdentityAlreadyExistsException') { return 'Diesen Namen gibt es schon.' }
          if ($m -match '(?i)access is denied|Zugriff verweigert') { return "Der Domänencontroller lässt das nicht zu. $m" }
          $m
        }
        $domSid = (New-Object Security.Principal.SecurityIdentifier([byte[]]([ADSI]"LDAP://$me/$nc").objectSid.Value, 0)).Value
        $power = @{}
        function mighty($path) { try { $g = [ADSI]$path; $n = "$($g.distinguishedName)"; if ($n) { $power[$n] = "$($g.name)" } } catch { } }
        foreach ($r in POWER_DOMAIN) { mighty "LDAP://$me/<SID=$domSid-$r>" }
        foreach ($r in POWER_BUILTIN) { mighty "LDAP://$me/<SID=S-1-5-32-$r>" }
        foreach ($n in POWER_NAMES) { $g = (finder $nc "(&(objectCategory=group)(sAMAccountName=$n))" @('distinguishedname')).FindOne(); if ($g) { $power["$($g.Properties['distinguishedname'][0])"] = $n } }
        $chain = -join @($power.Keys | ForEach-Object { "(memberOf:1.2.840.113556.1.4.1941:=$(esc $_))" })
        $own = "(objectSid=$domSid-500)(objectSid=$domSid-502)(userAccountControl:1.2.840.113556.1.4.803:=8192)(userAccountControl:1.2.840.113556.1.4.803:=67108864)"
        $kinds = @('user', 'computer', 'group', 'contact', 'organizationalUnit', 'container', 'inetOrgPerson', 'msDS-GroupManagedServiceAccount', 'msDS-ManagedServiceAccount', 'msDS-DelegatedManagedServiceAccount', 'foreignSecurityPrincipal')
        # Warum ein Objekt geschützt ist: Name der Gruppe oder des Kontos, sonst nichts.
        function why($dn) {
          if ($power.ContainsKey($dn)) { return $power[$dn] }
          $x = base $dn '(objectClass=*)' @('objectclass', 'samaccountname', 'primarygroupid')
          $c = "$($x.Properties['objectclass'][$x.Properties['objectclass'].Count - 1])"
          if ($c -in 'organizationalUnit', 'container', 'builtinDomain', 'domainDNS') {
            foreach ($k in $power.Keys) { if ($k.EndsWith(",$dn", [StringComparison]::OrdinalIgnoreCase)) { return $power[$k] } }
            $hit = (finder $dn "(|$own$chain)" @('name')).FindOne()
            if ($hit) { return "$($hit.Properties['name'][0])" }
            return $null
          }
          if ("$($x.Properties['samaccountname'])" -match 'SYNC_ACCOUNT') { return 'Konto von Entra Connect' }
          if (base $dn "(|$own)" @('name')) { return "$($x.Properties['samaccountname'])" }
          if (base $dn "(|$chain)" @('name')) {
            foreach ($k in $power.Keys) { if (base $dn "(memberOf:1.2.840.113556.1.4.1941:=$(esc $k))" @('name')) { return $power[$k] } }
          }
          # Die Hauptgruppe steht nicht in memberOf.
          if ($x.Properties['primarygroupid'].Count) {
            $g = "$(([ADSI]"LDAP://$me/<SID=$domSid-$($x.Properties['primarygroupid'][0])>").distinguishedName)"
            if ($g) { if ($power.ContainsKey($g)) { return $power[$g] }; if (base $g "(|$chain)" @('name')) { return "$($g -replace '^CN=([^,]+),.*$', '$1')" } }
          }
          $null
        }
        # Holt ein Objekt und prüft es. Alles außerhalb der Domäne und unter „System“ fasst Bastion nicht an.
        function pick($id, [switch]$folder, [switch]$free) {
          $o = Get-ADObject -Identity ([Guid]"$id") -Properties objectClass, ProtectedFromAccidentalDeletion, sAMAccountName, primaryGroupID, isCriticalSystemObject
          $dn = "$($o.DistinguishedName)"
          if ($folder) {
            if ($dn -ne $nc -and "$($o.ObjectClass)" -notin 'organizationalUnit', 'container') { throw 'Das ist kein Ordner.' }
          } elseif ("$($o.ObjectClass)" -notin $kinds) { throw "Objekte der Art '$($o.ObjectClass)' ändert Bastion nicht." }
          if (($dn -ne $nc -and -not $dn.EndsWith(",$nc", [StringComparison]::OrdinalIgnoreCase)) -or $dn -eq $cfg -or $dn.EndsWith(",$cfg", [StringComparison]::OrdinalIgnoreCase) -or $dn -eq "CN=System,$nc" -or $dn.EndsWith(",CN=System,$nc", [StringComparison]::OrdinalIgnoreCase)) { throw 'Dieses Objekt gehört zum System der Domäne. Bastion ändert es nicht.' }
          if (-not $free -and -not $mayAdmin) { $w = why $dn; if ($w) { throw "ADMIN:$w" } }
          $o
        }
        function inside($group, $dn) { [bool](base "$($group.DistinguishedName)" "(member=$(esc $dn))" @('name')) }
        function join($group, $o) { if (-not (inside $group "$($o.DistinguishedName)")) { Set-ADObject -Identity $group.ObjectGUID -Add @{ member = "$($o.DistinguishedName)" } } }
        function quit($group, $o) { if (inside $group "$($o.DistinguishedName)") { Set-ADObject -Identity $group.ObjectGUID -Remove @{ member = "$($o.DistinguishedName)" } } }
        function freed($o, $code) {
          $was = [bool]$o.ProtectedFromAccidentalDeletion
          if ($was) { Set-ADObject -Identity $o.ObjectGUID -ProtectedFromAccidentalDeletion $false }
          try { & $code } finally { if ($was) { Set-ADObject -Identity $o.ObjectGUID -ProtectedFromAccidentalDeletion $true } }
        }
        function mustChange($o, $on) {
          if ($on) { Set-ADUser -Identity $o.ObjectGUID -PasswordNeverExpires $false -CannotChangePassword $false; Set-ADUser -Identity $o.ObjectGUID -ChangePasswordAtLogon $true }
          else { Set-ADUser -Identity $o.ObjectGUID -ChangePasswordAtLogon $false }
        }
        function secret($text) { ConvertTo-SecureString $text -AsPlainText -Force }
        function random {
          $b = New-Object byte[] 48; $r = [Security.Cryptography.RandomNumberGenerator]::Create(); $r.GetBytes($b); $r.Dispose()
          [Convert]::ToBase64String($b) + 'aA1!'
        }
        function each($code) {
          foreach ($id in $ids) {
            $name = ''; $script:note = $null
            try { $o = pick $id; $name = "$($o.Name)"; & $code $o; say $id $name $null $script:note } catch { say $id $name (plain $_) $script:note }
          }
        }

        """;

    /// <summary>Setzt Attribute, wie es ihr Typ im Schema verlangt. Systemattribute und Verweise lehnt es ab, auch wenn der Agent sie durchgelassen hätte.</summary>
    private const string Fields = """
        function values($fields) {
          $set = @{}; $clear = @()
          if ($fields) {
            foreach ($f in $fields.PSObject.Properties) {
              $a = (finder "$($rootDse.schemaNamingContext)" "(&(objectClass=attributeSchema)(lDAPDisplayName=$($f.Name)))" @('attributesyntax', 'issinglevalued', 'systemonly', 'linkid')).FindOne()
              if (-not $a) { throw "Das Attribut '$($f.Name)' gibt es nicht." }
              if (($a.Properties['systemonly'].Count -and [bool]$a.Properties['systemonly'][0]) -or $a.Properties['linkid'].Count) { throw "Das Attribut '$($f.Name)' lässt sich so nicht ändern." }
              $v = @($f.Value | Where-Object { "$_" -ne '' })
              if ($v.Count -eq 0) { $clear += $f.Name; continue }
              $s = "$($a.Properties['attributesyntax'][0])"
              $v = @($v | ForEach-Object { if ($s -eq '2.5.5.8') { [bool]::Parse("$_") } elseif ($s -eq '2.5.5.9') { [int]"$_" } else { "$_" } })
              $set[$f.Name] = if ([bool]$a.Properties['issinglevalued'][0]) { $v[0] } else { $v }
            }
          }
          @{ set = $set; clear = $clear }
        }
        function apply($guid, $v) {
          if ($v.set.Count) { Set-ADObject -Identity $guid -Replace $v.set }
          $o = Get-ADObject -Identity $guid -Properties *
          $gone = @($v.clear | Where-Object { $_ -in $o.PropertyNames })
          if ($gone.Count) { Set-ADObject -Identity $guid -Clear $gone }
        }
        function account($o) {
          $user = "$($o.ObjectClass)" -in 'user', 'inetOrgPerson'
          if (has 'neverExpires') { Set-ADAccountControl -Identity $o.ObjectGUID -PasswordNeverExpires ([bool]$d.neverExpires) }
          if ((has 'mustChange') -and $user) { mustChange $o ([bool]$d.mustChange) }
          if (has 'expires') { if ($d.expires) { Set-ADAccountExpiration -Identity $o.ObjectGUID -DateTime ([DateTime]::ParseExact($d.expires, 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture).AddDays(1)) } else { Clear-ADAccountExpiration -Identity $o.ObjectGUID } }
          if ((has 'computers') -and $user) { Set-ADUser -Identity $o.ObjectGUID -LogonWorkstations $(if ($d.computers) { $d.computers } else { $null }) }
          if ((has 'hours') -and $user) { if ($d.hours) { Set-ADObject -Identity $o.ObjectGUID -Replace @{ logonHours = [byte[]][Convert]::FromBase64String($d.hours) } } else { Set-ADObject -Identity $o.ObjectGUID -Clear logonHours } }
        }

        """;

    private const string Create = """
        $name = "$($d.name)"; $made = $null
        try {
          $folder = pick $d.target -folder -free
          $path = "$($folder.DistinguishedName)"
          $groups = @($d.groups | Where-Object { $_ } | ForEach-Object { pick $_ })
          $v = values $d.fields
          $more = @{}
          if ($v.set.Count) { $more.OtherAttributes = $v.set }
          switch ("$($d.kind)") {
            'user' {
              if ($d.upn) { $more.UserPrincipalName = "$($d.upn)" }
              # Erst ohne Kennwort und gesperrt anlegen. Passt das Kennwort nicht, verschwindet das halbe Konto wieder.
              $made = New-ADUser -Name $name -Path $path -SamAccountName "$($d.sam)" -Enabled $false -PassThru @more
              Set-ADAccountPassword -Identity $made.ObjectGUID -Reset -NewPassword (secret $env:BASTION_ARG_PASSWORD)
              Set-ADAccountControl -Identity $made.ObjectGUID -PasswordNotRequired $false
              account $made
              if ($d.enabled -ne $false) { Enable-ADAccount -Identity $made.ObjectGUID }
            }
            'group' { $made = New-ADGroup -Name $name -Path $path -SamAccountName "$($d.sam)" -GroupScope $(switch ("$($d.scope)") { 'local' { 'DomainLocal' } 'universal' { 'Universal' } default { 'Global' } }) -GroupCategory $(if ($d.distribution) { 'Distribution' } else { 'Security' }) -PassThru @more }
            'pc' { $made = New-ADComputer -Name $name -Path $path -SamAccountName "$($d.sam)" -Enabled $true -PassThru @more }
            'mail' { $made = New-ADObject -Type contact -Name $name -Path $path -PassThru @more }
            'ou' { $made = New-ADOrganizationalUnit -Name $name -Path $path -ProtectedFromAccidentalDeletion ($d.protected -ne $false) -PassThru @more }
            default { throw 'Unbekannte Art.' }
          }
          foreach ($g in $groups) { join $g $made }
          say $made.ObjectGUID.ToString('N') $name $null $null
        } catch {
          $m = plain $_
          if ($made) { try { if ("$($d.kind)" -eq 'ou') { Set-ADObject -Identity $made.ObjectGUID -ProtectedFromAccidentalDeletion $false }; Remove-ADObject -Identity $made.ObjectGUID -Confirm:$false } catch { $m += ' Das unfertige Objekt liegt noch im Verzeichnis.' } }
          say '' $name $m $null
        }
        """;

    private const string Edit = """
        each {
          param($o)
          $g = $o.ObjectGUID; $dn = "$($o.DistinguishedName)"
          # Erst alles prüfen, dann ändern.
          $in = @($d.groups | Where-Object { $_ } | ForEach-Object { pick $_ }); $out = @($d.quitGroups | Where-Object { $_ } | ForEach-Object { pick $_ })
          $add = @($d.members | Where-Object { $_ } | ForEach-Object { pick $_ -free }); $gone = @($d.quitMembers | Where-Object { $_ } | ForEach-Object { pick $_ -free })
          $first = if ($d.primary) { pick $d.primary }
          $v = values $d.fields
          # Menschen haben einen Vorgesetzten, Gruppen, Computer und Ordner einen Verwalter.
          $chief = if ("$($o.ObjectClass)" -in 'user', 'inetOrgPerson', 'contact') { 'manager' } else { 'managedBy' }
          if (has 'boss') { if ($d.boss) { $v.set[$chief] = "$((pick $d.boss -free).DistinguishedName)" } else { $v.clear += $chief } }
          if (has 'sam') { $v.set['sAMAccountName'] = "$($d.sam)" }
          if (has 'upn') { if ($d.upn) { $v.set['userPrincipalName'] = "$($d.upn)" } else { $v.clear += 'userPrincipalName' } }
          apply $g $v
          account $o
          if (has 'scope') {
            # Von „lokal“ zu „global“ und zurück geht es nur über „universal“.
            $want = switch ("$($d.scope)") { 'local' { 'DomainLocal' } 'universal' { 'Universal' } default { 'Global' } }
            $now = "$((Get-ADGroup -Identity $g).GroupScope)"
            if ($now -ne $want) { if ($now -ne 'Universal' -and $want -ne 'Universal') { Set-ADGroup -Identity $g -GroupScope Universal }; Set-ADGroup -Identity $g -GroupScope $want }
          }
          if (has 'distribution') { Set-ADGroup -Identity $g -GroupCategory $(if ($d.distribution) { 'Distribution' } else { 'Security' }) }
          foreach ($x in $in) { join $x $o }
          if ($first) { Set-ADObject -Identity $g -Replace @{ primaryGroupID = [int](Get-ADGroup -Identity $first.ObjectGUID).SID.Value.Split('-')[-1] } }
          foreach ($x in $out) { quit $x $o }
          foreach ($x in $add) { join $o $x }
          foreach ($x in $gone) { quit $o $x }
          if (has 'unlock') { if ($d.unlock) { Unlock-ADAccount -Identity $g } }
          if (has 'enabled') { if ($d.enabled) { Enable-ADAccount -Identity $g } else { Disable-ADAccount -Identity $g } }
          if (has 'protected') { Set-ADObject -Identity $g -ProtectedFromAccidentalDeletion ([bool]$d.protected) }
        }
        """;

    private const string Leave = """
        $to = if ($d.target) { pick $d.target -folder -free }
        each {
          param($o)
          $g = $o.ObjectGUID; $dn = "$($o.DistinguishedName)"
          if ("$($o.ObjectClass)" -notin 'user', 'inetOrgPerson') { throw 'Das geht nur bei Benutzern.' }
          $did = @()
          if ($d.enabled -eq $false) { Disable-ADAccount -Identity $g }
          if ($d.scramble) { Set-ADAccountPassword -Identity $g -Reset -NewPassword (secret (random)) }
          if ($d.quitAll) {
            foreach ($x in @(Get-ADObject -LDAPFilter "(&(objectCategory=group)(member=$(esc $dn)))")) { Set-ADObject -Identity $x.ObjectGUID -Remove @{ member = $dn }; $did += "$($x.Name)"; $script:note = "Entfernt aus: $($did -join ', ')" }
          }
          if (has 'note') { if ($d.note) { Set-ADObject -Identity $g -Replace @{ description = "$($d.note)" } } }
          if ($to) { freed $o { Move-ADObject -Identity $g -TargetPath "$($to.DistinguishedName)" } }
        }
        """;

    private const string Delete = """
        each {
          param($o)
          $g = $o.ObjectGUID; $dn = "$($o.DistinguishedName)"
          if ($o.isCriticalSystemObject) { throw 'Dieses Objekt gehört zur Domäne und lässt sich nicht löschen.' }
          if ("$($o.ObjectClass)" -in 'organizationalUnit', 'container') {
            $below = @(Get-ADObject -SearchBase $dn -SearchScope Subtree -LDAPFilter '(!(objectClass=msFVE-RecoveryInformation))' -Properties ProtectedFromAccidentalDeletion, objectClass | Where-Object { $_.ObjectGUID -ne $g })
            $count = @($below | Where-Object { "$($_.ObjectClass)" -in $kinds }).Count
            if ($count -gt [int]$d.expect) { throw "Im Ordner liegen inzwischen $count Objekte statt $([int]$d.expect). Bitte neu laden und noch einmal prüfen." }
            foreach ($x in $below) { if ($x.ProtectedFromAccidentalDeletion) { Set-ADObject -Identity $x.ObjectGUID -ProtectedFromAccidentalDeletion $false } }
          }
          if ($o.ProtectedFromAccidentalDeletion) { Set-ADObject -Identity $g -ProtectedFromAccidentalDeletion $false }
          Remove-ADObject -Identity $g -Recursive -Confirm:$false
        }
        """;

    private const string Restore = """
        $to = if ($d.target) { pick $d.target -folder -free }
        foreach ($id in $ids) {
          $name = ''
          try {
            $o = Get-ADObject -Identity ([Guid]$id) -IncludeDeletedObjects -Properties 'msDS-LastKnownRDN', isDeleted, adminCount
            $name = if ($o.'msDS-LastKnownRDN') { "$($o.'msDS-LastKnownRDN')" } else { "$($o.Name)".Split("`n")[0] }
            if (-not $o.isDeleted) { throw 'Das Objekt liegt nicht mehr im Papierkorb.' }
            # War es vorher ein Admin-Konto, ist es das danach wieder.
            if (-not $mayAdmin -and [int]$o.adminCount -gt 0) { throw 'ADMIN:einer Gruppe mit Macht über die Domäne' }
            if ($to) { Restore-ADObject -Identity $o.ObjectGUID -TargetPath "$($to.DistinguishedName)" } else { Restore-ADObject -Identity $o.ObjectGUID }
            # Alte Gruppen zeigt das Verzeichnis erst jetzt sicher. Passt das Recht nicht, geht das Objekt zurück in den Papierkorb.
            if (-not $mayAdmin) { $w = why "$((Get-ADObject -Identity $o.ObjectGUID).DistinguishedName)"; if ($w) { Remove-ADObject -Identity $o.ObjectGUID -Recursive -Confirm:$false; throw "ADMIN:$w" } }
            say $id $name $null $null
          } catch { say $id $name (plain $_) $null }
        }
        """;

    private const string RuleSave = """
        $r = $d.rule
        $days = { param($n) if ([int]$n -gt 0) { New-TimeSpan -Days ([int]$n) } else { New-TimeSpan } }
        $mins = { param($n) New-TimeSpan -Minutes ([int]$n) }
        $lock = [int]$r.lockAfter
        $set = @{ MinPasswordLength = [int]$r.minLength; ComplexityEnabled = [bool]$r.complex; PasswordHistoryCount = [int]$r.history; MinPasswordAge = (& $days $r.minDays); MaxPasswordAge = (& $days $r.maxDays); LockoutThreshold = $lock }
        if ($lock -gt 0) { $set.LockoutDuration = (& $mins $r.lockMinutes); $set.LockoutObservationWindow = (& $mins $r.windowMinutes) }
        try {
          if (-not $r.id) {
            # Die Regel der Domäne nimmt der Server mit der Rolle PDC-Emulator an und schreibt sie in die „Default Domain Policy“ zurück.
            Set-ADDefaultDomainPasswordPolicy -Identity $nc @set
            say '' "$($r.name)" $null $null
          } else {
            $for = @($r.for | Where-Object { $_ } | ForEach-Object { pick $_ })
            if ("$($r.id)" -eq 'new') { $p = New-ADFineGrainedPasswordPolicy -Name "$($r.name)" -Precedence ([int]$r.order) -PassThru @set }
            else {
              $p = Get-ADFineGrainedPasswordPolicy -Identity ([Guid]"$($r.id)")
              Set-ADFineGrainedPasswordPolicy -Identity $p -Precedence ([int]$r.order) @set
              if ("$($p.Name)" -ne "$($r.name)") { Rename-ADObject -Identity $p.ObjectGUID -NewName "$($r.name)" }
              $p = Get-ADFineGrainedPasswordPolicy -Identity $p.ObjectGUID
            }
            $now = @($p.AppliesTo | ForEach-Object { "$_" }); $want = @($for | ForEach-Object { "$($_.DistinguishedName)" })
            $add = @($want | Where-Object { $_ -notin $now }); $gone = @($now | Where-Object { $_ -notin $want })
            if ($add.Count) { Set-ADObject -Identity $p.ObjectGUID -Add @{ 'msDS-PSOAppliesTo' = $add } }
            if ($gone.Count) { Set-ADObject -Identity $p.ObjectGUID -Remove @{ 'msDS-PSOAppliesTo' = $gone } }
            say $p.ObjectGUID.ToString('N') "$($r.name)" $null $null
          }
        } catch { say '' "$($r.name)" (plain $_) $null }
        """;

    private const string RuleDelete = """
        foreach ($id in $ids) {
          $name = ''
          try { $p = Get-ADFineGrainedPasswordPolicy -Identity ([Guid]$id); $name = "$($p.Name)"; Set-ADObject -Identity $p.ObjectGUID -ProtectedFromAccidentalDeletion $false; Remove-ADFineGrainedPasswordPolicy -Identity $p.ObjectGUID -Confirm:$false; say $id $name $null $null }
          catch { say $id $name (plain $_) $null }
        }
        """;

    /// <summary>Nur verschieben, nie erzwingen: Dafür muss der bisherige Inhaber antworten. „Seize“ würde bei einem Server, der später zurückkommt, die Domäne beschädigen.</summary>
    private const string Roles = """
        $all = @{ pdc = 'PDCEmulator'; rid = 'RIDMaster'; infra = 'InfrastructureMaster'; schema = 'SchemaMaster'; naming = 'DomainNamingMaster' }
        foreach ($r in $d.roles) {
          try { Move-ADDirectoryServerOperationMasterRole -Identity $me -OperationMasterRole $all["$r"] -Confirm:$false; say "$r" "$r" $null $null } catch { say "$r" "$r" (plain $_) $null }
        }
        """;

    private const string Bin = """
        try {
          $f = "$([System.DirectoryServices.ActiveDirectory.Forest]::GetCurrentForest().Name)"
          Enable-ADOptionalFeature -Identity 'Recycle Bin Feature' -Scope ForestOrConfigurationSet -Target $f -Confirm:$false
          say '' $f $null $null
        } catch { say '' '' (plain $_) $null }
        """;

    private const string Sync = """
        $text = & "$env:SystemRoot\System32\repadmin.exe" /syncall $me /AdeP 2>&1 | ForEach-Object { "$_" }
        if ($LASTEXITCODE -ne 0) {
          $e = @($text | Where-Object { $_ -match '\(0x[0-9a-f]+\)|\d{4,5} \(' } | Select-Object -First 1)
          say '' $me "Der Abgleich meldet Fehler $LASTEXITCODE. $($e -join ' ')".Trim() $null
        } else { say '' $me $null $null }
        """;

    /// <summary>Skript für einen Auftrag; null = kennt der Agent nicht.</summary>
    public static string? For(string op)
    {
        var body = op switch
        {
            AdOps.Unlock => "each { param($o) Unlock-ADAccount -Identity $o.ObjectGUID }",
            AdOps.Password => """
                each {
                  param($o)
                  if ("$($o.ObjectClass)" -notin 'user', 'inetOrgPerson') { throw 'Das geht nur bei Benutzern.' }
                  Set-ADAccountPassword -Identity $o.ObjectGUID -Reset -NewPassword (secret $env:BASTION_ARG_PASSWORD)
                  if (has 'mustChange') { mustChange $o ([bool]$d.mustChange) }
                  if ($d.unlock) { Unlock-ADAccount -Identity $o.ObjectGUID }
                }
                """,
            AdOps.MustChange => "each { param($o) if (\"$($o.ObjectClass)\" -notin 'user', 'inetOrgPerson') { throw 'Das geht nur bei Benutzern.' }; mustChange $o $true }",
            AdOps.Enable => "each { param($o) Enable-ADAccount -Identity $o.ObjectGUID }",
            AdOps.Disable => "each { param($o) Disable-ADAccount -Identity $o.ObjectGUID }",
            AdOps.Create => Fields + Create,
            AdOps.Edit => Fields + Edit,
            AdOps.Rename => "each { param($o) freed $o { Rename-ADObject -Identity $o.ObjectGUID -NewName \"$($d.name)\" }; $script:note = \"Vorher: $($o.Name)\" }",
            AdOps.Move => """
                $to = pick $d.target -folder -free
                each { param($o) if ("$($to.DistinguishedName)" -eq "$($o.DistinguishedName)" -or "$($to.DistinguishedName)".EndsWith(",$($o.DistinguishedName)", [StringComparison]::OrdinalIgnoreCase)) { throw 'Ein Ordner lässt sich nicht in sich selbst verschieben.' }; freed $o { Move-ADObject -Identity $o.ObjectGUID -TargetPath "$($to.DistinguishedName)" } }
                """,
            AdOps.Join or AdOps.Quit => $$"""
                $groups = @($d.groups | Where-Object { $_ } | ForEach-Object { pick $_ })
                foreach ($id in $ids) {
                  $name = ''
                  try { $o = pick $id -free; $name = "$($o.Name)"; foreach ($g in $groups) { {{op}} $g $o }; say $id $name $null $null } catch { say $id $name (plain $_) $null }
                }
                """,
            AdOps.Leave => Leave,
            AdOps.Delete => Delete,
            AdOps.Restore => Restore,
            AdOps.RuleSave => RuleSave,
            AdOps.RuleDelete => RuleDelete,
            AdOps.Roles => Roles,
            AdOps.Bin => Bin,
            AdOps.Sync => Sync,
            _ => null,
        };
        static string List(IEnumerable<long> rids) => string.Join(", ", rids);
        return body is null ? null : Head.Replace("POWER_DOMAIN", List(AdObjectList.PowerfulGroups.Where(r => r is > 500 and < 544)), StringComparison.Ordinal).Replace("POWER_BUILTIN", List(AdObjectList.PowerfulGroups.Where(r => r >= 544)), StringComparison.Ordinal)
            .Replace("POWER_NAMES", string.Join(", ", AdObjectList.PowerfulNames.Select(n => $"'{n}'")), StringComparison.Ordinal).Replace("SYNC_ACCOUNT", AdObjectList.SyncAccount().ToString(), StringComparison.Ordinal) + body;
    }
}
