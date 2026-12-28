using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bastion.Agent.Actions;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

internal static partial class Areas
{
    // ---- Profile ----
    private static readonly ConcurrentDictionary<string, (long Size, DateTime At)> Sizes = new(StringComparer.Ordinal);
    private static Task? _counting;
    private static readonly Lock CountGate = new();

    /// <summary>
    /// Ordner zählen dauert bei vielen Dateien Minuten. Der Agent zählt deshalb nebenher und wartet nur kurz: Was bis dahin fehlt,
    /// kommt mit dem nächsten Inventar.
    /// </summary>
    /// <returns>Alle Größen sind da.</returns>
    private static bool Count(IEnumerable<string> folders, TimeSpan wait)
    {
        var open = folders.Where(f => !Sizes.TryGetValue(f, out var s) || DateTime.UtcNow - s.At > TimeSpan.FromHours(20)).ToList();
        if (open.Count == 0) return true;
        Task task;
        lock (CountGate)
            task = _counting is { IsCompleted: false } ? _counting : _counting = Task.Run(() => Quietly(() =>
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromHours(3));
                foreach (var f in open) try { Sizes[f] = (SizeOf(f, cts.Token), DateTime.UtcNow); } catch (OperationCanceledException) { break; }
                return true;
            }));
        try { task.Wait(wait); } catch (AggregateException) { }
        return open.All(Sizes.ContainsKey);
    }

    /// <summary>Nach dem Löschen eines Profils zählt der alte Wert nicht mehr.</summary>
    internal static void Forget(string folder) => Sizes.TryRemove(folder, out _);

    [SupportedOSPlatform("windows")]
    internal static List<AreaRow> ProfilesWindows()
    {
        var profiles = WindowsSystem.Query(WindowsSystem.Cim, "SELECT SID, LocalPath, Loaded, Special, LastUseTime FROM Win32_UserProfile", o => WindowsSystem.Text(o, "SID") is { } sid && UserHives.IsPerson(sid)
            ? new { Sid = sid, Path = WindowsSystem.Text(o, "LocalPath") ?? "", Loaded = WindowsSystem.Text(o, "Loaded") == "True", Special = WindowsSystem.Text(o, "Special") == "True", Used = WindowsSystem.Text(o, "LastUseTime") } : null);
        if (!Count(profiles.Where(p => Directory.Exists(p.Path)).Select(p => p.Path), TimeSpan.FromSeconds(45))) SystemInventory.Again?.Invoke("sys.profiles");
        return profiles.Select(p =>
        {
            var there = Directory.Exists(p.Path);
            var used = LastUse(p.Sid) ?? (p.Used is { Length: > 14 } dmtf ? System.Management.ManagementDateTimeConverter.ToDateTime(dmtf) : null);
            var locked = p.Special ? "Gehört zu Windows." : p.Loaded ? "Der Benutzer ist angemeldet oder ein Dienst läuft unter dem Konto." : null;
            var days = used is { } u ? (DateTime.Now - u).TotalDays : 0;
            return new AreaRow(("title", UserHives.AccountName(p.Sid)), ("size", Sizes.TryGetValue(p.Path, out var s) ? s.Size : null), ("used", used), ("state", p.Loaded ? "In Benutzung" : !there ? "Ordner fehlt" : days > 180 ? "Lange unbenutzt" : "Nicht angemeldet"),
                ("tone", p.Loaded ? "ok" : !there || days > 180 ? "warn" : null), ("path", p.Path), ("id", p.Sid), ("locked", locked));
        }).OrderByDescending(r => r.GetValueOrDefault("size") as long? ?? 0).ToList();
    }

    /// <summary>„LastUseTime“ stellen Virenscanner und Updates immer wieder auf heute, die Zeiten der Anmeldung nicht.</summary>
    [SupportedOSPlatform("windows")]
    private static DateTime? LastUse(string sid)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
        DateTime? Time(string name) => key?.GetValue(name + "High") is int high && key.GetValue(name + "Low") is int low && ((long)(uint)high << 32 | (uint)low) is > 0 and var ticks ? DateTime.FromFileTime(ticks) : null;
        return new[] { Time("LocalProfileLoadTime"), Time("LocalProfileUnloadTime") }.Max();
    }

    private static List<AreaRow> ProfilesUnix()
    {
        var people = People().Where(p => Directory.Exists(p.Home)).ToList();
        if (!Count(people.Select(p => p.Home), TimeSpan.FromSeconds(45))) SystemInventory.Again?.Invoke("sys.profiles");
        var ids = OperatingSystem.IsLinux() ? Read("/etc/passwd").Split('\n').Select(l => l.Split(':')).Where(p => p.Length > 2).DistinctBy(p => p[0]).ToDictionary(p => p[0], p => int.TryParse(p[2], out var id) ? id : -1) : [];
        return people.Select(p =>
        {
            var used = OperatingSystem.IsLinux() ? LastLog(ids.GetValueOrDefault(p.Id, -1)) : Directory.GetLastWriteTime(Path.Combine(p.Home, "Library", "Preferences"));
            return new AreaRow(("title", p.Name), ("size", Sizes.TryGetValue(p.Home, out var s) ? s.Size : null), ("used", used), ("state", p.Id == "root" ? "Systemverwalter" : used is null ? "Nie angemeldet" : (DateTime.Now - used.Value).TotalDays > 180 ? "Lange unbenutzt" : "Benutzt"),
                ("tone", used is { } u && (DateTime.Now - u).TotalDays > 180 ? "warn" : null), ("path", p.Home), ("id", p.Id), ("locked", "Benutzerprofile löscht Bastion nur unter Windows."));
        }).OrderByDescending(r => r.GetValueOrDefault("size") as long? ?? 0).ToList();
    }

    /// <summary>/var/log/lastlog: je Benutzernummer 292 Byte, vorne die Zeit.</summary>
    private static DateTime? LastLog(int uid)
    {
        if (uid < 0) return null;
        try
        {
            using var file = File.OpenRead("/var/log/lastlog");
            if (file.Length < (uid + 1L) * 292) return null;
            file.Seek(uid * 292L, SeekOrigin.Begin);
            Span<byte> time = stackalloc byte[4];
            file.ReadExactly(time);
            return BinaryPrimitives.ReadInt32LittleEndian(time) is > 0 and var seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- Netzlaufwerke ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow> DrivesWindows()
    {
        var on = Registry.Users.GetSubKeyNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return PerUser("Netzlaufwerke", "Network", (p, key) => key.GetSubKeyNames().Select(letter =>
        {
            using var drive = key.OpenSubKey(letter);
            var here = on.Contains(p.Id);
            // UserName steht auch da, bleibt aber am Gerät.
            return new AreaRow(("title", letter.ToUpperInvariant() + ":"), ("path", drive?.Text("RemotePath")), ("account", p.Name), ("state", here ? "Benutzer angemeldet" : "Nicht angemeldet"), ("tone", here ? "ok" : null), ("sid", p.Id), ("session", here ? "1" : null));
        })).OrderBy(r => r.Text("account"), StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Text("title"), StringComparer.Ordinal).ToList();
    }

    private static List<AreaRow> DrivesUnix()
        => ParseMounts(OperatingSystem.IsMacOS() ? SystemTool.Run("/sbin/mount") : Read("/proc/mounts"), OperatingSystem.IsMacOS());

    internal static List<AreaRow> ParseMounts(string text, bool mac)
    {
        var rows = new List<AreaRow>();
        foreach (var line in text.Split('\n'))
        {
            var m = mac ? Regex.Match(line, @"^(.+?) on (.+?) \((\w+)") : Regex.Match(line, @"^(\S+) (\S+) (\S+)");
            if (!m.Success || m.Groups[3].Value is not ("cifs" or "smb3" or "nfs" or "nfs4" or "smbfs" or "afpfs" or "webdav" or "davfs" or "fuse.sshfs" or "fuse.davfs2" or "ceph" or "glusterfs")) continue;
            // „//anna@nas/projekte“: Der Name gehört zu den Zugangsdaten.
            var from = Regex.Replace(m.Groups[1].Value, "^//[^/@]*@", "//").Replace(@"\040", " ");
            rows.Add(new(("title", m.Groups[2].Value.Replace(@"\040", " ")), ("path", from), ("account", "Ganzes Gerät"), ("state", "Verbunden"), ("tone", "ok")));
        }
        return rows;
    }

    // ---- OneDrive ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow> OneDrive() => PerUser("OneDrive", "Software", (p, key) =>
    {
        var rows = new List<AreaRow>();
        using var accounts = key.OpenSubKey(@"Microsoft\OneDrive\Accounts");
        using var shell = key.OpenSubKey(@"Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
        using var program = key.OpenSubKey(@"Microsoft\OneDrive");
        string? Folder(string name) => shell?.Unexpanded(name)?.Replace("%USERPROFILE%", p.Home, StringComparison.OrdinalIgnoreCase);
        foreach (var name in accounts?.GetSubKeyNames() ?? [])
        {
            using var account = accounts!.OpenSubKey(name);
            if (account?.Text("UserFolder") is { Length: > 0 } root)
                rows.Add(OneDriveRow(p.Name, root, name == "Personal" ? "Privat" : $"Firma{(account.Text("DisplayName") is { Length: > 0 } firm ? $" ({firm})" : "")}", account.Text("UserEmail"), program?.Text("Version"), Folder("Desktop"), Folder("Personal"), Folder("My Pictures")));
        }
        if (rows.Count == 0) rows.Add(new(("title", p.Name), ("state", "Nicht eingerichtet")));
        return rows;
    }).ToList();

    internal static AreaRow OneDriveRow(string account, string root, string kind, string? mail, string? version, string? desktop, string? documents, string? pictures)
    {
        var folders = new[] { ("Desktop", desktop), ("Dokumente", documents), ("Bilder", pictures) };
        var missing = folders.Where(f => f.Item2 is null || !f.Item2.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)).Select(f => f.Item1).ToList();
        return new(("title", account), ("state", missing.Count == 0 ? "Alle gesichert" : missing.Count == 3 ? "Keine" : $"{3 - missing.Count} von 3"), ("tone", missing.Count == 0 ? "ok" : missing.Count == 3 ? "bad" : "warn"), ("mail", mail), ("kind", kind), ("missing", string.Join(", ", missing)), ("path", root), ("version", version));
    }

    // ---- Outlook-Dateien ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow> OutlookFiles()
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, account) in PerUser("Outlook-Dateien", @"Software\Microsoft\Office", (p, key) => key.GetSubKeyNames().Where(v => char.IsAsciiDigit(v[0])).SelectMany(v =>
                 {
                     using var catalog = key.OpenSubKey($@"{v}\Outlook\Search\Catalog");
                     return (catalog?.GetValueNames() ?? []).Where(IsStore).Select(n => (n, p.Name)).ToList();
                 }))) files.TryAdd(file, account);
        foreach (var p in People())
            foreach (var folder in new[] { Path.Combine(p.Home, "AppData", "Local", "Microsoft", "Outlook"), Path.Combine(p.Home, "Documents"), Path.Combine(p.Home, "Documents", "Outlook-Dateien"), Path.Combine(p.Home, "Documents", "Outlook Files") })
                foreach (var file in Files(folder, "*.?st").Where(IsStore)) files.TryAdd(file, p.Name);
        return files.Select(f =>
        {
            long? size = null; DateTime? changed = null;
            // Das Konto SYSTEM kommt an Netzlaufwerke der Benutzer nicht heran.
            var net = f.Key.StartsWith(@"\\", StringComparison.Ordinal);
            if (!net) { var info = new FileInfo(f.Key); if (!info.Exists) return null; (size, changed) = (info.Length, info.LastWriteTime); }
            return OutlookRow(f.Key, f.Value, size, changed, DateTime.Now);
        }).OfType<AreaRow>().OrderByDescending(r => r.GetValueOrDefault("size") as long? ?? 0).ToList();
    }

    private static bool IsStore(string file) => file.EndsWith(".pst", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".ost", StringComparison.OrdinalIgnoreCase);

    internal static AreaRow OutlookRow(string file, string account, long? size, DateTime? changed, DateTime now)
    {
        var pst = file.EndsWith(".pst", StringComparison.OrdinalIgnoreCase);
        var cut = file.LastIndexOf('\\');
        // Outlook hört ab Werk bei 50 GB auf.
        var (state, tone) = size >= 45L << 30 ? ("Fast voll, Grenze 50 GB", "bad") : pst && file.StartsWith(@"\\", StringComparison.Ordinal) ? ("Liegt im Netzwerk, dafür nicht gedacht", "warn") : pst && file.Contains("OneDrive", StringComparison.OrdinalIgnoreCase) ? ("Liegt in OneDrive, dafür nicht gedacht", "warn")
            : changed < now.AddDays(-180) ? ("Lange unbenutzt", "warn") : ("Unauffällig", (string?)null);
        return new(("title", file[(cut + 1)..]), ("kind", pst ? "Datendatei (PST)" : "Kopie des Postfachs (OST)"), ("size", size), ("state", state), ("tone", tone), ("account", account), ("changed", changed), ("path", cut > 0 ? file[..cut] : null));
    }

    // ---- Entra ID und Intune ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow> Entra()
    {
        var enrolled = new List<(string Provider, string? Account)>();
        using (var all = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Enrollments"))
            foreach (var id in all?.GetSubKeyNames() ?? [])
            {
                using var e = all!.OpenSubKey(id);
                if (e?.Text("ProviderID") is { Length: > 0 } provider && e.GetValue("EnrollmentState") is 1 && e.Text("DiscoveryServiceFullURL") is { Length: > 0 }) enrolled.Add((provider, e.Text("UPN")));
            }
        var mdm = enrolled.Select(e => e.Provider == "MS DM Server" ? "Intune" : e.Provider).Distinct().ToList();
        var rows = ParseDsreg(SystemTool.Run(Path.Combine(Environment.SystemDirectory, "dsregcmd.exe"), "/status"), mdm.Count > 0 ? string.Join(", ", mdm) : null, enrolled.Select(e => e.Account).FirstOrDefault(a => a?.Contains('@') == true));
        rows.AddRange(PerUser("Entra ID", @"Software\Microsoft\Windows NT\CurrentVersion\WorkplaceJoin", (p, key) =>
        {
            using var joins = key.OpenSubKey("JoinInfo");
            return (joins?.GetSubKeyNames() ?? []).Select(n =>
            {
                using var j = joins!.OpenSubKey(n);
                return new AreaRow(("title", "Entra ID"), ("kind", "Geschäftskonto eines Benutzers"), ("state", "Registriert"), ("tone", "info"), ("account", j?.Text("UserEmail") is { Length: > 0 } mail ? $"{p.Name} ({mail})" : p.Name), ("tenant", j?.Text("TenantId")));
            }).ToList();
        }));
        return rows;
    }

    internal static List<AreaRow> ParseDsreg(string text, string? manager, string? account)
    {
        var f = text.Split('\n').Select(l => l.Split(" : ", 2)).Where(p => p.Length == 2).DistinctBy(p => p[0].Trim()).ToDictionary(p => p[0].Trim(), p => p[1].Trim());
        bool Yes(string key) => f.GetValueOrDefault(key) == "YES";
        var rows = new List<AreaRow>();
        var (entra, domain) = (Yes("AzureAdJoined"), Yes("DomainJoined"));
        if (entra)
        {
            var broken = f.GetValueOrDefault("DeviceAuthStatus") is { } auth && !auth.StartsWith("SUCCESS", StringComparison.Ordinal);
            rows.Add(new(("title", f.GetValueOrDefault("TenantName") is { Length: > 0 } tenant ? tenant : "Entra ID"), ("kind", domain ? "Entra ID, hybrid mit Domäne" : "Entra ID"), ("state", broken ? "Anmeldung des Geräts gestört" : "Verbunden"), ("tone", broken ? "bad" : "ok"), ("account", account),
                ("manager", manager ?? "Niemand"), ("since", Regex.Match(f.GetValueOrDefault("DeviceCertificateValidity") ?? "", @"\[ (\d{4}-\d\d-\d\d)") is { Success: true } m && DateTimeOffset.TryParse(m.Groups[1].Value, out var since) ? since : null), ("ident", f.GetValueOrDefault("DeviceId")), ("tenant", f.GetValueOrDefault("TenantId"))));
        }
        if (domain) rows.Add(new(("title", f.GetValueOrDefault("DomainName") is { Length: > 0 } name ? name : "Domäne"), ("kind", "Active Directory"), ("state", "Mitglied"), ("tone", "ok"), ("manager", entra ? null : manager)));
        if (rows.Count == 0 && manager is not null) rows.Add(new(("title", manager), ("kind", "Nur Verwaltung"), ("state", "Verwaltet"), ("tone", "info"), ("account", account), ("manager", manager)));
        return rows;
    }

    // ---- Gruppenrichtlinien ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow> Policies()
    {
        var rows = new List<AreaRow>();
        using var state = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State");
        foreach (var who in state?.GetSubKeyNames() ?? [])
        {
            if (who != "Machine" && !UserHives.IsPerson(who)) continue;
            using var list = state!.OpenSubKey($@"{who}\GPO-List");
            using var run = state.OpenSubKey($@"{who}\Extension-List\{{00000000-0000-0000-0000-000000000000}}");
            DateTime? last = run?.GetValue("startTimeHi") is int high && run.GetValue("startTimeLo") is int low && ((long)(uint)high << 32 | (uint)low) is > 0 and var ticks ? DateTime.FromFileTime(ticks) : null;
            foreach (var number in (list?.GetSubKeyNames() ?? []).OrderBy(n => int.TryParse(n, out var i) ? i : 999))
            {
                using var gpo = list!.OpenSubKey(number);
                if (gpo is null) continue;
                rows.Add(new(("title", gpo.Text("DisplayName") is { Length: > 0 } name ? name == "Local Group Policy" ? "Richtlinie dieses Geräts" : name : gpo.Text("GPOName")), ("scope", who == "Machine" ? "Computer" : UserHives.AccountName(who)), ("link", LinkText(gpo.Text("Link") ?? gpo.Text("SOM"))), ("last", last), ("ident", gpo.Text("GPOName")), ("path", gpo.Text("FileSysPath"))));
            }
        }
        return rows;
    }

    /// <summary>„LDAP://OU=PCs,OU=Zentrale,DC=example,DC=com“ → „example.com/Zentrale/PCs“.</summary>
    internal static string? LinkText(string? link)
    {
        if (link is null or "Local") return link is null ? null : "Dieses Gerät";
        var parts = Regex.Split(link.Replace("LDAP://", "", StringComparison.OrdinalIgnoreCase), @"(?<!\\),").Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToList();
        var domain = string.Join('.', parts.Where(p => p[0].Equals("DC", StringComparison.OrdinalIgnoreCase)).Select(p => p[1]));
        return parts.Count == 0 ? link : string.Join('/', parts.Where(p => !p[0].Equals("DC", StringComparison.OrdinalIgnoreCase)).Select(p => p[1]).Append(domain).Reverse().Where(p => p.Length > 0));
    }
}
