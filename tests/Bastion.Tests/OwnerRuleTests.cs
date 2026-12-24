using Bastion.Agent.Actions;
using Bastion.Server.AdminPasswords;
using Bastion.Server.Data;
using Bastion.Server.LocalGroups;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Eigenes Admin-Konto und lokale Gruppen ab 0.70.1: Hier entscheidet sich, wer am Gerät noch Administrator ist.</summary>
public class OwnerRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    // ---------- Eigenes Konto ----------

    [Theory]
    [InlineData("it-support", true)]
    [InlineData("Wartung_2", true)]
    [InlineData("Administrator", false)]
    [InlineData("root", false)]
    [InlineData("2service", false)]
    [InlineData("mit leer", false)]
    [InlineData("zu-lang-fuer-windows1", false)]
    [InlineData("name\n", false)]
    [InlineData(null, false)]
    public void Kontoname_geht_auf_allen_Systemen(string? name, bool ok) => Assert.Equal(ok, AdminAccountStates.IsOwnName(name));

    [Fact]
    public void Eigenes_Konto_wird_nur_sicher_wiedererkannt()
    {
        OwnAccount.Local old = new("bastion-admin", "S-1"), other = new("it-support", "S-2");
        // Über die Kennung, auch wenn es umbenannt wurde.
        Assert.Equal((old, false), OwnAccount.Pick([old], "it-support", "S-1", null, true));
        // Der Wunschname gehört schon jemand anderem.
        Assert.Equal((old, true), OwnAccount.Pick([old, other], "it-support", "S-1", null, true));
        // Ein fremdes Konto mit dem Wunschnamen übernimmt Bastion nicht, sein eigenes (mit Beschreibung) schon.
        Assert.Equal(((OwnAccount.Local?)null, true), OwnAccount.Pick([other], "it-support", null, null, true));
        Assert.Equal((other with { Marked = true }, false), OwnAccount.Pick([other with { Marked = true }], "it-support", null, null, true));
        // Unter Linux kann eine Benutzernummer neu vergeben sein, und root ist nie das eigene Konto.
        Assert.Null(OwnAccount.Pick([new("fremd", "1005")], "it-support", "1005", "bastion-admin", false).Mine);
        Assert.Null(OwnAccount.Pick([new("bastion-admin", "0")], "bastion-admin", null, null, false).Mine);
    }

    [Fact]
    public void Konto_oeffnet_nur_auf_Zeit_oder_ohne_Verbindung()
    {
        var own = new OwnAccountState("it-support", "S-1", OnDemand: true, OfflineMinutes: 15);
        Assert.Equal((false, false), AdminAccountKeeper.Decide(own, Now, TimeSpan.FromMinutes(14)));
        Assert.Equal((true, true), AdminAccountKeeper.Decide(own, Now, TimeSpan.FromMinutes(15)));
        Assert.Equal((true, false), AdminAccountKeeper.Decide(own with { OpenUntil = Now.AddMinutes(5) }, Now, TimeSpan.Zero));
        Assert.Equal((false, false), AdminAccountKeeper.Decide(own with { OpenUntil = Now }, Now, TimeSpan.Zero));
        // Verstellte Uhr: Das Ende liegt Jahre weg.
        Assert.Equal((false, false), AdminAccountKeeper.Decide(own with { OpenUntil = Now.AddYears(3) }, Now, TimeSpan.Zero));
        Assert.Equal((false, false), AdminAccountKeeper.Decide(own with { OfflineMinutes = 0 }, Now, TimeSpan.FromDays(9)));
        Assert.Equal((true, false), AdminAccountKeeper.Decide(new("it-support", "S-1"), Now, TimeSpan.Zero));
    }

    [Fact]
    public void Sofort_wechselt_wenn_das_Fenster_zu_ist()
    {
        var rule = new PasswordRule { Hours = PasswordRule.AtOnce };
        var current = new AdminPasswordEntity { CreatedUtc = Now.AddDays(-1) };
        DateTimeOffset? After(AdminAccountEntity a, PasswordRule? r = null) => AdminPasswordService.AfterView(a, r ?? rule, current);
        Assert.Null(After(new()));
        Assert.Null(After(new() { ViewedUtc = Now.AddDays(-2) }));
        Assert.Null(After(new() { ViewedUtc = Now }, new() { Hours = 0 }));
        Assert.Equal(Now.AddHours(4), After(new() { ViewedUtc = Now }, new() { Hours = 4 }));
        Assert.Equal(Now.AddMinutes(15), After(new() { ViewedUtc = Now }));
        Assert.Equal(Now.AddMinutes(2), After(new() { ViewedUtc = Now, HeldUntilUtc = Now.AddMinutes(2) }));
        Assert.Equal(Now.AddHours(8), After(new() { ViewedUtc = Now, HeldUntilUtc = Now.AddDays(3) }));
        // Solange das Konto freigegeben ist, gilt auch das Kennwort.
        Assert.Equal(Now.AddHours(1), After(new() { ViewedUtc = Now, HeldUntilUtc = Now.AddMinutes(2), OpenUntilUtc = Now.AddHours(1) }));
    }

    [Fact]
    public void Kennwort_steht_nie_in_einer_Fehlermeldung()
    {
        const string password = "Abcd-Efgh-2345-Jkmn";
        Assert.Equal("Fehler bei •••.", AdminAccountActions.Redact($"Fehler bei {password}.", password, null));
        Assert.DoesNotContain("Efgh", AdminAccountActions.Redact("Fehler bei Abcd-Ef\r\ngh-2345", password));
        Assert.Equal("Zugriff verweigert.", AdminAccountActions.Redact("Zugriff verweigert.", password));
        Assert.Null(AdminAccountActions.Redact(null, password));
    }

    // ---------- Lokale Gruppen ----------

    private const string Machine = "S-1-5-21-1-2-3-", Domain = "S-1-5-21-7-8-9-";
    private static readonly GroupMemberDto BuiltIn = new(Machine + "500", @"PC-01\Administrator", "user", GroupSources.Local, false), Erika = new(Machine + "1001", @"PC-01\erika", "user", GroupSources.Local),
        Mine = new(Machine + "1005", @"PC-01\it-support", "user", GroupSources.Local, false), Admins = new(Domain + "512", @"FIRMA\Domänen-Admins", "group", GroupSources.Domain), Lost = new(Domain + "1200", null, "user", GroupSources.Unknown);
    private static LocalGroupDto Group(params GroupMemberDto[] members) => new(GroupPolicy.Admins, "Administratoren", members);
    private static string[] Verdicts(IReadOnlyList<GroupStep> steps) => [.. steps.Select(s => s.Verdict)];

    [Fact]
    public void Wer_bleibt_und_wer_geht()
    {
        var steps = GroupPolicy.Plan(Group(BuiltIn, Erika, Mine, Admins, Lost), [], "it-support", null);
        Assert.Equal([GroupVerdicts.Protected, GroupVerdicts.Extra, GroupVerdicts.Protected, GroupVerdicts.Protected, GroupVerdicts.Unknown], Verdicts(steps));
        Assert.Equal([GroupVerdicts.Allowed], Verdicts(GroupPolicy.Plan(Group(Erika), [new(@".\ERIKA")], null, null)));
        // Ein gleichnamiges Konto der Domäne ist nicht das lokale.
        Assert.Contains(GroupVerdicts.Missing, Verdicts(GroupPolicy.Plan(Group(BuiltIn, Mine, Erika with { Sid = Domain + "1300", Source = GroupSources.Domain, Name = @"FIRMA\erika" }), [new(@".\erika")], "it-support", null)));
    }

    [Fact]
    public void Der_letzte_nutzbare_Administrator_bleibt()
    {
        // Der eingebaute Administrator ist abgeschaltet und rettet niemanden.
        Assert.Equal([GroupVerdicts.Protected, GroupVerdicts.Last], Verdicts(GroupPolicy.Plan(Group(BuiltIn, Erika), [], null, null)));
        // Ein erlaubtes Konto, das es am Gerät nicht gibt, zählt nicht.
        Assert.Equal([GroupVerdicts.Last, GroupVerdicts.Absent], Verdicts(GroupPolicy.Plan(Group(Erika), [new(@".\niemand")], null, null, _ => null)));
        Assert.Equal([GroupVerdicts.Extra, GroupVerdicts.Missing], Verdicts(GroupPolicy.Plan(Group(Erika), [new(@".\it-support")], null, null, _ => Mine with { Enabled = true })));
    }

    [Fact]
    public void Jeder_wird_nie_Administrator()
    {
        var steps = GroupPolicy.Plan(Group(Admins), [new("Jeder", "S-1-1-0")], null, null, e => new(e.Sid!, "Jeder", "group", GroupSources.System));
        Assert.Equal(GroupVerdicts.Absent, steps[^1].Verdict);
    }

    private sealed class Store(params GroupMemberDto[] members) : IGroupStore
    {
        public readonly List<GroupMemberDto> Members = [.. members];
        public readonly List<string> Log = [];
        public string? AddError;
        public bool DomainController { get; init; }
        public IReadOnlyList<LocalGroupDto> Read() => [Group([.. Members])];
        public GroupMemberDto? Resolve(GroupEntry entry) => new[] { Erika, Mine with { Enabled = true } }.FirstOrDefault(m => GroupPolicy.Matches(entry, m));
        public string? Create(string name, string comment) => throw new NotSupportedException();
        public string? Edit(string oldName, string name, string comment) => throw new NotSupportedException();
        public string? Delete(string name) => throw new NotSupportedException();
        public string? Change(string group, string sid, bool add)
        {
            Log.Add((add ? "+" : "-") + sid);
            if (add && AddError is not null) return AddError;
            if (add) Members.Add(new[] { Erika, Mine with { Enabled = true } }.First(m => m.Sid == sid)); else Members.RemoveAll(m => m.Sid == sid);
            return null;
        }
    }

    private static readonly LocalGroupActions Actions = new(null!, NullLogger<LocalGroupActions>.Instance);
    private static readonly GroupOrder Order = new([new(GroupPolicy.Admins, [new(@".\it-support")])]);

    [Fact]
    public void Erst_aufnehmen_dann_entfernen()
    {
        var store = new Store(BuiltIn, Erika);
        var reply = Actions.Run(store, Order, true, null);
        Assert.Equal(["+" + Mine.Sid, "-" + Erika.Sid], store.Log);
        Assert.Equal(2, reply.Steps!.Count(s => s.Done));
        Assert.DoesNotContain(reply.Groups![0].Members, m => m.Sid == Erika.Sid);
    }

    [Fact]
    public void Schlaegt_das_Aufnehmen_fehl_bleibt_der_letzte_Administrator()
    {
        var store = new Store(BuiltIn, Erika) { AddError = "Zugriff verweigert" };
        var reply = Actions.Run(store, Order, true, null);
        Assert.Equal(["+" + Mine.Sid], store.Log);
        Assert.Contains(reply.Steps!, s => s.Verdict == GroupVerdicts.Last && s.Sid == Erika.Sid);
        Assert.Single(reply.Steps!, s => s.Sid == Mine.Sid && s.Error is not null);
    }

    [Fact]
    public void Einzelne_Mitglieder_aufnehmen_und_entfernen()
    {
        var store = new Store(BuiltIn, Erika);
        // Abgeschalteter eingebauter Administrator rettet niemanden, also bleibt Erika vorerst.
        Assert.Contains("keinen nutzbaren", Actions.ChangeMember(store, GroupPolicy.Admins, new("", Erika.Sid), false, null).Error);
        Assert.NotNull(Actions.ChangeMember(store, GroupPolicy.Admins, new("", BuiltIn.Sid), false, null).Error);
        Assert.NotNull(Actions.ChangeMember(store, GroupPolicy.Admins, new(@".\niemand"), true, null).Error);
        Assert.NotNull(Actions.ChangeMember(store, "S-1-5-32-999", new(@".\it-support"), true, null).Error);
        Assert.Empty(store.Log);

        var (error, reply) = Actions.ChangeMember(store, GroupPolicy.Admins, new(@".\it-support"), true, null);
        Assert.Null(error);
        Assert.Contains(reply!.Groups![0].Members, m => m.Sid == Mine.Sid);
        Assert.Null(Actions.ChangeMember(store, GroupPolicy.Admins, new("", Erika.Sid), false, null).Error);
        Assert.Equal(["+" + Mine.Sid, "-" + Erika.Sid], store.Log);
        // Schon weg: kein Fehler und keine zweite Änderung.
        Assert.Null(Actions.ChangeMember(store, GroupPolicy.Admins, new("", Erika.Sid), false, null).Error);
        Assert.Equal(2, store.Log.Count);
        Assert.NotNull(Actions.ChangeMember(new Store(BuiltIn) { DomainController = true }, GroupPolicy.Admins, new(@".\it-support"), true, null).Error);
    }

    [Fact]
    public void Hauptgruppe_steht_in_der_passwd() =>
        Assert.Equal(("gid:1000", null), (UnixGroups.MainGroup("root:x:0:0::/root:/bin/sh\nanna:x:1001:1000::/home/anna:/bin/sh", "anna"), UnixGroups.MainGroup("root:x:0:0::/root:/bin/sh", "anna")));

    [Fact]
    public void Pruefen_und_Domaenencontroller_aendern_nichts()
    {
        var store = new Store(BuiltIn, Erika);
        Assert.NotEmpty(Actions.Run(store, Order, false, null).Steps!);
        var dc = new Store(BuiltIn, Erika) { DomainController = true };
        Assert.Equal(GroupStates.DomainController, Actions.Run(dc, Order, true, null).State);
        Assert.Empty(store.Log.Concat(dc.Log));
    }

    [Theory]
    [InlineData("erika", @".\erika", null)]
    [InlineData(@"FIRMA\Technik", @"FIRMA\Technik", null)]
    [InlineData("S-1-5-21-1-2-3-1001", "S-1-5-21-1-2-3-1001", "S-1-5-21-1-2-3-1001")]
    [InlineData(@"a\b\c", null, null)]
    [InlineData("a;b", null, null)]
    [InlineData("a\0", null, null)]
    [InlineData(" ", null, null)]
    public void Eintraege_werden_gelesen(string text, string? name, string? sid) => Assert.Equal(name is null ? null : new GroupEntry(name, sid), GroupRule.Read(new(text)));

    [Fact]
    public void Regel_vergleicht_ihren_Inhalt()
    {
        GroupRule Rule() => new GroupRule { Mode = GroupRule.Align, AdminList = [new("erika"), new(@".\ERIKA"), new("max")] }.Clean();
        Assert.Equal(Rule(), Rule());
        Assert.Equal(2, Rule().AdminList.Count);
        Assert.Equal(Rule().Key, Rule().Key);
        Assert.NotEqual(Rule().Key, (Rule() with { Mode = GroupRule.Report }).Key);
        Assert.False(new GroupRule { Mode = "quatsch" }.Clean().Enabled);
        Assert.Equal([GroupPolicy.Admins], Rule().Wishes().Select(w => w.Group));
    }

    [Fact]
    public void Geprueft_wird_stuendlich_und_gleich_nach_einer_neuen_Regel()
    {
        var rule = new GroupRule { Mode = GroupRule.Report };
        LocalGroupStateEntity Tried(double hours, string key) => new() { AttemptUtc = Now.AddHours(-hours), RuleKey = key };
        Assert.True(LocalGroupService.IsDue(null, rule, Now));
        Assert.True(LocalGroupService.IsDue(Tried(0.1, ""), rule, Now));
        Assert.False(LocalGroupService.IsDue(Tried(0.9, rule.Key), rule, Now));
        Assert.True(LocalGroupService.IsDue(Tried(1, rule.Key), rule, Now));
        Assert.False(LocalGroupService.IsDue(Tried(20, ""), new(), Now));
    }

    [Fact]
    public void Abweichung_steht_nur_einmal_im_Verlauf()
    {
        GroupStep extra = new(GroupPolicy.Admins, Erika.Sid, Erika.Name!, GroupVerdicts.Extra), kept = extra with { Sid = "x", Verdict = GroupVerdicts.Protected };
        Assert.Equal(["localgroup.drift"], LocalGroupService.News([], [extra, kept]).Select(n => n.Action));
        Assert.Empty(LocalGroupService.News([extra], [extra, kept]));
        Assert.Equal(("localgroup.remove", $"Administratoren: {Erika.Name}", null), LocalGroupService.News([extra], [extra with { Done = true }]).Single());
        var failed = extra with { Error = "Zugriff verweigert" };
        Assert.Equal("Zugriff verweigert", LocalGroupService.News([extra], [failed]).Single().Error);
        Assert.Empty(LocalGroupService.News([failed], [failed]));
    }

    [Fact]
    public void Linux_and_mac_groups_include_the_main_group_of_each_user()
    {
        var linux = UnixGroups.Linux("root:x:0:\n# nichts\nsudo:x:27:erika,max\nerika:x:1000:\nbroken\n", "root:x:0:0::/root:/bin/bash\nerika:x:1000:1000::/home/erika:/bin/bash\nmax:x:1001:27::/home/max:/bin/sh\n");
        Assert.Equal(["root", "sudo", "erika"], linux.Select(g => g.Name));
        Assert.Equal(["max", "erika"], linux[1].Members.Select(m => m.Name));
        Assert.Equal("gid:27", linux[1].Sid);
        var mac = UnixGroups.Mac("name: admin\npassword: *\ngid: 80\nusers: root erika \n\nname: staff\ngid: 20\n\n", "name: erika\nuid: 501\ngid: 20\n\n");
        Assert.Equal(["root", "erika"], mac[0].Members.Select(m => m.Name));
        Assert.Equal("erika", Assert.Single(mac[1].Members).Name);
    }

    [Fact]
    public void Same_group_is_one_row_even_if_windows_speaks_another_language()
    {
        LocalGroupDto G(string sid, string name) => new(sid, name, []);
        Assert.Equal(LocalGroupService.Key("windows", G("S-1-5-32-555", "Remotedesktopbenutzer")), LocalGroupService.Key("windows", G("S-1-5-32-555", "Remote Desktop Users")));
        Assert.Equal(LocalGroupService.Key("windows", G("S-1-5-21-1-1-1-1010", "Scanner")), LocalGroupService.Key("windows", G("S-1-5-21-2-2-2-1044", "scanner")));
        Assert.NotEqual(LocalGroupService.Key("windows", G("S-1-5-21-1-1-1-1010", "docker")), LocalGroupService.Key("linux", G("gid:999", "docker")));
    }

    [Fact]
    public void Rules_never_reach_linux_and_a_newer_agent_is_asked_again_soon()
    {
        var rule = new GroupRule { Mode = GroupRule.Align };
        Assert.True(LocalGroupService.For("windows", rule).Enabled);
        Assert.False(LocalGroupService.For("linux", rule).Enabled);
        Assert.False(LocalGroupService.CanRead("linux", "0.75.0"));
        Assert.True(LocalGroupService.CanRead("windows", "0.75.0"));
        var now = DateTimeOffset.UtcNow;
        var state = new LocalGroupStateEntity { AttemptUtc = now.AddHours(-2), State = GroupStates.Ok, GroupsJson = System.Text.Json.JsonSerializer.Serialize(new[] { new LocalGroupDto(GroupPolicy.Admins, "Administratoren", []) }, System.Text.Json.JsonSerializerOptions.Web) };
        Assert.False(LocalGroupService.IsDue(state, new(), now));
        Assert.True(LocalGroupService.IsDue(state, new(), now, all: true));
    }
}
