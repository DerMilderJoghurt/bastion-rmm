using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Data;
using Bastion.Server.Microsoft365;

namespace Bastion.Tests;

/// <summary>Regeln im Posteingang, Sollzustand, Notfall-Admin, Backup, Nachverfolgung und die Verbindung zu Geräten (ab 0.116.0).</summary>
public sealed partial class Microsoft365Tests
{
    private static readonly HashSet<string> Own = ["firma.example"];
    private static M365User Person(string id = "u1", string name = "Eva Muster", string upn = "eva@firma.example", bool synced = false, string? ad = null) => new(id, name, upn, upn, true, false, synced, Now.AddDays(-400), Now, null, null, []) { AdName = ad };
    private static M365Rule? Rule(string actions, string conditions = "{}", string title = "Rechnungen", string? folder = null, bool on = true)
        => M365RuleJudge.Judge(JsonDocument.Parse($$"""{"id":"r","displayName":{{JsonSerializer.Serialize(title)}},"isEnabled":{{(on ? "true" : "false")}},"conditions":{{conditions}},"actions":{{actions}}}""").RootElement, Person(), folder, Own);

    [Theory]
    // So sieht die Regel eines Angreifers aus.
    [InlineData("""{"moveToFolder":"x","markAsRead":true,"forwardTo":[{"emailAddress":{"address":"weg@extern.example"}}]}""", "{}", "..", "RSS-Feeds", 2)]
    [InlineData("""{"delete":true}""", """{"subjectContains":["Rechnung"]}""", "x1", null, 2)]
    [InlineData("""{"permanentDelete":true}""", "{}", "Alles", null, 2)]
    // Newsletter in den Papierkorb kann gewollt sein.
    [InlineData("""{"delete":true}""", """{"senderContains":["werbung@extern.example"]}""", "Werbung", null, 1)]
    // Nur nach außen meldet schon ein anderer Check.
    [InlineData("""{"redirectTo":[{"emailAddress":{"address":"eva@privat.example"}}]}""", """{"senderContains":["x"]}""", "Privat", null, 0)]
    [InlineData("""{"moveToFolder":"x"}""", """{"senderContains":["chef@firma.example"]}""", "Chef", "Chef", null)]
    [InlineData("""{"forwardTo":[{"emailAddress":{"address":"kollege@firma.example"}}]}""", """{"senderContains":["x"]}""", "Kollege", null, null)]
    public void A_rule_that_hides_mail_stands_out(string actions, string conditions, string title, string? folder, int? weight) => Assert.Equal(weight, Rule(actions, conditions, title, folder)?.Weight);

    [Fact]
    public void Only_a_new_or_clearly_bad_rule_raises_an_alarm()
    {
        var (bad, mild) = (Rule("""{"permanentDelete":true}""")!, Rule("""{"delete":true}""", """{"senderContains":["x"]}""", "Werbung")! with { Id = "alt" });
        var first = Measure("m365-rules");
        Assert.Equal(SensorStatus.Ok, M365RuleSensor.Judge(new() { Rules = [mild] }, first).Status);
        Assert.NotEqual(SensorStatus.Ok, M365RuleSensor.Judge(new() { Rules = [mild, mild with { Id = "neu" }] }, Measure("m365-rules", first.Memory, Now.AddHours(1))).Status);
        Assert.NotEqual(SensorStatus.Ok, M365RuleSensor.Judge(new() { Rules = [bad] }, Measure("m365-rules")).Status);
        Assert.Equal(SensorStatus.Ok, M365RuleSensor.Judge(new() { Rules = [bad with { Enabled = false }] }, Measure("m365-rules")).Status);
        // Ohne Recht darf nie „alles gut“ dastehen.
        Assert.NotEqual(SensorStatus.Ok, M365RuleSensor.Judge(new() { Closed = { [M365Reader.RuleRight] = "other" } }, Measure("m365-rules")).Status);
    }

    [Fact]
    public void Signing_in_as_the_emergency_admin_is_critical()
    {
        M365SignIn In(bool ok, double hours, string user = "u1") => new("s" + hours, user, "Notfall", "notfall@firma.example", Now.AddHours(-hours), ok, null, "Azure Portal", "203.0.113.9", "Köln", "DE");
        SensorStatus Said(IReadOnlyList<string> marked, params M365SignIn[] seen) => M365EmergencySensor.Judge(new() { SignIns = [.. seen] }, marked, Measure("m365-emergency")).Status;
        Assert.Equal(SensorStatus.Ok, Said(["u1"]));
        Assert.Equal(SensorStatus.Error, Said(["U1"], In(true, 2)));
        Assert.Equal(SensorStatus.Warning, Said(["u1"], In(false, 2)));
        Assert.Equal(SensorStatus.Ok, Said(["u1"], In(true, 40), In(true, 1, "u2")));
        Assert.NotEqual(SensorStatus.Ok, Said([]));
    }

    [Fact]
    public void The_target_state_names_what_differs()
    {
        M365Users users = new() { Users = [Person(), Person("u2", "Uwe", "uwe@firma.example", true)], Admins = [new("u2", "Uwe", "uwe@firma.example", "user", "Global Administrator", true)] };
        M365Security safe = new() { Defaults = false, Policies = [new("Mehrfaktor", "enabled", true, 0, 0, 0, true, 0, ["mfa"], null)], Basics = new(true, false, "none", false), SmtpAuth = true };
        var items = M365Target.Judge(users, safe, new() { Sharing = "anyone" }, [], new()).ToDictionary(i => i.Key, i => i.State);
        Assert.Equal(M365Target.Ok, items["mfa"]);
        Assert.All(["legacy", "smtp", "consent", "admins", "cloudadmins", "emergency", "sharing"], k => Assert.Equal(M365Target.Bad, items[k]));
        Assert.All(["createapps", "invites", "guests"], k => Assert.Equal(M365Target.Ok, items[k]));
        Assert.Equal(M365Target.Unknown, items["adminmfa"]);
        Assert.Equal(items.Keys.Order(), M365Target.Keys.Order());
        // Ausgeschaltet zählt es nicht, und die Grenzen lassen sich ändern.
        items = M365Target.Judge(users, safe, null, ["u1"], new() { Off = ["smtp"], MinAdmins = 1 }).ToDictionary(i => i.Key, i => i.State);
        Assert.Equal((M365Target.Off, M365Target.Ok, M365Target.Ok, M365Target.Unknown), (items["smtp"], items["admins"], items["emergency"], items["sharing"]));
        // Ungelesenes ist nie in Ordnung und nie eine Abweichung.
        Assert.All(M365Target.Judge(null, null, null, [], new()), i => Assert.Equal(M365Target.Unknown, i.State));
        Assert.All(M365Target.Judge(users, new() { Defaults = true }, null, [], new()).Where(i => i.Key is "mfa" or "legacy"), i => Assert.Equal(M365Target.Ok, i.State));
    }

    [Fact]
    public void Backups_are_only_certain_with_microsoft()
    {
        M365App App(string name, bool on, params string[] rights) => new(name, name, false, on, null, false, null, [], rights, [], false);
        Assert.Equal(["Veeam Backup"], M365Backups.Apps(new() { Apps = [App("Veeam Backup", true, "Mail.ReadWrite"), App("Acronis", false, "Mail.Read"), App("AvePoint", true, "Sites.Read.All"), App("Zeiterfassung", true, "Mail.Read")] }));
        M365Mailbox box = new("Eva", "eva@firma.example", "user", 1, 2, 3, false, null, null);
        Assert.Equal((M365Backups.None, M365Backups.App, M365Backups.Noted, M365Backups.Microsoft), (M365Backups.Of(box, [], ""), M365Backups.Of(box, ["x"], ""), M365Backups.Of(box, ["x"], "NAS"), M365Backups.Of(box with { Safe = true }, [], "NAS")));
        Assert.Equal(SensorStatus.Warning, M365BackupSensor.Judge(new() { Boxes = [box, box with { Safe = true }] }, [], "", Measure("m365-backup")).Status);
        Assert.Equal(SensorStatus.Ok, M365BackupSensor.Judge(new() { Boxes = [box] }, [], "NAS", Measure("m365-backup")).Status);
    }

    [Theory]
    [InlineData("Reason: [{LED=550 5.1.1 RESOLVER.ADR.RecipNotFound; not found}]", "5.1.1")]
    [InlineData("550 5.7.26 This mail is unauthenticated", "5.7.26")]
    [InlineData("452 4.2.2 mailbox full", "4.2.2")]
    [InlineData("250 2.0.0 OK from 10.5.5.4", null)]
    [InlineData("", null)]
    public void Mail_errors_become_plain_words(string text, string? code)
    {
        var reason = M365MailReasons.Of(text);
        Assert.Equal(code, reason?.Code);
        if (code is not null) Assert.EndsWith(".", reason!.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"AzureAD\EvaMuster", true)]
    [InlineData("eva@firma.example", true)]
    [InlineData(@"FIRMA\eva", true)]
    // Ein lokales Konto mit demselben Namen ist jemand anderes.
    [InlineData(@"PC-01\eva", false)]
    [InlineData(@".\eva", false)]
    [InlineData("eva", false)]
    [InlineData(@"FIRMA\uwe", false)]
    [InlineData(null, false)]
    public void A_logon_belongs_to_the_right_account(string? account, bool same) => Assert.Equal(same, M365Links.Same(account, "PC-01", Person(synced: true, ad: "eva")));
}
