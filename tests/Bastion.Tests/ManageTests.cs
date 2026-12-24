using System.Text;
using Bastion.Agent.Actions;
using Bastion.Agent.Actions.Autostart;
using Bastion.Agent.Platform;
using Bastion.Agent.Platform.Inventory;
using Bastion.Server.Infrastructure;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Ändern am Gerät ab 0.71.0: Registrierung, Freigaben, Drucker, Cronjobs, Energie, Standardprogramme, dazu Datensicherung und die Suche im Inventar.</summary>
public class ManageTests
{
    // ---- Registrierung ----
    [Fact]
    public void Registry_export_looks_like_regedit()
    {
        static byte[] U(string s) => Encoding.Unicode.GetBytes(s);
        Assert.Equal("\r\n[HKEY_CURRENT_USER\\Software]\r\n", RegistryFile.Key(@"HKEY_CURRENT_USER\Software"));
        Assert.Equal("@=\"C:\\\\Pfad \\\"x\\\"\"\r\n", RegistryFile.Value("", 1, U("C:\\Pfad \"x\"\0")));
        Assert.Equal("\"Zahl\"=dword:0000000a\r\n", RegistryFile.Value("Zahl", 4, [10, 0, 0, 0]));
        Assert.Equal("\"Leer\"=hex:\r\n", RegistryFile.Value("Leer", 3, []));
        Assert.Equal("\"Liste\"=hex(7):61,00,00,00,00,00\r\n", RegistryFile.Value("Liste", 7, U("a\0\0")));
        // Ein Zeilenumbruch oder ein fehlendes Nullzeichen ginge als Text verloren.
        Assert.StartsWith("\"T\"=hex(1):", RegistryFile.Value("T", 1, U("a\nb\0")));
        Assert.StartsWith("\"T\"=hex(1):", RegistryFile.Value("T", 1, U("ab")));
        var lines = RegistryFile.Value("Bin", 3, new byte[100]).Split("\r\n");
        Assert.All(lines, l => Assert.True(l.Length <= 80));
        Assert.All(lines[1..^1], l => Assert.StartsWith("  ", l));
        Assert.Equal(100, string.Concat(lines).Split(':')[1].Split(',').Length);
    }

    [Fact]
    public void Registry_mirrors_are_skipped()
    {
        Assert.True(RegistrySearcher.IsMirror("HKEY_USERS", "S-1-5-21-1-2-3-1001_Classes", () => null));
        Assert.False(RegistrySearcher.IsMirror("HKEY_USERS", "S-1-5-21-1-2-3-1001", () => null));
        Assert.True(RegistrySearcher.IsMirror(@"HKEY_LOCAL_MACHINE\SYSTEM", "ControlSet001", () => "ControlSet001"));
        Assert.False(RegistrySearcher.IsMirror(@"HKEY_LOCAL_MACHINE\SYSTEM", "ControlSet002", () => "ControlSet001"));
        Assert.False(RegistrySearcher.IsMirror(@"HKEY_LOCAL_MACHINE\SYSTEM", "CurrentControlSet", () => "ControlSet001"));
    }

    private sealed class Node(Dictionary<string, Node?> keys, Dictionary<string, RegistryValueDto>? values = null) : IRegistryNode
    {
        public IReadOnlyList<string> Keys => [.. keys.Keys];
        public IReadOnlyList<string> Names => [.. values?.Keys.AsEnumerable() ?? []];
        public RegistryValueDto? Value(string name) => values?.GetValueOrDefault(name);
        public DateTimeOffset? Changed => null;
        public IRegistryNode? Open(string name) => keys.GetValueOrDefault(name);
        public void Dispose() { }
    }

    [Fact]
    public void Registry_search()
    {
        static RegistryValueDto V(string name, string type, string data, string? display = null) => new(name, type, display ?? data, data);
        var tree = new Node(new() { ["Muster"] = new Node([], new() { ["Pfad"] = V("Pfad", "REG_SZ", @"C:\Muster"), ["Zahl"] = V("Zahl", "REG_DWORD", "10", "0x0000000a (10)"), ["Bytes"] = V("Bytes", "REG_BINARY", Convert.ToHexString(Encoding.Unicode.GetBytes("muster"))) }), ["Gesperrt"] = null });
        List<string> Find(RegistryQuery q, out RegistrySearcher s)
        {
            var hits = new List<string>();
            s = new RegistrySearcher(q, h => { hits.Add($"{h.Path[(h.Path.LastIndexOf('\\') + 1)..]}/{h.What}/{h.Name}"); return true; }, CancellationToken.None);
            s.Run("HKEY_LOCAL_MACHINE", tree);
            return hits;
        }
        var all = new RegistryQuery("muster", "contains", true, true, true, false, [], null, null, ["HKEY_LOCAL_MACHINE"], null);
        Assert.Equal(["Muster/key/", "Muster/data/Pfad", "Muster/data/Bytes"], Find(all, out var search));
        Assert.Equal((3L, 1L), (search.Keys + search.Denied, search.Denied));
        Assert.Equal(["Muster/data/Zahl"], Find(all with { Text = "0xa", Mode = "exact" }, out _));
        Assert.Equal(["Muster/data/Pfad"], Find(all with { Text = "*muster", Mode = "wildcard", Keys = false, Types = ["REG_SZ"] }, out _));
        Assert.Empty(Find(all with { Text = "MUSTER", MatchCase = true }, out _));
        Assert.NotNull((all with { Text = " " }).Error());
        Assert.NotNull((all with { Mode = "regex" }).Error());
        Assert.Null(all.Error());
    }

    [Theory]
    [InlineData(0xF003F, "Vollzugriff")]
    [InlineData(0x10000000, "Vollzugriff")]
    [InlineData(0x20019, "Lesen")]
    [InlineData(unchecked((int)0x80000000), "Lesen")]
    [InlineData(0x3, "Werte lesen, Werte setzen")]
    [InlineData(0, "Keine")]
    public void Registry_rights(int rights, string expected) => Assert.Equal(expected, RegistryRightsText.Name(rights));

    // ---- Freigaben ----
    private const string Smb = "# Kopf\n[global]\n   workgroup = WORKGROUP\n\n# Projekte\n[Projekte]\n   path = /srv/projekte\n   browsable = yes\n   writeable = yes\n   ; bleibt\n   vfs objects = recycle\n\n# Rest\n[Alt]\n  path=/srv/alt\n";
    private static ShareOrder Share(string? old, string name, string path, params RightDto[] rights) => new(old, name, path, null, false, false, true, true, rights.Length == 0 ? null : rights);

    [Fact]
    public void Samba_changes_only_what_is_meant()
    {
        var changed = SambaEditor.Change(Smb, Share("Projekte", "Projekte 2", "/srv/projekte", new("@buero", "buero", "group", "change"), new("anna b", "anna b", "user", "read")));
        Assert.Contains("[Projekte 2]\n   path = /srv/projekte\n", changed);
        Assert.Contains("   ; bleibt\n   vfs objects = recycle\n", changed);
        Assert.Contains("   read only = yes\n   valid users = @buero, \"anna b\"\n   write list = @buero\n", changed);
        Assert.DoesNotContain("writeable", changed);
        Assert.StartsWith("# Kopf\n[global]\n   workgroup = WORKGROUP\n\n# Projekte\n", changed);
        Assert.EndsWith("\n\n# Rest\n[Alt]\n  path=/srv/alt\n", changed);
        // Gelesen kommt heraus, was geschrieben wurde.
        Assert.Equal(["@buero change", "anna b read"], SambaEditor.Rights(SambaEditor.Section(changed, "Projekte 2")!).Select(r => $"{r.Id} {r.Rights}"));

        var all = SambaEditor.Section(SambaEditor.Change(Smb, Share(null, "Neu", "/srv/neu", new("*", "Alle", "group", "read"), new("anna", "anna", "user", "change"))), "neu")!;
        Assert.False(all.ContainsKey("valid users"));
        Assert.Equal(("yes", "anna", "no"), (all["read only"], all["write list"], all["guest ok"]));

        var (rest, section) = SambaEditor.Without(Smb, "PROJEKTE");
        Assert.DoesNotContain("/srv/projekte", rest);
        Assert.Contains("[Alt]", rest);
        Assert.StartsWith("[Projekte]", section);
        Assert.Equal((Smb, ""), SambaEditor.Without(Smb, "Fehlt"));
        Assert.Equal(["@buero leitung", "anna", "+gast"], SambaEditor.Split("@\"buero leitung\", anna  +gast"));
    }

    [Theory]
    [InlineData("windows", "Projekte", true)]
    [InlineData("windows", "Versteckt$", true)]
    [InlineData("windows", "C$", false)]
    [InlineData("windows", "admin$", false)]
    [InlineData("windows", "a/b", false)]
    [InlineData("windows", " Projekte", false)]
    [InlineData("windows", "", false)]
    [InlineData("linux", "homes", false)]
    [InlineData("linux", "a]b", false)]
    [InlineData("linux", "a\nb", false)]
    public void Share_names(string platform, string name, bool ok) => Assert.Equal(ok, ShareRules.NameError(platform, name) is null);

    [Theory]
    [InlineData("windows", @"D:\", false)]
    [InlineData("windows", @"C:\Windows\Temp", false)]
    [InlineData("windows", "c:/program files/muster", false)]
    [InlineData("windows", @"C:\Users\anna", false)]
    [InlineData("windows", @"C:\Users\anna\Projekte", true)]
    [InlineData("windows", @"D:\Projekte", true)]
    [InlineData("linux", "/", false)]
    [InlineData("linux", "/etc/samba/", false)]
    [InlineData("linux", "/home", false)]
    [InlineData("linux", "/srv/projekte", true)]
    [InlineData("linux", "/var/www/seite", true)]
    public void Share_folders(string platform, string path, bool free)
    {
        var (risk, rights) = ShareRules.Check(platform, path);
        Assert.Equal((free, free), (risk is null, rights));
    }

    [Fact]
    public void Share_orders()
    {
        Assert.Null(ShareActions.Error("linux", Share(null, "Neu", "/srv/neu")));
        Assert.NotNull(ShareActions.Error("linux", Share(null, "Neu", "srv/neu")));
        Assert.NotNull(ShareActions.Error("linux", Share(null, "Neu", "//nas/x")));
        Assert.NotNull(ShareActions.Error("linux", Share("print$", "Neu", "/srv/neu")));
        Assert.NotNull(ShareActions.Error("linux", Share(null, "Neu", "/srv/neu", new RightDto("anna", "anna", "user", "alles"))));
#pragma warning disable CA1416 // Reine Textprüfung
        Assert.All(new[] { "S-1-1-0", "S-1-5-32-545", "S-1-5-21-1-2-3-513" }, sid => Assert.True(WindowsShareEditor.IsBroad(sid)));
        Assert.False(WindowsShareEditor.IsBroad("S-1-5-21-1-2-3-1001"));
#pragma warning restore CA1416
    }

    // ---- Drucker ----
    [Fact]
    public void Printer_addresses()
    {
        Assert.Equal("192.0.2.20", PrinterActions.Host("ipp://192.0.2.20:631/ipp/print"));
        Assert.Equal("2001:db8::1", PrinterActions.Host("socket://[2001:db8::1]:9100"));
        Assert.Null(PrinterActions.Host("usb://Muster/Drucker"));
        Assert.Null(PrinterActions.Host("dnssd://Muster._ipp._tcp.local/"));
        Assert.Equal("ipp://anna:x@drucker.example.com:631/ipp/print", PrinterActions.WithHost("ipp://anna:x@192.0.2.20:631/ipp/print", "drucker.example.com"));
        Assert.Equal("socket://[2001:db8::2]:9100", PrinterActions.WithHost("socket://[2001:db8::1]:9100", "2001:db8::2"));
        Assert.Equal("lpd://192.0.2.9", PrinterActions.WithHost("lpd://192.0.2.8", "192.0.2.9"));
        Assert.All(new[] { "192.0.2.1", "2001:db8::1", "drucker-1.example.com" }, h => Assert.True(PrinterRules.IsHost(h)));
        Assert.All(new[] { "", "192.0.2", "192.0.2.300", "a b", "-x", "x/y", "x:9100", "a;b" }, h => Assert.False(PrinterRules.IsHost(h)));
    }

    [Fact]
    public void Printer_orders()
    {
        var o = new PrinterOrder("Alt", "Neu", "p", true, "Drucker", "192.0.2.1", null, null, "Keller\nlinks");
        Assert.Null(PrinterRules.Error(o));
        Assert.NotNull(PrinterRules.Error(o with { Old = "" }));
        Assert.NotNull(PrinterRules.Error(o with { Name = "a,b" }));
        Assert.StartsWith("Freigabename", PrinterRules.Error(o with { ShareName = "a/b" }));
        Assert.NotNull(PrinterRules.Error(o with { Address = "a b" }));
        Assert.NotNull(PrinterRules.Error(o with { Comment = "\u0007" }));
    }

    // ---- Cronjobs ----
    [Fact]
    public void Cron_lines_are_replaced_exactly()
    {
        const string Text = "# Erster\n# Block\nPATH=/bin\n\n# Sicherung\n0 3 * * *  /opt/a.sh\n#bastion-aus# 5 4 * * * /opt/b.sh\n";
        Assert.Equal("Sicherung", CronTable.CommentOf(Text, "0 3 * * *  /opt/a.sh", true));
        Assert.Null(CronTable.CommentOf(Text, "5 4 * * * /opt/b.sh", false));
        CronOrder Order(string? line, bool wasOn, string when, string command, string? comment, bool on) => new(line is null ? null : "f", line, wasOn, "anna", when, command, comment, on);
        Assert.Equal(Text.Replace("# Sicherung\n0 3 * * *  /opt/a.sh", "# Neu\n30 2 * * 1-5 /opt/c.sh"), CronTable.Save(Text, Order("0 3 * * *  /opt/a.sh", true, "30 2  * * 1-5", "/opt/c.sh ", "Neu", true), false));
        Assert.Equal(Text.Replace("# Sicherung\n0 3 * * *  /opt/a.sh", "#bastion-aus# 0 3 * * * /opt/a.sh"), CronTable.Save(Text, Order("0 3 * * *  /opt/a.sh", true, "0 3 * * *", "/opt/a.sh", null, false), false));
        Assert.Equal("a\n# Neu\n@daily anna /opt/n.sh\n", CronTable.Save("a", Order(null, true, "@daily", "/opt/n.sh", "Neu", true), true));
        Assert.Null(CronTable.Save(Text, Order("9 9 * * * /weg", true, "@daily", "x", null, true), false));
        Assert.Equal("# Erster\n# Block\nPATH=/bin\n\n#bastion-aus# 5 4 * * * /opt/b.sh\n", CronTable.Remove(Text, "0 3 * * *  /opt/a.sh", true));
        // Steht dieselbe Zeile ausgeschaltet da, ist es eine andere.
        Assert.Null(CronTable.Remove(Text, "0 3 * * *  /opt/a.sh", false));
        // Kommentarblock und Kopf von crontab gehören keinem Job.
        Assert.Equal("# eins\n# zwei\n", CronTable.Remove("# eins\n# zwei\n@daily x\n", "@daily x", true));
        Assert.Null(CronTable.CommentOf("# (Cron version -- $Id$)\n@daily x\n", "@daily x", true));
    }

    [Fact]
    public void Cron_orders()
    {
        var o = new CronOrder(null, null, true, "anna", "*/5 * * * *", "/opt/a.sh", null, true);
        Assert.Null(o.Error());
        Assert.NotNull((o with { When = "61 * * * *" }).Error());
        Assert.Equal("Diesen Tag gibt es nie.", (o with { When = "0 0 31 2 *" }).Error());
        Assert.NotNull((o with { Command = "a\n* * * * * root b" }).Error());
        Assert.NotNull((o with { Comment = "a\nb" }).Error());
        Assert.NotNull((o with { User = "../root" }).Error());
        Assert.Equal([new(2026, 12, 25, 6, 30, 0), new(2026, 12, 28, 6, 30, 0)], CronExpression.Parse("30 6 * * mon-fri")!.NextRuns(new DateTime(2026, 12, 24, 14, 0, 0), 2));
        // Tag und Wochentag beide eingeschränkt: Eines von beiden reicht.
        Assert.Equal(new DateTime(2026, 12, 28), CronExpression.Parse("0 0 1 * 1")!.Next(new DateTime(2026, 12, 24)));
        Assert.Equal("Alle 5 Minuten", CronExpression.Describe("*/5 * * * *"));
    }

    // ---- Energie ----
    [Fact]
    public void Power_values()
    {
        Assert.Equal("Nie", PowerRules.Time(0));
        Assert.Equal("1 Std. 30 Min.", PowerRules.Time(5400));
        var screen = PowerRules.Find("screen_dc")!.Value;
        Assert.True(screen.Battery);
        Assert.Null(PowerRules.Find("screen"));
        Assert.Null(PowerRules.Find("fast_ac"));
        Assert.Equal("Netz: 30 Min., Akku: 5 Min.", PowerRules.Text(screen.Setting, new Dictionary<string, int> { ["screen_ac"] = 1800, ["screen_dc"] = 300 }));
        Assert.Equal("5 Min.", PowerRules.Text(screen.Setting, new Dictionary<string, int> { ["screen_ac"] = 300, ["screen_dc"] = 300 }));
        Assert.Null(PowerRules.Error(new("balanced", false, new() { ["lid_dc"] = 1, ["fast"] = 0 })));
        Assert.NotNull(PowerRules.Error(new(null, false, [])));
        Assert.NotNull(PowerRules.Error(new("a b", false, null)));
        Assert.NotNull(PowerRules.Error(new(null, false, new() { ["fast"] = 2 })));
        Assert.NotNull(PowerRules.Error(new(null, false, new() { ["lid_ac"] = 4 })));
        Assert.NotNull(PowerRules.Error(new(null, false, new() { ["screen_ac"] = -1 })));
        Assert.Equal("Plan: Höchstleistung; Bildschirm ausschalten (Akku): 5 Min.; Schnellstart: Aus", PowerRules.Describe(new("high", false, new() { ["screen_dc"] = 300, ["fast"] = 0 })));
    }

    [Fact]
    public void Power_per_system()
    {
        var mac = MacPower.Parse("Battery Power:\n displaysleep         2\n sleep                1\nAC Power:\n displaysleep         10\n sleep                0 (sleep prevented by coreaudiod)\n");
        Assert.Equal((120, 60, 600, 0), (mac["screen_dc"], mac["sleep_dc"], mac["screen_ac"], mac["sleep_ac"]));

        var config = LinuxPower.Config(["[Login]\n#HandlePowerKey=ignore\nHandleLidSwitch=hibernate\nHandlePowerKey=lock\n", "HandlePowerKey=\n"]);
        var values = LinuxPower.Values(config, true, true);
        Assert.Equal((3, 1, 2, 2), (values["button_ac"], values["sleepbutton_ac"], values["lid_ac"], values["lid_dc"]));
        Assert.False(LinuxPower.Values(config, false, false).ContainsKey("lid_ac"));
        Assert.Equal(config, LinuxPower.Config([LinuxPower.Compose(config)]));
        var (all, active) = LinuxPower.ParseProfiles("  performance:\n    CpuDriver:\tintel_pstate\n\n* balanced:\n    PlatformDriver:\tplaceholder\n\n  power-saver:\n");
        Assert.Equal("performance balanced power-saver, balanced", $"{string.Join(' ', all)}, {active}");

        var raw = new byte[76];
        raw[2] = raw[6] = raw[20] = raw[30] = 1;
#pragma warning disable CA1416 // Nur Bytes auswerten
        Assert.Equal(new WindowsPower.Capabilities(false, true, true, true, false, true), WindowsPower.Capabilities.From(raw));
#pragma warning restore CA1416
    }

    // ---- Standardprogramme ----
    [Fact]
    public void Default_programs()
    {
        Assert.Null(DefaultApps.Error(new(new() { ["https"] = "Firefox" }, true)));
        Assert.Null(DefaultApps.Error(new([], false)));
        Assert.NotNull(DefaultApps.Error(new(null, false)));
        Assert.NotNull(DefaultApps.Error(new(new() { [".exe"] = "x" }, false)));
        Assert.NotNull(DefaultApps.Error(new(new() { [".pdf"] = "" }, false)));

        var at = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var xml = DefaultAppsActions.Compose([(".pdf", "Muster.Pdf & Co", "Muster <PDF>")], true, at);
        Assert.Contains("<DefaultAssociations Version=\"30000000\">", xml);
        var (chosen, once) = DefaultAppsActions.Read(xml);
        Assert.Equal(("Muster.Pdf & Co", true), (chosen[".pdf"], once));
        var always = DefaultAppsActions.Compose([(".pdf", "x", "x")], false, at);
        Assert.DoesNotContain("Suggested", always);
        Assert.DoesNotContain("Version=\"3", always);
        Assert.False(DefaultAppsActions.Read(always).Once);
        Assert.Empty(DefaultAppsActions.Read("<kaputt").Chosen);
    }

    // ---- Dateibrowser als Benutzer ----
    [Fact]
    public void Files_as_a_user()
    {
        Assert.Equal(@"PC\anna", RemoteFilesProtocol.AccountOf(RemoteFilesProtocol.UserOption(@"PC\anna")));
        Assert.Null(RemoteFilesProtocol.AccountOf("user:"));
        Assert.Null(RemoteFilesProtocol.AccountOf(null));
        Assert.Null(RemoteFilesProtocol.AccountOf("anna"));
    }

    // ---- Datensicherung ----
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Veeam_agent_from_events_and_log()
    {
        const string Id = "11111111-2222-3333-4444-555555555555";
        Assert.Equal("Büro PC", VeeamAgent.JobName("Veeam Agent 'EndpointBackup Büro PC' has been started."));
        Assert.Null(VeeamAgent.JobName("ohne Namen"));
        Assert.Equal(Id, VeeamAgent.IdIn($"[01.01.2026] Info Job id: [{Id}]"));
        Assert.Null(VeeamAgent.IdIn("Job id: 00000000-0000-0000-0000-000000000000"));

        VeeamAgent.Event E(int id, int hours, int level, string message) => new(id, Now.AddHours(hours), level, VeeamAgent.JobName(message), message, [Id]);
        List<VeeamAgent.Event> events = [E(110, -30, 4, "'Büro PC' started"), E(190, -29, 2, "'Büro PC' finished with Failed. Job details: Kein Platz mehr"), E(110, -5, 4, "'Büro PC' started"), E(190, -4, 4, "'Büro PC' finished with Success"),
            E(110, -50, 4, "'Alt' started"), E(23090, -40, 4, "'Alt' was deleted")];
        var job = Assert.Single(VeeamAgent.Build(events, [], Now));
        Assert.Equal(("Büro PC", Id), (job.Name, job.Id));
        Assert.Equal(["ok ", "bad Kein Platz mehr"], job.Runs.Select(r => $"{r.Result} {r.Note}"));

        var log = new VeeamAgent.Log("Büro_PC", Now.AddMinutes(-1), ["Job progress: '12%'", "Job progress: '40%', x"], Id);
        Assert.Equal((true, 40), VeeamAgent.Progress(log, Now));
        Assert.Equal((false, null), VeeamAgent.Progress(log with { Written = Now.AddHours(-1) }, Now));
        Assert.Equal((false, null), VeeamAgent.Progress(log with { Lines = [.. log.Lines, "Veeam Agent Job Stopped"] }, Now));
        Assert.True(VeeamAgent.Build(events, [log], Now).Single().Runs[0].Running);
    }

    [Fact]
    public void Backup_rows()
    {
#pragma warning disable CA1416 // Nur Umrechnung, kein Aufruf von Windows
        var jobs = BackupJobs.Parse($$"""[{"id":"1","name":"Server\u0000","type":"vm","modes":"normal full","next":{{Now.AddHours(8).ToUnixTimeMilliseconds()}},"runs":[{"start":{{Now.AddHours(-2).ToUnixTimeMilliseconds()}},"end":{{Now.AddMinutes(-15).ToUnixTimeMilliseconds()}},"result":"warn","size":1024},{"start":{{Now.ToUnixTimeMilliseconds()}},"result":"running","percent":42}]},{"id":"2","name":"Leer","enabled":0}]""", BackupAreas.VeeamServer);
        var rows = BackupJobs.JobRows(jobs);
        Assert.Equal(["Server|Läuft, 42 %|1 Std. 45 Min.", "Leer|Noch kein Lauf|"], rows.Select(r => $"{r.Text("title")}|{r.Text("state")}|{r.Text("duration")}"));
        Assert.Equal("Zeitplan ausgeschaltet", rows[1].Text("plan"));
        Assert.Equal("Mit Warnung", Assert.Single(BackupJobs.RunRows(jobs)).Text("state"));
        Assert.Empty(BackupJobs.Parse("", "x"));

        var p = Assert.Single(BackupWatcher.Read("""[{"id":"1","name":"Server","percent":7}]""", "P")!);
        Assert.Equal(("P", "Server", 7), (p.Product, p.Name, p.Percent));
        Assert.Null(BackupWatcher.Read("WARNUNG: x", "P"));
        Assert.Null(BackupWatcher.Read("[kaputt", "P"));

        var runs = WindowsBackup.Runs([(4, Now.AddHours(1), ""), (1, Now, ""), (5, Now.AddHours(3), "Kein Ziel"), (1, Now.AddHours(2), "")]);
        Assert.Equal(["bad Kein Ziel", "ok "], runs.Select(r => $"{r.Result} {r.Note}"));
        Assert.Equal(TimeSpan.FromHours(1), runs[0].End - runs[0].Start);
        Assert.Contains("Users and Roles", VeeamServer.Reason("Access is denied."));
        Assert.Equal("Etwas anderes.", VeeamServer.Reason("Etwas anderes."));
#pragma warning restore CA1416
    }

    // ---- Suche im Inventar ----
    [Fact]
    public void Inventory_search_words()
    {
        bool Device(string w) => "NB-VERTRIEB Muster GmbH".Contains(w, StringComparison.OrdinalIgnoreCase);
        Assert.True(InfraSearch.Matches(["vertrieb", "chrome"], Device, ["Google Chrome"]));
        Assert.True(InfraSearch.Matches(["chrome", "vertrieb"], Device, ["Google Chrome"]));
        // Nur der Gerätename reicht nicht, sonst käme alles von diesem Gerät.
        Assert.False(InfraSearch.Matches(["vertrieb"], Device, ["Google Chrome"]));
        Assert.False(InfraSearch.Matches(["chrome", "lager"], Device, ["Google Chrome"]));
        InfraSearch.Fact[] facts = [new("Name", "Chrome"), new("Hersteller", "Google LLC")];
        Assert.Equal("Hersteller: Google LLC", InfraSearch.WhereOf(["chrome", "google"], "Chrome", facts));
        Assert.Null(InfraSearch.WhereOf(["chrome"], "Chrome", facts));
        Assert.Equal("(h ILIKE {2} OR h ILIKE {3}) AND (h ILIKE {2} OR d = ANY({4})) AND (h ILIKE {3} OR d = ANY({5}))", InfraGroups.WordSql(2, 2, "h", "d"));
        Assert.Equal(["Modell PC", "Ende 05.01.2027"], InfraSearch.FactsOf([("model", "Modell", ""), ("end", "Ende", "day"), ("x", "Fehlt", "")], new Dictionary<string, object> { ["model"] = "PC", ["end"] = new DateTimeOffset(2027, 1, 5, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() }).Select(f => $"{f.Name} {f.Value}"));
        // Was die Suche zeigt, ist auch im Bereich zu sehen, und Kennwörter kommen nicht vor.
        Assert.All(InfraSearch.Labels.Keys, k => Assert.Contains(InfraSection.All, s => s.Key == k));
        Assert.DoesNotContain(InfraSearch.Labels.Values.SelectMany(l => l), l => l.Key.Contains("password", StringComparison.OrdinalIgnoreCase) || l.Key.Contains("recovery", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void End_of_support()
    {
        Dictionary<string, object> S(string os, string platform, string? build) => InfraDevices.Support(new() { OsDescription = os, OsPlatform = platform, OsBuild = build }, new DateOnly(2026, 12, 24));
        var debian = S("Debian GNU/Linux 12 (bookworm)", "linux", "12.8");
        Assert.True(debian.ContainsKey("end"));
        Assert.Equal("Unbekannt", S("macOS 26.1", "macos", "25B78")["state"]);
        Assert.Contains("Apple", (string)S("macOS 26.1", "macos", "25B78")["text"]);
        Assert.StartsWith("seit ", (string)S("Fedora Linux 42", "linux", "42")["note"]);
    }
}
