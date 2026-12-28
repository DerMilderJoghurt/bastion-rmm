using System.Globalization;
using System.Text.Json;
using Bastion.Server.ActiveDirectory;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Die Domänen der Demo: Verzeichnis, Gruppenrichtlinien, Replikation, Papierkorb und Entra Connect. Änderungen wirken nur auf den gespeicherten Stand.</summary>
internal static class DemoDirectory
{
    private const string DefaultPolicy = "31b2f340-016d-11d2-945f-00c04fb984f9", ControllersPolicy = "6ac1786c-016f-11d2-945f-00c04fb984f9";
    private const string Authenticated = "S-1-5-11";

    /// <summary>Verzeichnis zum Umbauen: Verweise sind hier Kennungen, erst <see cref="Build"/> macht wieder Stellen daraus.</summary>
    internal sealed class Draft(string baseDn)
    {
        internal sealed class Node(AdObjectDto data, string? parent) { public AdObjectDto Data = data; public string? Parent = parent; public List<string> Groups = []; }
        public readonly List<Node> Nodes = [];

        public static Draft From(AdObjectsDto data)
        {
            var draft = new Draft(data.BaseDn);
            foreach (var o in data.Items) draft.Nodes.Add(new(o, o.Parent < 0 ? null : data.Items[o.Parent].Id) { Groups = [.. (o.Groups ?? []).Select(g => data.Items[g].Id)] });
            return draft;
        }

        public Node? Find(string? id) => id is null ? null : Nodes.Find(n => n.Data.Id == AdTree.Key(id));

        public AdObjectsDto Build()
        {
            var children = Nodes.Where(n => n.Parent is not null).GroupBy(n => n.Parent!).ToDictionary(g => g.Key, g => g.OrderBy(n => n.Data.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
            var (order, at) = (new List<Node>(), new Dictionary<string, int>());
            void Walk(Node n) { at[n.Data.Id] = order.Count; order.Add(n); foreach (var c in children.GetValueOrDefault(n.Data.Id) ?? []) Walk(c); }
            Walk(Nodes.Find(n => n.Parent is null)!);
            return new(baseDn, [.. order.Select(n => n.Data with { Parent = n.Parent is null ? -1 : at[n.Parent], Groups = n.Groups.Where(at.ContainsKey).Select(g => at[g]).ToList() is { Count: > 0 } g ? g : null })], order.Count);
        }
    }

    // ---- Aufbau ----
    private static string Domain(DemoMachine m) => DemoData.DomainOf(m.Site);
    private static DemoMachine Controller(DemoMachine m) => DemoMachine.All().First(x => x.Has("dc") && Domain(x) == Domain(m));
    private static string Prefix(DemoMachine dc) => dc.Name[..dc.Name.IndexOf('-')];
    private static string Key(string domain, string what) => DemoData.Id($"ad:{domain}:{what}").ToString("N");
    private static string Sid(DemoMachine dc, long rid) => DemoAreas.Sid(dc)[..DemoAreas.Sid(dc).LastIndexOf('-')] + "-" + rid.ToString(CultureInfo.InvariantCulture);
    private static string Company(DemoMachine dc) => dc.Site switch { 0 => "Muster Metallbau", 2 => "Kanzlei Beispiel", _ => "Demo Logistik" };
    private static string Gpo(DemoMachine dc, string name) => name switch { "default" => DefaultPolicy, "controllers" => ControllersPolicy, _ => DemoData.Id($"gpo:{Domain(dc)}:{name}").ToString() };
    /// <summary>Nur die große Domäne der Demo hat einen zweiten Domänencontroller, und der gleicht sich gerade nicht ab.</summary>
    private static bool Big(DemoMachine dc) => dc.Site == 5;

    internal static AdObjectsDto Objects(DemoMachine dc, DateTimeOffset now)
    {
        var domain = Domain(dc);
        var draft = new Draft("DC=" + domain.Replace(".", ",DC=", StringComparison.Ordinal));
        long Ago(double days) => now.AddDays(-days).ToUnixTimeSeconds();
        long rid = 1103;
        string Add(string key, string kind, string? parent, string name, Func<AdObjectDto, AdObjectDto>? more = null, params string[] groups)
        {
            var o = new AdObjectDto(Key(domain, key), kind, -1, name, Created: Ago(1500));
            draft.Nodes.Add(new(more?.Invoke(o) ?? o, parent is null ? null : Key(domain, parent)) { Groups = [.. groups.Select(g => Key(domain, g))] });
            return key;
        }
        static AdObjectDto Built(AdObjectDto o) => o with { Flags = o.Flags | AdFlags.System };
        AdLinkedPolicyDto Link(string name, bool on = true) => new(Gpo(dc, name), on, false);

        Add("root", AdObjectKinds.Domain, null, domain, o => Built(o) with { Links = [Link("default")] });
        Add("builtin", AdObjectKinds.Container, "root", "Builtin", Built);
        Add("computers", AdObjectKinds.Container, "root", "Computers", Built);
        Add("dcs", AdObjectKinds.Unit, "root", "Domain Controllers", o => Built(o) with { Links = [Link("controllers")] });
        Add("msa", AdObjectKinds.Container, "root", "Managed Service Accounts", Built);
        Add("fsp", AdObjectKinds.Container, "root", "ForeignSecurityPrincipals", Built);
        Add("system", AdObjectKinds.Container, "root", "System", o => Built(o) with { Flags = AdFlags.System | AdFlags.Hidden });
        Add("users", AdObjectKinds.Container, "root", "Users", Built);
        Add("firm", AdObjectKinds.Unit, "root", Company(dc), o => o with { Links = [Link("av")] });
        Add("people", AdObjectKinds.Unit, "firm", "Benutzer", o => o with { Links = [Link("lock", !Big(dc))] });
        string[] teams = Big(dc) ? ["Fahrer", "Lager", "Vertrieb", "Verwaltung"] : ["Verwaltung", "Vertrieb"];
        foreach (var t in teams) Add("ou:" + t, AdObjectKinds.Unit, "people", t, o => o with { Links = t is "Vertrieb" or "Verwaltung" ? [Link("drives:" + t)] : null });
        Add("pcs", AdObjectKinds.Unit, "firm", "Computer", o => o with { Links = [Link("vpn")] });
        Add("desks", AdObjectKinds.Unit, "pcs", "Arbeitsplätze", o => o with { Links = [Link("printer")] });
        Add("books", AdObjectKinds.Unit, "pcs", "Notebooks");
        Add("servers", AdObjectKinds.Unit, "firm", "Server");
        Add("services", AdObjectKinds.Unit, "firm", "Dienstkonten");
        Add("groups", AdObjectKinds.Unit, "firm", "Gruppen");
        Add("gone", AdObjectKinds.Unit, "firm", "Ausgeschieden", o => o with { Text = "Konten ausgeschiedener Mitarbeiter" });

        void Group(string key, string parent, string name, long id, string scope, string? text, AdFlags flags, params string[] groups)
            => Add(key, AdObjectKinds.Group, parent, name, o => o with { Sam = name, Rid = id, Scope = scope, Text = text, Flags = flags }, groups);
        Group("admins", "builtin", "Administratoren", 544, "local", "Vollzugriff auf Domänencontroller", AdFlags.System | AdFlags.Admin);
        Group("b-users", "builtin", "Benutzer", 545, "local", "Können keine systemweiten Änderungen vornehmen", AdFlags.System);
        Group("backup-op", "builtin", "Sicherungs-Operatoren", 551, "local", "Dürfen Dateien zum Sichern lesen, auch ohne Rechte daran", AdFlags.System | AdFlags.Admin);
        Group("b-rdp", "builtin", "Remotedesktopbenutzer", 555, "local", "Dürfen sich über Remotedesktop anmelden", AdFlags.System);
        Group("domain-admins", "users", "Domänen-Admins", 512, "global", "Administratoren der Domäne", AdFlags.System | AdFlags.Admin, "admins");
        Group("enterprise-admins", "users", "Organisations-Admins", 519, "universal", "Administratoren der ganzen Gesamtstruktur", AdFlags.System | AdFlags.Admin, "admins");
        Group("schema-admins", "users", "Schema-Admins", 518, "universal", "Dürfen den Aufbau des Verzeichnisses ändern", AdFlags.System | AdFlags.Admin);
        Group("domain-users", "users", "Domänen-Benutzer", 513, "global", "Alle Benutzer der Domäne", AdFlags.System, "b-users");
        Group("domain-guests", "users", "Domänen-Gäste", 514, "global", "Alle Gäste der Domäne", AdFlags.System);
        Group("domain-pcs", "users", "Domänencomputer", 515, "global", "Alle Arbeitsstationen und Server der Domäne", AdFlags.System);
        Group("domain-dcs", "users", "Domänencontroller", 516, "global", "Alle Domänencontroller der Domäne", AdFlags.System);
        Group("protected", "users", "Geschützte Benutzer", 525, "global", "Strengere Anmeldung für wichtige Konten", AdFlags.System);
        Group("dns-admins", "users", "DnsAdmins", 1101, "local", "Dürfen den DNS-Server verwalten", AdFlags.System);

        foreach (var t in teams)
        {
            Group("dl:" + t, "groups", $"DL-Freigabe-{t}-Ändern", rid++, "local", $"Ändern auf Freigabe {t}", AdFlags.None);
            Group("gg:" + t, "groups", $"GG-{t}", rid++, "global", $"Zugriff auf Freigabe {t}", AdFlags.None, "dl:" + t);
        }
        Group("gg-printer", "groups", "GG-Drucker-Büro", rid++, "global", "Computer, die die Drucker im Büro bekommen", AdFlags.None);
        Group("gg-service", "groups", "GG-Dienstkonten", rid++, "global", "Konten für Dienste und Geräte", AdFlags.None);
        Group("vpn", "groups", "VPN-Benutzer", rid++, "global", "Dürfen sich per VPN verbinden", AdFlags.None);
        if (dc.Site == 5) Group("rdp", "groups", "Terminalserver-Benutzer", rid++, "global", "Dürfen auf den Terminalserver", AdFlags.None, "b-rdp");
        Add("list", AdObjectKinds.Group, "ou:Verwaltung", "Verteiler Verwaltung", o => o with { Sam = "Verteiler Verwaltung", Mail = "verwaltung@" + domain, Scope = "universal", Flags = AdFlags.Distribution, Rid = rid++ });
        Add("tax", AdObjectKinds.Contact, "ou:Verwaltung", "Steuerbüro Beispiel", o => o with { Mail = "kontakt@steuer.example", Text = "Extern" });

        // ---- Benutzer: zuerst alle, die an den Geräten der Demo sitzen ----
        var people = DemoMachine.All().Where(m => m.Joined && !m.IsServer && Domain(m) == domain).Select(m => (m.User, !m.Online ? 26.0 : .1 + m.Index % 5 * .3))
            .Concat(Enumerable.Range(0, Big(dc) ? 34 : dc.Site == 0 ? 16 : 6).Select(i => (User: DemoMachine.Person(Big(dc) ? i * 3 + 1 : dc.Site * 9 + i * 2), .4 + i * .7)))
            .DistinctBy(p => p.User).ToList();
        string[] jobs = ["Buchhaltung", "Einkauf", "Empfang", "Assistenz", "Disposition", "Personal"];
        for (var i = 0; i < people.Count; i++)
        {
            var ((first, last), seen) = people[i];
            var (sam, team, set) = (DemoMachine.Account(first, last), teams[i % teams.Length], 8 + i * 7 % 74);
            // Ein paar Konten brauchen Hilfe, sonst gäbe es unter „Konten prüfen“ nichts zu sehen.
            var (locked, expired, off, idle, soon) = (Big(dc) ? i is 3 or 9 : i == 5, i == 6, i is 11 or 17 or 23, i == 13 || Big(dc) && i is 21 or 26, i is 4 or 8 or 15);
            Add("user:" + sam, AdObjectKinds.User, off && i > 11 ? "gone" : "ou:" + team, $"{first} {last}", o => o with
            {
                Sam = sam, Upn = $"{sam}@{domain}", Mail = $"{sam}@{domain}", Text = off ? i > 11 ? "Ausgeschieden" : "Elternzeit" : team == "Verwaltung" ? jobs[i / teams.Length % jobs.Length] : null, Department = team, Rid = 1200 + i,
                Flags = (off ? AdFlags.Disabled : 0) | (locked ? AdFlags.Locked : 0), LockedAt = locked ? Ago(i == 3 ? .05 : .4) : 0, Created = Ago(300 + i * 31),
                LastLogon = Ago(off ? 130 + i * 9 : idle ? 96 + i * 5 : seen), PasswordSet = Ago(expired ? 95 : soon ? 90 - i : set), PasswordEnds = now.AddDays(expired ? -5 : soon ? i : 90 - set).ToUnixTimeSeconds(),
            }, [.. off && i > 11 ? new[] { "domain-users" } : ["domain-users", "gg:" + team, .. i % 3 == 0 ? ["vpn"] : Array.Empty<string>(), .. dc.Site == 5 && i % 4 == 1 ? ["rdp"] : Array.Empty<string>()]]);
        }

        void Account(string key, string parent, string name, string sam, long id, AdFlags flags, string? text, double set, double? login, double ends, params string[] groups)
            => Add(key, AdObjectKinds.User, parent, name, o => o with { Sam = sam, Upn = $"{sam}@{domain}", Rid = id, Flags = flags, Text = text, PasswordSet = Ago(set), LastLogon = login is { } l ? Ago(l) : 0, PasswordEnds = ends > 0 ? now.AddDays(ends).ToUnixTimeSeconds() : 0 }, groups);
        Account("administrator", "users", "Administrator", "Administrator", 500, AdFlags.System | AdFlags.Admin, "Vordefiniertes Konto für die Verwaltung der Domäne", 220, 61, 0, "domain-users", "domain-admins", "enterprise-admins", "schema-admins");
        Account("guest", "users", "Gast", "Gast", 501, AdFlags.System | AdFlags.Disabled | AdFlags.NeverExpires | AdFlags.NoPassword, "Vordefiniertes Konto für Gastzugriff", 1500, null, 0, "domain-guests");
        Account("krbtgt", "users", "krbtgt", "krbtgt", 502, AdFlags.System | AdFlags.Disabled | AdFlags.Hidden, "Dienstkonto des Schlüsselverteilungscenters", Krbtgt(dc), null, 0, "domain-users");
        Account("boss", "users", "Greta Verwalterin", "adm-greta", 1180, AdFlags.Admin, "Konto nur für die Verwaltung", 41, .6, 49, "domain-users", "domain-admins");
        Account("svc-backup", "services", "svc-sicherung", "svc-sicherung", 1181, AdFlags.NeverExpires | AdFlags.Service | (Big(dc) ? AdFlags.Admin : 0), "Datensicherung", 804, .2, 0, Big(dc) ? ["domain-users", "gg-service", "domain-admins"] : ["domain-users", "gg-service"]);
        Account("svc-scan", "services", "svc-scan", "svc-scan", 1182, AdFlags.NeverExpires | (Big(dc) ? AdFlags.NoAes : 0), "Kopierer legen hier Scans ab", 1930, 1.2, 0, "domain-users", "gg-service");
        Account("svc-sql", "services", "svc-sql", "svc-sql", 1183, AdFlags.NeverExpires | AdFlags.Service, "Datenbank der Warenwirtschaft", 610, .1, 0, "domain-users", "gg-service");
        Account("scan-old", "services", "Scan alt", "scan-alt", 1184, AdFlags.NeverExpires, null, 1100, null, 0, "domain-users");

        // ---- Computer ----
        void Computer(string name, string parent, string os, double seen, AdFlags flags, params string[] groups)
            => Add("pc:" + name, AdObjectKinds.Computer, parent, name, o => o with { Sam = name + "$", Host = $"{name.ToLowerInvariant()}.{domain}", Os = os, Rid = 1300 + Math.Abs(name.Aggregate(7, (a, c) => a * 31 % 65521 + c)) % 5000, LastLogon = Ago(seen), PasswordSet = Ago(Math.Max(seen, 12)), Flags = flags, Created = Ago(Math.Max(700, seen + 90)) }, groups);
        foreach (var m in DemoMachine.All().Where(m => m.Joined && Domain(m) == domain))
            Computer(m.Name, m.Has("dc") ? "dcs" : m.IsServer ? "servers" : m.Laptop ? "books" : "desks", DemoInventory.SystemName(m), m.OfflineHours > 0 ? m.OfflineHours / 24.0 : .02 + m.Index % 7 * .11,
                (m.Has("dc") ? AdFlags.Controller | AdFlags.System : 0) | (m.IsServer ? 0 : AdFlags.BitLocker), m.Has("dc") ? ["domain-dcs"] : !m.IsServer && !m.Laptop && m.Name != Prefix(dc) + "-PC-01" ? ["domain-pcs", "gg-printer"] : ["domain-pcs"]);
        if (Big(dc)) Computer(Prefix(dc) + "-DC-02", "dcs", "Windows Server 2022 Standard", 4, AdFlags.Controller | AdFlags.System, "domain-dcs");
        Computer(Prefix(dc) + "-PC-07", "desks", "Windows 11 Pro", .8, 0, "domain-pcs");
        if (Big(dc)) Computer(Prefix(dc) + "-PC-08", "desks", "Windows 10 Pro", 7, 0, "domain-pcs");
        Computer("PC-ALT-07", "computers", "Windows 7 Professional", 512, 0, "domain-pcs");
        return draft.Build();
    }

    private static int Krbtgt(DemoMachine dc) => dc.Site == 2 ? 95 : 1412;

    internal static AdBaseDto Base(DemoMachine dc, AdObjectsDto objects, DateTimeOffset now)
    {
        var (domain, me) = (Domain(dc), $"{dc.Name.ToLowerInvariant()}.{Domain(dc)}");
        var devices = DemoMachine.All().Where(m => m.Joined && !m.IsServer && Domain(m) == domain && m.Online).ToList();
        var locks = objects.Items.Where(o => o.Is(AdFlags.Locked)).Select((o, i) => new AdLockDto(o.Sam!, devices[(i * 2 + 1) % devices.Count].Name, DateTimeOffset.FromUnixTimeSeconds(o.LockedAt))).ToList();
        string Group(string key) => Guid.Parse(Key(domain, key)).ToString();
        return new(domain, domain.Split('.')[0].ToUpperInvariant(), objects.BaseDn, domain, me, DemoData.Places[dc.Site].City, 7, 7,
            [new(me, DemoData.Places[dc.Site].City, DemoInventory.SystemName(dc), true, false, true, dc.Ip), .. Big(dc) ? [new AdControllerDto("do-dc-02." + domain, DemoData.Places[dc.Site].City, "Windows Server 2022 Standard", true, false, false)] : Array.Empty<AdControllerDto>()],
            AdRoles.All.ToDictionary(r => r, _ => me), dc.Site != 0, dc.Site != 0 ? 180 : null, 180, now.AddDays(-Krbtgt(dc)), [domain, .. Big(dc) ? ["demo-logistik.example"] : Array.Empty<string>()],
            [new("", "Regel der Domäne", 12, true, 90, 1, 24, 5, 30, 30), .. Big(dc) ? [new AdPasswordRuleDto(DemoData.Id("rule:admins").ToString(), "Admins streng", 16, true, 180, 1, 24, 3, 0, 30, 10, [Group("domain-admins")], ["Domänen-Admins"]),
                new AdPasswordRuleDto(DemoData.Id("rule:services").ToString(), "Dienstkonten", 24, true, 0, 0, 24, 0, 30, 30, 20, [Group("gg-service")], ["GG-Dienstkonten"])] : Array.Empty<AdPasswordRuleDto>()],
            new Dictionary<string, string> { ["Active Directory-Domänendienste"] = "Running", ["DNS-Server"] = "Running", ["Kerberos-Schlüsselverteilungscenter"] = "Running", ["Anmeldedienst"] = "Running" }, locks);
    }

    internal static AdReplicationDto Replication(DemoMachine dc, DateTimeOffset now) => !Big(dc) ? new([]) : new([.. new[] { "domain", "config", "schema", "domaindns", "forestdns" }.Select((p, i) =>
        new AdReplicationLinkDto("do-dc-02." + Domain(dc), $"{dc.Name.ToLowerInvariant()}.{Domain(dc)}", p, now.AddDays(-4).AddMinutes(-i * 7), now.AddMinutes(-3 - i * 6), 1722, 95))]);

    internal static AdPoliciesDto Policies(DemoMachine dc, AdObjectsDto objects, DateTimeOffset now)
    {
        var tree = new AdTree(objects);
        List<AdTrusteeDto> all = [new(Authenticated, "Authentifizierte Benutzer")];
        AdPolicyDto One(string key, string name, int computer, int user, double changed, List<AdTrusteeDto>? only = null, string? wmi = null, string? query = null, IReadOnlyList<string>? behind = null, string? text = null)
        {
            var id = Gpo(dc, key);
            var places = Enumerable.Range(0, tree.Items.Count).SelectMany(i => (tree[i].Links ?? []).Select((l, n) => (i, l, n))).Where(x => x.l.Id == id)
                .Select(x => new AdPolicyPlaceDto(tree.Dn(x.i), tree[x.i].Name, x.l.Enabled, x.l.Enforced, x.n + 1, tree[x.i].Links!.Count)).ToList();
            return new(id, name, true, true, computer, user, user << 16 | computer, now.AddDays(-changed), now.AddDays(-1500), only ?? all, true, places, wmi, query, behind, text);
        }
        return new([
            One("default", "Default Domain Policy", 9, 0, 289), One("controllers", "Default Domain Controllers Policy", 5, 0, 289),
            One("av", "Virenschutz und Firewall", 21, 0, 2, behind: Big(dc) ? ["do-dc-02." + Domain(dc)] : null), One("lock", "Bildschirmschoner", 0, 3, 719),
            One("vpn", "VPN für Notebooks", 6, 0, 70, wmi: "Nur Notebooks", query: "SELECT * FROM Win32_ComputerSystem WHERE PCSystemType = 2"),
            One("printer", "Drucker Büro", 14, 0, 17, only: [new(Sid(dc, tree[tree.FindSam("GG-Drucker-Büro")].Rid), "GG-Drucker-Büro")]),
            One("drives:Vertrieb", "Netzlaufwerke Vertrieb", 0, 4, 56), One("drives:Verwaltung", "Netzlaufwerke Verwaltung", 0, 7, 56),
            One("old", "Updates alt", 2, 0, 2049, text: "Stammt vom früheren Dienstleister"),
        ]);
    }

    internal static AdDeletedDto Deleted(DemoMachine dc, AdObjectsDto objects, DateTimeOffset now)
    {
        if (dc.Site == 0) return new([], 0);
        var (tree, domain) = (new AdTree(objects), Domain(dc));
        string Dn(string key) => tree.Dn(tree.Find(Key(domain, key)));
        List<AdDeletedItemDto> items = [new(Key(domain, "bin:1"), AdObjectKinds.User, "Sven Testmann", "sven.testmann", now.AddDays(-9), Dn("ou:Verwaltung"), false), new(Key(domain, "bin:2"), AdObjectKinds.Group, "GG-Projekt-Nord", "GG-Projekt-Nord", now.AddDays(-26), Dn("groups"), false),
            new(Key(domain, "bin:3"), AdObjectKinds.Computer, Prefix(dc) + "-PC-05", Prefix(dc) + "-PC-05$", now.AddDays(-78), Dn("desks"), false), new(Key(domain, "bin:4"), AdObjectKinds.User, "Messe 2025", "messe2025", now.AddDays(-120), "OU=Messe," + Dn("people"), true)];
        return new(items, items.Count);
    }

    /// <summary>Was an einem Gerät ankommt, ausgerechnet aus dem Verzeichnis. Zwei Geräte haben ein Problem, das im Verzeichnis nicht zu sehen ist.</summary>
    internal static GpoResultDto Result(DemoMachine m, AdObjectsDto objects, AdPoliciesDto policies, DateTimeOffset at)
    {
        var (dc, tree, items) = (Controller(m), new AdTree(objects), new List<GpoStateDto>());
        void Part(int i, string? user)
        {
            var groups = tree.GroupsOf(i);
            var above = tree.Above(i).ToList();
            foreach (var p in policies.Items)
            {
                var place = above.FindIndex(f => tree[f].Links?.Any(l => l.Id == p.Id) == true);
                if (place < 0 || !GpoLogic.Active(p, user is not null)) continue;
                var folder = above[place];
                var on = tree[folder].Links!.First(l => l.Id == p.Id).Enabled;
                var (state, reason) = !on ? (GpoStates.Off, GpoReasons.LinkOff) : !GpoLogic.Allowed(tree, i, p, groups) ? (GpoStates.Denied, GpoReasons.Security) : p.Wmi is not null && !m.Laptop ? (GpoStates.Skipped, GpoReasons.Wmi) : (GpoStates.Applied, (string?)null);
                var failed = state == GpoStates.Applied && user is not null && m.Index % 5 == 4;
                items.Add(new(p.Id, p.Name, user, failed ? GpoStates.Failed : state, reason, tree.Path(folder), p.Wmi, failed ? $@"Laufwerk V: nicht verbunden, \\{Prefix(dc)}-FS-01\{tree[folder].Name} war nicht erreichbar" : null, items.Count + 1));
            }
        }
        var pc = tree.FindComputer(m.Name);
        if (pc >= 0) Part(pc, null);
        if (!m.IsServer && tree.FindSam(m.UserAccount) is >= 0 and var u) Part(u, $@"{m.Authority}\{m.UserAccount}");
        return new(Domain(m), $"{dc.Name.ToLowerInvariant()}.{Domain(m)}", pc < 0 ? null : tree.Path(tree[pc].Parent), at, items, pc < 0 ? null : [.. tree.GroupsOf(pc).Select(g => Sid(dc, tree[g].Rid))]);
    }

    /// <summary>DN des Ordners, in dem ein Computer liegt.</summary>
    internal static string? Folder(DemoMachine m, DateTimeOffset now)
    {
        if (!m.Joined) return null;
        var tree = new AdTree(Objects(Controller(m), now));
        return tree.FindComputer(m.Name) is >= 0 and var i ? tree.Dn(tree[i].Parent) : null;
    }

    // ---- Entra Connect ----
    internal static EntraRunDto Run(DateTimeOffset start, int seconds, bool full, int added, int changed, string result, int errors, string text)
    {
        var steps = new List<EntraStepDto>();
        string[] names = full ? ["Full Import", "Full Synchronization", "Export"] : ["Delta Import", "Delta Synchronization", "Export"];
        foreach (var (name, i) in names.Select((n, i) => (n, i)))
        {
            var failed = result == "failed";
            if (failed && i > 0) break;
            steps.Add(new(name, i < 2 ? "Active Directory" : "Entra", start.AddSeconds(seconds * i / 3.0), start.AddSeconds(seconds * (i + 1) / 3.0), i == 2 || failed ? text : "success", i == 2 ? added : 0, i == 2 ? changed : 0, 0, i == 2 ? errors : 0));
        }
        return new(DemoData.Id("run:" + start.ToUnixTimeSeconds()).ToString(), start, start.AddSeconds(seconds), full, added, changed, 0, result, errors, text, steps);
    }

    internal static EntraSyncDto? Entra(DemoMachine m, DateTimeOffset now)
    {
        if (m.Name is not ("DO-EX-01" or "HH-DC-01")) return null;
        var (broken, domain, last) = (m.Name == "DO-EX-01", Domain(m), now.AddMinutes(-19));
        var runs = Enumerable.Range(0, 90).Select(i => i switch
        {
            6 when broken => Run(last.AddMinutes(-30 * i), 39, false, 0, 0, "failed", 0, "stopped-server-down"),
            22 => Run(last.AddMinutes(-30 * i), 380, true, 0, 134, broken ? "errors" : "ok", broken ? 1 : 0, broken ? "completed-export-errors" : "success"),
            _ => Run(last.AddMinutes(-30 * i), 40 + i * 7 % 13, false, i % 9 == 4 ? 1 : 0, i % 4 == 0 ? 3 : 0, broken ? "errors" : "ok", broken ? i < 20 ? 2 : 1 : 0, broken ? "completed-export-errors" : "success"),
        }).ToList();
        var person = DemoMachine.Person(1);
        var account = DemoMachine.Account(person.First, person.Last);
        return new("connect", broken ? "2.5.190.0" : "2.6.92.0", "running", now.AddDays(-16), true, false, false, 30, last.AddMinutes(30), false, (broken ? "demologistik" : "kanzleibeispiel") + ".onmicrosoft.example", [domain], !broken, true, now.AddMinutes(-2), "LocalDB", broken ? 1230 : 480, broken ? 114 : 29, Runs: runs,
            Errors: !broken ? [] :
            [
                new("e1", $"{person.First} {person.Last}", account, AdObjectKinds.User, Guid.Parse(Key(domain, "user:" + account)).ToString(), "AttributeValueMustBeUnique", "proxyAddresses", "SMTP:" + account + "@" + domain,
                    "Unable to update this object because the following attributes associated with this object have values that may already be associated with another object in your local directory services.", now.AddDays(-6)),
                new("e2", "GG-Lager", "GG-Lager", AdObjectKinds.Group, Guid.Parse(Key(domain, "gg:Lager")).ToString(), "InvalidSoftMatch", "mail", "lager@" + domain, "Unable to update this object in Microsoft Entra ID, because the attribute [Mail lager@" + domain + "] is associated with another object.", now.AddDays(-.5)),
            ]);
    }

    /// <summary>Alles, was ein Gerät der Demo mit seinem Inventar dazu meldet.</summary>
    public static void Add(DemoMachine m, DateTimeOffset now, Dictionary<string, string> snapshots)
    {
        static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
        if (m.Joined)
        {
            var dc = Controller(m);
            var objects = Objects(dc, now);
            var policies = Policies(dc, objects, now);
            snapshots[AdKinds.GpoResult] = Json(Result(m, objects, policies, now.AddMinutes(-20 - m.Index)));
            if (m.Has("dc"))
                (snapshots[AdKinds.Base], snapshots[AdKinds.Objects], snapshots[AdKinds.Replication], snapshots[AdKinds.Policies], snapshots[AdKinds.Deleted]) = (Json(Base(dc, objects, now)), Packed.Write(objects), Json(Replication(dc, now)), Json(policies), Json(Deleted(dc, objects, now)));
        }
        if (Entra(m, now) is { } entra) snapshots[AdKinds.Entra] = Json(entra);
    }

    // ---- Einzelheiten ----
    internal static AdDetailDto? Detail(AdObjectsDto objects, string id, DateTimeOffset now)
    {
        var tree = new AdTree(objects);
        if (tree.Find(id) is not (>= 0 and var i)) return null;
        var o = tree[i];
        var list = new List<AdAttributeDto>();
        void Text(string name, string? value, bool edit = true, string type = "text", bool many = false) => list.Add(new(name, value is null ? [] : [value], type, edit, Many: many));
        string? At(long s) => s > 0 ? DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime.ToString("o", CultureInfo.InvariantCulture) : null;
        if (o.Kind == AdObjectKinds.User)
        {
            var parts = o.Name.Split(' ');
            Text("givenName", parts.Length > 1 ? parts[0] : null); Text("sn", parts.Length > 1 ? parts[^1] : null); Text("displayName", o.Name); Text("physicalDeliveryOfficeName", "Raum 2.14"); Text("telephoneNumber", "0231 555 0142"); Text("mobile", null);
            Text("title", o.Text); Text("company", "Beispielfirma"); Text("homeDirectory", null); Text("homeDrive", null); Text("scriptPath", null); Text("profilePath", null); Text("extensionAttribute1", "Personalnummer " + (4700 + o.Rid % 100));
            Text("streetAddress", null); Text("postalCode", null); Text("l", null);
            list.Add(new("proxyAddresses", o.Mail is null ? [] : ["SMTP:" + o.Mail], "text", true, Many: true)); Text("lastLogon", At(o.LastLogon), false, "time"); Text("pwdLastSet", At(o.PasswordSet), false, "time"); Text("logonCount", (o.Rid % 900).ToString(CultureInfo.InvariantCulture), false, "int");
            list.Add(new("msDS-KeyCredentialLink", [], "secret", Secret: true));
        }
        if (o.Kind == AdObjectKinds.Computer) { Text("operatingSystem", o.Os, false); Text("dNSHostName", o.Host, false); Text("location", null); list.Add(new("msLAPS-Password", [], "secret", Secret: !o.Is(AdFlags.Controller))); }
        Text("department", o.Department); Text("mail", o.Mail); Text("wWWHomePage", null); Text("info", null); Text("description", o.Text, many: true); Text("name", o.Name, false); Text("sAMAccountName", o.Sam, false);
        Text("distinguishedName", tree.Dn(i), false, "link"); Text("whenCreated", At(o.Created), false, "time"); Text("whenChanged", now.AddDays(-2).UtcDateTime.ToString("o", CultureInfo.InvariantCulture), false, "time");
        return new(o.Id, tree.Dn(i), o.Kind, o.Rid > 0 ? "S-1-5-21-1000039595-2000523645-306498545-" + o.Rid : null, AdObjectKinds.Folder(o.Kind) && !o.Is(AdFlags.System), null, DateTimeOffset.FromUnixTimeSeconds(o.Created), now.AddDays(-2), [.. list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)]);
    }

    internal static GpoContentDto Content(string name) => name switch
    {
        "Drucker Büro" => new([new("Windows-Einstellungen › Drucker", [new("Drucker „Büro EG“", @"\\DO-FS-01\Buero-EG, Standarddrucker"), new("Drucker „Büro OG“", @"\\DO-FS-01\Buero-OG")]),
            new("Administrative Vorlagen › Drucker", [new("Nur Administratoren installieren Druckertreiber", "Aktiviert"), new("Point-and-Print-Einschränkungen", "Aktiviert, nur DO-FS-01")])], []),
        "Virenschutz und Firewall" => new([new("Administrative Vorlagen › Microsoft Defender Antivirus", [new("Schutz aus der Cloud", "Aktiviert"), new("Echtzeitschutz deaktivieren", "Deaktiviert")]), new("Windows-Einstellungen › Windows Defender Firewall", [new("Domänenprofil", "Ein, eingehend blockieren"), new("Öffentliches Profil", "Ein, eingehend blockieren")])], []),
        "Default Domain Policy" => new([new("Windows-Einstellungen › Kontorichtlinien › Kennwortrichtlinien", [new("Minimale Kennwortlänge", "12 Zeichen"), new("Kennwort muss Komplexitätsvoraussetzungen entsprechen", "Aktiviert"), new("Maximales Kennwortalter", "90 Tage")]), new("Windows-Einstellungen › Kontorichtlinien › Kontosperrungsrichtlinien", [new("Kontensperrungsschwelle", "5 ungültige Anmeldeversuche"), new("Kontosperrdauer", "30 Minuten")])], []),
        _ when name.StartsWith("Netzlaufwerke", StringComparison.Ordinal) => new([], [new("Windows-Einstellungen › Laufwerkzuordnungen", [new("Laufwerk V:", $@"\\DO-FS-01\{name.Split(' ')[^1]}", "Verbindung wiederherstellen")])]),
        "Bildschirmschoner" => new([], [new("Administrative Vorlagen › Anpassung", [new("Bildschirmschoner mit Kennwort schützen", "Aktiviert"), new("Wartezeit", "600 Sekunden")])]),
        _ => new([new("Administrative Vorlagen › Netzwerk", [new("Beispieleinstellung", "Aktiviert")])], []),
    };

    // ---- Ändern ----
    /// <summary>Spielt eine Änderung am Verzeichnis nach.</summary>
    internal static List<AdChangedDto> Change(Draft draft, List<Draft.Node> deleted, string op, IReadOnlyList<string> ids, AdChangeDto d, DateTimeOffset now)
    {
        var (done, t) = (new List<AdChangedDto>(), now.ToUnixTimeSeconds());
        if (op == AdOps.Create)
        {
            if (draft.Nodes.Exists(n => d.Sam is not null && string.Equals(n.Data.Sam, d.Sam, StringComparison.OrdinalIgnoreCase))) return [new("", d.Name ?? "", "Diesen Anmeldenamen gibt es schon.")];
            var o = new AdObjectDto(Guid.NewGuid().ToString("N"), d.Kind!, 0, d.Name!, d.Kind == AdObjectKinds.Computer ? d.Sam!.TrimEnd('$') + "$" : d.Sam, Created: t, Rid: 9000 + draft.Nodes.Count, Scope: d.Kind == AdObjectKinds.Group ? d.Scope ?? "global" : null);
            if (d.Kind == AdObjectKinds.User) o = o with { PasswordSet = t, PasswordEnds = d.NeverExpires == true ? 0 : now.AddDays(90).ToUnixTimeSeconds() };
            var node = new Draft.Node(Edit(o, d, t), AdTree.Key(d.Target!)) { Groups = [.. (d.Groups ?? []).Select(AdTree.Key)] };
            if (d.Kind is AdObjectKinds.User or AdObjectKinds.Computer && draft.Nodes.Find(n => n.Data.Kind == AdObjectKinds.Group && n.Data.Rid == (d.Kind == AdObjectKinds.User ? 513 : 515)) is { } main) node.Groups.Insert(0, main.Data.Id);
            draft.Nodes.Add(node);
            foreach (var m in d.Members ?? []) draft.Find(m)?.Groups.Add(o.Id);
            return [new(o.Id, o.Name)];
        }
        foreach (var id in ids)
        {
            if (op == AdOps.Restore)
            {
                if (deleted.Find(n => n.Data.Id == AdTree.Key(id)) is not { } gone) { done.Add(new(id, "Objekt", "Das Objekt liegt nicht mehr im Papierkorb.")); continue; }
                gone.Parent = draft.Find(d.Target) is { } to ? to.Data.Id : gone.Parent;
                draft.Nodes.Add(gone);
                done.Add(new(id, gone.Data.Name));
                continue;
            }
            if (draft.Find(id) is not { } n) { done.Add(new(id, "Objekt", "Das Objekt gibt es nicht mehr.")); continue; }
            var o = n.Data;
            string? note = null;
            switch (op)
            {
                case AdOps.Unlock: o = o with { Flags = o.Flags & ~AdFlags.Locked, LockedAt = 0 }; break;
                case AdOps.Password: o = Edit(o with { PasswordSet = t, PasswordEnds = o.Is(AdFlags.NeverExpires) ? 0 : now.AddDays(90).ToUnixTimeSeconds(), Flags = o.Flags & ~AdFlags.NoAes }, d, t); break;
                case AdOps.MustChange: o = o with { Flags = o.Flags | AdFlags.MustChange }; break;
                case AdOps.Enable: o = o with { Flags = o.Flags & ~AdFlags.Disabled }; break;
                case AdOps.Disable: o = o with { Flags = o.Flags | AdFlags.Disabled }; break;
                case AdOps.Rename: o = o with { Name = d.Name! }; o = Edit(o, d, t); break;
                case AdOps.Edit:
                    o = Edit(o, d, t);
                    n.Groups.AddRange((d.Groups ?? []).Select(AdTree.Key).Except(n.Groups)); n.Groups.RemoveAll(g => d.QuitGroups?.Any(q => AdTree.Key(q) == g) == true);
                    foreach (var m in d.Members ?? []) if (draft.Find(m) is { } member && !member.Groups.Contains(o.Id)) member.Groups.Add(o.Id);
                    foreach (var m in d.QuitMembers ?? []) draft.Find(m)?.Groups.Remove(o.Id);
                    break;
                case AdOps.Move: n.Parent = AdTree.Key(d.Target!); break;
                case AdOps.Join: n.Groups.AddRange((d.Groups ?? []).Select(AdTree.Key).Except(n.Groups)); break;
                case AdOps.Quit: n.Groups.RemoveAll(g => d.Groups?.Any(q => AdTree.Key(q) == g) == true); break;
                case AdOps.Leave:
                    o = Edit(o, d, t);
                    if (d.QuitAll)
                    {
                        note = "Entfernt aus: " + string.Join(", ", n.Groups.Skip(1).Select(g => draft.Find(g)?.Data.Name).OfType<string>());
                        n.Groups = [.. n.Groups.Take(1)];
                    }
                    if (d.Target is { Length: > 0 }) n.Parent = AdTree.Key(d.Target);
                    if (d.Note is { Length: > 0 }) o = o with { Text = d.Note };
                    break;
                case AdOps.Delete:
                    var all = new List<Draft.Node> { n };
                    for (var i = 0; i < all.Count; i++) all.AddRange(draft.Nodes.Where(x => x.Parent == all[i].Data.Id));
                    draft.Nodes.RemoveAll(all.Contains);
                    deleted.AddRange(all);
                    break;
            }
            n.Data = o;
            done.Add(new(id, o.Name, Note: note));
        }
        return done;
    }

    private static AdObjectDto Edit(AdObjectDto o, AdChangeDto d, long t)
    {
        AdFlags Set(AdFlags flags, AdFlags flag, bool? on) => on is { } v ? v ? flags | flag : flags & ~flag : flags;
        var flags = Set(Set(Set(Set(o.Flags, AdFlags.Disabled, !d.Enabled), AdFlags.MustChange, d.MustChange), AdFlags.NeverExpires, d.NeverExpires), AdFlags.Distribution, d.Distribution);
        if (d.Unlock == true) flags &= ~AdFlags.Locked;
        string? Field(string name, string? now) => d.Fields?.FirstOrDefault(f => f.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } f ? f.Value.FirstOrDefault() : now;
        return o with
        {
            Flags = flags, LockedAt = d.Unlock == true ? 0 : o.LockedAt, Sam = d.Sam ?? o.Sam, Upn = d.Upn ?? o.Upn, Scope = d.Scope ?? o.Scope, Display = Field("displayName", o.Display), Text = Field("description", o.Text), Mail = Field("mail", o.Mail), Department = Field("department", o.Department),
            Ends = d.Expires is null ? o.Ends : DateOnly.TryParse(d.Expires, CultureInfo.InvariantCulture, out var day) ? new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds() : 0, PasswordEnds = d.NeverExpires == true ? 0 : o.PasswordEnds,
        };
    }
}
