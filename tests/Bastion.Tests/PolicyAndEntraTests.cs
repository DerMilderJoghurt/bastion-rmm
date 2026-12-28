using Bastion.Agent.ActiveDirectory;
using Bastion.Server.ActiveDirectory;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Gruppenrichtlinien und Entra Connect (ab 0.103.0).</summary>
public class PolicyAndEntraTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
    private const string Root = "DC=firma,DC=example", A = "aaaaaaaa-0000-0000-0000-000000000001", B = "bbbbbbbb-0000-0000-0000-000000000002", C = "cccccccc-0000-0000-0000-000000000003";
    private static string Id(int n) => new Guid(n, 0, 0, new byte[8]).ToString("N");

    /// <summary>0 Domäne (A erzwungen, B) · 1 Büro (C) · 2 Labor (Vererbung aus) · 3 PC-01 · 4 Ida · 5 PC-02 in Büro · 6 Gruppe Drucken.</summary>
    private static AdTree Tree(bool member = false) => new(new(Root,
    [
        new(Id(1), AdObjectKinds.Domain, -1, "firma.example", Links: [new(A, true, true), new(B, true, false)]),
        new(Id(2), AdObjectKinds.Unit, 0, "Büro", Links: [new(C, true, false)]),
        new(Id(3), AdObjectKinds.Unit, 1, "Labor", Flags: AdFlags.BlocksPolicies),
        new(Id(4), AdObjectKinds.Computer, 2, "PC-01", "PC-01$", Rid: 1401),
        new(Id(5), AdObjectKinds.User, 2, "Ida Beispiel", "i.beispiel", Rid: 1301),
        new(Id(6), AdObjectKinds.Computer, 1, "PC-02", "PC-02$", Rid: 1402, Groups: member ? [6] : null),
        new(Id(7), AdObjectKinds.Group, 0, "Drucken", Rid: 1201, Scope: "global"),
    ], 7));
    private static AdPolicyDto Policy(string id, string name = "Muster", params AdPolicyPlaceDto[] links)
        => new(id, name, true, true, 3, 2, 2 << 16 | 3, Now, Now, [new("S-1-5-11", "Authentifizierte Benutzer")], true, links);
    private static AdPolicyPlaceDto At(string dn, string name, bool on = true) => new(dn, name, on, false, 1, 1);

    [Fact]
    public void Folders_can_block_everything_that_is_not_enforced()
    {
        var t = Tree();
        Assert.Equal([C, A, B], GpoLogic.In(t, 1).Select(l => l.Id));
        Assert.Equal([A], GpoLogic.In(t, 2).Select(l => l.Id));
    }

    [Fact]
    public void Moving_names_the_policies_that_change()
    {
        var (added, dropped) = GpoLogic.Moved(Tree(), [5], 2);
        Assert.Empty(added); Assert.Equal([B, C], dropped.Order());
        (added, dropped) = GpoLogic.Moved(Tree(), [3], 0);
        Assert.Equal([B], added); Assert.Empty(dropped);
    }

    [Fact]
    public void Security_groups_decide_who_gets_it()
    {
        var p = Policy(C) with { For = [new("S-1-5-21-1-2-3-1201", @"FIRMA\Drucken")] };
        Assert.False(GpoLogic.Allowed(Tree(), 5, p));
        Assert.True(GpoLogic.Allowed(Tree(member: true), 5, p));
        Assert.False(GpoLogic.Allowed(Tree(member: true), 5, p with { For = [.. p.For, new("S-1-5-21-1-2-3-1402", "PC-02$", Deny: true)] }));
        Assert.True(GpoLogic.ForAll(Policy(C))); Assert.False(GpoLogic.ForAll(p));
    }

    private static GpoWhy Why(AdTree t, AdPolicyDto p, int i, bool user = false, GpoStateDto? found = null, GpoResultDto? result = null) => GpoLogic.Why(t, p, i, user, found, result);
    private static bool Fails(GpoWhy w, string title) => w.Steps.Any(s => s.Ok == false && s.Title.Contains(title));

    [Fact]
    public void Why_goes_through_every_reason()
    {
        var t = Tree();
        var buero = Policy(C, "Muster", At("OU=Büro," + Root, "Büro"));
        Assert.True(Fails(Why(t, buero, -1), "nicht im Verzeichnis"));
        Assert.True(Fails(Why(t, Policy("dddddddd-0000-0000-0000-000000000004"), 5), "nirgends verknüpft"));
        Assert.True(Fails(Why(t, buero, 3), "übernimmt nichts von oben"));
        Assert.Contains(Why(t, buero, 3).Steps, s => s.Text?.Contains("„Labor“") == true);
        Assert.True(Fails(Why(t, Policy(C, "Muster", At("OU=Büro," + Root, "Büro", on: false)), 3), "Verknüpfung ist ausgeschaltet"));
        Assert.True(Fails(Why(t, buero with { ComputerOn = false }, 5), "Computerteil ist ausgeschaltet"));
        Assert.True(Fails(Why(t, buero with { ComputerVersion = 0 }, 5), "steht nichts darin"));
        Assert.Contains(Why(t, buero with { ComputerVersion = 0 }, 5).Steps, s => s.Text?.Contains("nur Einstellungen für Benutzer") == true);
        Assert.Contains(Why(t, buero with { ComputerVersion = 0, UserVersion = 0 }, 5).Steps, s => s.Text?.Contains("noch leer") == true);
        Assert.True(Fails(Why(t, buero with { Reads = false }, 5), "nicht lesen"));
        Assert.True(Fails(Why(t, buero with { Behind = ["dc02.firma.example"] }, 5, result: new("firma.example", "DC02", null, Now, [])), "DC02 hat einen alten Stand"));
        // Stimmt alles, war das Gerät nur noch nicht dran.
        var fine = Why(t, buero, 5, result: new("firma.example", "DC01", null, Now, []));
        Assert.DoesNotContain(fine.Steps, s => s.Ok == false);
        Assert.NotNull(fine.Hint);
    }

    [Fact]
    public void A_missing_group_is_offered_as_the_fix()
    {
        var p = Policy(C, "Muster", At("OU=Büro," + Root, "Büro")) with { For = [new("S-1-5-21-1-2-3-1201", @"FIRMA\Drucken")] };
        var why = Why(Tree(), p, 5);
        Assert.Equal(Id(7), why.Join); Assert.Equal("Drucken", why.JoinName); Assert.Equal(Id(6), why.ObjectId);
        Assert.Null(Why(Tree(member: true), p, 5).Join);
    }

    [Fact]
    public void Computers_that_did_not_get_it_stand_first()
    {
        var p = Policy(C, "Muster", At("OU=Büro," + Root, "Büro"));
        var one = new AdDevice(Guid.NewGuid(), "PC-02", "PC-02", true, []);
        var devices = new Dictionary<string, AdDevice>(StringComparer.OrdinalIgnoreCase) { ["PC-02"] = one };
        AdPolicies Desk(string state) => new(Tree(), new([p]), devices, new Dictionary<Guid, GpoResultDto> { [one.Id] = new("firma.example", "DC01", null, Now, [new(C, "Muster", null, state, GpoReasons.Security)]) });
        Assert.Equal((1, 1), (Desk(GpoStates.Applied).Row(p).Ok, Desk(GpoStates.Applied).Row(p).Of));
        var row = Desk(GpoStates.Denied).Row(p);
        Assert.Equal((0, 1), (row.Ok, row.Of));
        Assert.Contains(row.Marks, m => m.Key == "missing");
        // Ein WMI-Filter soll ja gerade manche auslassen.
        Assert.Equal(0, Desk(GpoStates.Skipped).Row(p).Of);
        var target = Desk(GpoStates.Denied).Targets(p)[0];
        Assert.Equal("bad", target.Tone); Assert.Equal(one.Id, target.Device!.Id); Assert.True(target.Known);
    }

    [Fact]
    public void Odd_policies_are_marked()
    {
        string[] Keys(AdPolicyDto p) => [.. AdPolicies.Marks(p).Select(m => m.Key)];
        var fine = Policy(C, "Muster", At(Root, "firma.example"));
        Assert.Empty(Keys(fine));
        Assert.Equal(["unlinked"], Keys(Policy(C)));
        Assert.Equal(["off"], Keys(Policy(C, "Muster", At(Root, "firma.example", on: false))));
        Assert.Equal(["files"], Keys(fine with { FilesVersion = null }));
        Assert.Equal(["files"], Keys(fine with { FilesVersion = 1 }));
        Assert.Equal(["behind"], Keys(fine with { Behind = ["dc02.firma.example"] }));
        Assert.Equal(["reads"], Keys(fine with { Reads = false }));
        Assert.Equal(["empty"], Keys(fine with { ComputerVersion = 0, UserVersion = 0, FilesVersion = 0 }));
    }

    // ---- gpresult ----
    private static string Gpo(string id, string name, string link, string more = "", bool valid = true) => $"""
        <GPO><Name>{name}</Name><Path><Identifier xmlns="http://www.microsoft.com/GroupPolicy/Types">{"{" + id.ToUpperInvariant() + "}"}</Identifier></Path><VersionDirectory>3</VersionDirectory><IsValid>{(valid ? "true" : "false")}</IsValid>{more}
        <Link><SOMPath>firma.example/Büro</SOMPath>{link}</Link></GPO>
        """;
    private static string Rsop(string inner) => $"""<?xml version="1.0"?><Rsop xmlns="http://www.microsoft.com/GroupPolicy/Rsop"><ComputerResults><Domain>firma.example</Domain><SOM>firma.example/Büro</SOM>{inner}</ComputerResults></Rsop>""";

    [Fact]
    public void Gpresult_tells_what_arrived_and_why_not()
    {
        const string on = "<Enabled>true</Enabled>", used = "<AppliedOrder>1</AppliedOrder>" + on;
        var r = GpoResults.Parse(Rsop(Gpo(A, "Angekommen", used) + Gpo(B, "Fremd", on, "<AccessDenied>true</AccessDenied>") + Gpo(C, "Filter", on, "<FilterAllowed>false</FilterAllowed><FilterName>Nur Laptops</FilterName>")
            + Gpo("dddddddd-0000-0000-0000-000000000004", "Aus", "<Enabled>false</Enabled>") + Gpo("eeeeeeee-0000-0000-0000-000000000005", "Fehlt", on, valid: false)
            + "<GPO><Name>Lokale Gruppenrichtlinie</Name><Path><Identifier>LocalGPO</Identifier></Path></GPO>"), null)!;
        Assert.Equal("firma.example/Büro", r.Place);
        Assert.Equal([("Angekommen", GpoStates.Applied, null), ("Aus", GpoStates.Off, GpoReasons.LinkOff), ("Fehlt", GpoStates.Denied, GpoReasons.Missing), ("Filter", GpoStates.Skipped, GpoReasons.Wmi), ("Fremd", GpoStates.Denied, GpoReasons.Security)],
            r.Items.OrderBy(i => i.Name).Select(i => (i.Name, i.State, i.Reason)));
        Assert.Equal(A, r.Items.Single(i => i.Name == "Angekommen").Id);
        Assert.Null(GpoResults.Parse("kein xml", null));
        Assert.Null(GpoResults.Parse(Rsop(""), "firma\\ida"));
    }

    [Fact]
    public void A_failed_part_belongs_to_the_policies_that_use_it()
    {
        var r = GpoResults.Parse(Rsop(Gpo(A, "Laufwerke", "<AppliedOrder>1</AppliedOrder><Enabled>true</Enabled>", "<ExtensionName>Drive Maps</ExtensionName>") + Gpo(B, "Anderes", "<AppliedOrder>2</AppliedOrder><Enabled>true</Enabled>")
            + "<ExtensionStatus><Name>Drive Maps</Name><Error>2147942405</Error></ExtensionStatus>"), null)!;
        Assert.Equal(GpoStates.Failed, r.Items[0].State);
        Assert.StartsWith("Drive Maps:", r.Items[0].Error);
        Assert.Equal(GpoStates.Applied, r.Items[1].State);
    }

    // ---- Inhalt ----
    [Fact]
    public void Reports_are_readable_and_never_show_saved_passwords()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-16"?><GPO xmlns="http://www.microsoft.com/GroupPolicy/Settings">
            <Computer><ExtensionData><Extension><Policy><Name>Autoplay deaktivieren</Name><State>Enabled</State><Category>Windows-Komponenten/Richtlinien</Category><DropDownList><Name>Für:</Name><Value><Name>Alle Laufwerke</Name></Value></DropDownList></Policy>
              <Blocked>false</Blocked></Extension><Name>Registry</Name></ExtensionData>
              <ExtensionData><Extension><Account><Name>MinimumPasswordLength</Name><SettingNumber>12</SettingNumber></Account></Extension><Name>Security</Name></ExtensionData>
              <ExtensionData><Extension><LocalUsersAndGroups><User name="Hilfe"><Properties action="U" userName="Hilfe" cpassword="j1Uyj3Vx8TY9LtLZil2uAuZkFQA"/></User></LocalUsersAndGroups></Extension><Name>Local Users and Groups</Name></ExtensionData></Computer>
            <User><ExtensionData><Extension><DriveMapSettings><Drive name="V:"><Properties action="U" path="\\server\daten" letter="V"/><Filters><FilterGroup/></Filters></Drive></DriveMapSettings></Extension><Name>Drive Maps</Name></ExtensionData></User></GPO>
            """;
        var c = GpoReport.Parse(xml);
        Assert.Null(c.Error);
        var first = c.Computer[0];
        Assert.Contains("Richtlinien", first.Title);
        Assert.Equal("Aktiviert, Für: Alle Laufwerke", first.Settings[0].Value);
        Assert.Contains(c.Computer.SelectMany(s => s.Settings), s => s.Name == "Minimale Kennwortlänge" && s.Value == "12");
        var text = string.Join('\n', c.Computer.SelectMany(s => s.Settings).Select(s => s.Name + s.Value + s.Note));
        Assert.DoesNotContain("j1Uyj3", text); Assert.Contains("Kennwort gespeichert", text);
        var drive = c.User.Single().Settings.Single();
        Assert.Contains(@"\\server\daten", drive.Value); Assert.Contains("Zielgruppenadressierung", drive.Note);
        Assert.NotNull(GpoReport.Parse("<kaputt").Error);
    }

    // ---- Entra Connect ----
    private const string Cloud = "firma.example.com - AAD", Local = "firma.example";
    private static EntraConnect.RawRun Run(int minute, string connector, string profile, string result = "success", int added = 0, int removed = 0, bool done = true)
        => new($"{minute}", connector, profile, Now.AddMinutes(minute), done ? Now.AddMinutes(minute).AddSeconds(20) : null, done, result, added, 0, removed);
    private static List<EntraRunDto> Cycles(params EntraConnect.RawRun[] rows) => EntraConnect.Cycles(rows, "firma.example.com", out _);

    [Fact]
    public void Steps_become_whole_runs_with_the_newest_first()
    {
        var runs = Cycles(Run(0, Local, "Delta Import"), Run(1, Cloud, "Delta Import"), Run(2, Local, "Delta Synchronization"), Run(3, Cloud, "Export", added: 2), Run(4, Local, "Export", added: 9),
            Run(30, Local, "Full Import"), Run(31, Cloud, "Export", "completed-export-errors"));
        Assert.Equal(2, runs.Count);
        Assert.Equal(("errors", true), (runs[0].Result, runs[0].Full));
        // Gezählt wird, was in Entra ankommt, nicht das Zurückschreiben in die Domäne.
        Assert.Equal(("ok", 2, 5), (runs[1].Result, runs[1].Added, runs[1].Steps!.Count));
        Assert.Equal("running", Cycles(Run(0, Local, "Delta Import", "", done: false))[0].Result);
        Assert.Null(Cycles(Run(0, Local, "Delta Import", "", done: false))[0].End);
        Assert.Equal("failed", Cycles(Run(0, Cloud, "Delta Import", "stopped-server-down"))[0].Result);
    }

    [Fact]
    public void Too_many_deletions_count_until_an_export_works_again()
    {
        EntraConnect.Cycles([Run(0, Cloud, "Export", "stopped-deletion-threshold-exceeded")], "firma.example.com", out var stopped);
        Assert.True(stopped);
        EntraConnect.Cycles([Run(0, Cloud, "Export", "stopped-deletion-threshold-exceeded"), Run(30, Local, "Delta Import"), Run(31, Cloud, "Export")], "firma.example.com", out stopped);
        Assert.False(stopped);
    }

    [Fact]
    public void Errors_are_read_with_name_cause_and_account()
    {
        var object1 = Guid.NewGuid();
        var anchor = Guid.NewGuid();
        var xml = $"<?xml version=\"1.0\"?><export-errors><cd-error cs-guid=\"{{{object1.ToString().ToUpperInvariant()}}}\"><first-occurred>2026-12-27T10:00:00</first-occurred><error-type>AttributeValueMustBeUnique</error-type>"
            + "<server-error-detail>Unable to update this object. [ProxyAddresses SMTP:info@firma.example;]</server-error-detail></cd-error></export-errors>";
        var e = Assert.Single(EntraConnect.Errors(xml, [new(object1.ToString(), "CN=x", "user", "Ida Beispiel", null, "i.beispiel@firma.example", Convert.ToBase64String(anchor.ToByteArray()))]));
        Assert.Equal(("Ida Beispiel", "AttributeValueMustBeUnique", "ProxyAddresses", AdObjectKinds.User), (e.Name, e.Code, e.Attribute, e.Kind));
        Assert.Equal(anchor.ToString("N"), e.ObjectId);
        Assert.Equal(new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero), e.Since);
        var row = EntraViews.Row(e);
        Assert.Equal("E-Mail-Adresse doppelt vergeben", row.Title);
        Assert.Contains("„info@firma.example“", row.Text);
        Assert.Equal("Unbekanntes Objekt", Assert.Single(EntraConnect.Errors(xml, [])).Name);
        Assert.Empty(EntraConnect.Errors("<kaputt", []));
    }

    [Theory]
    [InlineData("AttributeValueMustBeUnique")] [InlineData("InvalidSoftMatch")] [InlineData("InvalidHardMatch")] [InlineData("ObjectTypeMismatch")] [InlineData("DataValidationFailed")] [InlineData("LargeObject")] [InlineData("etwas-neues")]
    public void Every_error_has_words_and_help(string code)
    {
        var row = EntraViews.Row(new("1", "Ida", null, null, null, code, null, null, null, null));
        Assert.NotEmpty(row.Title); Assert.NotEmpty(row.Help); Assert.DoesNotContain(code, row.Title);
    }

    private static EntraSyncDto Sync() => new("connect", "2.6.92.0", "running", Now.AddDays(-5), true, false, false, 30, Now.AddMinutes(20), AppSignIn: true, PasswordSync: true, PasswordUtc: Now, DatabaseMb: 400,
        Runs: [new("1", Now.AddMinutes(-10), Now.AddMinutes(-9), false, 0, 0, 0, "ok", 0)]);

    [Fact]
    public void Entra_connect_is_quiet_when_all_is_well_and_names_the_worst_first()
    {
        Assert.Empty(EntraViews.Issues(Sync(), Now));
        Assert.Equal("ok", EntraViews.State(Sync(), Now).Key);
        Assert.Equal("service", EntraViews.State(Sync() with { Service = "stopped", Enabled = false }, Now).Key);
        Assert.Equal("stopped", EntraViews.State(Sync() with { Stopped = new(800, 500, Now) }, Now).Key);
        Assert.Equal("staging", EntraViews.State(Sync() with { Staging = true, Enabled = false }, Now).Key);
        Assert.Equal("off", EntraViews.State(Sync() with { Enabled = false }, Now).Key);
        Assert.Equal("late", EntraViews.State(Sync(), Now.AddHours(5)).Key);
        Assert.Contains(EntraViews.Issues(Sync() with { Stopped = new(800, 500, Now) }, Now), i => i.Title.Contains("800") && i.Title.Contains("500"));
        Assert.Contains(EntraViews.Issues(Sync() with { DatabaseMb = 9000 }, Now), i => i.Title.Contains("Datenbank"));
    }

    [Fact]
    public void Old_versions_are_warned_before_and_reported_after_the_deadline()
    {
        var old = Sync() with { Version = "2.4.18.0" };
        Assert.Equal("warn", Assert.Single(EntraViews.Issues(old, Now)).Tone);
        var after = EntraSyncDto.NeededFrom.AddDays(1);
        Assert.Contains(EntraViews.Issues(old with { PasswordUtc = after, Runs = [] }, after), i => i.Tone == "bad" && i.Title.Contains("nicht mehr abgleichen"));
        // Die Version allein reicht nicht, wenn sich der Server noch über ein Konto anmeldet.
        Assert.Single(EntraViews.Issues(Sync() with { AppSignIn = false }, Now));
        Assert.False(EntraViews.TooOld(Sync() with { Version = null }));
    }

    [Fact]
    public void Cloud_sync_is_only_an_agent()
    {
        var s = EntraConnect.Build(new(null, "1.1.2030.0", "missing", "running", null, Now, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null));
        Assert.Equal(("cloud", "running"), (s.Kind, s.Service));
        Assert.Equal("ok", EntraViews.State(s, Now).Key); Assert.Empty(EntraViews.Issues(s, Now));
        Assert.Single(EntraViews.Issues(s with { Service = "stopped" }, Now));
    }

    [Theory]
    [InlineData("Delta Import", "Änderungen einlesen")] [InlineData("Export", "Übertragen")] [InlineData("Eigenes Profil", "Eigenes Profil")]
    public void Steps_have_german_names(string profile, string expected) => Assert.Equal(expected, EntraViews.Step(profile));
}
