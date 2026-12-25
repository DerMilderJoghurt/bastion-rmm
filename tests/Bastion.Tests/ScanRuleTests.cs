using Bastion.Server.Recent;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Schwachstellen ab 0.70.1: Häufigkeit, ignorierte Ordner, Fortschritt, Filter. Dazu das Betriebssystem in drei Teilen.</summary>
public class ScanRuleTests
{
    private static readonly TimeZoneInfo Berlin = Bastion.Server.Assignments.ScheduleZones.DeviceZone("Europe/Berlin (UTC+01:00)")!;
    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(new DateTime(2026, 12, day, hour, minute, 0), TimeSpan.FromHours(1));

    // ---------- Ordner ----------

    [Theory]
    [InlineData(@"c:/Daten//Archiv/", @"C:\Daten\Archiv")]
    [InlineData(@" ""C:\Users\*\Downloads"" ", @"C:\Users\*\Downloads")]
    [InlineData("/srv//archiv/", "/srv/archiv")]
    [InlineData(@"node_modules\", "node_modules")]
    [InlineData("D:", @"D:\")]
    [InlineData(@"\\server\freigabe", null)]
    [InlineData(@"%USERPROFILE%\Downloads", null)]
    [InlineData(@"Daten\Archiv", null)]
    [InlineData(@"C:\Daten\..\Windows", null)]
    [InlineData("C:Daten", null)]
    [InlineData("*", null)]
    [InlineData("a\0b", null)]
    [InlineData("", null)]
    public void Ordner_werden_geprueft_und_vereinheitlicht(string text, string? saved)
    {
        Assert.Equal(saved, FolderPattern.Read(text, out var error, out _));
        Assert.Equal(saved is null, error is not null);
    }

    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:\*", true)]
    [InlineData("Windows", true)]
    [InlineData(@"C:\Program Files", true)]
    [InlineData(@"C:\Program Files\Beispiel", false)]
    public void Wer_fast_alles_ausnimmt_bekommt_einen_Hinweis(string text, bool warns)
    {
        FolderPattern.Read(text, out var error, out var warning);
        Assert.Null(error);
        Assert.Equal(warns, warning is not null);
    }

    [Theory]
    [InlineData(@"C:\Users\*\Downloads", @"c:\users\erika\downloads\alt\setup.exe", true, true)]
    [InlineData(@"C:\Users\*\Downloads", @"C:\Users\erika\a\Downloads\setup.exe", true, false)] // * bleibt in einer Ebene
    [InlineData(@"C:\Daten", @"C:\Daten2\x.exe", true, false)]
    [InlineData("node_modules", "/srv/app/node_modules/x/y.js", false, true)]
    [InlineData("node_modules", "/srv/app/my_node_modules/y.js", false, false)]
    [InlineData("/srv/Archiv", "/srv/archiv/x", false, false)]
    [InlineData(@"C:\", @"C:\x.exe", true, true)]
    [InlineData(@"C:\a.b", @"C:\aXb\x.exe", true, false)]
    public void Ordner_treffen_auch_alles_darunter(string pattern, string file, bool ignoreCase, bool hit) => Assert.Equal(hit, new FolderPattern(pattern, ignoreCase).Contains(file));

    [Fact]
    public void Ganzer_Ordner_wird_erkannt()
    {
        Assert.True(new FolderPattern(@"C:\", true).IsFolder(@"C:\"));
        Assert.True(new FolderPattern("cache", true).IsFolder(@"D:\Programme\Cache\"));
        Assert.False(new FolderPattern(@"C:\Daten", true).IsFolder(@"C:\Daten\Archiv"));
    }

    [Fact]
    public void Ordner_am_Fund_nennt_die_Ebene_und_achtet_auf_das_System()
    {
        var customer = Guid.NewGuid();
        ScopedFolder[] folders = [new("customer", customer, new("/srv/archiv")), new("global", Guid.Empty, new("tmp"))];
        Assert.Equal($"customer:{customer}", new FolderFilter(folders, "linux").Find("/srv/archiv/a/b")!.Key);
        Assert.Null(new FolderFilter(folders, "linux").Find("/srv/ARCHIV/a"));
        Assert.NotNull(new FolderFilter(folders, "macos").Find("/srv/ARCHIV/a"));
        Assert.Null(new FolderFilter(folders, "linux").Find(null));
        Assert.Equal(["/srv/archiv"], new ScanFolderList { Folders = [new("/srv/archiv/"), new("/srv/archiv"), new("..")] }.Clean().Folders.Select(f => f.Path));
    }

    // ---------- Häufigkeit ----------

    [Fact]
    public void Ohne_Zeitfenster_zaehlt_nur_der_Abstand()
    {
        Assert.Null(new ScanPlan { Hours = 0 }.Next(null, At(10, 12), null, Berlin));
        Assert.Equal(At(10, 12), new ScanPlan { Hours = 3 }.Next(null, At(10, 12), null, Berlin));
        Assert.Equal(At(10, 13), new ScanPlan { Hours = 3 }.Next(At(10, 10), At(10, 12), null, Berlin));
    }

    [Fact]
    public void Zeitfenster_ueber_Mitternacht()
    {
        var plan = new ScanPlan { Hours = 24, From = 22, To = 5 }.Clean();
        // Fällig am Mittag, also erst am Abend.
        Assert.Equal(At(11, 22), plan.Next(At(10, 12), At(11, 13), At(10, 8), Berlin));
        Assert.Equal(At(11, 23, 30), plan.Next(At(10, 12), At(11, 23, 30), At(10, 8), Berlin));
        Assert.Equal(At(12, 1), plan.Next(At(10, 12), At(12, 1), At(10, 8), Berlin));
    }

    [Fact]
    public void Verpasstes_Zeitfenster_wird_nachgeholt()
    {
        var plan = new ScanPlan { Hours = 24, From = 1, To = 4 };
        // Fällig in der Nacht zum 12., das Gerät kam erst um 8 Uhr.
        Assert.Equal(At(12, 9), plan.Next(At(10, 12), At(12, 9), At(12, 8), Berlin));
        // War es dabei an, wartet es auf die nächste Nacht.
        Assert.Equal(At(13, 1), plan.Next(At(10, 12), At(12, 9), At(12, 2), Berlin));
    }

    [Fact]
    public void Unsinnige_Plaene_werden_geradegerueckt()
    {
        Assert.Equal(new ScanPlan { Hours = ScanPlan.MaxHours }, new ScanPlan { Hours = 999999, From = 24, To = 3 }.Clean());
        Assert.Equal(0, new ScanPlan { Hours = -4, From = 1, To = 2 }.Clean().To);
        Assert.Equal("Alle 5 Stunden, 22 bis 5 Uhr", new ScanPlan { Hours = 5, From = 22, To = 5 }.Text);
        Assert.Equal("Stündlich", new ScanPlan { Hours = 1 }.Text);
        Assert.Equal("Alle 3 Tage", ScanPlan.HoursText(72));
    }

    // ---------- Fortschritt ----------

    [Fact]
    public void Fortschritt_kommt_nur_von_neuen_Agents_und_bleibt_in_Grenzen()
    {
        VulnScanDto State(ScanProgressDto? p) => new(true, 0, Progress: p);
        Assert.Null(VulnScans.Read(State(null)).Percent);
        var half = VulnScans.Read(State(new(ScanProgressDto.Folders, 0.5, true, @"C:\", 1234)));
        Assert.InRange(half.Percent!.Value, 40, 55);
        Assert.Contains("Laufwerk C:, 1.234 Ordner", half.Step);
        Assert.True(half.About);
        Assert.InRange(VulnScans.Read(State(new(ScanProgressDto.Folders, double.NaN))).Percent!.Value, 0, 10);
        Assert.InRange(VulnScans.Read(State(new(ScanProgressDto.Folders, 7, false, "C:"))).Percent!.Value, 80, 99);
    }

    // ---------- Fehlalarme ----------

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Microsoft\EdgeUpdate\1.3.215.9\msedgeupdate.dll", "1.3.215.9", true)]
    [InlineData(@"C:\Program Files (x86)\Google\Update\GoogleUpdate.exe", "1.3.36.1", true)]
    [InlineData(null, "1.3.215.9", true)]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "143.0.3650.96", false)]
    [InlineData(null, "143.0.3650.96", false)]
    public void Updater_ist_kein_Browser(string? path, string version, bool updater)
        => Assert.Equal(updater, KnownPrograms.IsUpdater(path, KnownPrograms.Find("Microsoft Edge", version, "Microsoft Corporation")!));

    // ---------- Filter am Gerät ----------

    [Fact]
    public void Filter_findet_Programme_und_angefangene_CVE()
    {
        VulnProgramEntity[] programs = [new() { Id = 1, Name = "Beispiel Editor", Group = "Beispiel Editor", Kind = "installed" }, new() { Id = 2, Name = "Muster Player", Group = "Muster Player", Kind = "portable" }];
        var range = CveId.Range("CVE-2025-80")!.First();
        VulnHit[] hits = [new(1, range.From, 4, true, false), new(1, 5, 2, false, false), new(2, 5, 3, false, false)];
        List<VulnHit> Pick(VulnFilter f, string? update = null) => VulnView.Pick(programs, hits, f, Picked.Parse(update), id => id == 2);
        Assert.Equal(3, Pick(new()).Count);
        Assert.Equal([hits[0]], Pick(new(Query: "2025-80")));
        Assert.Equal([hits[2]], Pick(new(Query: "player")));
        Assert.Equal([hits[0], hits[2]], Pick(new(Severity: Picked.Parse("3"))));
        Assert.Equal([hits[0]], Pick(new(Severity: Picked.Parse("9"))));
        Assert.Equal([hits[2]], Pick(new(Kind: Picked.Parse("portable"))));
        Assert.Equal([hits[2]], Pick(new(), "true"));
        // Ausgeschlossen heißt: alles außer dem.
        Assert.Equal([hits[1]], Pick(new(Severity: Picked.Parse("!3"))));
        Assert.Equal([hits[1]], Pick(new(Severity: Picked.Parse("!9"), Kind: Picked.Parse("!portable"))));
        var counts = VulnCounts.Of(hits);
        // Dieselbe CVE in zwei Programmen zählt einmal, die Funde zählen beide.
        Assert.Equal((1, 1, 2, 3), (counts.Critical, counts.Medium, counts.Total, counts.Findings));
        // Bedingte zählen für sich. Steckt die CVE woanders ohne Bedingung, zählt sie normal.
        VulnHit[] maybe = [new(1, 7, 4, true, true, true), new(1, 8, 3, false, false, true), new(2, 8, 3, false, false)];
        counts = VulnCounts.Of(maybe);
        Assert.Equal((0, 1, 0, 1, 1), (counts.Critical, counts.High, counts.Exploited, counts.Findings, counts.Conditional));
    }

    // ---------- Betriebssystem ----------

    [Theory]
    [InlineData("windows", "Microsoft Windows 11 Pro 25H2", "25H2", "26200.7462", "10.0.26200.0", "Windows 11 Pro", "25H2", "26200.7462")]
    [InlineData("windows", "Windows Server 2019 Standard", null, null, "10.0.17763.0", "Windows Server 2019 Standard", null, "17763.0")]
    [InlineData("linux", "Debian GNU/Linux 13 (trixie)", null, null, "Linux 6.12.43+deb13-amd64", "Debian GNU/Linux", "13 (trixie)", "6.12.43")]
    [InlineData("linux", "Arch Linux", null, null, null, "Arch Linux", null, null)]
    [InlineData("macos", "macOS 26.2", "26.2", "25C56", "26.2", "macOS", "26.2", "25C56")]
    [InlineData("windows", null, " ", null, null, null, null, null)]
    public void Betriebssystem_in_drei_Teilen(string platform, string? text, string? display, string? build, string? version, string? name, string? feature, string? number)
        => Assert.Equal(new OsParts(name, feature, number), OsParts.Of(new AgentEntity { OsPlatform = platform, OsDescription = text!, OsDisplayVersion = display, OsBuild = build, OsVersion = version! }));

    [Theory]
    [InlineData("Device 1234:1111 (rev 02)", "Virtuelle Grafikkarte von QEMU/Bochs (1234:1111)")]
    [InlineData("Beispiel Grafik 1234", "Beispiel Grafik 1234")]
    public void Grafikkarte_ohne_Namen(string name, string shown) => Assert.Equal(shown, DeviceOverview.GpuName(name));
}
