package tool

import (
	"os"
	"path/filepath"
	"testing"
)

func TestZeitzone(t *testing.T) {
	berlin, kiew := "TZif2"+string(make([]byte, 60))+"CET-1CEST", "TZif2"+string(make([]byte, 60))+"EET-2EEST"
	zones := map[string]string{"usr/share/zoneinfo/Europe/Berlin": berlin, "usr/share/zoneinfo/Europe/Kiev": kiew, "usr/share/zoneinfo/Europe/Athens": kiew,
		"usr/share/zoneinfo/zone1970.tab": "# Kommentar\nDE,DK\t+5230+01322\tEurope/Berlin\tmost\nUA\t+5026+03031\tEurope/Kiev\nGR\t+3758+02343\tEurope/Athens\n"}
	table := `{"Amsterdam":{"gmtoff":3600,"nameInTZDB":"Europe/Amsterdam"}}`
	for name, c := range map[string]struct {
		files map[string]string
		link  string
		want  string
	}{
		"Verknüpfung":                   {nil, "/usr/share/zoneinfo/Europe/Berlin", "Europe/Berlin"},
		"Verknüpfung am Mac":            {nil, "/var/db/timezone/zoneinfo/Europe/Berlin", "Europe/Berlin"},
		"Verknüpfung mit posix":         {nil, "../usr/share/zoneinfo/posix/America/New_York", "America/New_York"},
		"Verknüpfung ins Leere":         {nil, "/usr/share/zoneinfo/", ""},
		"QNAP":                          {map[string]string{"etc/config/uLinux.conf": "[System]\nModel = TS-000\nTime Zone = Europe/Berlin\nEnable Daylight Saving Time = TRUE\n"}, "", "Europe/Berlin"},
		"QNAP, eigene Schreibweise":     {map[string]string{"etc/config/uLinux.conf": "[System]\r\nTime Zone = (GMT+01:00) Berlin\r\n"}, "", ""},
		"Synology":                      {map[string]string{"etc/synoinfo.conf": "unique=\"x\"\ntimezone=\"Amsterdam\"\n", "usr/share/zoneinfo/Timezone/synotztable.json": table}, "/usr/share/zoneinfo/Timezone/Amsterdam", "Europe/Amsterdam"},
		"Synology ohne Tabelle":         {map[string]string{"etc/synoinfo.conf": "timezone=\"Amsterdam\"\n"}, "/usr/share/zoneinfo/Timezone/Amsterdam", ""},
		"Unraid":                        {map[string]string{"boot/config/ident.cfg": "NAME=\"nas\"\r\ntimeZone=\"Europe/Berlin\"\r\n"}, "", "Europe/Berlin"},
		"OpenWrt":                       {map[string]string{"etc/config/system": "config system\n\toption timezone 'EST5EDT,M3.2.0,M11.1.0'\n\toption zonename 'America/New York'\n"}, "", "America/New_York"},
		"Alpine":                        {map[string]string{"etc/timezone": "Europe/Berlin\n"}, "", "Europe/Berlin"},
		"FreeBSD":                       {map[string]string{"var/db/zoneinfo": "Europe/Berlin\n"}, "", "Europe/Berlin"},
		"OPNsense":                      {map[string]string{"etc/inc/config.inc": "", "conf/config.xml": "<opnsense><system><timezone>Europe/Berlin</timezone></system></opnsense>"}, "", "Europe/Berlin"},
		"kopierte Regeln":               {map[string]string{"etc/localtime": berlin}, "", "Europe/Berlin"},
		"kopierte Regeln, zwei möglich": {map[string]string{"etc/localtime": kiew}, "", ""},
		"nichts bekannt":                {nil, "", ""},
	} {
		root := t.TempDir()
		write := func(files map[string]string) {
			for path, text := range files {
				path = filepath.Join(root, path)
				if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
					t.Fatal(err)
				}
				if err := os.WriteFile(path, []byte(text), 0o644); err != nil {
					t.Fatal(err)
				}
			}
		}
		write(zones)
		write(c.files)
		if c.link != "" {
			os.MkdirAll(filepath.Join(root, "etc"), 0o755)
			if err := os.Symlink(c.link, filepath.Join(root, "etc/localtime")); err != nil {
				t.Fatal(err)
			}
		}
		if got := zoneIn(root); got != c.want {
			t.Errorf("%s: %q statt %q", name, got, c.want)
		}
	}
}
