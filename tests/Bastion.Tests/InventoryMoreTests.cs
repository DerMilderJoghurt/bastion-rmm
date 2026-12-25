using System.Text;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform.Inventory;
using Bastion.Server.Agents;
using Bastion.Server.Infrastructure;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Bereiche ab 0.78.0: was der Agent aus Registrierung, Dateien und Programmausgaben liest und was der Server daraus macht.</summary>
public class InventoryMoreTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    // ---- Secure Boot ----
    private static Areas.SecureBootFacts Boot(bool on = true, string? status = null, int error = 0, int capable = 0, params string[] has)
        => new(on, status, error, capable, new[] { "windows", "uefi", "rom", "old", "kek" }.ToDictionary(k => k, has.Contains));

    [Fact]
    public void Secure_boot_says_what_is_missing()
    {
        Assert.Equal("Secure Boot ist aus", Areas.SecureBootRow(Boot(on: false)).Text("state"));
        Assert.Equal(("Fehlen", "bad"), State(Areas.SecureBootRow(Boot(status: "NotStarted", has: ["old"]))));
        Assert.Equal(("Teilweise", "warn"), State(Areas.SecureBootRow(Boot(capable: 1, has: ["old", "windows"]))));
        Assert.Equal(("Vorhanden", "ok"), State(Areas.SecureBootRow(Boot(status: "Updated", capable: 2, has: ["old", "windows", "kek", "uefi"]))));
        // Vertraut das Gerät nur Windows, fehlt das Zertifikat für andere Hersteller zu Recht.
        var only = Areas.SecureBootRow(Boot(capable: 2, has: ["windows", "kek"]));
        Assert.Equal(("Vorhanden", "Nicht nötig"), (only.Text("state"), only.Text("uefi")));
        Assert.Equal(("Fehler bei der Umstellung", "0x80070005"), (Areas.SecureBootRow(Boot(error: unchecked((int)0x80070005))).Text("state"), Areas.SecureBootRow(Boot(error: unchecked((int)0x80070005))).Text("error")));
        // Weder die Firmware noch Windows verraten etwas: nicht raten.
        Assert.Equal("Unbekannt", Areas.SecureBootRow(new(true, null, 0, 0, null)).Text("state"));
    }

    private static (string, string) State(AreaRow row) => (row.Text("state"), row.Text("tone"));

    // ---- Härtung ----
    [Fact]
    public void Hardening_reads_the_registry()
    {
        var set = new Dictionary<string, object?>();
        AreaRow Row(string title) => Areas.HardeningRows((path, name) => set.GetValueOrDefault(name), true).Single(r => r.Text("title") == title);
        Assert.Equal(("An", "ok"), State(Row("Benutzerkontensteuerung (UAC)")));
        Assert.Equal(("An", "warn"), State(Row("LLMNR")));
        Assert.Equal("Vorgabe von Windows", Row("LLMNR").Text("origin"));
        (set["EnableLUA"], set["EnableMulticast"], set["LmCompatibilityLevel"], set["UseLogonCredential"]) = (0, 0, 2, 1);
        Assert.Equal(("Aus", "bad"), State(Row("Benutzerkontensteuerung (UAC)")));
        Assert.Equal(("Aus", "ok"), State(Row("LLMNR")));
        Assert.Equal("bad", Row("NTLM bei der Anmeldung").Text("tone"));
        Assert.Equal(("Im Klartext", "bad"), State(Row("Kennwörter im Arbeitsspeicher (WDigest)")));
        Assert.DoesNotContain(Areas.HardeningRows((_, _) => null, null), r => r.Text("title").StartsWith("NetBIOS", StringComparison.Ordinal));
    }

    [Fact]
    public void Attack_surface_rules()
    {
        Assert.Equal(19, Areas.Asr.Select(r => r.Id).Distinct().Count());
        Assert.All(Areas.Asr, r => Assert.True(Guid.TryParse(r.Id, out _)));
        var intune = Areas.IntuneRules("56a863a9-875e-4185-98a7-b882c64b5ce5=1|{d4f940ab-401b-4efc-aadc-ad5f3c50688a}=2|kaputt|x=y").ToList();
        Assert.Equal([("56a863a9-875e-4185-98a7-b882c64b5ce5", 1), ("d4f940ab-401b-4efc-aadc-ad5f3c50688a", 2)], intune);
        var rows = Areas.AsrRows(intune.ToDictionary(r => r.Id, r => (r.Mode, "Intune"), StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.Equal(["Blockiert", "Nicht eingerichtet"], rows.Take(2).Select(r => r.Text("state")));
        Assert.Equal("Nur protokolliert", rows.Single(r => r.Text("title") == "Office startet andere Programme").Text("state"));
    }

    [Fact]
    public void Audit_policy_compares_with_the_recommendation()
    {
        var rows = Areas.AuditRows(new Dictionary<int, int> { [0x15] = 3, [0x17] = 1, [0x16] = 1 });
        Assert.Equal([("Anmeldung", "Erfolg und Fehlschlag", "ok"), ("Abmeldung", "Erfolg", ""), ("Kontosperrung", "Erfolg", "warn")], rows.Select(r => (r.Text("title"), r.Text("state"), r.Text("tone") ?? "")));
        Assert.Equal(Guid.Parse("0CCE9215-69AE-11D9-BED3-505054503030"), Areas.AuditGuid(0x15));
        Assert.Equal(Areas.Audits.Length, Areas.Audits.Select(a => a.Id).Distinct().Count());
        Assert.Equal(Areas.Audits.Length, Areas.Audits.Select(a => a.Title).Distinct().Count());
    }

    [Fact]
    public void App_access_follows_the_switches_above_it()
    {
        var rows = Areas.AccessRows([
            new("webcam", null, null, false, "Allow"), new("webcam", "anna", null, false, "Allow"), new("webcam", "anna", "MSTeams_8wekyb3d8bbwe", false, "Allow"), new("webcam", "ben", "MSTeams_8wekyb3d8bbwe", false, "Allow"),
            new("webcam", "anna", "NonPackaged", true, "Deny"), new("webcam", "anna", "C:#Program Files#Zoom#Zoom.exe", true, null),
            new("location", null, null, false, "Deny"), new("location", "anna", "Microsoft.WindowsMaps_8wekyb3d8bbwe", false, "Allow")]);
        Assert.Equal(("Erlaubt", "anna\nben"), (rows.Single(r => r.Text("title") == "Microsoft Teams").Text("state"), rows.Single(r => r.Text("title") == "Microsoft Teams").Text("accounts")));
        var zoom = rows.Single(r => r.Text("title") == "Zoom.exe");
        Assert.Equal(("Blockiert, beim Benutzer aus", @"C:\Program Files\Zoom\Zoom.exe"), (zoom.Text("state"), zoom.Text("ident")));
        Assert.Equal("Für das ganze Gerät blockiert", rows.Single(r => r.Text("title") == "Alle Apps").Text("state"));
        Assert.Equal("Blockiert, für alle aus", rows.Single(r => r.Text("title") == "Karten").Text("state"));
    }

    // ---- Laufzeitumgebungen ----
    [Theory]
    [InlineData("JAVA_VERSION=\"1.8.0_391\"\nOS_ARCH=\"amd64\"\n", @"C:\Program Files\Java\jre-1.8", "Java 8", "oracle", "8")]
    [InlineData("IMPLEMENTOR=\"Eclipse Adoptium\"\nJAVA_VERSION=\"21.0.9\"\nOS_ARCH=\"x86_64\"", @"C:\Program Files\Eclipse Adoptium\jdk-21", "Java 21", "temurin", "21")]
    [InlineData("IMPLEMENTOR=\"Ubuntu\"\nJAVA_VERSION=\"17.0.17\"", "/usr/lib/jvm/java-17", "Java 17", "java", "17")]
    public void Java_from_its_release_file(string file, string home, string title, string product, string cycle)
    {
        var row = Areas.JavaRow(file, home, false)!;
        Assert.Equal((title, product, cycle), (row.Text("title"), row.Text("product"), row.Text("cycle")));
        Assert.Null(Areas.JavaRow("SOURCE=x", home, false));
    }

    [Fact]
    public void Versions_become_titles()
    {
        Assert.Equal(["4.8.1", "4.8", "4.7.2", "4.5"], new[] { 533325, 528372, 461814, 378389 }.Select(Areas.FrameworkVersion));
        Assert.Equal(("PowerShell 7.6", "7.6"), (Areas.Pwsh("7.6.1+abc", "x").Text("title"), Areas.Pwsh("7.6.1+abc", "x").Text("cycle")));
        Assert.Equal("Python 3.13", Areas.Python("3.13.11", "64", "x", false).Text("title"));
        SoftwareDto App(string name, string version) => new(name, name, version, "Microsoft Corporation", null, "exe", "machine", null, null, null, true);
        var found = Areas.VisualC([App("Microsoft Visual C++ 2013 Redistributable (x86) - 12.0.40664", "12.0.40664.0"), App("Microsoft Visual C++ v14 Redistributable (x64)", "14.50.35719.0"), App("Microsoft Visual C++ 2022 X64 Minimum Runtime", "14.4")]).ToList();
        Assert.Equal([("Visual C++ 2013", "32"), ("Visual C++ v14", "64")], found.Select(r => (r.Text("title"), r.Text("arch"))));
    }

    [Fact]
    public void Support_of_a_runtime_depends_on_the_day()
    {
        string Rate(string product, string cycle, DateOnly day, string? system = null)
        {
            var row = new Dictionary<string, object> { ["product"] = product, ["cycle"] = cycle };
            if (system is not null) row["system"] = system;
            RuntimeSupport.Rate(row, day);
            return (string)row["state"];
        }
        Assert.Equal("Abgelaufen", Rate("dotnet", "8", Today));
        Assert.Equal("Endet bald", Rate("dotnet", "8", new(2026, 10, 1)));
        Assert.Equal("Unterstützt", Rate("dotnet", "10", Today));
        Assert.Equal("Über das Betriebssystem", Rate("python", "3.8", Today, "1"));
        Assert.Equal("Unbekannt", Rate("dotnet", "99", Today));
    }

    // ---- Programmnutzung ----
    [Fact]
    public void Explorer_remembers_the_last_start()
    {
        var at = new DateTime(2026, 11, 3, 8, 15, 0, DateTimeKind.Utc);
        var data = new byte[72];
        BitConverter.GetBytes(at.ToFileTimeUtc()).CopyTo(data, 60);
        // ROT13 von „{6D809377-…}\7-Zip\7zFM.exe“
        var started = Areas.UserAssist(@"{6Q809377-6NS0-444O-8957-N3773S02200R}\7-Mvc\7mSZ.rkr", data)!;
        Assert.Equal((@"\Program Files\7-Zip\7zFM.exe", at), (started.Path, started.At.UtcDateTime));
        Assert.Null(Areas.UserAssist("HRZR_PGYFRFFVBA", data));
        Assert.Null(Areas.UserAssist(@"P:\n.rkr", new byte[16]));
    }

    [Fact]
    public void Usage_keeps_only_program_and_day()
    {
        SoftwareDto App(string name, string folder) => new(name, name, "1.0", "Beispiel", folder, "exe", "machine", null, new(2025, 1, 1), 5, true);
        var at = new DateTimeOffset(2026, 11, 3, 8, 15, 0, TimeSpan.Zero);
        var rows = Areas.UsageRows([(App("7-Zip 24.08 (x64)", @"C:\Program Files\7-Zip"), [@"C:\Program Files\7-Zip\7zFM.exe", @"C:\Program Files\7-Zip\Uninstall.exe"]), (App("Nie benutzt", @"C:\Program Files\Nie"), [@"C:\Program Files\Nie\nie.exe"]), (App("Treiber", @"C:\Treiber"), [])],
            [new(@"\Program Files\7-Zip\7zFM.exe", null, null, at), new(null, "UNINSTALL.EXE", null, at.AddDays(9))]);
        Assert.Equal(["Nie benutzt", "7-Zip 24.08 (x64)"], rows.Select(r => r.Text("title")));
        // Nur der Tag, damit sich daraus kein Arbeitsablauf lesen lässt. Kein Benutzer in den Zeilen.
        Assert.All(rows, r => Assert.Empty(r.Keys.Except(["title", "last", "version", "maker", "installed", "size"])));
        Assert.Equal(new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), Assert.IsType<long>(rows[1]["last"]));
        Assert.Equal("7-Zip", Areas.PlainName("7-Zip 24.08 (x64)"));
        Assert.True(Areas.IsHelper(@"C:\x\unins000.exe"));
    }

    [Theory]
    [InlineData(1, "Wird benutzt")]
    [InlineData(120, "Seit über 3 Monaten nicht")]
    [InlineData(200, "Seit über 6 Monaten nicht")]
    [InlineData(400, "Seit über 1 Jahr nicht")]
    public void Usage_is_rated_when_shown(int days, string state)
    {
        var row = new Dictionary<string, object> { ["last"] = new DateTimeOffset(Today.AddDays(-days).ToDateTime(new(12, 0)), TimeSpan.Zero).ToUnixTimeMilliseconds() };
        AreaRows.Usage(row, Today);
        Assert.Equal(state, row["state"]);
    }

    [Fact]
    public void Without_a_start_nothing_is_claimed()
    {
        Dictionary<string, object> Installed(int days) => new() { ["installed"] = new DateTimeOffset(Today.AddDays(-days).ToDateTime(new(12, 0)), TimeSpan.Zero).ToUnixTimeMilliseconds() };
        var (old, fresh) = (Installed(300), Installed(10));
        AreaRows.Usage(old, Today);
        AreaRows.Usage(fresh, Today);
        Assert.Equal(("Kein Start festgehalten", "Neu installiert"), (old["state"], fresh["state"]));
        var mac = Areas.MacUsage("Notizen", "kMDItemLastUsedDate = 2026-11-02 08:15:00 +0000\nkMDItemVersion      = \"4.1\"\nkMDItemDateAdded    = (null)");
        Assert.Equal(("4.1", false), (mac.Text("version"), mac.ContainsKey("installed")));
    }

    // ---- Akku ----
    [Fact]
    public void Battery_from_windows_linux_and_mac()
    {
        var windows = Areas.BatteryReport("""<BatteryReport xmlns="x"><Batteries><Battery><Id>BX</Id><Manufacturer>Beispiel</Manufacturer><Chemistry>LiP</Chemistry><DesignCapacity>50000</DesignCapacity><FullChargeCapacity>35000</FullChargeCapacity><CycleCount>412</CycleCount></Battery></Batteries></BatteryReport>""").Single();
        Assert.Equal(("Nachgelassen", 70L, "Lithium-Polymer"), (windows.Text("state"), Convert.ToInt64(windows["health"]), windows.Text("kind")));
        var files = new Dictionary<string, string> { ["voltage_min_design"] = "11400000", ["charge_full_design"] = "5000000", ["charge_full"] = "2500000", ["technology"] = "Li-ion" };
        var linux = Areas.BatteryFolder(files.GetValueOrDefault)!;
        Assert.Equal(("Verbraucht", 50L, 57000L), (linux.Text("state"), Convert.ToInt64(linux["health"]), Convert.ToInt64(linux["design"])));
        var mac = Areas.MacBattery("""{"SPPowerDataType":[{"sppower_battery_health_info":{"sppower_battery_cycle_count":143,"sppower_battery_health_maximum_capacity":"91%"}},{"x":1}]}""").Single();
        Assert.Equal(("Gut", 91L), (mac.Text("state"), Convert.ToInt64(mac["health"])));
        Assert.Null(Areas.BatteryFolder(_ => null));
    }

    // ---- Gerätealter ----
    [Theory]
    [InlineData("Intel(R) Core(TM) i5-6500 CPU @ 3.20GHz", 2015)]
    [InlineData("11th Gen Intel(R) Core(TM) i5-1135G7 @ 2.40GHz", 2021)]
    [InlineData("Intel(R) Core(TM) i7-8650U CPU", 2018)]
    [InlineData("13th Gen Intel(R) Core(TM) i5-13500", 2023)]
    [InlineData("Intel(R) Xeon(R) Silver 4314 CPU @ 2.40GHz", 2021)]
    [InlineData("AMD Ryzen 7 PRO 8840U", 2024)]
    [InlineData("Apple M4 Pro", 2024)]
    [InlineData("Irgendein Prozessor", null)]
    [InlineData("", null)]
    public void Processor_tells_the_year(string cpu, int? year) => Assert.Equal(year, DeviceAge.CpuYear(cpu));

    [Fact]
    public void Age_trusts_the_processor_more_than_the_bios()
    {
        // Ein BIOS-Update von 2025 macht ein Gerät mit Prozessor von 2015 nicht neu.
        var old = DeviceAge.Of("Intel(R) Core(TM) i5-6500 CPU", "2025-03-11", "OfficeDesk", Today)!;
        Assert.Equal((2016, 10, "Austauschen", "Prozessor und BIOS"), (old.Year, old.Years, old.State, old.Source));
        Assert.Equal(("BIOS", "Bald austauschen"), (DeviceAge.Of("Unbekannt", "2021-05-01", null, Today)!.Source, DeviceAge.Of("Unbekannt", "2021-05-01", null, Today)!.State));
        Assert.Null(DeviceAge.Of(null, "1970-01-01", null, Today));
        Assert.Equal(2024, DeviceAge.Of("Apple M4 Pro", null, "MacBook Pro (14 Zoll, 2024)", Today)!.Year);
    }

    // ---- Computername ----
    [Theory]
    [InlineData("BUERO-PC-01", true, true)]
    [InlineData("", true, false)]
    [InlineData("BÜRO", true, false)]
    [InlineData("PC 1", true, false)]
    [InlineData("-PC", true, false)]
    [InlineData("12345", true, false)]
    [InlineData("SECHZEHN-ZEICHEN", true, false)]
    [InlineData("SECHZEHN-ZEICHEN", false, true)]
    public void Computer_name_rules(string name, bool windows, bool ok) => Assert.Equal(ok, ComputerNames.Problem(name, windows) is null);

    [Fact]
    public void Services_that_depend_on_the_name()
    {
        Assert.True(ComputerNames.Of(["Spooler", "NTDS"]).Single().Blocks);
        Assert.False(ComputerNames.Of(["MSSQL$WAWI"]).Single().Blocks);
        Assert.Equal([true, false], ComputerNames.Of(["W3SVC", "MSExchangeIS"]).Select(r => r.Blocks));
        Assert.True(ComputerNames.Of(["pve-cluster.service"]).Single().Blocks);
        Assert.Empty(ComputerNames.Of(["Spooler", "MSDTC"]));
    }

    [Fact]
    public void Hosts_file_keeps_everything_else()
    {
        const string text = "127.0.0.1 localhost\n127.0.1.1\talt.example.com alt # alt bleibt im Kommentar\n10.0.0.5 alt\n::1 alt\n127.0.1.1 altbau";
        Assert.Equal("127.0.0.1 localhost\n127.0.1.1\tneu.example.com neu # alt bleibt im Kommentar\n10.0.0.5 alt\n::1 neu\n127.0.1.1 altbau", ComputerNameActions.HostsFor(text, "alt", "neu"));
        Assert.Equal(text, ComputerNameActions.HostsFor(text, "", "neu"));
        Assert.NotEmpty(ComputerNameActions.Reason(5, true));
    }

    // ---- Vergleich ----
    private static string Json(object value) => System.Text.Json.JsonSerializer.Serialize(value, System.Text.Json.JsonSerializerOptions.Web);

    [Fact]
    public void Same_program_in_two_versions_is_one_line()
    {
        SoftwareDto App(string name, string version) => new(name, name, version, "Beispiel", null, "exe", "machine", null, null, null, true);
        var rows = DeviceCompare.Software(Json(new[] { App("7-Zip 24.08 (x64)", "24.08"), App("Greenshot 1.3.301", "1.3.301"), App("Nur hier", "1") }), Json(new[] { App("7-Zip 26.01 (x64)", "26.01"), App("greenshot 1.3.301", "1.3.301") }));
        Assert.Equal([("7-Zip (x64)", "24.08", "26.01", false), ("Greenshot", "1.3.301", "1.3.301", true), ("Nur hier", "1", null, false)], rows.Select(r => (r.Entry!, r.A, r.B, r.Same)));
        Assert.Equal("Programm", DeviceCompare.ProgramKey("Programm version 2.5.1", "2.5.1"));
        Assert.Equal("2.5.1", DeviceCompare.ProgramKey("2.5.1", "2.5.1"));
    }

    [Fact]
    public void Services_per_logon_match_across_devices()
    {
        ServiceDto Service(string name, string display, string start) => new(name, display, "running", start, 5, null);
        var rows = DeviceCompare.Services(Json(new[] { Service("CDPUserSvc_1a2b3", "Plattformdienst_1a2b3", "auto"), Service("Spooler", "Druckwarteschlange", "auto") }), Json(new[] { Service("CDPUserSvc_9f8e7", "Plattformdienst_9f8e7", "auto"), Service("Spooler", "Druckwarteschlange", "disabled") }));
        Assert.Equal([("CDPUserSvc", "Plattformdienst", true), ("Spooler", "Druckwarteschlange", false)], rows.Select(r => (r.Group, r.Entry!, r.Same)));
        Assert.Equal("Deaktiviert\nLäuft", rows[1].B);
    }

    [Fact]
    public void Areas_compare_by_entry_or_by_column()
    {
        var hardening = SystemAreas.All.First(a => a.Key == "hardening");
        var rows = DeviceCompare.Area(hardening, """[{"title":"LLMNR","kind":"Namensauflösung","state":"An","note":"a"}]""", """[{"title":"LLMNR","kind":"Namensauflösung","state":"Aus","note":"b"},{"title":"Neu","state":"An"}]""");
        Assert.Equal([("LLMNR", "An", "Aus"), ("Neu", null, "An")], rows.Select(r => (r.Fact!, r.A, r.B)));
        var boot = DeviceCompare.Area(SystemAreas.All.First(a => a.Key == "secureboot"), """[{"title":"An","state":"Vorhanden","note":"x"}]""", """[{"title":"An","state":"Fehlen"}]""");
        Assert.Equal([("Secure Boot", true), ("Zertifikate von 2023", false)], boot.Select(r => (r.Fact!, r.Same)));
        // Hat ein Gerät dazu noch nichts gemeldet, wäre jeder Unterschied erfunden.
        Assert.Empty(DeviceCompare.Area(hardening, "[]", null));
        Assert.NotEmpty(DeviceCompare.Areas);
    }

    [Fact]
    public void Serial_numbers_and_free_space_are_no_difference()
    {
        Bastion.Server.Data.AgentEntity Device(string serial, long free) => new() { Hostname = serial, OsPlatform = "windows", SerialNumber = serial, Manufacturer = "Beispiel", Model = "Modell", TotalMemoryBytes = 1L << 34, DrivesJson = System.Text.Json.JsonSerializer.Serialize(new[] { new DriveDto("C:", null, "NTFS", 500L << 30, free, true, true) }) };
        var rows = DeviceCompare.Facts(Device("A1", 100L << 30), Device("B2", 200L << 30));
        Assert.All(rows, r => Assert.True(r.Same, r.Fact));
        Assert.True(rows.Single(r => r.Fact == "Seriennummer").Own);
        Assert.Contains("500 GB", rows.Single(r => r.Fact == "C:").A);
    }
}
