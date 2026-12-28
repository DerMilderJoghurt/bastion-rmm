using System.Text.Json;
using Bastion.Agent.ActiveDirectory;
using Bastion.Server.ActiveDirectory;
using Bastion.Server.Agents;
using Bastion.Server.Demo;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Active Directory: Verzeichnis, Konten, Änderungen (ab 0.103.0).</summary>
public class DirectoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
    private const string Root = "DC=firma,DC=example";
    private static long Ago(double days) => Now.AddDays(-days).ToUnixTimeSeconds();
    private static string Id(int n) => new Guid(n, 0, 0, new byte[8]).ToString("N");
    private static readonly IReadOnlyDictionary<string, AdDevice> NoDevices = new Dictionary<string, AdDevice>();
    private static Dictionary<string, AdDevice> Devices(params string[] names) => names.ToDictionary(n => n, n => new AdDevice(Guid.NewGuid(), n, n, true, []), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 0 Domäne · 1 Gruppen · 2 Domänen-Admins · 3 Technik (in 2, im Kreis mit 4) · 4 Kreis · 5 Drucken · 6 Büro · 7 Finn (über 3 Admin) · 8 Ida · 9 PC-01 · 10 Keller · 11 PC-02
    /// </summary>
    private static AdObjectsDto Small() => new(Root,
    [
        new(Id(1), AdObjectKinds.Domain, -1, "firma.example"),
        new(Id(2), AdObjectKinds.Unit, 0, "Gruppen"),
        new(Id(3), AdObjectKinds.Group, 1, "Domänen-Admins", Flags: AdFlags.Admin | AdFlags.System, Rid: 512, Scope: "global"),
        new(Id(4), AdObjectKinds.Group, 1, "Technik", Flags: AdFlags.Admin, Rid: 1201, Groups: [2, 4], Scope: "global"),
        new(Id(5), AdObjectKinds.Group, 1, "Kreis", Flags: AdFlags.Admin, Rid: 1202, Groups: [3], Scope: "global"),
        new(Id(6), AdObjectKinds.Group, 1, "Drucken", Rid: 1203, Scope: "global"),
        new(Id(7), AdObjectKinds.Unit, 0, "Büro"),
        new(Id(8), AdObjectKinds.User, 6, "Muster, Finn", "f.muster", Flags: AdFlags.Admin, Rid: 1301, Groups: [3], LastLogon: Ago(1), PasswordSet: Ago(10), PasswordEnds: Ago(-60)),
        new(Id(9), AdObjectKinds.User, 6, "Ida Beispiel", "i.beispiel", Rid: 1302, Groups: [5], LastLogon: Ago(1), PasswordSet: Ago(10), PasswordEnds: Ago(-60)),
        new(Id(10), AdObjectKinds.Computer, 6, "PC-01", "PC-01$", Rid: 1401, LastLogon: Ago(2)),
        new(Id(11), AdObjectKinds.Unit, 6, "Keller"),
        new(Id(12), AdObjectKinds.Computer, 10, "PC-02", "PC-02$", Rid: 1402, LastLogon: Ago(400)),
    ], 12);
    private static AdTree With(int i, Func<AdObjectDto, AdObjectDto> change) { var d = Small(); return new(d with { Items = [.. d.Items.Select((o, x) => x == i ? change(o) : o)] }); }

    // ---- Baum ----
    [Fact]
    public void The_tree_knows_paths_names_and_what_lies_below()
    {
        var t = new AdTree(Small());
        Assert.Equal(7, t.Find(Id(8)));
        Assert.Equal(7, t.Find(new Guid(8, 0, 0, new byte[8]).ToString().ToUpperInvariant()));
        Assert.Equal(-1, t.Find("gibt es nicht"));
        Assert.Equal(7, t.FindSam(@"FIRMA\F.Muster"));
        Assert.Equal(9, t.FindComputer("pc-01.firma.example"));
        Assert.Equal(-1, t.FindComputer(""));
        Assert.Equal("firma.example/Büro/Keller/PC-02", t.Path(11));
        Assert.Equal(10, t.FindFolder("firma.example/Büro/Keller"));
        // Das Komma im Namen gehört maskiert, sonst zeigt der Weg woanders hin.
        Assert.Equal(@"CN=Muster\, Finn,OU=Büro,DC=firma,DC=example", t.Dn(7));
        Assert.Equal(Root, t.Dn(0));
        Assert.Equal([7, 8, 9, 10, 11], t.Below(6));
        Assert.Equal([11], t.Below(10));
        Assert.True(t.IsBelow(11, 6)); Assert.False(t.IsBelow(5, 6));
    }

    [Fact]
    public void Groups_may_contain_each_other_in_a_circle()
    {
        var t = new AdTree(Small());
        Assert.Equal([2, 3, 4], t.GroupsOf(7).Order());
        Assert.Contains(7, t.MembersOf(2));
        Assert.Equal([8], t.Members(5));
    }

    [Fact]
    public void Admins_are_found_through_nested_groups_and_inside_folders()
    {
        var t = new AdTree(Small());
        Assert.Equal("Domänen-Admins", t.AdminBy(7));
        Assert.Null(t.AdminBy(8));
        Assert.Equal("Muster, Finn", t.AdminBy(6));
        Assert.Null(t.AdminBy(10));
    }

    [Fact]
    public void Broken_trees_are_refused()
    {
        var d = Small();
        Assert.True(AdTree.Sound(d));
        Assert.False(AdTree.Sound(d with { Items = [] }));
        Assert.False(AdTree.Sound(d with { BaseDn = "" }));
        AdObjectsDto Change(int i, Func<AdObjectDto, AdObjectDto> f) => d with { Items = [.. d.Items.Select((o, x) => x == i ? f(o) : o)] };
        Assert.False(AdTree.Sound(Change(8, o => o with { Groups = [99] })));
        Assert.False(AdTree.Sound(Change(8, o => o with { Parent = 50 })));
        // Hinter einem anderen Ordner statt am Stück: „alles darunter“ würde dann zu viel oder zu wenig treffen.
        Assert.False(AdTree.Sound(Change(11, o => o with { Parent = 1 })));
        Assert.False(AdTree.Sound(Change(3, o => o with { Name = null! })));
    }

    [Theory]
    [InlineData("Muster, Finn")] [InlineData("#1 \"Büro\"")] [InlineData(" Rand ")] [InlineData(@"a\b=c;d<e>+f")]
    public void Names_survive_the_way_into_the_directory_and_back(string name)
    {
        var dn = $"CN={DistinguishedName.Escape(name)},OU=Büro,{Root}";
        Assert.Equal(name, DistinguishedName.Value(DistinguishedName.Split(dn)[0]));
        Assert.Equal("OU=Büro," + Root, DistinguishedName.Parent(dn));
        Assert.Equal("firma.example/Büro/" + name, DistinguishedName.Path(dn));
    }

    // ---- Vom Domänencontroller ----
    private static string Line(string dn, string cls, params (string Name, string Value)[] more)
    {
        var f = AdScripts.ObjectProperties.Select(_ => "").ToArray();
        void Set(string n, string v) => f[Array.IndexOf(AdScripts.ObjectProperties, n)] = v;
        Set("objectguid", Convert.ToBase64String(Guid.NewGuid().ToByteArray())); Set("distinguishedname", dn); Set("objectclass", cls.Replace(' ', AdScripts.ValueSeparator)); Set("name", DistinguishedName.Value(DistinguishedName.Split(dn)[0]));
        foreach (var (n, v) in more) Set(n, v);
        return "O\t" + string.Join('\t', f);
    }
    private static string Sid(uint rid) => Convert.ToBase64String([1, 5, 0, 0, 0, 0, 0, 5, .. BitConverter.GetBytes(21u), .. BitConverter.GetBytes(1u), .. BitConverter.GetBytes(2u), .. BitConverter.GetBytes(3u), .. BitConverter.GetBytes(rid)]);
    private static string File(double daysAgo) => Now.AddDays(-daysAgo).ToFileTime().ToString();

    [Fact]
    public void The_agent_builds_the_tree_from_the_lines_of_the_server()
    {
        var built = AdObjectList.Build(
        [
            "R\t" + Root, "T\t7",
            // Ein Kind kann vor seinem Ordner kommen.
            Line("CN=Muster\\, Finn,OU=Büro," + Root, "top person user", ("samaccountname", "f.muster"), ("objectsid", Sid(1301)), ("useraccountcontrol", "512"), ("primarygroupid", "513"), ("memberof", $"CN=Technik,OU=Büro,{Root}"),
                ("msds-user-account-control-computed", "16"), ("lockouttime", File(0.5)), ("pwdlastset", File(5)), ("description", "Mit\0Null"), ("accountexpires", "9223372036854775807")),
            Line(Root, "top domain domainDNS", ("gplink", "[LDAP://cn={31B2F340-016D-11D2-945F-00C04FB984F9},cn=policies,cn=system,DC=firma,DC=example;0][LDAP://cn={AAAAAAAA-016D-11D2-945F-00C04FB984F9},cn=policies;3]")),
            Line("OU=Büro," + Root, "top organizationalUnit", ("gpoptions", "1")),
            Line("CN=Technik,OU=Büro," + Root, "top group", ("samaccountname", "Technik"), ("objectsid", Sid(1201)), ("grouptype", "-2147483646"), ("memberof", $"CN=Domänen-Admins,OU=Büro,{Root}")),
            Line("CN=Domänen-Admins,OU=Büro," + Root, "top group", ("samaccountname", "Domänen-Admins"), ("objectsid", Sid(512)), ("grouptype", "-2147483646")),
            Line("CN=Domänen-Benutzer,OU=Büro," + Root, "top group", ("samaccountname", "Domänen-Benutzer"), ("objectsid", Sid(513)), ("grouptype", "-2147483646")),
            Line("CN=PC-01,OU=Büro," + Root, "top person user computer", ("samaccountname", "PC-01$"), ("objectsid", Sid(1401)), ("useraccountcontrol", "4096")),
            Line("CN=Policies,CN=System," + Root, "top container"),
            $"K\tCN=2026-01-01,CN=PC-01,OU=Büro,{Root}",
            "O\tkaputt",
        ], Now)!;
        Assert.True(AdTree.Sound(built));
        var t = new AdTree(built);
        Assert.Equal("firma.example", t[0].Name);
        // Nummer 1 gilt am stärksten und steht im Attribut zuletzt. 3 = aus und erzwungen.
        Assert.Equal([("aaaaaaaa-016d-11d2-945f-00c04fb984f9", false, true), ("31b2f340-016d-11d2-945f-00c04fb984f9", true, false)], t[0].Links!.Select(l => (l.Id, l.Enabled, l.Enforced)));
        var finn = t[t.FindSam("f.muster")];
        Assert.Equal("Muster, Finn", finn.Name);
        Assert.True(finn.Is(AdFlags.Locked)); Assert.True(finn.Is(AdFlags.Admin)); Assert.False(finn.Is(AdFlags.Disabled));
        Assert.True(finn.LockedAt > 0);
        Assert.Equal(0, finn.Ends);
        Assert.DoesNotContain('\0', finn.Text!);
        Assert.Equal(["Domänen-Benutzer", "Technik"], finn.Groups!.Select(g => t[g].Name));
        Assert.True(t[t.FindFolder("firma.example/Büro")].Is(AdFlags.BlocksPolicies));
        Assert.True(t[t.FindComputer("PC-01")].Is(AdFlags.BitLocker));
        Assert.DoesNotContain(built.Items, o => o.Name == "Policies");
        Assert.Null(AdObjectList.Build(["T\t5"], Now));
    }

    [Fact]
    public void Old_passwords_without_aes_keys_are_marked()
    {
        // Gruppe 521 gibt es, seit die Domäne AES kann.
        var built = AdObjectList.Build(["R\t" + Root, Line(Root, "domainDNS"), Line("CN=Leser," + Root, "group", ("objectsid", Sid(521)), ("whencreated", File(1000))),
            Line("CN=alt," + Root, "user", ("samaccountname", "alt"), ("useraccountcontrol", "512"), ("pwdlastset", File(2000))),
            Line("CN=neu," + Root, "user", ("samaccountname", "neu"), ("useraccountcontrol", "512"), ("pwdlastset", File(20))),
            Line("CN=rc4," + Root, "user", ("samaccountname", "rc4"), ("useraccountcontrol", "512"), ("pwdlastset", File(20)), ("msds-supportedencryptiontypes", "4"))], Now)!;
        Assert.Equal(["alt", "rc4"], built.Items.Where(o => o.Is(AdFlags.NoAes)).Select(o => o.Name).Order());
    }

    [Theory]
    [InlineData("0", 0)] [InlineData("9223372036854775807", 0)] [InlineData("", 0)] [InlineData("116444736010000000", 1)] [InlineData("-1", 0)]
    public void Windows_times_become_seconds(string raw, long expected) => Assert.Equal(expected, AdObjectList.FileTime(raw));

    [Theory]
    [InlineData("MSOL_0a1b2c3d4e5f", true)] [InlineData("AAD_0a1b2c3d4e5f", true)] [InlineData("ADToAADSyncServiceAccount$", true)] [InlineData("MSOL_muster", false)] [InlineData("a.beispiel", false)]
    public void Accounts_of_entra_connect_count_as_admins(string sam, bool expected) => Assert.Equal(expected, AdObjectList.SyncAccount().IsMatch(sam));

    [Theory]
    [InlineData("ms-Mcs-AdmPwd")] [InlineData("msLAPS-Password")] [InlineData("msLAPS-EncryptedPassword")] [InlineData("msFVE-RecoveryPassword")] [InlineData("msDS-ManagedPassword")] [InlineData("unicodePwd")]
    [InlineData("userPassword")] [InlineData("supplementalCredentials")] [InlineData("ntPwdHistory")] [InlineData("trustAuthIncoming")] [InlineData("msDS-KeyCredentialLink")]
    public void Secrets_never_leave_the_server(string name)
    {
        Assert.True(AdDetails.Secret(name));
        Assert.True(AdDetails.Locked(name));
        var a = Assert.Single(AdDetails.Build(new("1", "CN=x," + Root, "user", null, false, null, null, null, [new(name, "2.5.5.12", true, false, false, ["Birke-7-geheim"])])).Attributes);
        Assert.True(a.Secret); Assert.Empty(a.Values); Assert.False(a.Edit);
    }

    [Theory]
    [InlineData("description", false)] [InlineData("telephoneNumber", false)] [InlineData("extensionAttribute1", false)]
    [InlineData("userAccountControl", true)] [InlineData("sIDHistory", true)] [InlineData("SERVICEPRINCIPALNAME", true)] [InlineData("msDS-AllowedToActOnBehalfOfOtherIdentity", true)] [InlineData("nTSecurityDescriptor", true)]
    public void Attributes_that_would_grant_rights_stay_locked(string name, bool locked) => Assert.Equal(locked, AdDetails.Locked(name));

    // ---- Konten prüfen ----
    private static List<AdAccountRow> Check(AdTree t, AdBaseDto? domain = null, IReadOnlyDictionary<string, AdDevice>? devices = null) => AdViews.Accounts(t, domain, devices ?? NoDevices, 90, Now);

    [Fact]
    public void A_locked_account_names_the_device_with_the_wrong_password()
    {
        var t = With(8, o => o with { Flags = AdFlags.Locked, LockedAt = Ago(0.1) });
        var domain = Domain() with { Locks = [new("i.beispiel", "ALT", Now.AddDays(-9)), new("I.Beispiel", "PC-01", Now.AddHours(-2))] };
        var row = Check(t, domain, Devices("PC-01"))[0];
        Assert.Equal("Ida Beispiel", row.Row.Name);
        Assert.Equal("PC-01", row.From!.Name); Assert.True(row.From.Online);
        Assert.Equal("unlock", row.Do);
        // Ohne Agent bleibt der Name, ohne Eintrag im Protokoll steht der Grund da.
        Assert.Equal(Guid.Empty, Check(t, domain)[0].From!.Id);
        Assert.Null(Check(t)[0].From);
        Assert.Contains("Protokoll", Check(t)[0].Advice);
    }

    [Theory]
    [InlineData("expired", 5, 0, 1, AdFlags.None, "password")]
    [InlineData("ended", 0, 5, 1, AdFlags.None, "disable")]
    [InlineData("soon", -3, 0, 1, AdFlags.None, "password")]
    [InlineData("stale", -60, 0, 200, AdFlags.None, "disable")]
    [InlineData("nopass", -60, 0, 1, AdFlags.NoPassword, "password")]
    [InlineData("aes", -60, 0, 1, AdFlags.NoAes, "password")]
    [InlineData("never", -60, 0, 1, AdFlags.NeverExpires, null)]
    public void Every_kind_of_trouble_is_found(string key, double passwordEnded, double accountEnded, double lastLogon, AdFlags flags, string? button)
    {
        var t = With(8, o => o with { PasswordEnds = Ago(passwordEnded), Ends = accountEnded > 0 ? Ago(accountEnded) : 0, LastLogon = Ago(lastLogon), Flags = flags });
        var row = Check(t).Single(r => r.Row.Name == "Ida Beispiel");
        Assert.Equal([key], row.Why.Select(w => w.Key));
        Assert.Equal(button, row.Do);
        // Bei einem deaktivierten Konto ist das alles nicht mehr wichtig.
        Assert.DoesNotContain(Check(With(8, o => o with { PasswordEnds = Ago(passwordEnded), LastLogon = Ago(lastLogon), Flags = flags | AdFlags.Disabled })), r => r.Row.Name == "Ida Beispiel");
    }

    [Fact]
    public void Healthy_accounts_do_not_show_up_and_old_computers_do()
    {
        var rows = Check(new AdTree(Small()));
        Assert.DoesNotContain(rows, r => r.Row.Name is "Ida Beispiel" or "PC-01");
        Assert.Equal("delete", rows.Single(r => r.Row.Name == "PC-02").Do);
        // krbtgt ist immer deaktiviert und gehört so.
        Assert.DoesNotContain(Check(With(8, o => o with { Rid = 502, Flags = AdFlags.Disabled | AdFlags.NoAes })), r => r.Row.Name == "Ida Beispiel");
    }

    [Fact]
    public void Computers_without_agent_are_only_counted_while_they_are_in_use()
    {
        var t = new AdTree(Small());
        Assert.Equal([9], AdViews.Query(t, "noagent", NoDevices, Now));
        Assert.Empty(AdViews.Query(t, "noagent", Devices("pc-01"), Now));
    }

    [Fact]
    public void Search_needs_every_word()
    {
        var t = new AdTree(Small());
        Assert.True(AdViews.Matches(t, 7, AdViews.Words("  FINN muster ")));
        Assert.False(AdViews.Matches(t, 7, AdViews.Words("finn beispiel")));
    }

    // ---- Übersicht ----
    private static AdBaseDto Domain() => new("firma.example", "FIRMA", Root, "firma.example", "dc01.firma.example", null, 7, 7,
        [new("dc01.firma.example", null, null, true, false, true), new("dc02.firma.example", null, null, true, false, true)], AdRoles.All.ToDictionary(r => r, _ => "dc01.firma.example"), true, 180, 180, Now.AddDays(-30), [],
        [new("", "Regel der Domäne", 12, true, 90, 1, 24, 5, 15, 15)], new Dictionary<string, string> { ["DNS-Server"] = "Running" }, []);
    private static List<AdIssue> Issues(AdBaseDto? b, AdReplicationDto? r = null, AdTree? t = null) => AdViews.Issues(new(b, t, r, null, null, new Dictionary<string, DateTimeOffset>()), NoDevices, Now);

    [Fact]
    public void A_healthy_domain_has_no_issues() => Assert.Empty(Issues(Domain(), new([new("dc02.firma.example", "dc01.firma.example", "domain", Now, Now, 0, 0)])));

    [Fact]
    public void Broken_replication_says_who_and_since_when()
    {
        var issue = Issues(Domain(), new([new("dc02.firma.example", "dc01.firma.example", "domain", Now.AddDays(-4), Now, 1256, 9), new("dc02.firma.example", "dc01.firma.example", "schema", Now.AddDays(-4), Now, 1722, 9)]))[0];
        Assert.Equal("bad", issue.Tone);
        Assert.Contains("DC02", issue.Title); Assert.Contains("4 Tagen", issue.Title);
        // 1256 heißt nur „siehe andere Meldung“, der wahre Grund geht vor.
        Assert.Contains("1722", issue.Text);
    }

    [Fact]
    public void The_domain_itself_is_checked_too()
    {
        var all = Issues(Domain() with { Bin = false, KrbtgtChanged = Now.AddDays(-400), Services = new Dictionary<string, string> { ["DNS-Server"] = "Stopped" }, Controllers = [new("dc01.firma.example", null, null, true, false, false)] });
        Assert.Contains(all, i => i.Title.Contains("DNS-Server"));
        Assert.Contains(all, i => i.Title == "Der Papierkorb ist aus");
        Assert.Contains(all, i => i.Title.Contains("krbtgt") && i.Help!.Count > 3);
        Assert.Contains(all, i => i.Title.Contains("antwortet nicht") && i.Text.Contains("PDC-Emulator"));
        Assert.Contains(all, i => i.Title == "Es gibt nur einen Domänencontroller");
        // Das Schlimmste steht oben.
        Assert.Equal(all.OrderBy(i => i.Tone switch { "bad" => 0, "warn" => 1, _ => 2 }), all);
    }

    [Fact]
    public void The_password_rule_with_the_lowest_rank_wins_and_a_direct_one_beats_groups()
    {
        AdPasswordRuleDto Rule(int n, int order, params string[] who) => new(new Guid(n, 0, 0, new byte[8]).ToString(), "Regel " + n, 14, true, 90, 1, 24, 5, 15, 15, order, who);
        AdWorld World(params AdPasswordRuleDto[] rules) => new(Domain() with { Rules = [.. Domain().Rules, .. rules] }, new AdTree(Small()), null, null, null, new Dictionary<string, DateTimeOffset>());
        Assert.Equal("Regel der Domäne", World(Rule(50, 1, Id(3))).RuleFor(8)!.Name);
        Assert.Equal("Regel 51", World(Rule(50, 20, Id(6)), Rule(51, 10, Id(6))).RuleFor(8)!.Name);
        Assert.Equal("Regel 50", World(Rule(50, 20, Id(9)), Rule(51, 10, Id(6))).RuleFor(8)!.Name);
        // Über mehrere Gruppen hinweg.
        Assert.Equal("Regel 50", World(Rule(50, 20, Id(3))).RuleFor(7)!.Name);
    }

    // ---- Ändern ----
    [Fact]
    public void Admin_accounts_need_the_extra_permission()
    {
        var t = new AdTree(Small());
        Assert.Contains("Domänen-Admins", AdChanges.Guarded(t, AdOps.Password, [Id(8)], new()));
        Assert.Null(AdChanges.Guarded(t, AdOps.Password, [Id(9)], new()));
        // Einer unter vielen reicht, auch in einem Ordner.
        Assert.NotNull(AdChanges.Guarded(t, AdOps.Disable, [Id(9), Id(8)], new()));
        Assert.NotNull(AdChanges.Guarded(t, AdOps.Delete, [Id(7)], new()));
        // Einen Admin in eine harmlose Gruppe geht, jemanden in eine mächtige nicht.
        Assert.Null(AdChanges.Guarded(t, AdOps.Join, [Id(8)], new(Groups: [Id(6)])));
        Assert.NotNull(AdChanges.Guarded(t, AdOps.Join, [Id(9)], new(Groups: [Id(5)])));
        Assert.NotNull(AdChanges.Guarded(t, AdOps.Create, [], new(Groups: [Id(3)])));
    }

    [Fact]
    public void Every_change_has_a_permission_and_a_script()
    {
        var ops = typeof(AdOps).GetFields().Where(f => f.IsLiteral && f.FieldType == typeof(string) && !f.Name.StartsWith("Need", StringComparison.Ordinal)).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Equal(ops.Order(), AdOps.Need.Keys.Order());
        Assert.All(ops, op =>
        {
            Assert.True(FinerPermissionTests.Asks(AdChanges.Permission(op)), op);
            Assert.False(string.IsNullOrEmpty(AdChangeScripts.For(op)), op);
        });
        Assert.Null(AdChangeScripts.For("quatsch"));
    }

    [Fact]
    public void The_activity_feed_names_people_but_never_new_values()
    {
        var t = new AdTree(Small());
        var text = AdChanges.Describe(t, AdOps.Edit, [Id(9)], new(Fields: new Dictionary<string, IReadOnlyList<string>> { ["info"] = ["Birke-7-geheim"] }, Groups: [Id(6)], Unlock: true), null);
        Assert.Equal("Ida Beispiel: info, entsperrt, neu in Drucken", text);
        Assert.Equal("Ida Beispiel nach „Keller“", AdChanges.Describe(t, AdOps.Move, [Id(9)], new(Target: Id(11)), null));
        Assert.True(AdChanges.Describe(t, AdOps.Disable, [.. Enumerable.Repeat(Id(9), 400)], new(), null).Length < 1000);
        Assert.Contains("und 390 weitere", AdChanges.Describe(t, AdOps.Disable, [.. Enumerable.Repeat(Id(9), 400)], new(), null));
        Assert.Contains("unbekannt", AdChanges.Describe(null, AdOps.Disable, [Id(9)], new(), null));
    }

    private static string? Wrong(string op, AdChangeDto d) => AdChangeCheck.Wrong(op, d);

    [Fact]
    public void Incomplete_or_wrong_changes_are_refused_in_plain_words()
    {
        var ok = new AdChangeDto(AdObjectKinds.User, Id(7), "Neu Person", Sam: "n.person", Upn: "n.person@firma.example");
        Assert.Null(Wrong(AdOps.Create, ok));
        Assert.Equal("Der Ordner fehlt.", Wrong(AdOps.Create, ok with { Target = null }));
        Assert.NotNull(Wrong(AdOps.Create, ok with { Name = " " }));
        Assert.NotNull(Wrong(AdOps.Create, ok with { Name = "a\nb" }));
        Assert.NotNull(Wrong(AdOps.Create, ok with { Kind = "gpo" }));
        Assert.NotNull(Wrong(AdOps.Create, ok with { Sam = new string('a', 21) }));
        Assert.NotNull(Wrong(AdOps.Create, ok with { Sam = "a;b" }));
        Assert.NotNull(Wrong(AdOps.Create, ok with { Upn = "ohne-at" }));
        Assert.NotNull(Wrong(AdOps.Create, new(AdObjectKinds.Computer, Id(7), "EIN-VIEL-ZU-LANGER-NAME", Sam: "x$")));
        Assert.NotNull(Wrong(AdOps.Edit, new(Expires: "2026-02-30")));
        Assert.Null(Wrong(AdOps.Edit, new(Expires: "")));
        Assert.NotNull(Wrong(AdOps.Edit, new(Hours: "abc")));
        Assert.Null(Wrong(AdOps.Edit, new(Hours: Convert.ToBase64String(new byte[21]))));
        Assert.NotNull(Wrong(AdOps.Edit, new(Fields: new Dictionary<string, IReadOnlyList<string>> { ["a b"] = [] })));
        Assert.NotNull(Wrong(AdOps.Edit, new(Fields: new Dictionary<string, IReadOnlyList<string>> { ["info"] = null! })));
        Assert.NotNull(Wrong(AdOps.Edit, new(Members: ["x"])));
        Assert.NotNull(Wrong(AdOps.Join, new()));
        Assert.NotNull(Wrong(AdOps.Move, new()));
        Assert.NotNull(Wrong(AdOps.Roles, new(Roles: ["alles"])));
        Assert.Null(Wrong(AdOps.Roles, new(Roles: [AdRoles.Pdc])));
        Assert.NotNull(Wrong(AdOps.RuleSave, new()));
    }

    [Fact]
    public void Password_rules_keep_to_the_limits_of_windows()
    {
        var r = new AdPasswordRuleDto("new", "Admins", 14, true, 90, 1, 24, 5, 15, 15, 10);
        Assert.Null(AdRuleCheck.Wrong(r));
        Assert.NotNull(AdRuleCheck.Wrong(r with { Name = "" }));
        Assert.NotNull(AdRuleCheck.Wrong(r with { Order = null }));
        Assert.NotNull(AdRuleCheck.Wrong(r with { MinDays = 90 }));
        Assert.Null(AdRuleCheck.Wrong(r with { MinDays = 90, MaxDays = 0 }));
        Assert.NotNull(AdRuleCheck.Wrong(r with { LockMinutes = 5 }));
        Assert.Null(AdRuleCheck.Wrong(r with { LockMinutes = 0 }));
        Assert.Null(AdRuleCheck.Wrong(r with { Id = "", Name = "", Order = null }));
        Assert.NotNull(AdRuleCheck.Wrong(r with { Id = "abc" }));
    }

    [Fact]
    public void The_agent_checks_again_and_keeps_the_password_out_of_the_data()
    {
        Dictionary<string, string> Args(string op, string ids, string? data = null, string? password = null)
        {
            var a = new Dictionary<string, string> { ["op"] = op, ["ids"] = ids };
            if (data is not null) a["data"] = data;
            if (password is not null) a["password"] = password;
            return a;
        }
        Assert.Null(AdActions.Check(Args(AdOps.Password, Id(9), """{"mustChange":true}""", "Birke-7-geheim"), out var env));
        Assert.Equal("Birke-7-geheim", env["password"]);
        Assert.DoesNotContain("Birke", env["data"]);
        Assert.Equal("0", env["admin"]);
        Assert.NotNull(AdActions.Check(Args(AdOps.Password, Id(9)), out _));
        Assert.NotNull(AdActions.Check(Args(AdOps.Password, Id(9), password: "a\nb"), out _));
        Assert.NotNull(AdActions.Check(Args("quatsch", Id(9)), out _));
        Assert.NotNull(AdActions.Check(Args(AdOps.Disable, ""), out _));
        Assert.NotNull(AdActions.Check(Args(AdOps.Disable, "'; Remove-Item"), out _));
        Assert.NotNull(AdActions.Check(Args(AdOps.Disable, Id(9), "{kaputt"), out _));
        Assert.Contains("userAccountControl", AdActions.Check(Args(AdOps.Edit, Id(9), """{"fields":{"userAccountControl":["544"]}}"""), out _));
        Assert.NotNull(AdActions.Check(Args(AdOps.Rename, Id(8) + "," + Id(9), """{"name":"x"}"""), out _));
        Assert.NotNull(AdActions.Check(Args(AdOps.Disable, string.Join(',', Enumerable.Range(1, AdOps.MaxIds + 1).Select(Id))), out _));
    }

    [Fact]
    public void Answers_of_the_server_are_read_line_by_line()
    {
        var items = AdActions.Items("Warnung davor\r\n{\"id\":\"1\",\"name\":\"Ida\"}\r\n{kaputt\r\n{\"id\":\"2\",\"name\":\"Finn\",\"error\":\"ADMIN:Domänen-Admins\"}\r\n");
        Assert.Equal(2, items.Count);
        Assert.Null(items[0].Error);
        Assert.Contains("„Domänen-Admins“", items[1].Error);
    }

    // ---- Speichern ----
    [Fact]
    public void Snapshots_are_checked_before_they_are_stored()
    {
        var packed = Packed.Write(Small());
        Assert.NotNull(SnapshotStore.Normalize(AdKinds.Objects, packed));
        Assert.Null(SnapshotStore.Normalize(AdKinds.Objects, "kein Paket"));
        Assert.Null(SnapshotStore.Normalize(AdKinds.Objects, Packed.Write(Small() with { Items = [] })));
        // PostgreSQL lehnt Nullzeichen ab, dann fehlte der ganze Datensatz.
        var stored = SnapshotStore.Normalize(AdKinds.Base, JsonSerializer.Serialize(Domain() with { Netbios = "FIR\0MA" }, JsonSerializerOptions.Web))!;
        Assert.DoesNotContain("\\u0000", stored); Assert.Contains("FIRMA", stored);
        Assert.All(AdKinds.All, k => Assert.NotNull(AdKinds.Title(k)));
    }

    // ---- Demo ----
    public static TheoryData<string> Controllers => [.. DemoMachine.All().Where(m => m.Has("dc")).Select(m => m.Name)];

    [Theory, MemberData(nameof(Controllers))]
    public void The_demo_domains_fit_together(string name)
    {
        var m = DemoMachine.All().First(x => x.Name == name);
        var objects = DemoDirectory.Objects(m, Now);
        Assert.True(AdTree.Sound(objects));
        Assert.Equal(objects.Items.Count, objects.Items.Select(o => o.Id).Distinct().Count());
        var tree = new AdTree(objects);
        var policies = DemoDirectory.Policies(m, objects, Now);
        Assert.All(objects.Items.SelectMany(o => o.Links ?? []), l => Assert.Contains(policies.Items, p => p.Id == l.Id));
        Assert.All(policies.Items.SelectMany(p => p.Links).Where(l => !l.Site), l => Assert.True(tree.FindFolder(DistinguishedName.Path(l.Path)) >= 0, l.Path));
        foreach (var kind in objects.Items.Where(o => o.Kind == AdObjectKinds.User)) Assert.NotEmpty(AdViews.Marks(kind, Now));
    }

    [Fact]
    public void The_demo_plays_changes_and_brings_deleted_things_back()
    {
        var draft = DemoDirectory.Draft.From(Small());
        var bin = new List<DemoDirectory.Draft.Node>();
        List<AdChangedDto> Do(string op, string[] ids, AdChangeDto? d = null) => DemoDirectory.Change(draft, bin, op, ids, d ?? new(), Now);
        var made = Assert.Single(Do(AdOps.Create, [], new(AdObjectKinds.User, Id(7), "Neu Person", Sam: "n.person", Groups: [Id(6)])));
        Assert.Null(made.Error);
        Assert.NotNull(Assert.Single(Do(AdOps.Create, [], new(AdObjectKinds.User, Id(7), "Noch einer", Sam: "N.PERSON"))).Error);
        Do(AdOps.Move, [Id(9)], new(Target: Id(11)));
        Do(AdOps.Delete, [Id(11)]);
        Assert.True(AdTree.Sound(draft.Build()));
        Assert.Equal(-1, new AdTree(draft.Build()).Find(Id(9)));
        Assert.All(Do(AdOps.Restore, [Id(11), Id(9), Id(12)]), i => Assert.Null(i.Error));
        var t = new AdTree(draft.Build());
        Assert.Equal("firma.example/Büro/Keller/Ida Beispiel", t.Path(t.Find(Id(9))));
        Assert.NotNull(Assert.Single(Do(AdOps.Unlock, [Id(99)])).Error);
    }

    // ---- Eigenheiten von Windows PowerShell 5.1 (ab 0.108.0) ----

    /// <summary>So schreibt Windows PowerShell 5.1 Felder, deren Ausdruck gar nichts geliefert hat: als leeres Objekt statt als null.</summary>
    [Fact]
    public void Leere_Objekte_aus_Windows_PowerShell_gelten_als_nichts()
    {
        var policies = AdReader.Shape(AdKinds.Policies, """
            {"domain":"firma.example","items":[{"id":"{31B2F340-016D-11D2-945F-00C04FB984F9}","name":"Default Domain Policy","flags":0,"version":3,"files":3,"changed":"2026-12-01T08:00:00.0000000Z","created":{},"for":[{"sid":"S-1-5-11","name":"Authentifizierte Benutzer","deny":false}],"reads":true,"wmi":{},"query":{},"behind":[],"text":{}}],
             "places":[{"path":"DC=firma,DC=example","name":"firma","link":"[LDAP://cn={31B2F340-016D-11D2-945F-00C04FB984F9},cn=policies,cn=system,DC=firma,DC=example;0]","site":false}]}
            """);
        var policy = Assert.Single(JsonSerializer.Deserialize<AdPoliciesDto>(policies!, JsonSerializerOptions.Web)!.Items);
        Assert.Equal((null, null, null, null), (policy.Wmi, policy.WmiQuery, policy.Text, policy.Created));
        Assert.Equal("firma.example", Assert.Single(policy.Links).Name);

        // Ein einziger Domänencontroller hat keine Partner und keine Fehler.
        var replication = AdReader.Shape(AdKinds.Replication, """{"base":"DC=firma,DC=example","config":"CN=Configuration,DC=firma,DC=example","links":[],"error":{}}""");
        var read = JsonSerializer.Deserialize<AdReplicationDto>(replication!, JsonSerializerOptions.Web)!;
        Assert.Empty(read.Links);
        Assert.Null(read.Error);
    }

    [Fact]
    public void Eine_unlesbare_Antwort_nennt_im_Log_nur_die_Stelle()
    {
        const string json = """{"base":"DC=geheim,DC=example","links":[{"from":"DC01","to":"DC02","partition":{"x":"geheim"},"result":0,"failures":0}]}""";
        var ex = Assert.Throws<JsonException>(() => AdReader.Shape(AdKinds.Replication, json));
        var text = Bastion.Agent.Actions.PowerShellJson.Where(ex, json);
        Assert.Contains("$.links[0].partition", text);
        Assert.DoesNotContain("geheim", text);
    }

    [Fact]
    public void Jedes_if_in_einem_Feld_hat_ein_else()
    {
        foreach (var script in new[] { AdScripts.Base, AdScripts.Replication, AdScripts.Policies, AdScripts.Deleted, AdScripts.Detail, EntraConnect.State })
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(script, @"\w = \$\(if "))
            {
                var (depth, end) = (1, m.Index + m.Length);
                for (; depth > 0; end++) depth += script[end] switch { '(' => 1, ')' => -1, _ => 0 };
                Assert.Contains("} else {", script[m.Index..end]);
            }
    }
}
