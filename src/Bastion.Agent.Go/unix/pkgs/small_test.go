//go:build unix

package pkgs

import (
	"context"
	"slices"
	"strings"
	"testing"

	"bastion-agent/unix/sys"
)

func short(list []App) string {
	var all []string
	for _, a := range list {
		all = append(all, a.Source+":"+a.Id+" "+a.Version+">"+sys.Val(a.Available))
	}
	return strings.Join(all, ", ")
}

func TestSmallLists(t *testing.T) {
	for _, c := range []struct{ name, got, want string }{
		{"apk Updates", short(parseApkOutdated("Installed:                                Available:\ntapp-1.0-r0                             < 1.1-r0 \npy3-foo-bar-2.0_rc1-r3 < 2.0-r0\n")), "apk:tapp 1.0-r0>1.1-r0, apk:py3-foo-bar 2.0_rc1-r3>2.0-r0"},
		{"apk Suche", short(parseApkSearch("WARNING: opening /repo: No such file\ncurl-dbg-8.14.1-r2 - Debug\ncurl-8.14.1-r2 - URL retrival utility and library\n")), "apk:curl-dbg 8.14.1-r2>, apk:curl 8.14.1-r2>"},
		{"opkg Updates", short(parseOpkg("curl - 8.10.1-r1 - 8.12.1-r1\nCollected errors:\n", true)), "opkg:curl 8.10.1-r1>8.12.1-r1"},
		{"opkg Suche", short(parseOpkg("curl - 8.12.1-r1 - A client-side URL - transfer utility\n", false)), "opkg:curl 8.12.1-r1>"},
		{"pkg Suche", short(parsePkgSearch("os-theme-cicada\t1.42_1\tThe cicada theme - dark grey onyx\n")), "pkg:os-theme-cicada 1.42_1>"},
		{"apk Entfernen", strings.Join(parseApkPurge("(1/2) Purging tapp (1.1-r0)\n(2/2) Purging tlib (1.0-r0)\nOK: 7 MiB in 16 packages\n"), " "), "tapp tlib"},
		{"pkg Entfernen", strings.Join(parsePkgRemoval("Checking integrity... done (0 conflicting)\nDeinstallation has been requested for the following 2 packages (of 0 packages in the universe):\n\nInstalled packages to be REMOVED:\n\tcurl: 8.23.0_1\n\tgit: 2.51.0\n\nNumber of packages to be removed: 2\n"), " "), "curl git"},
	} {
		if c.got != c.want {
			t.Errorf("%s: %s, erwartet %s", c.name, c.got, c.want)
		}
	}
	if a := parseOpkg("curl - 8.12.1-r1 - A client-side URL - transfer utility\n", false)[0]; sys.Val(a.Description) != "A client-side URL - transfer utility" {
		t.Error(sys.Val(a.Description))
	}
}

func TestTruenasApps(t *testing.T) {
	list, err := parseTruenas(`[{"name":"nextcloud","id":"nextcloud","state":"RUNNING","upgrade_available":true,"latest_version":"2.0.5","version":"2.0.1","human_version":"31.0.1_2.0.1","metadata":{"title":"Nextcloud"}},
		{"name":"syncthing","upgrade_available":false,"latest_version":null,"version":"1.2.0","metadata":{}},{"name":"bad name"}]`)
	if err != nil || short(list) != "truenas:nextcloud 31.0.1_2.0.1>2.0.5, truenas:syncthing 1.2.0>" || list[0].Name != "Nextcloud" {
		t.Error(short(list), err)
	}
	if _, err := parseTruenas("Connection refused"); err == nil {
		t.Error("Eine Fehlermeldung ist keine leere Liste")
	}
}

// Nur Plugins, alles übrige gehört zur Firewall. Ein Update nimmt immer alles, die Hauptversion nie nebenbei.
func TestOpnsense(t *testing.T) {
	s := opnsenseStore()
	if !s.keep("curl") || !s.keep("opnsense") || s.keep("os-theme-cicada") {
		t.Error("Entfernen darf Bastion nur Plugins")
	}
	for _, c := range [][2]string{{"opnsense:curl,opnsense:base", "opnsense:curl"}, {"opnsense:major,opnsense:curl", "opnsense:curl"}, {"opnsense:major", "opnsense:major"}} {
		if got := strings.Join(s.bundle(strings.Split(c[0], ",")), ","); got != c[1] {
			t.Errorf("%s: %s", c[0], got)
		}
	}
	for _, c := range [][3]string{{"curl", "upgrade", "firmware update"}, {"base", "upgrade", "firmware update"}, {"major", "upgrade", "firmware upgrade"}, {"os-theme-cicada", "install", "firmware install os-theme-cicada"}, {"os-theme-cicada", "uninstall", "firmware remove os-theme-cicada"}} {
		command, err := s.command(c[0], c[1], "")
		if got := strings.Join(command.Args, " "); err != nil || got != c[2] || command.do == nil {
			t.Errorf("%v: %s %v", c, got, err)
		}
	}
	if _, err := s.command("curl", "uninstall", ""); err == nil {
		t.Error("curl darf nicht weg")
	}
	for text, bad := range map[string]bool{"***GOT REQUEST TO UPDATE***\nYour packages are up to date.\n***DONE***\n": false, "Partial update failure detected: report this": true, "Installation out of date. The update to opnsense-26.7.11 is required.": true} {
		if (opnProblem(text) != "") != bad {
			t.Error(text)
		}
	}
}

func TestSmallNeeded(t *testing.T) {
	for _, name := range []string{"musl", "busybox", "alpine-base", "linux-lts", "apk-tools"} {
		if !apkNeeded.MatchString(name) {
			t.Error(name)
		}
	}
	for _, name := range []string{"kmod-usb-core", "dropbear", "libubox20240329", "base-files", "firewall4"} {
		if !opkgNeeded.MatchString(name) {
			t.Error(name)
		}
	}
	if apkNeeded.MatchString("curl") || opkgNeeded.MatchString("luci-app-sqm") || !pkgNeeded.MatchString("pkg") || pkgNeeded.MatchString("pkgconf") {
		t.Error("zu viel gesperrt")
	}
}

func TestExplainSmall(t *testing.T) {
	for _, c := range [][3]string{
		{"apk", "ERROR: unable to select packages:\n  nixda (no such package):\n    required by: world[nixda]", "gibt es in den Paketquellen"},
		{"opkg", "Collected errors:\n * verify_pkg_installable: Only have 120kb available on filesystem /overlay, pkg curl needs 340", "zu wenig Speicherplatz"},
		{"opkg", "Collected errors:\n * opkg_download: Failed to download https://example.com/x, wget returned 4.\n", "opkg: opkg_download: Failed"},
		{"apk", "fetch https://example.com\nERROR: Unable to lock database: Permission denied\n", "apk: Unable to lock database"},
		{"dnf", "irgendwas", ""},
	} {
		if got := explainSmall(c[0], c[1]); got != c[2] && (c[2] == "" || !strings.Contains(got, c[2])) {
			t.Errorf("%s: %q", c[0], got)
		}
	}
}

func TestAgree(t *testing.T) {
	if agree("a", nil, "") != nil || agree("a", []string{"b"}, "b") != nil {
		t.Error("nichts mehr zu fragen")
	}
	if r := agree("a", []string{"b", "c"}, "b"); r == nil || sys.Val(r.Output) != "b,c" {
		t.Error("nach c muss er fragen")
	}
	if r := agree("a", slices.Repeat([]string{"x"}, maxRemovals+1), ""); r == nil || r.Output != nil {
		t.Error("so viele entfernt er nicht")
	}
}

func TestStorePrepares(t *testing.T) {
	ran := false
	c := Command{do: func(context.Context, func(string)) (int, string) { ran = true; return 0, "fertig" }}
	if code, out := c.stream(context.Background(), 0, nil); !ran || code != 0 || out != "fertig" {
		t.Error(code, out)
	}
}
