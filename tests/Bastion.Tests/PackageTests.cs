using System.Text;
using AppManagers = Bastion.Agent.Actions.AppManagers;
using PackageCommand = Bastion.Agent.Actions.PackageCommand;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Jobs;
using Bastion.Server.Packages;
using Bastion.Server.Patching;
using Bastion.Shared.Contracts;
using Microsoft.Data.Sqlite;

namespace Bastion.Tests;

/// <summary>Programmpakete im Patchmanagement (ab 0.99.0): Regeln, Zeitplan, Katalog und Kiosk.</summary>
public class PackageTests
{
    private static readonly PackageSource Winget = new("winget", "WinGet", "windows", ["winget"]), Brew = new("brew", "Homebrew", "macos", ["brew", "cask"]), Apt = new("apt", "APT", "linux", ["apt"]), Dnf = new("dnf", "DNF", "linux", ["dnf"]);
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly DateTimeOffset T0 = new(2026, 12, 28, 7, 0, 0, TimeSpan.Zero);
    private const string Firefox = "winget:Mozilla.Firefox", Chrome = "winget:Google.Chrome";

    private static PackageConfigEntity Config(Action<PackageConfigEntity>? change = null, params ConfigPackage[] packages)
    {
        var c = PackageRules.Fresh("winget");
        (c.Id, c.Name, c.PackagesJson) = (Guid.NewGuid(), "Test", PackageRules.ToJson(packages.Length > 0 ? packages : [new(Firefox, "Mozilla Firefox")]));
        change?.Invoke(c);
        return c;
    }

    private static PackageStand Stand(IEnumerable<AppVersionDto>? apps = null, IEnumerable<SoftwareDto>? software = null, params string[] managers)
        => PackageStand.Of(new UpdateStateDto(T0, null, [], [], null, 0, null, null, false, true, Apps: [.. apps ?? []], Managers: managers.Length > 0 ? managers : ["winget"]), [.. software ?? []]);

    private static AppVersionDto App(string id, string version, string? available = null) => new(id.Split(':')[1], id.Split(':')[1], version, available, id.Split(':')[0]);
    private static SoftwareDto Program(string id, string name, string version) => new(id, name, version, null, null, "registry", "machine", null, null, null, true);

    private static DateTimeOffset Local(int day, int hour, int minute = 0, int month = 12, int year = 2026)
    {
        var at = new DateTime(year, month, day, hour, minute, 0);
        return new(at, Berlin.GetUtcOffset(at));
    }

    // ---- Konfiguration ----

    [Fact]
    public void Eine_neue_Konfiguration_ist_in_Ordnung_sobald_ein_Paket_drin_ist()
    {
        Assert.Null(PackageRules.Problem(Config(), Winget));
        Assert.Equal("Bitte mindestens ein Paket hinzufügen.", PackageRules.Problem(Config(c => c.PackagesJson = "[]"), Winget));
        Assert.Null(PackageRules.Problem(Config(c => (c.PackagesJson, c.What) = ("[]", PackageRules.All)), Winget));
        var fresh = PackageRules.Fresh("winget");
        // Der Kiosk und das Deinstallieren sind ab Werk aus.
        Assert.False(fresh.Kiosk || fresh.KioskRemove || fresh.Enabled);
    }

    [Fact]
    public void Was_nicht_zusammenpasst_lehnt_Bastion_ab()
    {
        Assert.Contains("sonst tut die Konfiguration nichts", PackageRules.Problem(Config(c => c.Auto = false), Winget));
        Assert.Equal("Für den Kiosk bitte einzelne Pakete auswählen.", PackageRules.Problem(Config(c => (c.What, c.Kiosk) = (PackageRules.All, true)), Winget));
        Assert.Contains("gleich wieder installieren", PackageRules.Problem(Config(c => (c.Kiosk, c.KioskRemove) = (true, true)), Winget));
        Assert.Null(PackageRules.Problem(Config(c => (c.Kiosk, c.KioskRemove, c.Auto) = (true, true, false)), Winget));
        Assert.Null(PackageRules.Problem(Config(c => (c.Kiosk, c.KioskRemove, c.What) = (true, true, PackageRules.Update)), Winget));
        Assert.Contains("Beim Systemstart durchführen", PackageRules.Problem(Config(c => c.Schedule = Timetable.None), Winget));
        Assert.Null(PackageRules.Problem(Config(c => (c.Schedule, c.AtBoot) = (Timetable.None, true)), Winget));
        Assert.Equal("Dieses Konto gibt es hier nicht.", PackageRules.Problem(Config(c => c.RunAs = PackageRules.User, new ConfigPackage("apt:curl", "curl")), Apt));
        Assert.Equal("„curl“ ist kein Paket dieser Quelle.", PackageRules.Problem(Config(null, new ConfigPackage("apt:curl", "curl")), Winget));
        Assert.Equal("„B“ ist kein Paket dieser Quelle.", PackageRules.Problem(Config(null, new ConfigPackage("winget:A & calc", "B")), Winget));
        Assert.Equal("„A“ steht doppelt in der Liste.", PackageRules.Problem(Config(null, new ConfigPackage(Firefox, "A"), new ConfigPackage(Firefox.ToLowerInvariant(), "A")), Winget));
        Assert.Equal("Homebrew kennt nur die neueste Version.", PackageRules.Problem(Config(null, new ConfigPackage("cask:firefox", "Firefox", "162.0")), Brew));
        Assert.NotNull(PackageRules.Problem(Config(null, new ConfigPackage(Firefox, "Firefox", InstalledAs: "**a*")), Winget));
        Assert.Null(PackageRules.Problem(Config(null, new ConfigPackage(Firefox, "Firefox", InstalledAs: "Mozilla Firefox*")), Winget));
    }

    [Fact]
    public void Flathub_und_Snap_sind_eigene_Quellen()
    {
        PackageSource flathub = new("flatpak", "Flathub", "linux", ["flatpak"]), snap = new("snap", "Snap", "linux", ["snap"]);
        Assert.Contains(JobRules.Sources, s => s.Key == "flatpak");
        Assert.Contains(JobRules.Sources, s => s.Key == "snap");
        Assert.True(flathub is { Latest: true, Slow: true, FromDevices: false, AsUser: false });
        Assert.True(Apt is { Latest: false, Slow: false, FromDevices: true });
        Assert.Null(PackageRules.Problem(Config(null, new ConfigPackage("flatpak:org.videolan.VLC", "VLC", Parameters: "--from=flathub")), flathub));
        Assert.Equal("Flathub kennt nur die neueste Version.", PackageRules.Problem(Config(null, new ConfigPackage("flatpak:org.videolan.VLC", "VLC", "3.0")), flathub));
        Assert.Null(PackageRules.Problem(Config(null, new ConfigPackage("snap:code", "Code", Parameters: "--classic")), snap));
        Assert.NotNull(PackageRules.Problem(Config(null, new ConfigPackage("snap:code", "Code", Parameters: "--dangerous")), snap));
        // Beim Aktualisieren lehnt der Agent weitere Parameter ab.
        Assert.Equal("--classic", PackageRules.ParametersFor("snap:code", PackageRules.Install, "--classic"));
        Assert.Null(PackageRules.ParametersFor("snap:code", PackageRules.Upgrade, "--classic"));
        Assert.Equal("--best", PackageRules.ParametersFor("dnf:nginx", PackageRules.Upgrade, "--best"));
        // Installiertes steht in der Software-Liste, auch wenn es kein Update gibt.
        var stand = Stand(null, [Program("snap|code", "code", "1.0"), Program("flatpak|org.videolan.VLC", "VLC", "3.0.23"), Program("flatpak|org.gimp.GIMP@max", "GIMP", "3.2")]);
        Assert.Equal("1.0", stand.Find("snap:code")?.Version);
        Assert.Equal("3.0.23", stand.Find("flatpak:org.videolan.VLC")?.Version);
        Assert.Null(stand.Find("flatpak:org.gimp.GIMP")); // nur im Profil eines Benutzers
    }

    [Fact]
    public void Tags_haben_Grenzen()
    {
        Assert.Null(PackageRules.Problem(Config(c => c.Tags = ["Büro", "Labor"]), Winget));
        Assert.NotNull(PackageRules.Problem(Config(c => c.Tags = [new('x', 41)]), Winget));
        Assert.NotNull(PackageRules.Problem(Config(c => c.Tags = [.. Enumerable.Range(0, PackageRules.MaxTags + 1).Select(i => $"T{i}")]), Winget));
    }

    [Theory]
    [InlineData("--force --locale de-DE", true)]
    [InlineData("--override \"/S /L=1031\"", true)]
    [InlineData("--override \"/S", false)]
    [InlineData("--force & calc", false)]
    [InlineData("--log %TEMP%", false)]
    [InlineData("--force\0", false)]
    public void Parameter_fuer_winget(string text, bool ok) => Assert.Equal(ok, PackageRules.ParameterProblem(text, Winget) is null);

    /// <summary>APT und DNF laufen als root: Nur ausdrücklich Erlaubtes geht durch, sonst ließe sich darüber jeder Befehl starten.</summary>
    [Theory]
    [InlineData("apt", "--no-install-recommends --reinstall", true)]
    [InlineData("apt", "-t=trixie-backports", true)]
    [InlineData("apt", "-t=", false)]
    [InlineData("apt", "-o DPkg::Pre-Invoke::=reboot", false)]
    [InlineData("apt", "--allow-unauthenticated", false)]
    [InlineData("dnf", "--enablerepo=epel --best", true)]
    [InlineData("dnf", "--nogpgcheck", false)]
    [InlineData("dnf", "--setopt=install_weak_deps=False", true)]
    [InlineData("dnf", "--setopt=pluginpath=/tmp", false)]
    [InlineData("dnf", "--installroot=/tmp", false)]
    public void Parameter_fuer_APT_und_DNF(string source, string text, bool ok) => Assert.Equal(ok, PackageRules.ParameterProblem(text, source == "apt" ? Apt : Dnf) is null);

    [Fact]
    public void Das_Protokoll_nennt_keine_Parameter()
    {
        var text = PackageRules.Details(Config(null, new ConfigPackage(Firefox, "Firefox", "162.0", "--override \"KEY=geheim\"")));
        Assert.DoesNotContain("geheim", text);
        Assert.Contains("Firefox 162.0 mit Parametern", text);
    }

    // ---- Entscheiden ----

    [Fact]
    public void Installiert_aktualisiert_oder_uebersprungen()
    {
        ConfigPackage newest = new(Firefox, "Mozilla Firefox"), pinned = new(Firefox, "Mozilla Firefox", "160.0");
        PackageVerdict Of(ConfigPackage p, PackageStand stand, string what = PackageRules.Keep, bool excepted = false, bool tried = false) => PackageRules.Decide(p, what, stand, excepted, _ => tried);

        Assert.Equal(new(PackageRules.Install), Of(newest, Stand()));
        Assert.Equal(new(PackageRules.Install, To: "160.0"), Of(pinned, Stand()));
        Assert.Equal(PackageRules.Absent, Of(newest, Stand(), PackageRules.Update).Reason);
        Assert.Equal(PackageRules.Tried, Of(newest, Stand(), tried: true).Reason);
        Assert.Equal(PackageRules.NoTool, Of(newest, Stand(null, null, "apt")).Reason);

        var old = Stand([App(Firefox, "150.0", "162.0")]);
        Assert.Equal(new(PackageRules.Upgrade, null, "150.0", "162.0"), Of(newest, old, PackageRules.Update));
        Assert.Equal(new(PackageRules.Upgrade, null, "150.0", "160.0"), Of(pinned, old));
        Assert.Equal(PackageRules.Excepted, Of(newest, old, excepted: true).Reason);
        Assert.Equal(PackageRules.Tried, Of(newest, old, tried: true).Reason);

        Assert.Equal(PackageRules.Current, Of(newest, Stand([App(Firefox, "162.0")])).Reason);
        Assert.Equal(PackageRules.Current, Of(pinned, Stand([App(Firefox, "160", "162.0")])).Reason);
        // Eine feste Version stuft nie zurück.
        Assert.Equal(PackageRules.Newer, Of(pinned, Stand([App(Firefox, "161.0", "162.0")])).Reason);
        Assert.Equal(PackageRules.Unclear, Of(pinned, Stand([App(Firefox, "Unknown")])).Reason);
    }

    [Fact]
    public void Auf_anderem_Weg_installiert_wird_nicht_doppelt_installiert()
    {
        PackageVerdict Of(ConfigPackage p, params SoftwareDto[] software) => PackageRules.Decide(p, PackageRules.Keep, Stand(null, software), false, _ => false);
        Assert.Equal("7-Zip 26.00 (x64)", Of(new("winget:7zip.7zip", "7-Zip"), Program("a", "7-Zip 26.00 (x64)", "26.00")).Note);
        Assert.Equal(PackageRules.Install, Of(new(Firefox, "Mozilla Firefox"), Program("a", "Mozilla Firefox Focus", "1")).Action);
        Assert.Equal(PackageRules.Elsewhere, Of(new(Firefox, "Browser", InstalledAs: "Mozilla * (x64*"), Program("a", "Mozilla Firefox (x64 de)", "150")).Reason);
        Assert.Equal(PackageRules.Install, Of(new(Firefox, "Mozilla Firefox", InstalledAs: "Etwas anderes"), Program("a", "Mozilla Firefox", "150")).Action);
        // Muster vom Benutzer sind kein regulärer Ausdruck.
        Assert.False(PackageRules.NameMatches("a.c*", "abc"));
        Assert.True(PackageRules.NameMatches("a.c*", "A.C 5"));
    }

    [Fact]
    public void Unter_Linux_und_auf_dem_Mac_zaehlt_die_Softwareliste()
    {
        var stand = Stand([App("apt:curl", "8.5.0-2", "8.5.0-3")], [Program("dpkg|curl", "curl", "8.5.0-2"), Program("dpkg|htop", "htop", "3.3.0-4"), Program("cask|firefox", "Firefox", "162.0")], "apt", "cask");
        Assert.Equal(PackageRules.Upgrade, PackageRules.Decide(new("apt:curl", "curl"), PackageRules.Keep, stand, false, _ => false).Action);
        Assert.Equal(PackageRules.Current, PackageRules.Decide(new("apt:htop", "htop"), PackageRules.Keep, stand, false, _ => false).Reason);
        Assert.Equal(PackageRules.Current, PackageRules.Decide(new("cask:firefox", "Firefox"), PackageRules.Keep, stand, false, _ => false).Reason);
    }

    [Theory]
    [InlineData("26.00", "26.0", 0)]
    [InlineData("162.0", "99.0.1", 1)]
    [InlineData("1.0~rc1", "1.0", -1)]
    [InlineData("1.0-1ubuntu2", "1.0-1ubuntu10", -1)]
    [InlineData("5:29.2.1", "29.2.1", 0)]
    [InlineData("1:1.0", "2:0.5", -1)]
    [InlineData("7.13", "7.13.1", -1)]
    [InlineData("99999999999999999999.1", "99999999999999999998.2", 1)]
    public void Versionen_vergleichen(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(PackageRules.Compare(a, b)));
        Assert.Equal(-expected, Math.Sign(PackageRules.Compare(b, a)));
    }

    // ---- Zeitplan ----

    [Fact]
    public void Mehrere_Uhrzeiten_am_Tag()
    {
        var c = Config(x => (x.Times, x.AtBoot) = ([16 * 60, 9 * 60, 12 * 60 + 30], true));
        Assert.Equal("Täglich um 09:00, 12:30, 16:00 Uhr", Timetable.Text(c));
        Assert.Equal(Local(28, 9), Timetable.Next(c, Berlin, T0, null));
        Assert.Equal(Local(28, 12, 30), Timetable.Next(c, Berlin, Local(28, 9), null));
        Assert.Equal(Local(29, 9), Timetable.Next(c, Berlin, Local(28, 16), null));
        Assert.Equal("Jede Uhrzeit darf nur einmal vorkommen.", PackageRules.Problem(Config(x => x.Times = [540, 540]), Winget));
        Assert.Null(PackageRules.Problem(Config(x => x.Times = [.. Enumerable.Range(0, 12).Select(i => i * 60)]), Winget));
        Assert.NotNull(PackageRules.Problem(Config(x => x.Times = [.. Enumerable.Range(0, 13).Select(i => i * 60)]), Winget));
    }

    [Theory]
    [InlineData(60, "Jede Stunde")]
    [InlineData(120, "Alle 2 Stunden")]
    [InlineData(480, "Alle 8 Stunden")]
    [InlineData(90, "Alle 90 Minuten")]
    [InlineData(1440, "Jeden Tag")]
    [InlineData(2880, "Alle 2 Tage")]
    public void Abstand_in_Worten(int minutes, string text) => Assert.Equal(text, Timetable.Text(Config(c => (c.Schedule, c.Every) = (Timetable.Every, minutes))));

    [Fact]
    public void Fester_Abstand_mit_festen_Zeiten()
    {
        var c = Config(x => (x.Schedule, x.Every) = (Timetable.Every, 240));
        Assert.Null(PackageRules.Problem(c, Winget));
        Assert.Equal(Local(28, 12), Timetable.Next(c, Berlin, T0, null));
        Assert.Equal(Local(29, 0), Timetable.Next(c, Berlin, Local(28, 20), null));
        Assert.Equal(Local(28, 8), Timetable.Current(c, Berlin, Local(28, 8, 5), T0, null)!.Value.Start);
        Assert.NotNull(PackageRules.Problem(Config(x => (x.Schedule, x.Every) = (Timetable.Every, 14)), Winget));
        Assert.NotNull(PackageRules.Problem(Config(x => (x.Schedule, x.Every, x.Days) = (Timetable.Every, 60, 0)), Winget));
        // Am 28.3.2027 gibt es 2 Uhr nicht. Kein Termin darf doppelt kommen.
        var hourly = Config(x => (x.Schedule, x.Every) = (Timetable.Every, 60));
        List<DateTimeOffset> starts = [];
        for (var at = Local(28, 0, 0, 3, 2027).AddMinutes(-1); starts.Count < 24;) starts.Add((at = Timetable.Next(hourly, Berlin, at, null)!.Value));
        Assert.Equal(24, starts.Distinct().Count());
        Assert.All(starts.Zip(starts.Skip(1)), x => Assert.True(x.Second - x.First >= TimeSpan.FromMinutes(59)));
    }

    [Fact]
    public void Abstand_ab_Systemstart()
    {
        var c = Config(x => (x.Schedule, x.Every, x.FromBoot) = (Timetable.Every, 120, true));
        Assert.Equal("Alle 2 Stunden, ab Systemstart", Timetable.Text(c));
        var boot = Local(28, 7, 12);
        Assert.Equal(Local(28, 9, 12), Timetable.Next(c, Berlin, boot, boot));
        Assert.Equal(Local(28, 11, 12), Timetable.Next(c, Berlin, Local(28, 9, 12), boot));
        // Gleich nach dem Start ist noch nichts dran, das macht nur „Beim Systemstart durchführen“.
        Assert.Null(Timetable.Current(c, Berlin, boot.AddMinutes(3), T0, boot));
        // Nennt das Gerät seinen Start nicht, gelten feste Zeiten.
        Assert.Equal(Local(28, 10), Timetable.Next(c, Berlin, Local(28, 8, 30), null));
    }

    [Fact]
    public void Einmaliger_Termin_und_kein_Zeitplan()
    {
        var once = Config(x => (x.Schedule, x.OnceAt) = (Timetable.Once, new DateTime(2027, 1, 10, 22, 0, 0)));
        Assert.Equal("Einmalig am 10.01.2027 um 22:00 Uhr", Timetable.Text(once));
        Assert.Equal(Local(10, 22, 0, 1, 2027), Timetable.Next(once, Berlin, T0, null));
        Assert.Null(Timetable.Next(once, Berlin, Local(11, 0, 0, 1, 2027), null));
        Assert.Null(Timetable.Next(Config(x => (x.Schedule, x.AtBoot) = (Timetable.None, true)), Berlin, T0, null));
    }

    // ---- Katalog ----

    [Fact]
    public void Index_von_winget()
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using (var sql = db.CreateCommand())
        {
            sql.CommandText = """
                CREATE TABLE ids(id TEXT); CREATE TABLE names(name TEXT); CREATE TABLE monikers(moniker TEXT); CREATE TABLE versions(version TEXT); CREATE TABLE tags(tag TEXT); CREATE TABLE tags_map(manifest INT, tag INT);
                CREATE TABLE manifest(id INT, name INT, moniker INT, version INT);
                INSERT INTO ids VALUES ('TheDocumentFoundation.LibreOffice'), ('bad id & x'); INSERT INTO names VALUES ('LibreOffice alt'), ('LibreOffice'); INSERT INTO monikers VALUES ('libreoffice');
                INSERT INTO versions VALUES ('9.8.1'), ('26.2.4.2'), ('25.8.5'); INSERT INTO tags VALUES ('office');
                INSERT INTO manifest VALUES (1, 1, NULL, 1), (1, 2, 1, 2), (1, 1, NULL, 3), (2, 1, NULL, 1); INSERT INTO tags_map VALUES (2, 1);
                """;
            sql.ExecuteNonQuery();
        }
        var p = Assert.Single(PackageLists.ReadWinget(db));
        Assert.Equal(("TheDocumentFoundation.LibreOffice", "LibreOffice", "The Document Foundation", "libreoffice", "office"), (p.PackageId, p.Name, p.Publisher, p.Moniker, p.Tags));
        Assert.Equal(["26.2.4.2", "25.8.5", "9.8.1"], p.Versions);
    }

    [Fact]
    public async Task Listen_von_Homebrew()
    {
        static MemoryStream Json(string text) => new(Encoding.UTF8.GetBytes(text));
        var cask = Assert.Single(await PackageLists.BrewAsync("cask", Json("""[{"token":"firefox","name":["Mozilla Firefox"],"desc":"Web\u0000 browser","homepage":"https://www.example.org/x","version":"162.0,de","disabled":false},{"token":"alt","name":["Alt"],"version":"1","disabled":true}]"""), default));
        Assert.Equal(("firefox", "Mozilla Firefox", "example.org"), (cask.PackageId, cask.Name, cask.Publisher));
        Assert.Equal(["162.0"], cask.Versions);
        Assert.DoesNotContain('\0', cask.Description);
        var formula = Assert.Single(await PackageLists.BrewAsync("brew", Json("""[{"name":"jq","desc":"JSON","homepage":null,"versions":{"stable":"1.8.1"},"aliases":["jquery-cli"]}]"""), default));
        Assert.Equal(("jq", "jquery-cli"), (formula.PackageId, formula.Tags));
    }

    private static byte[] Pack(string text)
    {
        using var packed = new MemoryStream();
        using (var stream = new System.IO.Compression.BrotliStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true)) stream.Write(Encoding.UTF8.GetBytes(text));
        return packed.ToArray();
    }

    [Fact]
    public void Repositorys_werden_zu_einer_Liste()
    {
        PackageFeedEntity Feed(string label, string system, string text) => new() { Id = label, Manager = "apt", Label = label, Systems = [system], Data = Pack(text) };
        var list = PackageLists.Merge("apt", [Feed("Ubuntu noble/main", "Ubuntu 24.04", "curl\t8.5.0-2\tcommand line tool\n; rm -rf\t1\tx\n"), Feed("Debian trixie/main", "Debian 13", "curl\t8.14.1-2 8.12.0-1\tcommand line tool\n")]);
        var curl = Assert.Single(list);
        Assert.Equal(["8.14.1-2", "8.12.0-1", "8.5.0-2"], curl.Versions);
        Assert.Equal(["Debian 13", "Ubuntu 24.04"], curl.Systems);
        Assert.Equal("Ubuntu noble/main, Debian trixie/main", curl.Origin);
    }

    // ---- Kiosk ----

    [Fact]
    public void Stand_eines_Programms_im_Kiosk()
    {
        ConfigPackage p = new(Chrome, "Google Chrome");
        KioskItemDto Of(PackageStand stand, PackageJobEntity? job = null, bool excepted = false) => PackageKiosk.Item(p, "WinGet", stand, job, T0, "159.0", excepted);
        PackageJobEntity Job(string state, string action = PackageRules.Install, int minutes = 5) => new() { PackageId = Chrome, State = state, Action = action, AtUtc = T0.AddMinutes(minutes), Cause = InstallCauses.Unknown };

        Assert.Equal((KioskStates.None, (string?)null, "159.0"), Of(Stand()) is var none ? (none.State, none.Installed, none.Version) : default);
        Assert.Equal((KioskStates.Update, "150.0", "159.0"), Of(Stand([App(Chrome, "150.0", "159.0")])) is var update ? (update.State, update.Installed, update.Version) : default);
        Assert.Equal(KioskStates.Current, Of(Stand([App(Chrome, "159.0")])).State);
        Assert.Equal(KioskStates.Blocked, Of(Stand(), excepted: true).State);
        Assert.Equal(KioskStates.Running, Of(Stand(), Job(PackageJobEntity.Running)).State);
        // Gerade fertig, das Gerät hat seinen Stand aber noch nicht neu gemeldet.
        Assert.Equal(KioskStates.Current, Of(Stand(), Job(PackageJobEntity.Ok)).State);
        Assert.Equal(KioskStates.None, Of(Stand([App(Chrome, "159.0")]), Job(PackageJobEntity.Ok, PackageRules.Uninstall)).State);
        // Danach zählt wieder, was das Gerät sagt.
        Assert.Equal(KioskStates.None, Of(Stand(), Job(PackageJobEntity.Ok, minutes: -5)).State);
        Assert.Equal("Das hat nicht geklappt. Bitte wenden Sie sich an Ihre IT.", Of(Stand(), Job(PackageJobEntity.Failed)).Message);
    }

    [Fact]
    public void Von_Hand_Installiertes_steht_im_Kiosk_als_installiert()
    {
        KioskItemDto Of(string name, string version, string? newest = "26.06", string id = "winget:7zip.7zip", string package = "7-Zip") => PackageKiosk.Item(new(id, package), "WinGet", Stand(null, [Program("HKLM64|x", name, version)]), null, T0, newest, false);
        Assert.Equal((KioskStates.Update, "26.00", "26.06"), Of("7-Zip 26.00 (x64)", "26.00") is var old ? (old.State, old.Installed, old.Version) : default);
        Assert.Equal(KioskStates.Current, Of("7-Zip 26.06 (x64)", "26.06.00").State);
        Assert.Equal(KioskStates.Current, Of("7-Zip 26.00 (x64)", "26.00", null).State);
        Assert.Equal(KioskStates.None, Of("7-Zip Manager", "1").State);
        Assert.Equal(KioskStates.Current, Of("WinMerge x64", "26.06", id: "winget:WinMerge.WinMerge", package: "WinMerge").State);
        // Der Name passt nicht, aber winget hat „schon installiert“ gesagt: kein wortloser Rücksprung auf „Installieren“.
        var said = new PackageJobEntity { PackageId = "winget:a.b", State = PackageJobEntity.Ok, Action = PackageRules.Install, AtUtc = T0.AddMinutes(-5), Code = unchecked((int)0x8A15002B) };
        Assert.Equal(KioskStates.Current, PackageKiosk.Item(new("winget:a.b", "Beispiel"), "WinGet", Stand(), said, T0, "1.0", false).State);
        // Homebrew kann eine App nicht übernehmen, die schon da ist.
        Assert.Equal(KioskStates.Current, Of("Firefox", "150.0", "162.0", "cask:firefox", "Firefox").State);
    }

    [Fact]
    public void Von_Hand_aktualisiert_zaehlt_sofort()
    {
        var app = new AppVersionDto("Mozilla Firefox (x64 de)", Firefox, "150.0", "162.0", "winget") with { Id = "Mozilla.Firefox" };
        Assert.Equal(("162.0", (string?)null), Stand([app], [Program("a", app.Name, "162.0")]).Find(Firefox) is { } now ? (now.Version, now.Available) : default);
        Assert.Equal(("155.0", "162.0"), Stand([app], [Program("a", app.Name, "155.0")]).Find(Firefox) is { } half ? (half.Version, half.Available) : default);
        Assert.Equal(("150.0", "162.0"), Stand([app], [Program("a", app.Name, "150.0")]).Find(Firefox) is { } same ? (same.Version, same.Available) : default);
    }

    [Fact]
    public void Fremde_Programme_mit_moeglichen_Namen_im_Katalog()
    {
        var stand = Stand([App(Firefox, "150.0")], [Program("a", "Mozilla.Firefox", "150.0"), Program("b", "7-Zip 26.00 (x64)", "26.00")]);
        var (program, names) = Assert.Single(stand.Foreign());
        Assert.Equal("b", program.Id);
        Assert.Equal(["7-zip 26.00 (x64)", "7-zip", "7-zip 26.00"], names);
    }

    // ---- Agent ----

    [Fact]
    public void Angemeldeter_Benutzer_mit_erhoehten_Rechten_ohne_festen_Bereich()
    {
        Assert.DoesNotContain("--scope", AppManagers.WingetInstall("install", "Foo.Bar", [], true, [], elevated: true));
        Assert.Contains("--scope", AppManagers.WingetInstall("install", "Foo.Bar", [], true, []));
    }

    [Fact]
    public void Parameter_stehen_nicht_in_der_Anzeige()
    {
        var command = new PackageCommand("winget.exe", ["install", "--id", "Foo.Bar", "--override", "KEY=geheim"], "winget", _ => true) { Extra = ["--override", "KEY=geheim"] };
        Assert.DoesNotContain("geheim", command.Display);
        Assert.StartsWith("winget install --id Foo.Bar", command.Display);
    }

    // ---- Englisch ----

    [Theory]
    [InlineData("Täglich um 09:00, 12:30, 16:00 Uhr", "Daily at 09:00, 12:30, 16:00")]
    [InlineData("Alle 4 Stunden, ab Systemstart", "Every 4 hours, from system start")]
    [InlineData("Einmalig am 10.01.2027 um 22:00 Uhr", "Once on 10.01.2027 at 22:00")]
    [InlineData("Schon auf anderem Weg installiert („7-Zip 26.00“)", "Already installed another way (“7-Zip 26.00”)")]
    [InlineData("Installation auf 3 Geräten eingereiht.", "Installation queued on 3 devices.")]
    [InlineData("Alle 90 Minuten, ab Systemstart, Montag bis Freitag", "Every 90 minutes, from system start, Monday to Friday")]
    [InlineData("Alle 2 Stunden, Samstag", "Every 2 hours, Saturday")]
    [InlineData("Von 150.0 aktualisiert", "Updated from 150.0")]
    public void Zusammengesetzte_Texte_gibt_es_auf_Englisch(string german, string expected) => Assert.Equal(expected, new LanguageStore().Find("en")!.Say(german));
}

/// <summary>Softwarepakete (ab 0.113.0): mehrere Programme unter einem Namen, auch aus verschiedenen Quellen.</summary>
public sealed class SoftwareSetTests
{
    private static readonly PackageSource Winget = new("winget", "WinGet", "windows", ["winget"]), Brew = new("brew", "Homebrew", "macos", ["brew", "cask"]);
    private const string Firefox = "winget:Mozilla.Firefox", Chrome = "winget:Google.Chrome", MacFirefox = "cask:firefox";

    private static SoftwareSetEntity Set(params ConfigPackage[] items) => new() { Id = Guid.NewGuid(), Name = "Standardsoftware", ItemsJson = PackageRules.ToJson(items) };
    private static PackageConfigEntity Config(string source, params ConfigPackage[] lines)
    {
        var c = PackageRules.Fresh(source);
        (c.Name, c.PackagesJson) = ("Test", PackageRules.ToJson(lines));
        return c;
    }

    [Fact]
    public void Eine_Konfiguration_bekommt_nur_die_Programme_ihrer_Quelle()
    {
        var set = Set(new(Firefox, "Firefox"), new(Chrome, "Chrome"), new(MacFirefox, "Firefox"));
        ConfigPackage line = new(SoftwareSets.IdOf(set.Id), set.Name);
        var (windows, mac) = (Config("winget", line), Config("brew", line));
        windows.FromSets = SoftwareSets.For(windows, Winget, [set]);
        mac.FromSets = SoftwareSets.For(mac, Brew, [set]);
        Assert.Equal([Firefox, Chrome], PackageRules.Packages(windows).Select(p => p.Id));
        Assert.Equal([MacFirefox], PackageRules.Packages(mac).Select(p => p.Id));
        Assert.Equal(line.Id, Assert.Single(PackageRules.Lines(windows)).Id);
        Assert.Null(PackageRules.Problem(windows, Winget));
        // Gelöschtes Softwarepaket: nichts tun statt raten.
        Assert.Empty(SoftwareSets.For(windows, Winget, []));
    }

    [Fact]
    public void Ein_einzelner_Eintrag_geht_dem_Softwarepaket_vor()
    {
        var set = Set(new(Firefox, "Firefox"), new(Chrome, "Chrome"));
        var c = Config("winget", new(SoftwareSets.IdOf(set.Id), set.Name), new(Firefox.ToLowerInvariant(), "Firefox ESR", "128.0"));
        c.FromSets = SoftwareSets.For(c, Winget, [set]);
        var all = PackageRules.Packages(c);
        Assert.Equal(2, all.Count);
        Assert.Equal("128.0", all.Single(p => p.Id.Equals(Firefox, StringComparison.OrdinalIgnoreCase)).Version);
    }

    [Fact]
    public void Version_und_Parameter_gibt_es_nur_am_einzelnen_Programm()
        => Assert.Contains("einzelnen Programm", PackageRules.Problem(Config("winget", new ConfigPackage(SoftwareSets.IdOf(Guid.NewGuid()), "Standardsoftware", "1.0")), Winget));

    [Fact]
    public void Ein_Softwarepaket_braucht_Namen_und_Programme_aus_eingerichteten_Quellen()
    {
        Assert.Null(SoftwareSets.Problem(Set(new(Firefox, "Firefox"), new(MacFirefox, "Firefox")), [Winget, Brew]));
        Assert.Contains("mindestens ein Programm", SoftwareSets.Problem(Set(), [Winget]));
        Assert.Contains("keiner eingerichteten Paketquelle", SoftwareSets.Problem(Set(new ConfigPackage(MacFirefox, "Firefox")), [Winget]));
        // Ein Softwarepaket im Softwarepaket gibt es nicht, sonst ginge es im Kreis.
        Assert.NotNull(SoftwareSets.Problem(Set(new ConfigPackage(SoftwareSets.IdOf(Guid.NewGuid()), "Anderes")), [Winget, Brew]));
        var nameless = Set(new ConfigPackage(Firefox, "Firefox"));
        nameless.Name = "";
        Assert.Contains("Name", SoftwareSets.Problem(nameless, [Winget]));
    }

    [Fact]
    public void Ein_Job_merkt_sich_nur_die_Kennung()
    {
        var id = SoftwareSets.IdOf(Guid.NewGuid());
        var o = JobRules.Clean(JobKinds.Install, new() { Source = SoftwareSets.Key, Programs = [new(id, "Standardsoftware")] });
        Assert.Equal(id, Assert.Single(o.Programs!).Id);
        Assert.True(SoftwareSets.Is(id));
        Assert.False(SoftwareSets.Is("set:quatsch") || SoftwareSets.Is(Firefox) || SoftwareSets.Is(null));
    }
}
