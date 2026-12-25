//go:build unix

package pkgs

import (
	"context"
	"errors"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

func eq(t *testing.T, got, want any) {
	t.Helper()
	if a, b := sys.JSON(got), sys.JSON(want); a != b {
		t.Errorf("\nerhalten: %s\nerwartet: %s", a, b)
	}
}

func list[T any](items []T, f func(T) string) string {
	var parts []string
	for _, i := range items {
		parts = append(parts, f(i))
	}
	return strings.Join(parts, " | ")
}

func appText(a App) string {
	return a.Source + ":" + a.Id + " " + a.Version + ">" + sys.Val(a.Available) + " " + sys.Val(a.Description)
}

func TestLinuxTabellen(t *testing.T) {
	eq(t, list(parseAptApps("Listing...\ncurl/noble-updates 8.5.0-2ubuntu10.6 amd64 [upgradable from: 8.5.0-2ubuntu10.5]\n"), appText), "apt:curl 8.5.0-2ubuntu10.5>8.5.0-2ubuntu10.6 ")
	secure := parseAptUpgradable("curl/noble-security 2 amd64 [upgradable from: 1]\n")
	eq(t, []string{secure[0].Title, *secure[0].Category, *secure[0].Severity}, []string{"curl 1 → 2", "Sicherheitsupdates", "Important"})
	eq(t, list(parseAptSearch("cowsay - configurable talking cow\nbad name - x\n"), appText), "apt:cowsay > configurable talking cow")
	eq(t, list(parseDnfSearch("Last metadata expiration check: 0:01:00 ago.\n=== Name Matched: htop ===\nhtop.x86_64 : Interactive process viewer\n htop-debuginfo.x86_64\tDebug information\n"), appText), "dnf:htop > Interactive process viewer | dnf:htop-debuginfo > Debug information")
	eq(t, list(parseZypperUpdates("S | Repository | Name | Current Version | Available Version | Arch\n--+-----+-----+-----+-----+----\nv | Main | vim  | 9.0.1 | 9.0.2 | x86_64\n"), appText), "zypper:vim 9.0.1>9.0.2 ")
	eq(t, list(parsePacmanUpdates("bash 5.2-1 -> 5.3-1\n"), appText), "pacman:bash 5.2-1>5.3-1 ")
	brew, err := parseBrewOutdated(`{"formulae":[{"name":"git","installed_versions":["2.42.0"],"current_version":"2.43.0"}],"casks":[{"name":"firefox","installed_versions":"120.0","current_version":"121.0"}]}`)
	eq(t, []any{err, list(brew, appText)}, []any{nil, "brew:git 2.42.0>2.43.0  | cask:firefox 120.0>121.0 "})
	snaps := parseSnaps("Name     Version   Rev   Size   Publisher   Notes\nfirefox  146.0-1   5751  260MB  mozilla**   -\ncore24   20251210  1267  70MB   canonical** base\n")
	eq(t, snaps, map[string]string{"firefox": "146.0-1", "core24": "20251210"})
	eq(t, len(parseSnaps("All snaps up to date.\n")), 0)
	eq(t, aptRemovals("Reading package lists...\nRemv flatpak [1.14.6-1]\nRemv ostree [2024.5]\nPurg libostree-1-1 [2024.5] []\nRemv ostree [2024.5]\n"), []string{"flatpak", "ostree", "libostree-1-1"})
	history := parseAptHistory("\nStart-Date: 2026-12-01  10:00:00\nUpgrade: curl:amd64 (1, 2), libc6:amd64 (2.1, 2.2)\nEnd-Date: 2026-12-01  10:00:05\n\nStart-Date: 2026-12-02  10:00:00\nInstall: jq:amd64 (1.7)\nError: Sub-process /usr/bin/dpkg returned an error code (1)\n")
	eq(t, list(history, func(u Update) string { return u.Title + " " + u.Status + " " + *u.Category }), "jq 1.7 failed Installation | curl 1 → 2 installed Update | libc6 2.1 → 2.2 installed Update")
	rpm := parseRpmHistory("1700000000 bash 5.1\n1700000100 gpg-pubkey 1\n1700001000 curl 8\n1700100000 jq 1.7-1\n")
	eq(t, list(rpm, func(u Update) string { return u.Title }), "jq 1.7-1")
}

func TestKennungenUndParameter(t *testing.T) {
	for id, ok := range map[string]bool{"apt:libc6-dev": true, "apt:git & calc": false, "rpm:git": false, "flatpak:org.example.Maler@max.muster": true, "apt:-y": false} {
		if ValidId(id) != ok {
			t.Errorf("%s: %v", id, !ok)
		}
	}
	if !ValidVersion("1.2.3-beta+4") || ValidVersion("1.0; calc") {
		t.Error("Version")
	}
	for text, want := range map[string]string{"": "", "  ": "", "--force  --locale de-DE": "--force|--locale|de-DE", `--override "/S /L=1031"`: "--override|/S /L=1031", `--params ""`: "--params|"} {
		got, ok := SplitArguments(text)
		if !ok || strings.Join(got, "|") != want {
			t.Errorf("%q: %q %v", text, got, ok)
		}
	}
	for _, text := range []string{"--force & calc", "--log %TEMP%", "--force\ncalc", `--override "/S`} {
		if _, ok := SplitArguments(text); ok {
			t.Errorf("%q angenommen", text)
		}
	}
	for id, ok := range map[string]bool{"adopt:firefox": true, "service:nginx.service": false, "docker:web": false, "macos:--all; reboot": false, "adopt:--force": false} {
		if extraId.MatchString(id) != ok {
			t.Errorf("%s: %v", id, !ok)
		}
	}
	if main() == "apt" {
		c, err := PackageCommand(context.Background(), "apt:cowsay", "install", "3.03+dfsg2-8", "")
		eq(t, []any{err, c.Args[len(c.Args)-1]}, []any{nil, "cowsay=3.03+dfsg2-8"})
		c, _ = PackageCommand(context.Background(), "apt:cowsay", "uninstall", "1.0", "")
		eq(t, c.Args[len(c.Args)-1], "cowsay")
		if _, err := PackageCommand(context.Background(), "apt:cowsay", "install", "1;rm", ""); err == nil {
			t.Error("Version ungeprüft")
		}
		if _, err := PackageCommand(context.Background(), "apt:cowsay", "install", "", "--force"); err == nil {
			t.Error("Parameter angenommen")
		}
	}
}

func TestFlatpak(t *testing.T) {
	max := &person{"max", "1000", "/home/max"}
	apps := parseFlatpakList("org.example.Maler\t3.0.6\tMaler\tflathub\t512.3\u00A0MB\r\norg.example.Ohne\t\t\tfirma\t?\nkaputt\nboese@max.example\t1\tx\ty\t1 MB\n", max)
	eq(t, len(apps), 2)
	eq(t, []any{apps[0].Id, apps[0].Name, apps[0].Version, apps[0].Publisher, apps[0].SizeBytes, apps[1].SizeBytes}, []any{"flatpak|org.example.Maler@max", "Maler", "3.0.6", "Flathub", 512_300_000, nil})
	hits := parseFlatpakSearch("org.example.Maler\tMaler\tBilder malen\t3.0.6\tflathub,firma, --boese\nNo matches found\n")
	eq(t, []any{len(hits), hits[0].Origin}, []any{1, "flathub,firma"})
	eq(t, []*int64{flatpakBytes("1.5 kB"), flatpakBytes("2,0 GB"), flatpakBytes("viel"), flatpakBytes("900 B")}, []any{1500, 2_000_000_000, nil, 900})
	passwd := []string{"root:x:0:0:root:/root:/bin/bash", "max.muster:x:1000:1000::/home/max.muster:/bin/bash", "dienst:x:1001:1001::/home/dienst:/usr/sbin/nologin",
		"nobody:x:65534:65534::/nonexistent:/bin/sh", "ohne:x:1002:1002::/home/ohne:/bin/bash", "tina@firma.example:x:90001:1::/home/tina:/bin/bash", "-u:x:1003:1::/home/max.muster:/bin/bash"}
	found := people(passwd, func(p string) bool { return p == "/home/max.muster" || p == "/home/tina" })
	eq(t, list(found, func(p person) string { return p.Name }), "max.muster | tina@firma.example")
	app, user := splitUser("org.example.Maler@tina@firma.example")
	eq(t, []string{app, user}, []string{"org.example.Maler", "tina@firma.example"})
	file, args := flatpakCall(max, func(p string) bool { return p == "/usr/sbin/runuser" || p == "/run/user/1000" }, func(k string) string { return map[string]string{"https_proxy": "http://proxy:3128"}[k] }, "list", "--user")
	eq(t, file+" "+strings.Join(args, " "), "/usr/sbin/runuser -u max -- /usr/bin/env -i HOME=/home/max USER=max LOGNAME=max PATH=/usr/local/bin:/usr/bin:/bin LC_ALL=C.UTF-8 LANG=C.UTF-8 XDG_RUNTIME_DIR=/run/user/1000 https_proxy=http://proxy:3128 /usr/bin/flatpak list --user")
}

func TestSnap(t *testing.T) {
	var snaps []snap
	if err := sys.Unmarshal([]byte(`[{"name":"notiz","title":"Notizbuch","summary":"Notizen schreiben","version":"2.1","type":"app","status":"active","install-date":"2026-12-01T10:00:00Z","installed-size":1000},
		{"name":"alt","title":"alt","summary":"Alte Fassung","version":"1","type":"app","status":"installed"},
		{"name":"core24","title":"core24","summary":"Grundlage","version":"20251210","type":"base","status":"active"},
		{"name":"nix\u0000da","title":"x","status":"active"}, {"title":"ohne Namen"}]`), &snaps); err != nil {
		t.Fatal(err)
	}
	apps := snapSoftware(snaps)
	eq(t, list(apps, func(s Software) string { return s.Id }), "snap|notiz | snap|core24 | snap|nixda")
	eq(t, []any{apps[0].Detail, apps[0].CanUninstall, apps[0].SizeBytes, apps[0].Publisher, apps[1].Detail, apps[1].CanUninstall}, []any{"Notizbuch", true, 1000, "Snap Store", "Grundlage", false})
	for _, c := range []struct{ name, verb, extra, want string }{{"notiz", "install", "", "install notiz"}, {"code", "install", "--classic", "install --classic code"}, {"code", "uninstall", "", "remove code"}, {"code", "install", "--dangerous", "Fehler"}} {
		extra := strings.Fields(c.extra)
		command, err := snapCommand(c.name, c.verb, extra)
		got := strings.Join(command.Args, " ")
		if err != nil {
			got = "Fehler"
		}
		eq(t, got, c.want)
	}
}

func TestSoftwareUpdate(t *testing.T) {
	found := parseSoftwareUpdate("Software Update Tool\n\nFinding available software\nSoftware Update found the following new or updated software:\n* Label: Safari26.2-26.2\n\tTitle: Safari, Version: 26.2, Size: 170000KiB, Recommended: YES, \n* Label: macOS Tahoe 26.2-25C56\n\tTitle: macOS Tahoe 26.2, Version: 26.2, Size: 3500000KiB, Recommended: YES, Action: restart, \n")
	if len(found) != 2 || found[0] != (systemUpdate{"Safari26.2-26.2", "Safari", "26.2", false}) || found[1] != (systemUpdate{"macOS Tahoe 26.2-25C56", "macOS Tahoe 26.2", "26.2", true}) {
		t.Errorf("%+v", found)
	}
	if found[0].extra().Action == nil || found[1].extra().Action != nil || !extraId.MatchString(found[1].extra().Id) {
		t.Error("Aktion")
	}
	if parseSoftwareUpdate("Software Update Tool\n\nNo new software available.\n") != nil {
		t.Error("nichts da")
	}
}

func TestKatalog(t *testing.T) {
	apps, err := parseCatalog([]byte(`[{"token":"beispiel","version":"2.1,4711","name":["Beispiel"],"deprecated":false,"disabled":false,"artifacts":[{"uninstall":[{"quit":"org.example.app"}]},{"app":["Beispiel.app"]}]},
		{"token":"beispiel@beta","version":"3.0","artifacts":[{"app":["Beispiel.app"]}]},
		{"token":"paket","version":"5.0","artifacts":[{"app":["Paket.app"]},{"pkg":["x.pkg"]}]},
		{"token":"doppelt-a","version":"5.0","artifacts":[{"app":["Doppelt.app"]}]},{"token":"doppelt-b","version":"5.0","artifacts":[{"app":["Doppelt.app"]}]},
		{"token":"alt","version":"5.0","deprecated":true,"artifacts":[{"app":["Alt.app"]}]}, null]`))
	if err != nil {
		t.Fatal(err)
	}
	files := byFile(apps)
	a := func(file, id, version, build string) macApp {
		return macApp{path: "/Applications/" + file + ".app", bundle: id, version: version, build: build}
	}
	hit := match(a("Beispiel", "org.example.app", "2.0", "1"), files)
	if hit == nil || hit.token != "beispiel" || hit.version != "2.1" || !hit.simple {
		t.Fatalf("%+v", hit)
	}
	eq(t, []bool{outdated(a("", "", "2.0", "1"), hit), outdated(a("", "", "2.1", "1"), hit), outdated(a("", "", "2.0", "2.1"), hit)}, []bool{true, false, false})
	if match(a("Beispiel", "org.example.andere", "2.0", "1"), files) != nil || match(a("Doppelt", "x", "2.0", "1"), files) != nil || match(a("Alt", "x", "2", "1"), files) != nil || match(a("Paket", "x", "2", "1"), files).simple {
		t.Error("Zuordnung")
	}
}

func TestAppcast(t *testing.T) {
	build, shown, err := parseAppcast([]byte(`<?xml version="1.0"?><rss xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle"><channel>
		<item><sparkle:version>120</sparkle:version><sparkle:shortVersionString>1.2</sparkle:shortVersionString></item>
		<item><enclosure url="https://example.org/a.zip" sparkle:version="130" sparkle:shortVersionString="1.3"/></item>
		<item><sparkle:channel>beta</sparkle:channel><sparkle:version>200</sparkle:version></item>
		<item><sparkle:version>300</sparkle:version><sparkle:minimumSystemVersion>99</sparkle:minimumSystemVersion></item></channel></rss>`), "15.0")
	eq(t, []any{build, shown, err}, []any{"130", "1.3", nil})
	if _, _, err := parseAppcast([]byte(`<!DOCTYPE a [<!ENTITY x SYSTEM "file:///etc/passwd">]><a>&x;</a>`), "15.0"); err == nil {
		t.Error("Entität angenommen")
	}
}

func TestVersionen(t *testing.T) {
	for _, c := range []struct {
		a, b string
		want bool
	}{{"1.10", "1.9", true}, {"v2.0", "1.9", true}, {"1.2.0", "1.2", false}, {"1.2b3", "1.1", false}, {"2.0", "", false}, {"24.08", "24.08.1", false}} {
		if newer(c.a, c.b) != c.want {
			t.Errorf("%s > %s", c.a, c.b)
		}
	}
	eq(t, []bool{bothReadable("3.7", "3.7.0"), bothReadable("2.1", "2.0b3"), bothReadable("2.1", "")}, []bool{true, false, false})
}

func TestMau(t *testing.T) {
	eq(t, list(parseMau("Updates available:\n  Microsoft Word MSWD2019 Version 16.104.1\n  XMSWD2019Y 1.2\nTEAMS21\nMSau04 4.80\n"), func(u mauUpdate) string { return mauKnown[u.index].id + " " + u.version }), "MSau04 4.80 | MSWD2019 16.104.1 | TEAMS21 ")
}

func TestDienste(t *testing.T) {
	const lib = "/usr/lib/x86_64-linux-gnu/libssl.so.3"
	for line, want := range map[string]string{
		"7f1200000000-7f1200100000 r-xp 00000000 08:01 1234                       " + lib + " (deleted)": lib,
		"7f1200000000-7f1200100000 r--p 00000000 08:01 1234                       " + lib + " (deleted)": "",
		"7f1200000000-7f1200100000 r-xp 00000000 08:01 1234                       " + lib:                "",
		"7f1200000000-7f1200100000 r-xp 00000000 00:01 1234                       /tmp/x.so (deleted)":   "",
	} {
		eq(t, replacedFile(line), want)
	}
	for group, want := range map[string]string{"0::/system.slice/nginx.service\n": "nginx.service", "0::/system.slice/system-postgresql.slice/postgresql@16-main.service": "postgresql@16-main.service",
		"0::/system.slice/docker-abc123.scope": "", "0::/lxc/101/ns/system.slice/nginx.service": "", "0::/user.slice/user-1000.slice/session-3.scope": ""} {
		eq(t, unitOf(group), want)
	}
	eq(t, []bool{rebootUnits.MatchString("dbus.service"), rebootUnits.MatchString("user@1000.service"), rebootUnits.MatchString("nginx.service")}, []bool{true, true, false})
	rows, err := parseFirmware(`{"Devices":[{"Name":"System Firmware","DeviceId":"a1","Version":"1.10","Releases":[{"Version":"1.12"},{"Version":"1.11"}]},{"Name":"Ohne","Releases":[]}]}`)
	eq(t, []any{err, len(rows), rows[0].Name, rows[0].Version, rows[0].Available, rows[0].Action}, []any{nil, 1, "System Firmware", "1.10", "1.12", nil})
}

func TestKernel(t *testing.T) {
	eq(t, []bool{idleKernel("linux-image-6.8.0-1-generic", "linux", "6.8.0-1-generic"), idleKernel("linux-image-6.7.0-1-generic", "linux", "6.8.0-1-generic"), idleKernel("linux-headers-6.8.0-1", "linux-hwe", "6.8.0-1"), idleKernel("curl", "curl", "x")}, []bool{false, true, true, false})
	eq(t, []*string{sourceOfRpm("openssl-3.2.2-6.el9.src.rpm"), sourceOfRpm("(none)")}, []any{"openssl", nil})
	deb := parseDpkg("curl\t8.5.0\tUbuntu Developers <x@example.org>\t500\tii \tcurl\t8.5.0\tcommand line tool\t\ndpkg\t1\tx\t1\tii \tdpkg\t1\tz\tyes\nweg\t1\tx\t1\trc \tx\t1\tz\t\n", "x", true)
	eq(t, deb, []Software{{Id: "dpkg|curl", Name: "curl", Version: sys.Ptr("8.5.0"), Publisher: sys.Ptr("Ubuntu Developers"), Source: "dpkg", Scope: "machine", SizeBytes: sys.Ptr(int64(512000)), CanUninstall: true, FromSource: sys.Ptr("curl"), SourceVersion: sys.Ptr("8.5.0"), Detail: sys.Ptr("command line tool")},
		{Id: "dpkg|dpkg", Name: "dpkg", Version: sys.Ptr("1"), Publisher: sys.Ptr("x"), Source: "dpkg", Scope: "machine", SizeBytes: sys.Ptr(int64(1024)), FromSource: sys.Ptr("dpkg"), SourceVersion: sys.Ptr("1"), Detail: sys.Ptr("z")}})
}

// ---------- Beenden, aktualisieren, starten ----------

type fakeApp struct {
	stubborn int // 0 = schließt sich, 1 = nur mit Gewalt, 2 = gar nicht
	apps     []runningApp
	log      []string
	fails    bool
}

func (f *fakeApp) running(context.Context) []runningApp { return slices.Clone(f.apps) }
func (f *fakeApp) askToQuit(context.Context, []runningApp) {
	f.log = append(f.log, "fragen")
	if f.stubborn == 0 {
		f.apps = nil
	}
}
func (f *fakeApp) kill(context.Context, []runningApp) {
	f.log = append(f.log, "erzwingen")
	if f.stubborn == 1 {
		f.apps = nil
	}
}
func (f *fakeApp) start(_ context.Context, user string) error {
	f.log = append(f.log, "start "+user)
	if f.fails {
		return errors.New("weg")
	}
	return nil
}

func TestBeendenUndStarten(t *testing.T) {
	quitPatience = 40 * time.Millisecond
	defer func() { quitPatience = 30 * time.Second }()
	editor, helper, second := runningApp{10, "1", true}, runningApp{11, "1", false}, runningApp{12, "2", true}
	for _, c := range []struct {
		app    fakeApp
		mode   quitMode
		result string
		steps  string
		err    string
	}{
		{fakeApp{apps: []runningApp{editor, helper, second}}, quitAsk, "", "fragen,update,start 1,start 2", ""},
		{fakeApp{apps: []runningApp{editor}}, quitLeave, "", "update", ""},
		{fakeApp{}, quitAsk, "", "update", ""},
		{fakeApp{apps: []runningApp{editor}}, quitAsk, "Fehler 5", "fragen,update,start 1", "Fehler 5"},
		{fakeApp{apps: []runningApp{editor}, fails: true}, quitAsk, "", "fragen,update,start 1", ""},
		{fakeApp{apps: []runningApp{editor}, stubborn: 1}, quitAsk, "", "fragen", "nichts geändert"},
		{fakeApp{apps: []runningApp{editor}, stubborn: 1}, quitForce, "", "fragen,erzwingen,update,start 1", ""},
	} {
		app := c.app
		err := withQuit(context.Background(), "Editor", &app, c.mode, func() error {
			app.log = append(app.log, "update")
			if c.result != "" {
				return errors.New(c.result)
			}
			return nil
		}, func(string) {})
		if strings.Join(app.log, ",") != c.steps || (err == nil) != (c.err == "") || err != nil && !strings.Contains(err.Error(), c.err) {
			t.Errorf("%v %v, erwartet %s %s", app.log, err, c.steps, c.err)
		}
	}
	mac := selectApps("  77   501 /Applications/Beispiel.app/Contents/MacOS/Beispiel\n 78 501 /Applications/Beispiel.app/Contents/Frameworks/Hilfe\n 79 0 /Applications/Beispiel.app/Contents/MacOS/Dienst\n 80 501 /Applications/Beispiel.app2/x\n", "/Applications/Beispiel.app")
	if !slices.Equal(mac, []runningApp{{77, "501", true}, {78, "501", false}}) {
		t.Errorf("%+v", mac)
	}
}

func TestFortschritt(t *testing.T) {
	for line, want := range map[string]float64{"  45 %": .45, "██████ 12.0 MB / 48.0 MB": .25, "512 KB / 1 MB": .512, "Version 12.5": 0, "900 %": 0} {
		if got := shareOf(line); got != want {
			t.Errorf("%s: %v", line, got)
		}
	}
	r := runs{index: -1}
	r.plan([]target{{"a", "Editor"}, {"b", "Player"}})
	r.begin(0, "Editor wird aktualisiert")
	last := 0
	for _, line := range []string{"Downloading https://example.com/a\n", "10 %\r", "8", "0 %\r", "20 %\r", "Installing\n", "Downloading https://example.com/b\n", "5 %\r"} {
		r.read(line)
		p, _ := r.now(100)
		if p < last || p > 49 {
			t.Errorf("%d nach %d", p, last)
		}
		last = p
	}
	eq(t, last, 35)
	r.end("")
	r.begin(1, "Player wird aktualisiert")
	p, text := r.now(100)
	eq(t, []any{p, text}, []any{50, "Player wird aktualisiert (2 von 2) …"})
	r.end("Fehler 5")
	eq(t, list(r.states(), func(s RunState) string { return s.State + sys.Val(s.Text) }), "done | failedFehler 5")
}

func TestFehlschlaegeBleibenBisEsKlappt(t *testing.T) {
	file := filepath.Join(t.TempDir(), "fehler.json")
	open := func() *kept[Failure] { return &kept[Failure]{file: func() string { return file }} }
	k := open()
	recordFailure(k, "brew:editor", "Editor", "brew", "2.0", "")
	if sys.Exists(file) {
		t.Error("ohne Anlass geschrieben")
	}
	recordFailure(k, "brew:editor", "Editor", "brew", "2.0", "erster Fehler")
	recordFailure(k, "brew:editor", "Editor", "brew", "2.0", strings.Repeat("x", 900))
	if all := open().all(); len(all) != 1 || len([]rune(*all[0].Reason)) > 410 {
		t.Errorf("%+v", all)
	}
	recordFailure(open(), "BREW:editor", "Editor", "brew", "2.0", "")
	eq(t, len(open().all()), 0)
	// So schreibt der .NET-Agent die Datei, nach dem Umstieg gilt sie weiter.
	os.WriteFile(file, []byte(`[{"Id":"snap:x","Title":"X","Source":"snap","Version":"2","Date":"2026-12-24T10:11:12.1234567+00:00","Reason":"weg","Kb":null,"Open":false}]`), 0o600)
	eq(t, *open().all()[0].Reason, "weg")
}

// ---------- Mac ----------

func bundle(t *testing.T, dir, path, id, version, copyright string) {
	t.Helper()
	contents := filepath.Join(dir, path, "Contents")
	os.MkdirAll(contents, 0o755)
	os.WriteFile(filepath.Join(contents, "Info.plist"), []byte(`<?xml version="1.0" encoding="UTF-8"?><plist version="1.0"><dict><key>CFBundleIdentifier</key><string>`+id+`</string><key>CFBundleShortVersionString</key><string>`+version+`</string><key>NSHumanReadableCopyright</key><string>`+copyright+`</string></dict></plist>`), 0o644)
}

func TestMacProgramme(t *testing.T) {
	dir := t.TempDir()
	bundle(t, dir, "Applications/Beispiel Browser.app", "de.beispiel.browser", "131.0", "Copyright © 2012-2026 Beispiel GmbH. All rights reserved.")
	bundle(t, dir, "Applications/Utilities/Werkzeug.app", "com.apple.werkzeug", "2.1", "")
	bundle(t, dir, "Users/muster/Applications/Notiz.app", "de.beispiel.notiz", "3", "")
	for _, p := range []string{"Applications/Kaputt.app", "brew/Cellar/wget/1.25.0", "brew/Caskroom/beispiel-browser/131.0/Beispiel Browser.app", "brew/Caskroom/beispiel-browser/.metadata", "brew/Caskroom/nur-befehl/2.0"} {
		os.MkdirAll(filepath.Join(dir, p), 0o755)
	}
	apps := collectMac(filepath.Join(dir, "Applications"), filepath.Join(dir, "Users"), []string{filepath.Join(dir, "brew"), filepath.Join(dir, "fehlt")})
	eq(t, list(apps, func(s Software) string {
		return s.Id + " " + s.Name + " " + *s.Version + " " + sys.Val(s.Publisher) + " " + s.Scope + sys.Val(s.User)
	}), "cask|beispiel-browser Beispiel Browser 131.0 Beispiel GmbH machine | app|de.beispiel.notiz Notiz 3  usermuster | cask|nur-befehl nur-befehl 2.0  machine | app|com.apple.werkzeug Werkzeug 2.1 Apple machine | brew|wget wget 1.25.0  machine")
	for text, want := range map[string]string{"Copyright © 2024 Beispiel LLC. All rights reserved.": "Beispiel LLC", "© 2010–2025 Muster, Inc.": "Muster, Inc.", "Copyright (c) 2026": "", "": ""} {
		eq(t, sys.Val(publisher(text)), want)
	}
	past := parseMacHistory([]byte(`<?xml version="1.0"?><plist version="1.0"><array><dict><key>date</key><date>2026-11-01T10:00:00Z</date><key>displayName</key><string>Safari</string><key>displayVersion</key><string>26.1</string><key>processName</key><string>softwareupdated</string></dict>
		<dict><key>date</key><date>2026-12-01T10:00:00Z</date><key>displayName</key><string>macOS 26.2</string><key>displayVersion</key><string>26.2</string><key>processName</key><string>macOS Installer</string></dict>
		<dict><key>date</key><date>2026-12-02T10:00:00Z</date><key>displayName</key><string>Spiel</string><key>processName</key><string>appstoreagent</string></dict></array></plist>`))
	eq(t, list(past, func(u Update) string { return u.Title + " " + u.Date.Format(time.DateOnly) }), "macOS 26.2 2026-12-01 | Safari 26.1 2026-11-01")
}

func TestAppErsetzen(t *testing.T) {
	root := t.TempDir()
	hold, apps := filepath.Join(root, "beiseite"), filepath.Join(root, "Applications")
	app := filepath.Join(apps, "Beispiel.app")
	write := func(dir, version string) { bundle(t, dir, "", "x", version, "") }
	version := func() string {
		return plist.ReadFile(filepath.Join(app, "Contents", "Info.plist")).Text("CFBundleShortVersionString")
	}
	left := func() int { e, _ := os.ReadDir(hold); return len(e) }
	lines := 0
	log := func(string) { lines++ }
	write(app, "alt")
	if err := swapApp(app, hold, func() error {
		if sys.Exists(app) {
			t.Error("Platz nicht frei")
		}
		write(app, "neu")
		return nil
	}, log); err != nil || version() != "neu" || left() != 0 || lines != 0 {
		t.Fatal(err, version(), left(), lines)
	}
	// Halb kopiert und dann abgebrochen, ganz ohne neue App, und mit einem Absturz.
	if err := swapApp(app, hold, func() error { write(app, "halb"); return errors.New("brew meldet 1") }, log); err == nil || err.Error() != "brew meldet 1" || version() != "neu" {
		t.Error(err, version())
	}
	if err := swapApp(app, hold, func() error { return nil }, log); err == nil || err.Error() != "Die neue App ist nicht angekommen." || version() != "neu" {
		t.Error(err, version())
	}
	func() {
		defer func() { _ = recover() }()
		_ = swapApp(app, hold, func() error { panic("aus") }, log)
	}()
	eq(t, []any{version(), left(), lines}, []any{"neu", 0, 3})
	// Mittendrin beendet: Beim nächsten Mal kommt die alte zurück. Ist die neue schon da, bleibt sie.
	os.MkdirAll(filepath.Join(hold, "1"), 0o755)
	os.Rename(app, filepath.Join(hold, "1", "Beispiel.app"))
	recoverApps(hold, apps)
	eq(t, version(), "neu")
	write(filepath.Join(hold, "2", "Beispiel.app"), "uralt")
	recoverApps(hold, apps)
	eq(t, []any{version(), left()}, []any{"neu", 0})
	os.RemoveAll(hold)
	os.WriteFile(hold, nil, 0o600) // dort lässt sich kein Ordner anlegen
	if err := swapApp(app, hold, func() error { t.Error("begonnen"); return nil }, log); err == nil || !strings.HasPrefix(err.Error(), "Die App lässt sich nicht ersetzen: ") {
		t.Error(err)
	}
	brew := Command{Tool: "brew"}
	if !strings.Contains(failure(brew, 1, "/Applications/Beispiel.app: Operation not permitted"), "Festplattenvollzugriff") || !strings.Contains(explainMac("your terminal does not have App Management permissions"), "Festplattenvollzugriff") {
		t.Error("Schutz nicht erklärt")
	}
	eq(t, failure(brew, 1, "x\ny\n"), "brew meldet 1: y")
}

// ---------- Ganzer Weg mit echter Paketverwaltung ----------

func TestAuftraegeLaufenNacheinander(t *testing.T) {
	var j jobs
	done := make(chan string, 4)
	j.done = func(id, problem string) { done <- id + problem }
	first := j.add("appinstall", "gibtesnicht:x", "X", "", "")
	eq(t, <-done, first+"Diese Paketquelle gibt es auf dem Gerät nicht.")
	list := j.snapshot()
	eq(t, []any{list[0].Status, list[0].Output, list[0].RunAs}, []any{"failed", "[fehler] Diese Paketquelle gibt es auf dem Gerät nicht.\n", "system"})
	if !j.dismiss(first) || j.dismiss(first) {
		t.Error("Eintrag bleibt")
	}
}
