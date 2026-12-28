using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Lokale Benutzer des Betriebssystems: auflisten, anlegen, Kennwort setzen, Admin-Rechte und Aktivieren/Deaktivieren.
/// Windows über PowerShell (Microsoft.PowerShell.LocalAccounts, Werte nur als Umgebungsvariablen), Linux über useradd/chpasswd/usermod.
/// </summary>
public static partial class LocalUserActions
{
    public static readonly string[] Ops = ["create", "password", "admin", "enable", "disable", "unlock", "delete"];
    public static readonly string[] AdOps = ["password", "enable", "disable", "unlock"];
    public const int MaxPassword = 127;

    // Windows: max. 20 Zeichen, keine der Zeichen " / \ [ ] : ; | = , + * ? < > @ und nicht nur Punkte/Leerzeichen.
    [GeneratedRegex(@"^[^""/\\\[\]:;|=,+*?<>@\x00-\x1f]{1,20}$")] private static partial Regex WindowsName();
    [GeneratedRegex(@"^[a-z_][a-z0-9_-]{0,31}$")] private static partial Regex UnixName();
    [GeneratedRegex(@"^[^""/\\\[\]:;|=,+*?<>@\x00-\x1f]{1,64}$")] private static partial Regex AdName();
    // Kennungen der Gruppen: S-1-5-32-545 unter Windows, gid:27 unter Linux.
    [GeneratedRegex(@"^(S-1-5-[0-9-]{1,80}|gid:[0-9]{1,10})$")] private static partial Regex GroupId();
    // Proxmox-Benutzer: name@realm.
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}@[A-Za-z0-9._-]{1,32}$")] private static partial Regex PveName();
    internal static bool IsWindowsName(string name) => WindowsName().IsMatch(name) && name.Trim('.', ' ').Length > 0;
    public static readonly string[] PveOps = ["password", "enable", "disable", "delete"];
    private const string Pvesh = "/usr/bin/pvesh";

    private const string AdList = """
        Import-Module ActiveDirectory
        $dom = Get-ADDomain
        $da = @{}
        $gap = $false
        try { Get-ADGroupMember -Identity "$($dom.DomainSID.Value)-512" -Recursive | ForEach-Object { $da[$_.SID.Value] = $true } } catch { $gap = $true }
        $list = foreach ($u in Get-ADUser -Filter * -Properties DisplayName, LockedOut, PasswordLastSet, LastLogonDate, Description, PasswordNeverExpires) {
            $rid = [int]($u.SID.Value.Split('-')[-1])
            [pscustomobject]@{
                name = $u.SamAccountName; fullName = $(if ($u.DisplayName) { $u.DisplayName } else { $u.Name }); enabled = [bool]$u.Enabled
                admin = [bool]$da[$u.SID.Value]; builtIn = ($rid -lt 1000); description = $u.Description; locked = [bool]$u.LockedOut
                container = $u.DistinguishedName; neverExpires = [bool]$u.PasswordNeverExpires
                passwordChanged = $(if ($u.PasswordLastSet) { $u.PasswordLastSet.ToUniversalTime().ToString('o') } else { $null })
                lastLogon = $(if ($u.LastLogonDate) { $u.LastLogonDate.ToUniversalTime().ToString('o') } else { $null })
            }
        }
        [pscustomobject]@{ domain = $dom.DNSRoot; users = @($list); gap = $gap } | ConvertTo-Json -Depth 4 -Compress
        """;

    private const string AdAction = """
        Import-Module ActiveDirectory
        $name = $env:BASTION_ARG_NAME
        $u = Get-ADUser -Identity $name
        switch ($env:BASTION_ARG_OP) {
            'password' {
                Set-ADAccountPassword -Identity $u -Reset -NewPassword (ConvertTo-SecureString $env:BASTION_ARG_PASSWORD -AsPlainText -Force)
                if ($env:BASTION_ARG_NEVEREXPIRES -eq '1') { Set-ADUser -Identity $u -PasswordNeverExpires $true }
                elseif ($env:BASTION_ARG_MUSTCHANGE -eq '1') { Set-ADUser -Identity $u -PasswordNeverExpires $false -ChangePasswordAtLogon $true }
            }
            'unlock' { Unlock-ADAccount -Identity $u }
            'enable' { Enable-ADAccount -Identity $u }
            'disable' { Disable-ADAccount -Identity $u }
        }
        'ok'
        """;

    /// <summary>Domänencontroller (ProductType LanmanNT): dort gibt es keine lokalen Benutzer, sondern die der Domäne.</summary>
    public static bool IsDomainController()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
        return k?.Text("ProductType") is string t && t.Equals("LanmanNT", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>„OU=Vertrieb,OU=Firma,DC=example,DC=local“ → „Firma/Vertrieb“ (ohne den Benutzer selbst).</summary>
    internal static string? ContainerPath(string? dn)
    {
        if (string.IsNullOrEmpty(dn)) return null;
        var parts = Regex.Split(dn, @"(?<!\\),").Skip(1)
            .Where(p => !p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase))
            .Select(p => p[(p.IndexOf('=') + 1)..].Replace("\\,", ","))
            .Reverse().ToList();
        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    private const string WindowsList = """
        $admins = @{}
        try { Get-LocalGroupMember -SID 'S-1-5-32-544' | ForEach-Object { if ($_.SID) { $admins[$_.SID.Value] = $true } } }
        catch {
            # Get-LocalGroupMember scheitert bei verwaisten SIDs; dann über ADSI.
            $g = Get-LocalGroup -SID 'S-1-5-32-544'
            ([ADSI]"WinNT://./$($g.Name),group").Invoke('Members') | ForEach-Object {
                $sid = New-Object Security.Principal.SecurityIdentifier(($_.GetType().InvokeMember('objectSid', 'GetProperty', $null, $_, $null)), 0)
                $admins[$sid.Value] = $true
            }
        }
        $list = foreach ($u in Get-LocalUser) {
            $rid = [int]($u.SID.Value.Split('-')[-1])
            [pscustomobject]@{
                name = $u.Name; fullName = $u.FullName; enabled = [bool]$u.Enabled; admin = [bool]$admins[$u.SID.Value]
                builtIn = ($rid -lt 1000); description = $u.Description; neverExpires = ($null -eq $u.PasswordExpires)
                passwordChanged = $(if ($u.PasswordLastSet) { $u.PasswordLastSet.ToUniversalTime().ToString('o') } else { $null })
                lastLogon = $(if ($u.LastLogon) { $u.LastLogon.ToUniversalTime().ToString('o') } else { $null })
            }
        }
        ConvertTo-Json -InputObject @($list) -Compress
        """;

    /// <summary>
    /// New-LocalUser lässt an jedem neuen Konto „Kennwort nicht erforderlich“ stehen (UF_PASSWD_NOTREQD, 0x20), auch mit Kennwort. Damit dürfte es später ein leeres bekommen, an den
    /// Kennwortregeln vorbei. Set-LocalUser ändert daran nichts, das geht nur über ADSI (ab 0.103.3).
    /// </summary>
    internal const string NeedsPassword = """
        function Set-NeedsPassword($n) {
            $a = [ADSI]"WinNT://./$n,user"
            $flags = [int]$a.UserFlags.Value
            if (-not ($flags -band 0x20)) { return }
            $a.UserFlags = $flags -band (-bnot 0x20)
            $a.SetInfo()
            $a.RefreshCache()
            if ([int]$a.UserFlags.Value -band 0x20) { throw 'Windows hat die Änderung nicht übernommen.' }
        }

        """;

    private const string WindowsAction = NeedsPassword + """
        $name = $env:BASTION_ARG_NAME
        $adminGroup = Get-LocalGroup -SID 'S-1-5-32-544'
        function Set-MustChange($n) { $a = [ADSI]"WinNT://./$n,user"; $a.PasswordExpired = 1; $a.SetInfo() }
        switch ($env:BASTION_ARG_OP) {
            'create' {
                $pw = ConvertTo-SecureString $env:BASTION_ARG_PASSWORD -AsPlainText -Force
                $p = @{ Name = $name; Password = $pw }
                if ($env:BASTION_ARG_FULLNAME) { $p.FullName = $env:BASTION_ARG_FULLNAME }
                New-LocalUser @p | Out-Null
                $loose = $null
                try { Set-NeedsPassword $name } catch { $loose = $_.Exception.Message }
                if ($env:BASTION_ARG_NEVEREXPIRES -eq '1') { Set-LocalUser -Name $name -PasswordNeverExpires $true }
                elseif ($env:BASTION_ARG_MUSTCHANGE -eq '1') { Set-MustChange $name }
                if ($env:BASTION_ARG_PICKED -eq '1') {
                    $failed = @(foreach ($sid in ($env:BASTION_ARG_GROUPS -split ',' | Where-Object { $_ })) {
                        try { Add-LocalGroupMember -SID $sid -Member $name -ErrorAction Stop } catch { $_.Exception.Message }
                    })
                    if ($failed) { throw "Der Benutzer ist angelegt, steht aber nicht in allen Gruppen: $($failed -join ' ')" }
                } else {
                    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $name -ErrorAction SilentlyContinue
                    if ($env:BASTION_ARG_ADMIN -eq '1') { Add-LocalGroupMember -Group $adminGroup -Member $name }
                }
                if ($loose) { throw "Der Benutzer ist angelegt, Windows erlaubt ihm aber weiter ein leeres Kennwort: $loose" }
            }
            'password' {
                $pw = ConvertTo-SecureString $env:BASTION_ARG_PASSWORD -AsPlainText -Force
                Set-LocalUser -Name $name -Password $pw
                $loose = $null
                try { Set-NeedsPassword $name } catch { $loose = $_.Exception.Message }
                if ($env:BASTION_ARG_NEVEREXPIRES -eq '1') { Set-LocalUser -Name $name -PasswordNeverExpires $true }
                elseif ($env:BASTION_ARG_MUSTCHANGE -eq '1') { Set-LocalUser -Name $name -PasswordNeverExpires $false; Set-MustChange $name }
                if ($loose) { throw "Das Kennwort ist gesetzt, Windows erlaubt dem Benutzer aber weiter ein leeres: $loose" }
            }
            'delete' {
                $u = Get-LocalUser -Name $name
                if ([int]($u.SID.Value.Split('-')[-1]) -lt 1000) { throw 'Integrierte Konten lassen sich nicht löschen.' }
                Remove-LocalUser -Name $name
            }
            'admin' {
                if ($env:BASTION_ARG_ADMIN -eq '1') { Add-LocalGroupMember -Group $adminGroup -Member $name }
                else { Remove-LocalGroupMember -Group $adminGroup -Member $name }
            }
            'enable' { Enable-LocalUser -Name $name }
            'disable' { Disable-LocalUser -Name $name }
        }
        'ok'
        """;

    public static async Task<AgentActionResult> ListAsync()
    {
        if (IsDomainController())
        {
            var r = await PowerShellRunner.RunAsync(AdList, timeout: TimeSpan.FromSeconds(40));
            if (r.ExitCode != 0) return new AgentActionResult(false, r.Error.Length > 0 ? r.Error : "Die AD-Benutzer ließen sich nicht lesen.");
            var ad = JsonSerializer.Deserialize<AdResult>(r.Output, JsonSerializerOptions.Web);
            if (ad is not { Gap: false, Users: not null }) Gaps.Note(); // wer Administrator ist, war nicht zu lesen
            var users = (ad?.Users ?? []).Select(u => u with { Container = ContainerPath(u.Container) })
                .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return Ok(new LocalUsersDto("ad", ad?.Domain, users));
        }
        if (OperatingSystem.IsWindows())
        {
            var r = await PowerShellRunner.RunAsync(WindowsList);
            if (r.ExitCode != 0) return new AgentActionResult(false, r.Error.Length > 0 ? r.Error : "Die Benutzer ließen sich nicht lesen.");
            var raw = JsonSerializer.Deserialize<List<LocalUserDto>>(string.IsNullOrWhiteSpace(r.Output) ? "[]" : r.Output, JsonSerializerOptions.Web) ?? [];
            return Ok(new LocalUsersDto("local", null, raw.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList()));
        }
        if (OperatingSystem.IsLinux())
        {
            var list = LinuxList(File.ReadAllLines("/etc/passwd"), SafeRead("/etc/group"), SafeRead("/etc/shadow"), LastLogins());
            // Proxmox VE: zusätzlich die Benutzer der Proxmox-Oberfläche (pam, pve, ldap …).
            if (File.Exists(Pvesh))
            {
                var (uc, users) = Run(Pvesh, ["get", "/access/users", "--output-format", "json"], null);
                var (ac, acl) = Run(Pvesh, ["get", "/access/acl", "--output-format", "json"], null);
                if (uc != 0 || ac != 0) Gaps.Note();
                if (uc == 0) list.AddRange(PveList(users, ac == 0 ? acl : "[]"));
            }
            return Ok(new LocalUsersDto("local", null, list));
        }
        return new AgentActionResult(false, "Lokale Benutzer gibt es bisher unter Windows und Linux.");
    }

    /// <summary>Höchstens so viele Benutzer gehen mit dem Inventar (AD-Domänen können groß sein).</summary>
    public const int MaxInventoryUsers = 2000;

    /// <summary>Für das Inventar (ab 0.26.0): der Reiter zeigt diesen Stand, solange das Gerät offline ist.</summary>
    public static LocalUsersDto? Collect()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return null;
        var r = ListAsync().GetAwaiter().GetResult();
        if (!r.Ok || r.Output is null) return null;
        var dto = JsonSerializer.Deserialize<LocalUsersDto>(r.Output, JsonSerializerOptions.Web);
        return dto is null ? null : dto with { Users = dto.Users.Take(MaxInventoryUsers).ToList() };
    }

    private static AgentActionResult Ok(LocalUsersDto result)
    {
        var json = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
        return json.Length > AgentActions.MaxOutputChars
            ? new AgentActionResult(false, $"Zu viele Benutzer ({result.Users.Count}) für eine Antwort.")
            : new AgentActionResult(true, $"{result.Users.Count} Benutzer", json);
    }

    private sealed record AdResult(string? Domain, List<LocalUserDto>? Users, bool Gap = false);

    private static string[] SafeRead(string path) { try { return File.ReadAllLines(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; } }

    /// <summary>
    /// Linux: root und Benutzer mit UID ab 1000 (ohne nobody), Admin = Mitglied von sudo, wheel oder admin.
    /// root zählt als integriertes Konto (immer Admin, nicht löschbar). Auf Servern wie Proxmox ist es oft das einzige Konto.
    /// </summary>
    internal static List<LocalUserDto> LinuxList(string[] passwd, string[] group, string[] shadow, IReadOnlyDictionary<string, DateTimeOffset> lastLogins)
    {
        var admins = new HashSet<string>(StringComparer.Ordinal);
        var adminGids = new HashSet<string>();
        foreach (var line in group)
        {
            var f = line.Split(':');
            if (f.Length < 4 || f[0] is not ("sudo" or "wheel" or "admin")) continue;
            adminGids.Add(f[2]);
            foreach (var m in f[3].Split(',', StringSplitOptions.RemoveEmptyEntries)) admins.Add(m);
        }
        var shadows = shadow.Select(l => l.Split(':')).Where(f => f.Length >= 3).ToDictionary(f => f[0], f => f, StringComparer.Ordinal);
        var list = new List<LocalUserDto>();
        foreach (var line in passwd)
        {
            var f = line.Split(':');
            if (f.Length < 7 || !int.TryParse(f[2], out var uid) || (uid != 0 && (uid < 1000 || uid >= 60000))) continue;
            shadows.TryGetValue(f[0], out var sh);
            var locked = sh is not null && sh[1].StartsWith('!');
            var noLogin = f[6].EndsWith("nologin", StringComparison.Ordinal) || f[6].EndsWith("/false", StringComparison.Ordinal);
            DateTimeOffset? changed = sh is not null && long.TryParse(sh[2], out var days) && days > 0 ? DateTimeOffset.UnixEpoch.AddDays(days) : null;
            var gecos = f[4].Split(',')[0];
            list.Add(new LocalUserDto(f[0], gecos.Length > 0 ? gecos : null, !locked && !noLogin, uid == 0 || admins.Contains(f[0]) || adminGids.Contains(f[3]),
                uid == 0, changed, lastLogins.TryGetValue(f[0], out var ll) ? ll : null, null,
                NeverExpires: sh is null || sh.Length < 5 || sh[4].Length == 0 || sh[4] == "-1" || (int.TryParse(sh[4], out var max) && max >= 99999)));
        }
        return list.OrderBy(u => u.Name, StringComparer.Ordinal).ToList();
    }

    private sealed record PveUser(string? Userid, JsonElement Enable, string? Firstname, string? Lastname, string? Comment, string? Groups, long Expire);
    private sealed record PveAcl(string? Path, string? Roleid, string? Type, string? Ugid);

    /// <summary>
    /// Benutzer der Proxmox-Oberfläche aus „pvesh get /access/users“. Admin = Rolle Administrator auf „/“
    /// (für den Benutzer selbst oder eine seiner Gruppen). root@pam ist das integrierte Konto.
    /// </summary>
    internal static List<LocalUserDto> PveList(string usersJson, string aclJson)
    {
        // Run liefert stdout und stderr zusammen: nur den JSON-Teil nehmen.
        static string Json(string text) { var a = text.IndexOf('['); var b = text.LastIndexOf(']'); return a >= 0 && b > a ? text[a..(b + 1)] : "[]"; }
        usersJson = Json(usersJson); aclJson = Json(aclJson);
        List<PveUser> users; List<PveAcl> acl;
        try
        {
            users = JsonSerializer.Deserialize<List<PveUser>>(usersJson, JsonSerializerOptions.Web) ?? [];
            acl = JsonSerializer.Deserialize<List<PveAcl>>(aclJson, JsonSerializerOptions.Web) ?? [];
        }
        catch (JsonException) { return []; }
        var adminUsers = acl.Where(a => a.Path == "/" && a.Roleid == "Administrator" && a.Type == "user").Select(a => a.Ugid).ToHashSet(StringComparer.Ordinal);
        var adminGroups = acl.Where(a => a.Path == "/" && a.Roleid == "Administrator" && a.Type == "group").Select(a => a.Ugid).ToHashSet(StringComparer.Ordinal);
        var list = new List<LocalUserDto>();
        foreach (var u in users)
        {
            if (u.Userid is null || !PveName().IsMatch(u.Userid)) continue;
            // enable fehlt = aktiv; Proxmox liefert 0/1 als Zahl (ältere Versionen auch als Text).
            var enabled = u.Enable.ValueKind switch
            {
                JsonValueKind.Number => u.Enable.GetInt32() != 0,
                JsonValueKind.String => u.Enable.GetString() != "0",
                JsonValueKind.False => false,
                _ => true,
            };
            var expired = u.Expire > 0 && DateTimeOffset.FromUnixTimeSeconds(u.Expire) < DateTimeOffset.UtcNow;
            var full = $"{u.Firstname} {u.Lastname}".Trim();
            var groups = (u.Groups ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
            var root = u.Userid == "root@pam";
            list.Add(new LocalUserDto(u.Userid, full.Length > 0 ? full : null, enabled && !expired,
                root || adminUsers.Contains(u.Userid) || groups.Any(adminGroups.Contains), root, null, null,
                string.IsNullOrWhiteSpace(u.Comment) ? null : u.Comment.Trim(), Source: "pve"));
        }
        return list.OrderBy(u => u.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Proxmox-Benutzer ändern. Kennwörter nur im Realm pve (pam = Linux-Konto, ldap/ad = Verzeichnis).</summary>
    private static string? PveAction(Dictionary<string, string> env)
    {
        var name = env["name"];
        string? Step(string[] a)
        {
            var (code, output) = Run(Pvesh, a, null);
            return code == 0 ? null : $"pvesh meldet Fehler {code}: {output.Trim()}";
        }
        return env["op"] switch
        {
            "password" => Step(["set", "/access/password", "--userid", name, "--password", env["password"]]),
            "enable" => Step(["set", $"/access/users/{name}", "--enable", "1"]),
            "disable" => Step(["set", $"/access/users/{name}", "--enable", "0"]),
            _ => Step(["delete", $"/access/users/{name}"]),
        };
    }

    /// <summary>Letzte Anmeldung aus lastlog2 bzw. lastlog (falls vorhanden).</summary>
    private static Dictionary<string, DateTimeOffset> LastLogins()
    {
        var result = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var (code, output) = Run("lastlog", ["--time", "36500"], null);
        if (code != 0) return result;
        foreach (var line in output.Split('\n').Skip(1))
        {
            // Format: Name  Port  Von  Wochentag Mon Tag HH:MM:SS +ZONE Jahr
            var m = Regex.Match(line, @"^(\S+)\s.*?(\w{3} \w{3} +\d+ \d\d:\d\d:\d\d [+-]\d{4} \d{4})\s*$");
            if (m.Success && DateTimeOffset.TryParseExact(Regex.Replace(m.Groups[2].Value, " +", " "), "ddd MMM d HH:mm:ss zzz yyyy",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                result[m.Groups[1].Value] = t.ToUniversalTime();
        }
        return result;
    }

    /// <summary>Prüft die Werte aus dem Browser. Gibt eine Fehlermeldung zurück oder null.</summary>
    internal static string? Validate(IReadOnlyDictionary<string, string> args, bool windows, out Dictionary<string, string> env, bool ad = false)
    {
        env = [];
        var op = Arg(args, "op");
        if (!(ad ? AdOps : Ops).Contains(op) || (op == "unlock" && !ad)) return ad ? "Diese Aktion gibt es für AD-Benutzer nicht." : "Unbekannte Aktion.";
        var name = Arg(args, "name").Trim();
        if (!windows && !ad && name.Contains('@'))
        {
            if (!PveName().IsMatch(name)) return "Ungültiger Benutzername.";
            if (!PveOps.Contains(op)) return "Diese Aktion gibt es für Proxmox-Benutzer nicht.";
            if (name == "root@pam" && op is "delete" or "disable") return "root@pam lässt sich nicht löschen oder deaktivieren.";
            if (op == "password" && !name.EndsWith("@pve", StringComparison.Ordinal))
                return name.EndsWith("@pam", StringComparison.Ordinal)
                    ? "Das Kennwort von pam-Benutzern ist das Kennwort des Linux-Kontos. Bitte dort zurücksetzen."
                    : "Kennwörter lassen sich nur für Benutzer im Realm pve setzen.";
            env["op"] = op; env["name"] = name; env["pve"] = "1";
            if (op == "password")
            {
                var pw = Arg(args, "password");
                if (pw.Length is < 5 or > MaxPassword || pw.Any(char.IsControl)) return "Das Kennwort muss 5 bis 127 Zeichen lang sein und darf keine Steuerzeichen enthalten.";
                env["password"] = pw;
            }
            return null;
        }
        var valid = ad ? AdName().IsMatch(name) : windows ? WindowsName().IsMatch(name) : UnixName().IsMatch(name);
        if (!valid || (windows && name.Trim('.', ' ').Length == 0)) return "Ungültiger Benutzername.";
        if (op == "delete" && (name.Equals("root", StringComparison.Ordinal) || name.Equals("Administrator", StringComparison.OrdinalIgnoreCase)))
            return "Dieses Konto lässt sich nicht löschen.";
        if (!windows && !ad && op == "admin" && name.Equals("root", StringComparison.Ordinal)) return "root hat immer Admin-Rechte.";
        env["op"] = op; env["name"] = name;
        if (op is "create" or "password")
        {
            var pw = Arg(args, "password");
            if (pw.Length is 0 or > MaxPassword || pw.Any(char.IsControl)) return "Das Kennwort ist leer, zu lang oder enthält Steuerzeichen.";
            env["password"] = pw;
            // „Kennwort läuft nie ab“ schließt „Kennwort bei der nächsten Anmeldung ändern“ aus.
            env["neverexpires"] = Arg(args, "neverexpires") == "1" ? "1" : "0";
            env["mustchange"] = Arg(args, "mustchange") == "1" && env["neverexpires"] == "0" ? "1" : "0";
        }
        if (op == "create")
        {
            var full = Arg(args, "fullname").Trim();
            if (full.Length > 64 || full.Any(char.IsControl) || (!windows && (full.Contains(':') || full.Contains(',')))) return "Ungültiger Anzeigename.";
            env["fullname"] = full;
            // Ab 0.79.0 kommen die Gruppen einzeln mit, dann gilt genau diese Auswahl.
            var groups = Arg(args, "groups").Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (groups.Length > GroupPolicy.MaxEntries || groups.Any(g => !GroupId().IsMatch(g) || g.StartsWith("gid:", StringComparison.Ordinal) == windows)) return "Ungültige Gruppe.";
            env["picked"] = Arg(args, "picked") == "1" ? "1" : "0";
            env["groups"] = string.Join(',', groups);
        }
        if (op is "create" or "admin") env["admin"] = Arg(args, "admin") == "1" ? "1" : "0";
        return null;
    }

    public static async Task<AgentActionResult> ActionAsync(IReadOnlyDictionary<string, string> args)
    {
        var windows = OperatingSystem.IsWindows();
        if (!windows && !OperatingSystem.IsLinux()) return new AgentActionResult(false, "Lokale Benutzer gibt es bisher unter Windows und Linux.");
        var ad = IsDomainController();
        var error = Validate(args, windows, out var env, ad);
        if (error is not null) return new AgentActionResult(false, error);
        if (windows)
        {
            var r = await PowerShellRunner.RunAsync(ad ? AdAction : WindowsAction, env);
            if (r.ExitCode != 0) return new AgentActionResult(false, r.Error.Length > 0 ? r.Error : "Windows hat einen Fehler gemeldet.");
        }
        else
        {
            var failed = env.ContainsKey("pve") ? PveAction(env) : LinuxAction(env);
            if (failed is not null) return new AgentActionResult(false, failed);
        }
        var name = env["name"];
        return new AgentActionResult(true, env["op"] switch
        {
            "create" => $"Benutzer „{name}“ angelegt.",
            "password" => $"Kennwort von „{name}“ gesetzt.",
            "admin" => env["admin"] == "1" ? $"„{name}“ hat jetzt Admin-Rechte." : $"„{name}“ hat keine Admin-Rechte mehr.",
            "enable" => $"„{name}“ aktiviert.",
            "unlock" => $"„{name}“ entsperrt.",
            "delete" => $"Benutzer „{name}“ gelöscht.",
            _ => $"„{name}“ deaktiviert.",
        });
    }

    private static string? LinuxAction(Dictionary<string, string> env)
    {
        var name = env["name"];
        var adminGroup = File.Exists("/etc/group") && File.ReadLines("/etc/group").Any(l => l.StartsWith("sudo:", StringComparison.Ordinal)) ? "sudo" : "wheel";
        string? Step(string file, string[] a, string? input = null)
        {
            var (code, output) = Run(file, a, input);
            return code == 0 ? null : $"{file} meldet Fehler {code}: {output.Trim()}";
        }
        string? Expiry() => env["neverexpires"] == "1" ? Step("chage", ["-M", "-1", "--", name])
            : env["mustchange"] == "1" ? Step("chage", ["-d", "0", "--", name]) : null;
        switch (env["op"])
        {
            case "create":
                var create = new List<string> { "-m", "-s", "/bin/bash" };
                if (env["fullname"].Length > 0) { create.Add("-c"); create.Add(env["fullname"]); }
                create.Add("--"); create.Add(name);
                // Eine Gruppe, die es nicht mehr gibt, soll auffallen, bevor das Konto entsteht.
                var known = UnixGroups.Read();
                var picked = env["groups"].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(id => known.FirstOrDefault(g => g.Sid == id)?.Name).ToList();
                if (picked.Contains(null)) return "Eine der gewählten Gruppen gibt es auf dem Gerät nicht mehr.";
                return Step("useradd", [.. create])
                    ?? Step("chpasswd", [], $"{name}:{env["password"]}\n")
                    ?? Expiry()
                    ?? (env["picked"] == "1" ? picked.Count == 0 ? null : Step("usermod", ["-aG", string.Join(',', picked), "--", name]) : env["admin"] == "1" ? Step("usermod", ["-aG", adminGroup, "--", name]) : null);
            case "password":
                return Step("chpasswd", [], $"{name}:{env["password"]}\n") ?? Expiry();
            case "delete":
                // Nur echte Benutzerkonten (UID ab 1000), der Benutzerordner bleibt erhalten.
                var entry = File.ReadLines("/etc/passwd").Select(l => l.Split(':')).FirstOrDefault(f => f.Length >= 3 && f[0] == name);
                if (entry is null || !int.TryParse(entry[2], out var uid) || uid < 1000) return "Dieses Konto lässt sich nicht löschen.";
                return Step("userdel", ["--", name]);
            case "admin":
                return env["admin"] == "1" ? Step("usermod", ["-aG", adminGroup, "--", name]) : Step("gpasswd", ["-d", name, adminGroup]);
            case "enable":
                return Step("usermod", ["-U", "-e", "", "--", name]);
            default:
                return Step("usermod", ["-L", "-e", "1", "--", name]);
        }
    }

    internal static (int Code, string Output) Run(string file, string[] args, string? input)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input is not null, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["LC_ALL"] = "C";
            using var p = VerboseLog.Start(psi)!;
            if (input is not null) { p.StandardInput.Write(input); p.StandardInput.Close(); }
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(30_000);
            return (p.ExitCode, output);
        }
        catch (System.ComponentModel.Win32Exception ex) { return (-1, ex.Message); }
    }

    private static string Arg(IReadOnlyDictionary<string, string> a, string k) => a.TryGetValue(k, out var v) ? v : "";
}
