using System.Globalization;
using Bastion.Agent.Platform.Inventory;
using Bastion.Server.Agents;
using Bastion.Server.Infrastructure;
using Bastion.Server.Queue;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Bereiche aus <see cref="SystemAreas"/>: Beschreibung, Aktionen und was der Agent aus Dateien und Programmausgaben liest.</summary>
public class AreaTests
{
    // ---- Beschreibung und Aktionen ----
    [Fact]
    public void Areas_are_described_completely()
    {
        // Diese Namen belegt die Tabelle im Inventar selbst.
        string[] taken = ["name", "customer", "site", "seen"];
        Assert.All(SystemAreas.All, a =>
        {
            Assert.InRange(a.Kind.Length, 1, 32);
            Assert.Contains(a.Group, SystemAreas.Groups);
            Assert.NotEmpty(a.None);
            Assert.Equal(a.Columns.Count, a.Columns.Select(c => c.Key).Distinct().Count());
            Assert.Empty(a.Columns.Select(c => c.Key).Intersect(taken));
            Assert.All(a.Columns, c => Assert.Contains(c.Type, new[] { "", "mono", "num", "bytes", "rate", "date", "day", "badge", "lines", "hidden" }));
            Assert.Contains(a.Columns, c => c.Key == "title");
        });
        Assert.Equal(SystemAreas.All.Count, SystemAreas.All.Select(a => a.Kind).Distinct().Count());
        Assert.Equal(InfraSection.All.Count, InfraSection.All.Select(s => s.Key).Distinct().Count());
    }

    [Fact]
    public void Every_area_action_is_logged_and_has_a_right()
    {
        Assert.Equal(SystemOps.All.Count, SystemOps.All.Select(o => (o.Area, o.Op)).Distinct().Count());
        Assert.All(SystemOps.All, o =>
        {
            Assert.Contains(Permissions.All, p => p.Key == o.Permission);
            // Vorgemerkt wird nur, was etwas ändert, und jede Änderung steht im Activity Feed.
            Assert.True(o.Audit is not null || !o.Queue, $"{o.Area} {o.Op}");
            if (o.Audit is null) return;
            Assert.NotEqual(o.Audit, AuditActions.Describe(o.Audit));
            Assert.NotNull(o.Text);
            Assert.NotNull(o.Text(new()));
        });
        Assert.Null(SystemOps.Find("sys.cron", "rm"));
        Assert.Equal(["inspect", "save", "delete"], SystemOps.Allowed("sys.cron", p => p is Permissions.AutostartEditTasks or Permissions.AutostartEditDelete));
    }

    [Fact]
    public void Rows_from_a_device_are_cleaned()
    {
        var area = SystemAreas.All.First(a => a.Kind == "sys.cron");
        Assert.Equal("""[{"title":"a","tone":"ok"},{"title":"Ja"}]""", AreaRows.Normalize(area, """[{"title":"a\u0000","tone":"ok","fremd":"x"},5,{"title":true},{"title":"  "},{}]"""));
        Assert.EndsWith(" \\u2026\"}]", AreaRows.Normalize(area, $$"""[{"title":"{{new string('x', 5000)}}"}]"""));
        Assert.Throws<System.Text.Json.JsonException>(() => AreaRows.Normalize(area, "{}"));
        Assert.Empty(AreaRows.Read(null));
    }

    [Fact]
    public void Old_backup_runs_stay()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        string Run(string title, int days, string state) => $$"""{"product":"P","title":"{{title}}","start":{{now.AddDays(-days).ToUnixTimeMilliseconds()}},"state":"{{state}}"}""";
        var rows = AreaRows.Read(AreaRows.KeepRuns($"[{Run("A", 1, "alt")},{Run("A", 30, "alt")},{Run("A", 500, "alt")}]", $"[{Run("A", 1, "neu")},{Run("B", 0, "neu")}]", now)).Select(r => $"{r["title"]} {r["state"]}");
        Assert.Equal(["B neu", "A neu", "A alt"], rows);
    }

    // ---- Programme ----
    [Fact]
    public void Browser_extensions()
    {
        var root = Directory.CreateTempSubdirectory("bastion-ext").FullName;
        try
        {
            void File_(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!); File.WriteAllText(Path.Combine(root, path), text); }
            File_("Default/Preferences", """{"profile":{"name":"Büro"},"extensions":{"settings":{"aaa":{"location":1,"path":"aaa/1.0_0","state":1},"bbb":{"location":4,"disable_reasons":[],"manifest":{"name":"Selbst gebaut","version":"0.1"}},"ccc":{"location":5,"manifest":{"name":"Fest"}},"ddd":{"location":1,"manifest":{"name":"Design","theme":{}}},"eee":{"location":7,"disable_reasons":[1],"manifest":{"name":"Per Richtlinie","version":"2"}}}}}""");
            File_("Default/Extensions/aaa/1.0_0/manifest.json", """{"name":"__MSG_appName__","version":"1.0","default_locale":"en","permissions":["tabs"],"host_permissions":["https://example.com/*"]}""");
            File_("Default/Extensions/aaa/1.0_0/_locales/en/messages.json", """{"appname":{"message":"Notizen"}}""");
            var rows = Areas.ChromiumExtensions(Path.Combine(root, "Default"), "Chrome", "anna").OrderBy(r => r.Text("ident")).ToList();
            Assert.Equal(["Notizen|An|Store|Büro", "Selbst gebaut|An, nicht aus dem Store|Entwicklermodus, von Hand geladen|Büro", "Per Richtlinie|Aus|Richtlinie|Büro"], rows.Select(r => $"{r.Text("title")}|{r.Text("state")}|{r.Text("origin")}|{r.Text("profile")}"));
            Assert.Equal("tabs\nhttps://example.com/*", rows[0].Text("rights"));

            File_("abc.default/extensions.json", """{"addons":[{"id":"a@example.com","type":"extension","location":"app-profile","active":true,"signedState":2,"version":"3","defaultLocale":{"name":"Leser"},"sourceURI":"https://addons.mozilla.org/x.xpi"},{"id":"b","type":"extension","location":"app-builtin"},{"id":"c","type":"theme","location":"app-profile"},{"id":"d@example.com","type":"extension","location":"app-profile","active":true,"signedState":0}]}""");
            Assert.Equal(["Leser|An|Store", "d@example.com|An, ohne Signatur|Nicht aus dem Store"], Areas.FirefoxExtensions(Path.Combine(root, "abc.default"), "anna").Select(r => $"{r.Text("title")}|{r.Text("state")}|{r.Text("origin")}"));
            Assert.Empty(Areas.FirefoxExtensions(root, "anna"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Other_remote_tools()
    {
        var rows = Areas.Tools([("AnyDesk", "9.0"), ("TeamViewer Host", "15"), ("RealVNC Viewer 7", "7"), ("Guitar Pro", "8")], new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "anydesk", "gui", "MeshAgent" });
        Assert.Equal(["TeamViewer|Installiert", "AnyDesk|Läuft", "MeshCentral|Läuft ohne Installation"], rows.Select(r => $"{r.Text("title")}|{r.Text("state")}"));
    }

    [Theory]
    [InlineData("O365ProPlusRetail", "Microsoft 365 Apps for Enterprise")]
    [InlineData("O365HomePremRetail", "Microsoft 365 Family oder Single")]
    [InlineData("Office 24, Office24ProPlus2024VL_MAK_AE edition", "Office Pro Plus 2024")]
    [InlineData("VisioProRetail", "Visio Professional")]
    [InlineData("Etwas anderes", "Etwas anderes")]
    public void Office_products(string id, string expected) => Assert.Equal(expected, Areas.OfficeName(id));

    // ---- Gerät ----
    [Theory]
    [InlineData(@"USB\VID_0951&PID_1666\1", "DiskDrive", "disk", true)]
    [InlineData(@"USB\VID_05E3&PID_0610\1", "USB", "usbhub3", false)]
    [InlineData(@"USB\VID_046D&PID_C52B\1", "USB", "usbccgp", false)]
    [InlineData(@"USBSTOR\DISK&VEN\1", "DiskDrive", "disk", true)]
    [InlineData(@"BTHENUM\DEV_001122334455\1", "Bluetooth", "", true)]
    [InlineData(@"PCI\VEN_8086\1", "Net", "e1i68x64", false)]
    [InlineData(@"DISPLAY\ACM0001\1", "Monitor", "monitor", true)]
    public void Attached_devices(string id, string type, string service, bool expected) => Assert.Equal(expected, Areas.IsAttached(id, type, service));

    [Fact]
    public void Mac_devices()
    {
        var rows = Areas.ParseMacDevices("""{"SPUSBDataType":[{"_name":"USB31Bus","_items":[{"_name":"USB3.0 Hub","vendor_id":"0x05e3","_items":[{"_name":"Stick","vendor_id":"0x0951  (Muster)","product_id":"0x1666","manufacturer":"Muster","Media":[{}]}]}]}],"SPBluetoothDataType":[{"device_connected":[{"Maus":{"device_address":"00:11:22:33:44:55"}}],"device_not_connected":[{"Alt":{}}]}],"SPCameraDataType":[{"_name":"FaceTime HD"}]}""");
        Assert.Equal(["Stick|Speicher|0x0951 0x1666", "Maus|Bluetooth|00:11:22:33:44:55", "FaceTime HD|Kamera|"], rows.Select(r => $"{r.Text("title")}|{r.Text("kind")}|{r.Text("ident")}"));
    }

    [Fact]
    public void Memory_slots()
    {
        var rows = Areas.ParseDmi("""
            Handle 0x1000, DMI type 16, 23 bytes
            Physical Memory Array
            	Maximum Capacity: 64 GB
            	Number Of Devices: 2

            Handle 0x1100, DMI type 17, 40 bytes
            Memory Device
            	Size: 16 GB
            	Locator: DIMM A
            	Bank Locator: BANK 0
            	Type: DDR5
            	Speed: 5600 MT/s
            	Manufacturer: Muster
            	Part Number: ABC-1
            	Configured Memory Speed: 5200 MT/s

            Handle 0x1101, DMI type 17, 40 bytes
            Memory Device
            	Size: No Module Installed
            	Locator: DIMM B
            """)!;
        Assert.Equal(["Insgesamt|1 von 2 frei|", "DIMM A|Belegt|5200 MHz", "DIMM B|Frei|"], rows.Select(r => $"{r.Text("title")}|{r.Text("state")}|{r.Text("speed")}"));
        Assert.Equal((16L << 30, 64L << 30), ((long)rows[0]["size"]!, (long)rows[0]["max"]!));
        Assert.Null(Areas.MemoryRows([], 0, 0, null));
        // Mehr Riegel, als das Mainboard Plätze nennt
        Assert.Equal("Alle belegt", Areas.MemoryRows([new("A", 1, null, null, null, null), new("B", 1, null, null, null, null)], 1, 0, null)![0].Text("state"));
    }

    [Fact]
    public void Mobile_modem()
    {
        var row = Assert.Single(Areas.ParseMbn("    Name                   : Mobilfunk\n    Geräte-ID              : 490154203237518\n    Anbietername           : Muster Mobil\n    Firmwareversion        : 1.2.3\n", "SIM-ICC-ID: 8949000000000000000F\nTelefonnummer: +4915100000000"));
        Assert.Equal("Mobilfunk|490154203237518|Muster Mobil|1.2.3|8949000000000000000|+4915100000000", string.Join('|', new[] { "title", "imei", "provider", "firmware", "sim", "phone" }.Select(row.Text)));
    }

    [Fact]
    public void Clock()
    {
        Assert.Equal(("Kein Abgleich", "warn"), Areas.Deviation(TimeSpan.Zero, null));
        Assert.Equal(("Zeitserver antwortet nicht", "warn"), Areas.Deviation(null, "ntp.example.com"));
        Assert.Equal(("12 ms", "ok"), Areas.Deviation(TimeSpan.FromMilliseconds(12), "x"));
        Assert.Equal(("6 min nach", "bad"), Areas.Deviation(TimeSpan.FromMinutes(6), "x"));
        Assert.Equal(("5,0 s vor", "warn"), Areas.Deviation(TimeSpan.FromSeconds(-5), "x"));
        var sent = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);
        var answer = new byte[48];
        answer[1] = 2;
        var seconds = (uint)(sent.AddSeconds(10) - new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(answer.AsSpan(32), seconds);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(answer.AsSpan(40), seconds);
        Assert.Equal(TimeSpan.FromSeconds(9), Areas.NtpOffset(answer, sent, sent.AddSeconds(2)));
        answer[1] = 0;
        Assert.Null(Areas.NtpOffset(answer, sent, sent));
    }

    private static Windows11.Facts Good => new(19045, true, "Intel(R) Core(TM) i5-10400", "GenuineIntel", "Intel64 Family 6 Model 165 Stepping 3", null, null, 12, 2900, 16L << 30, 200L << 30, "2.0", true);

    [Fact]
    public void Windows_11()
    {
        string State(Windows11.Facts f) => Windows11.Row(f).Text("state");
        Assert.Equal("Geeignet", State(Good));
        Assert.Equal("Läuft schon", State(Good with { Build = 26100 }));
        Assert.Equal("Erst BIOS umstellen", State(Good with { Tpm = "", Uefi = false }));
        Assert.Equal("Nicht geeignet", State(Good with { Tpm = "1.2" }));
        Assert.Equal("Nicht geeignet", State(Good with { Memory = 2L << 30 }));
        Assert.Equal("Unklar", State(Good with { Disk = null }));
        Assert.Equal("Läuft, aber nicht unterstützt", State(Good with { Build = 26100, Uefi = false }));
        Assert.Contains("nötig sind 64 GB", Windows11.Row(Good with { Disk = 50L << 30 }).Text("reason"));
    }

    [Theory]
    [InlineData("GenuineIntel", "Intel64 Family 6 Model 94 Stepping 3", null, false)] // 6. Generation
    [InlineData("GenuineIntel", "Intel64 Family 6 Model 158 Stepping 10", null, true)] // 8. Generation
    [InlineData("GenuineIntel", "Intel64 Family 6 Model 158 Stepping 9", 8, true)]
    [InlineData("GenuineIntel", "Intel64 Family 6 Model 158 Stepping 9", 2, false)]
    [InlineData("GenuineIntel", "Intel64 Family 6 Model 158 Stepping 9", null, null)]
    [InlineData("AuthenticAMD", "AMD64 Family 23 Model 1 Stepping 1", null, false)] // Ryzen 1000
    [InlineData("AuthenticAMD", "AMD64 Family 23 Model 8 Stepping 2", null, true)]
    [InlineData("AuthenticAMD", "AMD64 Family 25 Model 33 Stepping 0", null, true)]
    [InlineData("AuthenticAMD", "unlesbar", null, null)]
    public void Windows_11_processors(string vendor, string identifier, int? field, bool? expected) => Assert.Equal(expected, Windows11.Supported(Good with { Vendor = vendor, Identifier = identifier, Field1 = field }));

    // ---- Sicherheit ----
    [Theory]
    [InlineData(@"C:\", "path", "bad")]
    [InlineData(@"C:\Users\*", "path", "bad")]
    [InlineData("%TEMP%", "path", "bad")]
    [InlineData(@"C:\Users\anna\Downloads", "path", "warn")]
    [InlineData(@"C:\Program Files\Muster", "path", null)]
    [InlineData(".ps1", "extension", "bad")]
    [InlineData("log", "extension", null)]
    [InlineData(@"C:\Windows\System32\cmd.exe", "process", "bad")]
    [InlineData("muster.exe", "process", "warn")]
    [InlineData(@"C:\Program Files\Muster\muster.exe", "process", null)]
    public void Defender_exclusions(string name, string kind, string? tone) => Assert.Equal(tone, DefenderExclusions.Rate(kind, name).Tone);

    [Fact]
    public void Ssh_keys()
    {
        static string Rsa(int bits)
        {
            using var s = new MemoryStream();
            foreach (var part in new[] { "ssh-rsa"u8.ToArray(), [1, 0, 1], [0, .. Enumerable.Repeat((byte)0xff, bits / 8)] }) { s.Write([0, 0, (byte)(part.Length >> 8), (byte)part.Length]); s.Write(part); }
            return Convert.ToBase64String(s.ToArray());
        }
        var weak = Areas.SshKey($"ssh-rsa {Rsa(1024)} anna@example.com", "anna", "f")!;
        Assert.Equal(("anna@example.com", "RSA 1024", "Unsicher: nur 1024 Bit"), (weak.Text("title"), weak.Text("kind"), weak.Text("state")));
        Assert.Equal("Voller Zugriff als root", Areas.SshKey($"ssh-rsa {Rsa(4096)}", "root", "f")!.Text("state"));
        var limited = Areas.SshKey($"command=\"/usr/bin/true\",no-pty ssh-rsa {Rsa(4096)} sicherung", "root", "f")!;
        Assert.Equal(("In Ordnung", "command=\"/usr/bin/true\",no-pty"), (limited.Text("state"), limited.Text("limits")));
        Assert.StartsWith("SHA256:", limited.Text("finger"));
        Assert.DoesNotContain(limited.Values, v => v is string s && s.Contains(Rsa(4096)));
        Assert.Null(Areas.SshKey("# Kommentar", "anna", "f"));
        Assert.Null(Areas.SshKey("ssh-rsa kaputt", "anna", "f"));
    }

    [Fact]
    public void Mac_backup_and_profiles()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("Nicht eingerichtet", Areas.TimeMachine("tmutil: No destinations configured.", "", now).Text("state"));
        Assert.Equal("Noch keine Sicherung", Areas.TimeMachine("Name          : Platte\n", "<plist/>", now).Text("state"));
        var row = Areas.TimeMachine("Name          : Platte\n", "<key>SnapshotDates</key>\n<array><date>2026-12-01T10:00:00Z</date><date>2026-12-19T12:00:00Z</date></array>", now);
        Assert.Equal(("Vor 5 Tagen gesichert", "warn"), (row.Text("state"), row.Text("tone")));
        var profile = Assert.Single(Areas.ParseProfiles("_computerlevel[1] attribute: name: WLAN Büro\n_computerlevel[1] attribute: profileIdentifier: com.example.wlan\n_computerlevel[1] attribute: installationDate: 2026-01-02 08:00:00 +0000\n_computerlevel[1] attribute: removalDisallowed: TRUE\n_computerlevel[1] payload[1] type          = com.apple.wifi.managed\n"));
        Assert.Equal("WLAN Büro|Dieser Mac|Nein|com.apple.wifi.managed", string.Join('|', new[] { "title", "account", "state", "content" }.Select(profile.Text)));
    }

    /// <summary>„05.12.“ darf nicht als 12. Mai gelesen werden.</summary>
    [Theory]
    [InlineData("05.12.2026 14:59:12", "dd.MM.yyyy", "HH:mm:ss")]
    [InlineData("12/5/2026 2:59:12\u202fPM", "M/d/yyyy", "h:mm:ss tt")]
    [InlineData("\u200e05/\u200e12/\u200e2026 14:59:12", "dd/MM/yyyy", "HH:mm:ss")]
    [InlineData("2026-12-05 14:59:12", "yyyy-MM-dd", "HH:mm:ss")]
    public void Last_time_sync(string value, string date, string time)
    {
        var status = $"Sprungindikator: 0\nStratum: 3\nPräzision: -23\nStammverzögerung: 0.01s\nStammabweichung: 0.02s\nReferenz-ID: 0xC0000201\nLetzte erfolgr. Synchronisierungszeit: {value}\nQuelle: time.example.com\n";
        Assert.Equal(new DateTime(2026, 12, 5, 14, 59, 12), Areas.SyncTime(status, date, time)!.Value.LocalDateTime);
        Assert.Null(Areas.SyncTime(status, null, null));
        Assert.Null(Areas.SyncTime("Der Dienst wurde nicht gestartet. (0x80070426)", date, time));
    }

    // ---- Benutzer ----
    [Fact]
    public void People_and_drives()
    {
        Assert.Equal(["root", "anna"], Areas.ParsePasswd("root:x:0:0::/root:/bin/bash\ndaemon:x:1:1::/:/usr/sbin/nologin\nanna:x:1000:1000::/home/anna:/bin/zsh\ndienst:x:1001:1001::/srv:/bin/false\n").Select(p => p.Name));
        var linux = Assert.Single(Areas.ParseMounts("/dev/sda1 / ext4 rw 0 0\n//anna@nas/Eigene\\040Dateien /mnt/nas cifs rw,username=anna 0 0\n", false));
        Assert.Equal(("/mnt/nas", "//nas/Eigene Dateien"), (linux.Text("title"), linux.Text("path")));
        var mac = Assert.Single(Areas.ParseMounts("/dev/disk3s1 on / (apfs, local)\n//anna:geheim@nas/projekte on /Volumes/projekte (smbfs, nodev)\n", true));
        Assert.DoesNotContain("geheim", mac.Text("path"));
    }

    [Theory]
    [InlineData(@"C:\Users\anna\OneDrive\Desktop", @"C:\Users\anna\OneDrive\Dokumente", @"C:\Users\anna\OneDrive\Bilder", "Alle gesichert", "")]
    [InlineData(@"C:\Users\anna\OneDrive\Desktop", @"C:\Users\anna\Documents", null, "1 von 3", "Dokumente, Bilder")]
    [InlineData(@"C:\Users\anna\OneDrive Alt\Desktop", null, null, "Keine", "Desktop, Dokumente, Bilder")]
    public void OneDrive_folders(string desktop, string? documents, string? pictures, string state, string missing)
    {
        var row = Areas.OneDriveRow("anna", @"C:\Users\anna\OneDrive", "Privat", null, null, desktop, documents, pictures);
        Assert.Equal((state, missing), (row.Text("state"), row.Text("missing")));
    }

    [Fact]
    public void Outlook_files()
    {
        var now = new DateTime(2026, 12, 24);
        string State(string file, long size, DateTime? changed) => Areas.OutlookRow(file, "anna", size, changed, now).Text("state");
        Assert.StartsWith("Fast voll", State(@"C:\a\archiv.pst", 46L << 30, now));
        Assert.StartsWith("Liegt im Netzwerk", State(@"\\nas\a\archiv.pst", 1, null));
        Assert.StartsWith("Liegt in OneDrive", State(@"C:\Users\anna\OneDrive\archiv.pst", 1, now));
        Assert.Equal("Lange unbenutzt", State(@"C:\a\post.ost", 1, now.AddYears(-1)));
        Assert.Equal("Unauffällig", State(@"C:\a\post.ost", 1, now));
    }

    [Fact]
    public void Entra_and_policies()
    {
        var rows = Areas.ParseDsreg("             AzureAdJoined : YES\n              DomainJoined : YES\n                DomainName : EXAMPLE\n                  DeviceId : 1111\n DeviceCertificateValidity : [ 2025-03-04 08:00:00.000 UTC -- 2035-03-04 08:30:00.000 UTC ]\n          DeviceAuthStatus : FAILED. Device is either disabled or deleted\n                TenantName : Muster GmbH\n", "Intune", "anna@example.com");
        Assert.Equal(["Muster GmbH|Entra ID, hybrid mit Domäne|Anmeldung des Geräts gestört", "EXAMPLE|Active Directory|Mitglied"], rows.Select(r => $"{r.Text("title")}|{r.Text("kind")}|{r.Text("state")}"));
        Assert.Empty(Areas.ParseDsreg("AzureAdJoined : NO\nDomainJoined : NO\n", null, null));
        Assert.Equal("example.com/Zentrale/PCs", Areas.LinkText("LDAP://OU=PCs,OU=Zentrale,DC=example,DC=com"));
        Assert.Equal("example.com", Areas.LinkText("LDAP://DC=example,DC=com"));
        Assert.Equal("Dieses Gerät", Areas.LinkText("Local"));
        Assert.Null(Areas.LinkText(null));
    }

    // ---- Netzwerk ----
    [Fact]
    public void Wifi_without_the_key()
    {
        var row = Areas.WifiProfile("""<WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1"><name>Büro</name><SSIDConfig><SSID><name>Büro-Funk</name></SSID></SSIDConfig><connectionMode>auto</connectionMode><MSM><security><authEncryption><authentication>WPA3SAE</authentication><encryption>AES</encryption></authEncryption><sharedKey><keyMaterial>geheim</keyMaterial></sharedKey></security></MSM></WLANProfile>""", "WLAN")!;
        Assert.Equal("Büro|WPA3|Ja", $"{row.Text("title")}|{row.Text("state")}|{row.Text("auto")}");
        Assert.DoesNotContain(row.Values, v => v is string s && s.Contains("geheim"));
        Assert.Null(Areas.WifiProfile("kein xml", null));
        Assert.Equal("bad", Areas.Encryption("open").Tone);
        Assert.Equal("WEP, unsicher", Areas.Encryption("open", "WEP").Text);
        Assert.Equal(["Büro: Gast", "yes"], Areas.NmcliRows("Büro\\: Gast:yes\n").Single());
    }

    [Fact]
    public void Vpn_connections()
    {
        var rows = Areas.ParsePhonebook("[Firma]\r\nVpnStrategy=5\r\nType=2\r\nPhoneNumber=vpn.example.com\r\n\r\n[Einwahl]\r\nType=1\r\nPhoneNumber=0\r\n\r\n[Alt]\r\nType=2\r\nVpnStrategy=1\r\nPhoneNumber=192.0.2.1\r\n", "anna");
        Assert.Equal(["Firma|vpn.example.com|SSTP", "Alt|192.0.2.1|PPTP, unsicher"], rows.Select(r => $"{r.Text("title")}|{r.Text("host")}|{r.Text("kind")}"));
        Assert.Equal(["Büro|L2TP/IPsec", "Lager|IKEv2"], Areas.ParseScutil("* (Disconnected)   0A1B PPP --> L2TP   \"Büro\"   [PPP:L2TP]\n* (Connected)   0A1C VPN   \"Lager\"   [VPN:com.apple.IKEv2]\n").Select(r => $"{r.Text("title")}|{r.Text("kind")}"));
    }

    // ---- Server ----
    [Fact]
    public void Web_sites()
    {
        const string Config = """
            <configuration><system.applicationHost><sites>
              <site name="Shop" id="2"><application path="/" applicationPool="Shop"><virtualDirectory path="/" physicalPath="D:\web\shop" /></application>
                <bindings><binding protocol="http" bindingInformation="*:80:shop.example.com" /><binding protocol="https" bindingInformation="*:443:shop.example.com" /></bindings></site>
              <site name="Alt" id="3"><application path="/"><virtualDirectory path="/" physicalPath="D:\web\alt" /></application><bindings><binding protocol="http" bindingInformation="[::1]:8080:" /></bindings></site>
            </sites></system.applicationHost></configuration>
            """;
        var rows = Areas.ParseSites(Config, new Dictionary<string, string> { ["2"] = "Started", ["3"] = "Stopped" }, new Dictionary<string, (string, DateTime)> { ["shop.example.com:443"] = ("shop.example.com", DateTime.Now.AddDays(-2)) });
        Assert.Equal(["Shop|Zertifikat abgelaufen|Shop", "Alt|Gestoppt|DefaultAppPool"], rows.Select(r => $"{r.Text("title")}|{r.Text("state")}|{r.Text("pool")}"));
        Assert.Equal("http://shop.example.com\nhttps://shop.example.com", rows[0].Text("hosts"));
        Assert.Equal("http://[::1]:8080", rows[1].Text("hosts"));
        Assert.Equal("Exchange 2019 (15.2.1544.4)", Areas.ExchangeName(15, 2, 1544, 4));
        Assert.StartsWith("Exchange SE", Areas.ExchangeName(15, 2, 2562, 17));
    }
}
