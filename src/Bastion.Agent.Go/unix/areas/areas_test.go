//go:build unix

package areas

import (
	"context"
	"crypto/rand"
	"crypto/rsa"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/base64"
	"encoding/binary"
	"encoding/json"
	"encoding/pem"
	"math/big"
	"os"
	"path/filepath"
	"reflect"
	"slices"
	"strings"
	"testing"
	"time"

	"bastion-agent/unix/autostart"
	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

func eq(t *testing.T, got, want any) {
	t.Helper()
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("ist   %v\nsoll  %v", got, want)
	}
}

// show macht aus Zeilen „a|b|c“, mehrere mit „; “ getrennt.
func show(list []Row, keys ...string) string {
	var all []string
	for _, r := range list {
		var p []string
		for _, k := range keys {
			p = append(p, r.text(k))
		}
		all = append(all, strings.Join(p, "|"))
	}
	return strings.Join(all, "; ")
}

func write(t *testing.T, root, path, text string) {
	t.Helper()
	file := filepath.Join(root, path)
	if err := os.MkdirAll(filepath.Dir(file), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(file, []byte(text), 0o644); err != nil {
		t.Fatal(err)
	}
}

func TestZeile(t *testing.T) {
	r := row("title", " A\x00B ", "leer", "  ", "nichts", nil, "jahr", time.Unix(0, 0), "am", time.UnixMilli(1767000000000), "liste", []string{"a", "b"})
	eq(t, map[string]any(r), map[string]any{"title": "AB", "am": int64(1767000000000), "liste": "a\nb"})
}

func TestErweiterungen(t *testing.T) {
	root := t.TempDir()
	write(t, root, "Default/Preferences", `{"profile":{"name":"Büro"},"extensions":{"settings":{"aaa":{"location":1,"path":"aaa/1.0_0","state":1},"bbb":{"location":4,"disable_reasons":[],"manifest":{"name":"Selbst gebaut","version":"0.1"}},"ccc":{"location":5,"manifest":{"name":"Fest"}},"ddd":{"location":1,"manifest":{"name":"Design","theme":{}}},"eee":{"location":7,"disable_reasons":[1],"manifest":{"name":"Per Richtlinie","version":"2"}}}}}`)
	write(t, root, "Default/Extensions/aaa/1.0_0/manifest.json", `{"name":"__MSG_appName__","version":"1.0","default_locale":"en","permissions":["tabs"],"host_permissions":["https://example.com/*"]}`)
	write(t, root, "Default/Extensions/aaa/1.0_0/_locales/en/messages.json", `{"appname":{"message":"Notizen"}}`)
	list := chromiumExtensions(root+"/Default", "Chrome", "anna")
	slices.SortFunc(list, byText("ident"))
	eq(t, show(list, "title", "state", "origin", "profile"), "Notizen|An|Store|Büro; Selbst gebaut|An, nicht aus dem Store|Entwicklermodus, von Hand geladen|Büro; Per Richtlinie|Aus|Richtlinie|Büro")
	eq(t, list[0].text("rights"), "tabs\nhttps://example.com/*")

	write(t, root, "abc.default/extensions.json", `{"addons":[{"id":"a@example.com","type":"extension","location":"app-profile","active":true,"signedState":2,"version":"3","defaultLocale":{"name":"Leser"},"sourceURI":"https://addons.mozilla.org/x.xpi"},{"id":"b","type":"extension","location":"app-builtin"},{"id":"c","type":"theme","location":"app-profile"},{"id":"d@example.com","type":"extension","location":"app-profile","active":true,"signedState":0}]}`)
	eq(t, show(firefoxExtensions(root+"/abc.default", "anna"), "title", "state", "origin"), "Leser|An|Store; d@example.com|An, ohne Signatur|Nicht aus dem Store")
	eq(t, len(firefoxExtensions(root, "anna")), 0)
}

func TestFernwartung(t *testing.T) {
	app := func(name, version string) pkgs.Software { return pkgs.Software{Name: name, Version: &version} }
	list := findTools([]pkgs.Software{app("AnyDesk", "9.0"), app("TeamViewer Host", "15"), app("RealVNC Viewer 7", "7"), app("Guitar Pro", "8")}, []string{"anydesk", "gui", "MeshAgent"})
	eq(t, show(list, "title", "state"), "TeamViewer|Installiert; AnyDesk|Läuft; MeshCentral|Läuft ohne Installation")
}

func TestLaufzeiten(t *testing.T) {
	for _, x := range [][5]string{
		{"JAVA_VERSION=\"1.8.0_391\"\nOS_ARCH=\"amd64\"\nIMPLEMENTOR=\"Oracle Corporation\"\n", "Java 8", "oracle", "8", "64"},
		{"IMPLEMENTOR=\"Eclipse Adoptium\"\nJAVA_VERSION=\"21.0.9\"\nOS_ARCH=\"x86_64\"", "Java 21", "temurin", "21", "64"},
		{"IMPLEMENTOR=\"Ubuntu\"\nJAVA_VERSION=\"17.0.17\"", "Java 17", "java", "17", ""},
	} {
		r := javaRow(x[0], "/opt/java", false)
		eq(t, [4]string{r.text("title"), r.text("product"), r.text("cycle"), r.text("arch")}, [4]string(x[1:]))
	}
	eq(t, javaRow("SOURCE=x", "/opt/java", false) == nil, true)
	eq(t, show([]Row{pwsh("7.6.1+abc", "x"), pythonRow("3.13.11", "x", false)}, "title", "cycle", "version"), "PowerShell 7.6|7.6|7.6.1; Python 3.13|3.13|3.13.11")
	root := t.TempDir()
	for _, d := range []string{"shared/Microsoft.NETCore.App/10.0.1", "shared/Microsoft.NETCore.App/3.1.32", "sdk/10.0.100", "sdk/NuGetFallbackFolder"} {
		_ = os.MkdirAll(filepath.Join(root, d), 0o755)
	}
	eq(t, show(dotnet(root, "", true), "title", "cycle", "system"), ".NET-Laufzeit 10|10|1; .NET-Laufzeit 3.1|3.1|1; .NET SDK 10|10|1")
}

func TestSpeicher(t *testing.T) {
	list := parseDmi("Handle 0x1000, DMI type 16, 23 bytes\nPhysical Memory Array\n\tMaximum Capacity: 64 GB\n\tNumber Of Devices: 2\n\n" +
		"Handle 0x1100, DMI type 17, 40 bytes\nMemory Device\n\tSize: 16 GB\n\tLocator: DIMM A\n\tBank Locator: BANK 0\n\tType: DDR5\n\tSpeed: 5600 MT/s\n\tManufacturer: Muster\n\tPart Number: ABC-1\n\tConfigured Memory Speed: 5200 MT/s\n\n" +
		"Handle 0x1101, DMI type 17, 40 bytes\nMemory Device\n\tSize: No Module Installed\n\tLocator: DIMM B\n")
	eq(t, show(list, "title", "state", "speed"), "Insgesamt|1 von 2 frei|; DIMM A|Belegt|5200 MHz; DIMM B|Frei|")
	eq(t, [2]int64{list[0].number("size"), list[0].number("max")}, [2]int64{16 << 30, 64 << 30})
	eq(t, memoryRows(nil, 0, 0, nil) == nil, true)
	// Mehr Riegel, als das Mainboard Plätze nennt
	eq(t, memoryRows([]stick{{slot: "A", size: 1}, {slot: "B", size: 1}}, 1, 0, nil)[0].text("state"), "Alle belegt")
	eq(t, show(parseMacMemory(`{"SPMemoryDataType":[{"SPMemoryDataType":"16 GB","dimm_type":"LPDDR5"}]}`), "title", "state", "kind"), "Insgesamt|Fest verbaut|LPDDR5")
}

func TestMobilfunk(t *testing.T) {
	modem, _ := sys.Parse(`{"generic":{"manufacturer":"Muster","model":"M1","state":"connected","own-numbers":["+4915100000000"],"revision":"--"},"3gpp":{"imei":"490154203237518","operator-name":"--"}}`)
	sim, _ := sys.Parse(`{"iccid":"8949000000000000000","operator-name":"Muster Mobil"}`)
	eq(t, show([]Row{modemRow(modem, sim), modemRow(modem, sys.Node{})}, "title", "imei", "sim", "phone", "provider", "state", "firmware"),
		"Muster M1|490154203237518|8949000000000000000|+4915100000000|Muster Mobil|Verbunden|; Muster M1|490154203237518||+4915100000000||Keine SIM|")
}

func TestUhr(t *testing.T) {
	for _, x := range []struct {
		offset       time.Duration
		known        bool
		source, want string
	}{{0, false, "", "Kein Abgleich warn"}, {0, false, "x", "Zeitserver antwortet nicht warn"}, {12 * time.Millisecond, true, "x", "12 ms ok"}, {6 * time.Minute, true, "x", "6 min nach bad"}, {-5 * time.Second, true, "x", "5,0 s vor warn"}} {
		text, tone := deviation(x.offset, x.known, x.source)
		eq(t, text+" "+tone, x.want)
	}
	sent := time.Date(2026, 12, 24, 0, 0, 0, 0, time.UTC)
	answer := make([]byte, 48)
	answer[1] = 2
	seconds := uint32(sent.Add(10*time.Second).Unix() + 2208988800)
	binary.BigEndian.PutUint32(answer[32:], seconds)
	binary.BigEndian.PutUint32(answer[40:], seconds)
	offset, ok := ntpOffset(answer, sent, sent.Add(2*time.Second))
	eq(t, []any{offset, ok}, []any{9 * time.Second, true})
	answer[1] = 0
	_, ok = ntpOffset(answer, sent, sent)
	eq(t, ok, false)
}

func TestAkku(t *testing.T) {
	files := map[string]string{"voltage_min_design": "11400000", "charge_full_design": "5000000", "charge_full": "2500000", "technology": "Li-ion"}
	r := batteryFolder(func(n string) string { return files[n] })
	eq(t, []any{r["title"], r["state"], r["kind"], r["health"], r["design"]}, []any{"Akku", "Verbraucht", "Lithium-Ionen", int64(50), int64(57000)})
	eq(t, batteryFolder(func(string) string { return "" }) == nil, true)
	mac := parseMacBattery(`{"SPPowerDataType":[{"sppower_battery_health_info":{"sppower_battery_cycle_count":143,"sppower_battery_health_maximum_capacity":"91%"}},{"x":1}]}`)
	eq(t, []any{len(mac), mac[0]["state"], mac[0]["health"], mac[0]["cycles"]}, []any{1, "Gut", int64(91), int64(143)})
}

func TestSshSchluessel(t *testing.T) {
	key := func(bits int) string {
		var b []byte
		for _, part := range [][]byte{[]byte("ssh-rsa"), {1, 0, 1}, append([]byte{0}, slices.Repeat([]byte{0xff}, bits/8)...)} {
			b = append(binary.BigEndian.AppendUint32(b, uint32(len(part))), part...)
		}
		return base64.StdEncoding.EncodeToString(b)
	}
	weak := sshKey("ssh-rsa "+key(1024)+" anna@example.com", "anna", "f")
	eq(t, show([]Row{weak}, "title", "kind", "state"), "anna@example.com|RSA 1024|Unsicher: nur 1024 Bit")
	eq(t, sshKey("ssh-rsa "+key(4096), "root", "f").text("state"), "Voller Zugriff als root")
	limited := sshKey(`command="/usr/bin/true",no-pty ssh-rsa `+key(4096)+" sicherung", "root", "f")
	eq(t, show([]Row{limited}, "state", "limits", "title"), `In Ordnung|command="/usr/bin/true",no-pty|sicherung`)
	eq(t, strings.HasPrefix(limited.text("finger"), "SHA256:") && !strings.Contains(sys.JSON(limited), key(4096)), true)
	eq(t, sshKey("# Kommentar", "anna", "f") == nil && sshKey("ssh-rsa kaputt", "anna", "f") == nil, true)
}

func TestSsh(t *testing.T) {
	f := sshFacts("PermitRootLogin yes\n#PasswordAuthentication no\nMatch User backup\nPasswordAuthentication no\n")
	eq(t, f[0].Value+", "+f[1].Value, "Mit Kennwort erlaubt, Erlaubt")
	eq(t, sshFacts("")[0].Value, "Nur mit Schlüssel")
}

func TestBenutzerUndLaufwerke(t *testing.T) {
	eq(t, parsePeople("root:x:0:0::/root:/bin/bash\ndaemon:x:1:1::/:/usr/sbin/nologin\nanna:x:1000:1000::/home/anna:/bin/zsh\ndienst:x:1001:1001::/srv:/bin/false\n"), []person{{"root", "/root"}, {"anna", "/home/anna"}})
	eq(t, show(parseMounts("/dev/sda1 / ext4 rw 0 0\n//anna@nas/Eigene\\040Dateien /mnt/nas cifs rw,username=anna 0 0\n", linuxMount), "title", "path"), "/mnt/nas|//nas/Eigene Dateien")
	eq(t, show(parseMounts("/dev/disk3s1 on / (apfs, local)\n//anna:geheim@nas/projekte on /Volumes/projekte (smbfs, nodev)\n", macMount), "title", "path"), "/Volumes/projekte|//nas/projekte")
}

func TestProfile(t *testing.T) {
	now := time.Date(2026, 12, 24, 12, 0, 0, 0, time.UTC)
	eq(t, show([]Row{profileRow(person{"anna", "/home/anna"}, now.AddDate(-1, 0, 0), now), profileRow(person{"bert", "/home/bert"}, time.Time{}, now)}, "title", "state", "tone"), "anna|Lange unbenutzt|warn; bert|Nie angemeldet|")
	root := t.TempDir()
	write(t, root, "a/b", "12345")
	write(t, root, "c", "123")
	_ = os.Symlink("/etc/passwd", root+"/link")
	eq(t, count(context.Background(), []string{root}, time.Minute), true)
	eq(t, counting.sizes[root].bytes, int64(8))
	log := make([]byte, 3*292)
	binary.LittleEndian.PutUint32(log[2*292:], 1767000000)
	write(t, root, "lastlog", string(log))
	eq(t, []any{lastLogin(root+"/lastlog", 2).Unix(), lastLogin(root+"/lastlog", 1).IsZero(), lastLogin(root+"/lastlog", 9).IsZero()}, []any{int64(1767000000), true, true})
}

func TestNetz(t *testing.T) {
	eq(t, nmRows("Büro\\: Gast:yes\n", 2), [][]string{{"Büro: Gast", "yes"}})
	text, tone := encryption("open")
	eq(t, text+tone, "Offenbad")
	eq(t, show(parseScutil("* (Disconnected)   0A1B PPP --> L2TP   \"Büro\"   [PPP:L2TP]\n* (Connected)   0A1C VPN   \"Lager\"   [VPN:com.apple.IKEv2]\n"), "title", "kind"), "Büro|L2TP/IPsec; Lager|IKEv2")
}

func TestMac(t *testing.T) {
	list := parseMacDevices(`{"SPUSBDataType":[{"_name":"USB31Bus","_items":[{"_name":"USB3.0 Hub","vendor_id":"0x05e3","_items":[{"_name":"Stick","vendor_id":"0x0951  (Muster)","product_id":"0x1666","manufacturer":"Muster","Media":[{}]}]}]}],"SPBluetoothDataType":[{"device_connected":[{"Maus":{"device_address":"00:11:22:33:44:55"}}],"device_not_connected":[{"Alt":{}}]}],"SPCameraDataType":[{"_name":"FaceTime HD"}]}`)
	slices.SortFunc(list, byText("title"))
	eq(t, show(list, "title", "kind", "state", "ident"), "FaceTime HD|Kamera|In Ordnung|; Maus|Bluetooth|Verbunden|00:11:22:33:44:55; Stick|Speicher|In Ordnung|0x0951 0x1666")

	now := time.Date(2026, 12, 24, 12, 0, 0, 0, time.UTC)
	eq(t, timeMachine("tmutil: No destinations configured.", nil, now).text("state"), "Nicht eingerichtet")
	eq(t, timeMachine("Name          : Platte\n", nil, now).text("state"), "Noch keine Sicherung")
	settings, _ := plist.Parse([]byte(`<plist version="1.0"><dict><key>Destinations</key><array><dict><key>SnapshotDates</key><array><date>2026-12-01T10:00:00Z</date><date>2026-12-19T12:00:00Z</date></array></dict></array></dict></plist>`)).(plist.Dict)
	eq(t, show([]Row{timeMachine("Name          : Platte\n", settings, now)}, "state", "tone"), "Vor 5 Tagen gesichert|warn")

	eq(t, show(parseProfiles("_computerlevel[1] attribute: name: WLAN Büro\n_computerlevel[1] attribute: profileIdentifier: com.example.wlan\n_computerlevel[1] attribute: installationDate: 2026-01-02 08:00:00 +0000\n_computerlevel[1] attribute: removalDisallowed: TRUE\n_computerlevel[1] payload[1] type          = com.apple.wifi.managed\n"),
		"title", "account", "state", "content"), "WLAN Büro|Dieser Mac|Nein|com.apple.wifi.managed")

	d := parseExtensions("1 extension(s)\n--- com.apple.system_extension.network_extension\nenabled\tactive\tteamID\tbundleID (version)\tname\t[state]\n*\t*\tTEAM\tcom.example.vpn (1.2.3/45)\tBeispiel VPN\t[activated enabled]\n")
	eq(t, sys.JSON(d), `[{"name":"Beispiel VPN","provider":"com.example.vpn","version":"1.2.3","date":null,"class":"Netzwerk"}]`)

	r := usageRow("Notizen", "kMDItemLastUsedDate = 2026-11-02 08:15:00 +0000\nkMDItemVersion      = \"4.1\"\nkMDItemDateAdded    = (null)")
	eq(t, []any{r["version"], r["last"], r["installed"]}, []any{"4.1", time.Date(2026, 11, 2, 12, 0, 0, 0, time.UTC).UnixMilli(), nil})

	root := t.TempDir()
	write(t, root, "Safari-2026-12-24-101530.ips", "")
	write(t, root, "Andere.txt", "")
	got := crashes(root, time.Now().Add(-time.Hour))
	eq(t, []any{len(got), got[0].Source, got[0].Level}, []any{1, "Safari", "error"})
}

func TestEreignisse(t *testing.T) {
	list := groupEvents(parseJournal(`{"__REALTIME_TIMESTAMP":"1767000000000000","PRIORITY":"3","SYSLOG_IDENTIFIER":"sshd","MESSAGE":"Fehler bei Vorgang 1234"}
{"__REALTIME_TIMESTAMP":"1767000100000000","PRIORITY":"3","SYSLOG_IDENTIFIER":"sshd","MESSAGE":"Fehler bei Vorgang 5678"}
{"__REALTIME_TIMESTAMP":"1767000050000000","PRIORITY":"4","SYSLOG_IDENTIFIER":"kernel","MESSAGE":"Etwas ist heiss"}
{"__REALTIME_TIMESTAMP":"1767000050000000","PRIORITY":"4","MESSAGE":[1,2,3]}`))
	eq(t, []any{len(list), list[0].Count, list[0].Level, list[0].Message, list[1].Log, list[1].Level}, []any{2, 2, "error", "Fehler bei Vorgang 5678", "Kernel", "warning"})
}

// testPem ist ein Zertifikat samt privatem Schlüssel und einem kaputten Block, wie es Webserver oft in einer Datei haben.
func testPem(t *testing.T) string {
	t.Helper()
	key, err := rsa.GenerateKey(rand.Reader, 2048)
	if err != nil {
		t.Fatal(err)
	}
	c := &x509.Certificate{SerialNumber: big.NewInt(1), Subject: pkix.Name{CommonName: "nas.example.com"}, DNSNames: []string{"nas.example.com", "www.example.com"}, NotBefore: time.Now(), NotAfter: time.Now().AddDate(0, 1, 0)}
	der, err := x509.CreateCertificate(rand.Reader, c, c, &key.PublicKey, key)
	if err != nil {
		t.Fatal(err)
	}
	return string(pem.EncodeToMemory(&pem.Block{Type: "PRIVATE KEY", Bytes: x509.MarshalPKCS1PrivateKey(key)})) + string(pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: der})) + "-----BEGIN CERTIFICATE-----\nkaputt\n-----END CERTIFICATE-----\n"
}

func TestZertifikate(t *testing.T) {
	text := testPem(t)
	list := parsePem(text, "/etc/nginx/nas.pem", 5)
	eq(t, []any{len(list), list[0].Subject, *list[0].Names, len(list[0].Thumbprint)}, []any{1, "nas.example.com", "nas.example.com, www.example.com", 40})
}

// ---- Freigaben ----

const smb = "# Kopf\n[global]\n   workgroup = WORKGROUP\n\n# Projekte\n[Projekte]\n   path = /srv/projekte\n   browsable = yes\n   writeable = yes\n   ; bleibt\n   vfs objects = recycle\n\n# Rest\n[Alt]\n  path=/srv/alt\n"

func TestFreigaben(t *testing.T) {
	names := func(list []share) (s string) {
		for _, x := range list {
			s += x.Name + "|" + *x.Path + "|" + sys.Val(x.Description) + "|" + map[bool]string{true: "versteckt", false: ""}[x.Hidden] + "; "
		}
		return s
	}
	eq(t, names(parseSamba("[global]\n path = /x\n[homes]\n browseable = no\n[Daten]\n comment = Für alle\n path = /srv/daten\n; alt\n[Intern$]\npath=/srv/intern\n")), "Daten|/srv/daten|Für alle|; Intern$|/srv/intern||versteckt; ")
	eq(t, names(parseExports("# NFS\n/srv/nfs 192.0.2.0/24(rw)\n\"/mein ordner\" *(ro)\n")), "/srv/nfs|/srv/nfs|192.0.2.0/24(rw)|; /mein ordner|/mein ordner|*(ro)|; ")
	eq(t, names(parseSharing("List of Share Points\nname:\t\tBilder\npath:\t\t/Users/Shared/Bilder\n\tsmb:\t{\n\t\tname:\tBilder\n")), "Bilder|/Users/Shared/Bilder||; ")
}

func TestSambaAendertNurWasGemeintIst(t *testing.T) {
	changed := sambaChange(smb, shareOrder{Old: sys.Ptr("Projekte"), Name: "Projekte 2", Path: "/srv/projekte", Rights: []right{newRight("@buero", "change"), newRight("anna b", "read")}})
	for _, part := range []string{"[Projekte 2]\n   path = /srv/projekte\n", "   ; bleibt\n   vfs objects = recycle\n", "   read only = yes\n   valid users = @buero, \"anna b\"\n   write list = @buero\n"} {
		if !strings.Contains(changed, part) {
			t.Fatalf("%q fehlt in\n%s", part, changed)
		}
	}
	eq(t, !strings.Contains(changed, "writeable") && strings.HasPrefix(changed, "# Kopf\n[global]\n   workgroup = WORKGROUP\n\n# Projekte\n") && strings.HasSuffix(changed, "\n\n# Rest\n[Alt]\n  path=/srv/alt\n"), true)
	// Gelesen kommt heraus, was geschrieben wurde.
	got := sambaRights(sambaSection(changed, "Projekte 2"))
	eq(t, []string{got[0].Id, got[0].Rights, got[1].Id, got[1].Rights}, []string{"@buero", "change", "anna b", "read"})

	all := sambaSection(sambaChange(smb, shareOrder{Name: "Neu", Path: "/srv/neu", Rights: []right{{Id: "*", Rights: "read"}, newRight("anna", "change")}}), "neu")
	eq(t, []string{all["valid users"], all["read only"], all["write list"], all["guest ok"]}, []string{"", "yes", "anna", "no"})

	rest, section := sambaWithout(smb, "PROJEKTE")
	eq(t, !strings.Contains(rest, "/srv/projekte") && strings.Contains(rest, "[Alt]") && strings.HasPrefix(section, "[Projekte]"), true)
	rest, section = sambaWithout(smb, "Fehlt")
	eq(t, rest+section, smb)
	eq(t, splitNames("@\"buero leitung\", anna  +gast"), []string{"@buero leitung", "anna", "+gast"})
}

func TestFreigabeRegeln(t *testing.T) {
	ok := shareOrder{Name: "Daten", Path: "/srv/daten"}
	eq(t, ok.problem(), "")
	for _, bad := range []shareOrder{{Name: "global", Path: "/x"}, {Name: "a/b", Path: "/x"}, {Name: "", Path: "/x"}, {Name: "x", Path: "srv"}, {Name: "x", Path: "//nas/x"}, {Name: "x\n[y]", Path: "/x"}, {Name: "x", Path: "/x\npublic = yes"},
		{Name: "x", Path: "/x", Description: sys.Ptr("a\nb")}, {Name: "x", Path: "/x", Rights: []right{{Rights: "read"}}}, {Old: sys.Ptr("homes"), Name: "x", Path: "/x"}} {
		if bad.problem() == "" {
			t.Fatalf("angenommen: %+v", bad)
		}
	}
	eq(t, []bool{folderRisk("/") != "", folderRisk("/etc/x") != "", folderRisk("/home") != "", folderRisk("/home/anna") == "", folderRisk("/var/www/html") == "", folderRisk("/srv") == ""}, []bool{true, true, true, true, true, true})
}

// ---- Drucker ----

func TestDrucker(t *testing.T) {
	list := parsePrinters("printer Buero is idle.  enabled since heute\nprinter Lager disabled since heute -\n", "device for Buero: ipp://anna:geheim@192.0.2.20/ipp/print\ndevice for Lager: usb://Marke/Modell\n", "system default destination: Buero\n")
	eq(t, []any{*list[0].Port, list[0].Default, *list[0].Status, *list[1].Port, list[1].Default, *list[1].Status}, []any{"ipp://192.0.2.20/ipp/print", true, "Bereit", "usb://Marke/Modell", false, "Angehalten"})
	eq(t, withoutLogin("ipp://anna:geheim@192.0.2.20"), "ipp://192.0.2.20")
	list[0].options(`copies=1 printer-info='Empfang vorne' printer-is-shared=true printer-location=Halle\ 3 printer-make-and-model='Muster X'`)
	eq(t, []string{*list[0].Comment, *list[0].Location, *list[0].Driver, *list[0].ShareName, *list[0].Address}, []string{"Empfang vorne", "Halle 3", "Muster X", "Buero", "192.0.2.20"})

	for uri, want := range map[string]string{"ipp://192.0.2.20:631/ipp/print": "192.0.2.20", "socket://[2001:db8::1]:9100": "2001:db8::1", "usb://Muster/Drucker": "", "dnssd://Muster._ipp._tcp.local/": ""} {
		eq(t, printerHost(uri), want)
	}
	eq(t, withHost("ipp://anna:x@192.0.2.20:631/ipp/print", "drucker.example.com"), "ipp://anna:x@drucker.example.com:631/ipp/print")
	eq(t, withHost("socket://[2001:db8::1]:9100", "2001:db8::2"), "socket://[2001:db8::2]:9100")
	eq(t, withHost("lpd://192.0.2.8", "192.0.2.9"), "lpd://192.0.2.9")

	o := printerOrder{Old: "Alt", Name: "Neu", Address: "192.0.2.1", Comment: "Keller\nlinks", Shared: true, ShareName: "Drucker"}
	eq(t, o.problem(), "")
	for _, change := range []func(*printerOrder){func(o *printerOrder) { o.Old = "" }, func(o *printerOrder) { o.Name = "a,b" }, func(o *printerOrder) { o.ShareName = "a/b" }, func(o *printerOrder) { o.Address = "a b" }, func(o *printerOrder) { o.Address = "192.0.2" }, func(o *printerOrder) { o.Comment = "\a" }} {
		bad := o
		if change(&bad); bad.problem() == "" {
			t.Fatalf("angenommen: %+v", bad)
		}
	}
}

// ---- Energie ----

func TestEnergie(t *testing.T) {
	screen := findPower("screen_dc")
	eq(t, []string{screen.format(0), screen.format(5400), screen.text(map[string]int{"screen_ac": 1800, "screen_dc": 300}), screen.text(map[string]int{"screen_ac": 300, "screen_dc": 300})}, []string{"Nie", "1 Std. 30 Min.", "Netz: 30 Min., Akku: 5 Min.", "5 Min."})
	eq(t, findPower("screen") == nil && findPower("fast_ac") == nil, true)
	eq(t, powerOrder{Plan: sys.Ptr("balanced"), Values: map[string]int{"lid_dc": 1, "fast": 0}}.problem(), "")
	for _, bad := range []powerOrder{{}, {Plan: sys.Ptr("a b")}, {Values: map[string]int{"fast": 2}}, {Values: map[string]int{"lid_ac": 4}}, {Values: map[string]int{"screen_ac": -1}}, {Values: map[string]int{"x": 1}}} {
		if bad.problem() == "" {
			t.Fatalf("angenommen: %+v", bad)
		}
	}
	eq(t, parsePmset("Battery Power:\n displaysleep         2\n sleep                1\nAC Power:\n displaysleep         10\n sleep                0 (sleep prevented by coreaudiod)\n"), map[string]int{"screen_dc": 120, "sleep_dc": 60, "screen_ac": 600, "sleep_ac": 0})
	config := logindConfig("[Login]\n#HandlePowerKey=ignore\nHandleLidSwitch=hibernate\nHandlePowerKey=lock\n", "HandlePowerKey=\n")
	eq(t, logindValues(config, true, true), map[string]int{"button_ac": 3, "sleepbutton_ac": 1, "lid_ac": 2, "lid_dc": 2})
	eq(t, len(logindValues(config, false, false)), 2)
	eq(t, logindConfig(composeLogind(config)), config)
	all, active := parsePlans("  performance:\n    CpuDriver:\tintel_pstate\n\n* balanced:\n    PlatformDriver:\tplaceholder\n\n  power-saver:\n")
	eq(t, strings.Join(all, " ")+", "+active, "performance balanced power-saver, balanced")
}

// ---- Echtes Gerät ----

// TestReal liest alle Bereiche des Geräts, auf dem er läuft.
func TestReal(t *testing.T) {
	if os.Getenv("BASTION_TEST_REAL") != "1" {
		t.Skip("nur mit BASTION_TEST_REAL=1")
	}
	for kind, a := range known {
		start := time.Now()
		v, err := a.read(context.Background())
		data, _ := json.Marshal(v)
		text := string(data)
		t.Logf("%-18s %5d ms %7d Zeichen, Fehler %v: %s", kind, time.Since(start).Milliseconds(), len(text), err, text[:min(len(text), 300)])
	}
}

func TestCronZeile(t *testing.T) {
	now := time.Date(2026, 12, 24, 18, 0, 0, 0, time.Local)
	jobs := autostart.ParseTable("0 3 * * * root /opt/a.sh\n#bastion-aus# @daily anna /opt/b.sh\n", true)
	on := cronRow(cronEntry{file: "/etc/crontab", comment: "Sicherung", job: jobs[0]}, now)
	eq(t, []any{on["title"], on["when"], on["account"], on["state"], on["note"], on["next"], on["kind"]}, []any{"/opt/a.sh", "Täglich um 03:00", "root", "An", "Sicherung", time.Date(2026, 12, 25, 3, 0, 0, 0, time.Local).UnixMilli(), "system"})
	off := cronRow(cronEntry{file: "/var/spool/cron/crontabs/anna", owner: "anna", job: jobs[1]}, now)
	eq(t, []any{off["state"], off["next"], off["tone"], off["kind"]}, []any{"Aus", nil, nil, "user"})
}

// TestRealCron legt in der Tabelle von root einen Cronjob an, ändert und löscht ihn.
func TestRealCron(t *testing.T) {
	if os.Getenv("BASTION_TEST_REAL") != "1" {
		t.Skip("nur mit BASTION_TEST_REAL=1")
	}
	old := sys.File("/var/spool/cron/crontabs/root")
	do := func(op, data string) string {
		got := change(context.Background(), sys.Request{Args: sys.Args{"area": "sys.cron", "op": op, "data": data}, User: "test"})
		if !got.Ok {
			t.Fatal(got.Message)
		}
		return sys.Val(got.Output)
	}
	t.Log(do("inspect", ""))
	do("save", `{"user":"root","when":"0 3 * * 1-5","command":"/bin/true a","comment":"Prüfung","enabled":true}`)
	const file = "/var/spool/cron/crontabs/root"
	do("save", `{"file":"`+file+`","line":"0 3 * * 1-5 /bin/true a","wasOn":true,"user":"root","when":"@daily","command":"/bin/true b","comment":"Neu","enabled":true}`)
	do("toggle", `{"file":"`+file+`","line":"@daily /bin/true b","wasOn":true}`)
	t.Log(sys.File(file))
	do("delete", `{"file":"`+file+`","line":"@daily /bin/true b","wasOn":false}`)
	eq(t, strings.Contains(sys.File(file), "/bin/true"), old != "" && strings.Contains(old, "/bin/true"))
	t.Log(sys.File(file))
}
