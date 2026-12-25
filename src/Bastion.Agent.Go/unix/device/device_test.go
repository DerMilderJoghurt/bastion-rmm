//go:build unix

package device

import (
	"context"
	"os"
	"path/filepath"
	"slices"
	"testing"
	"time"

	"bastion-agent/unix/sys"
)

func edid() []byte {
	e := make([]byte, 128)
	for i := 1; i < 7; i++ {
		e[i] = 0xff
	}
	id := 1<<10 | 2<<5 | 3 // ABC
	e[8], e[9], e[21], e[22] = byte(id>>8), byte(id), 52, 32
	// 1920x1200, Pixeltakt 154 MHz, etwa 60 Hz
	clock := 15400
	copy(e[54:], []byte{byte(clock), byte(clock >> 8), 1920 & 255, 160, 1920 >> 8 << 4, 1200 & 255, 35, 1200 >> 8 << 4})
	e[75], e[93] = 0xfc, 0xff
	copy(e[77:], "Testmonitor\n")
	copy(e[95:], "SN12345\n")
	return e
}

func TestBildschirm(t *testing.T) {
	m := parseEdid(edid())
	if m == nil || m.Name != "Testmonitor" || *m.Serial != "SN12345" || *m.Manufacturer != "ABC" || *m.Width != 1920 || *m.Height != 1200 || *m.RefreshHz != 60 || *m.DiagonalInch != 24 {
		t.Fatalf("%+v", m)
	}
	if parseEdid(make([]byte, 10)) != nil {
		t.Error("zu kurz")
	}
	root := t.TempDir()
	put := func(name, text string) {
		path := filepath.Join(root, name)
		_ = os.MkdirAll(filepath.Dir(path), 0o755)
		_ = os.WriteFile(path, []byte(text), 0o644)
	}
	put("card0-HDMI-A-1/status", "connected\n")
	put("card0-HDMI-A-1/edid", string(edid()))
	put("card0-HDMI-A-1/modes", "2560x1440i\n1920x1080\n")
	put("card0-DP-1/status", "disconnected\n")
	put("card0-eDP-1/status", "connected\n")
	put("card0-eDP-1/edid", "")
	list := linuxMonitors(root)
	if len(list) != 2 || *list[0].Connection != "HDMI" || *list[0].Width != 2560 || list[1].Name != "eDP-1" || *list[1].Connection != "intern (eDP)" {
		t.Errorf("%+v", list)
	}
}

func TestSpeicherriegel(t *testing.T) {
	list := parseModules("Handle 0x0011, DMI type 17, 40 bytes\nMemory Device\n\tSize: 32 GB\n\tLocator: DIMM A1\n\tType: DDR4\n\tSpeed: 3200 MT/s\n\tConfigured Memory Speed: 2666 MT/s\n\tManufacturer: Beispiel\n\tPart Number: TEST-123\n\n" +
		"Handle 0x0012, DMI type 17, 40 bytes\nMemory Device\n\tSize: No Module Installed\n\tLocator: DIMM A2\n")
	if len(list) != 1 || list[0].Slot != "DIMM A1" || list[0].CapacityBytes != 32<<30 || *list[0].SpeedMhz != 2666 || *list[0].PartNumber != "TEST-123" {
		t.Errorf("%+v", list)
	}
}

func TestProzessorUndGrafik(t *testing.T) {
	f := parseCpu("processor\t: 0\nmodel name\t: Beispiel CPU\nphysical id\t: 0\ncpu cores\t: 2\n\nprocessor\t: 1\nmodel name\t: Beispiel CPU\nphysical id\t: 1\ncpu cores\t: 2\n")
	if f.LogicalCores != 2 || f.PhysicalCores != 4 || f.Sockets != 2 || *f.Cpu != "Beispiel CPU" {
		t.Errorf("%+v", f)
	}
	if f := parseCpu("processor\t: 0\nprocessor\t: 1\n"); f.PhysicalCores != 2 || f.Sockets != 1 {
		t.Errorf("ARM: %+v", f)
	}
	g := parseGpus(`00:02.0 "VGA compatible controller" "Beispiel AG" "Grafik 770" -r04 "Muster" "Board"` + "\n" + `00:1f.0 "ISA bridge" "Beispiel AG" "Chip"`)
	if len(g) != 1 || g[0].Name != "Beispiel AG Grafik 770" {
		t.Errorf("%+v", g)
	}
}

func TestDomaene(t *testing.T) {
	for _, c := range [][3]string{{"srv01.firma.example", "", "firma.example"}, {"srv01", "search a.example\nsearch b.example. c.example", "b.example"}, {"srv01", "search .", ""}, {"srv01.", "nameserver 192.0.2.1", ""}} {
		if got := sys.Val(domain(c[0], c[1])); got != c[2] {
			t.Errorf("%s: %s", c[0], got)
		}
	}
}

func TestZeitzone(t *testing.T) {
	for link, want := range map[string]string{"/var/db/timezone/zoneinfo/Europe/Berlin": "Europe/Berlin", "../usr/share/zoneinfo/UTC": "UTC", "/usr/share/zoneinfo/": "", "": ""} {
		if got := zoneOf(link); got != want {
			t.Errorf("%s: %s", link, got)
		}
	}
	winter := time.Date(2026, 12, 25, 12, 0, 0, 0, time.UTC)
	if got := zoneLabel("Europe/Berlin", winter); got != "Europe/Berlin (UTC+01:00)" {
		t.Error(got)
	}
	if got := zoneLabel("America/New_York", winter.AddDate(0, -6, 0)); got != "America/New_York (UTC-04:00)" {
		t.Error(got)
	}
}

func TestStandardrouten(t *testing.T) {
	v4 := "Iface\tDestination\tGateway \tFlags\tRefCnt\tUse\tMetric\tMask\t\tMTU\tWindow\tIRTT\neth0\t00000000\t010200C0\t0003\t0\t0\t100\t00000000\t0\t0\t0\neth0\t000200C0\t00000000\t0001\t0\t0\t100\t00FFFFFF\t0\t0\t0\n"
	v6 := "00000000000000000000000000000000 00 00000000000000000000000000000000 00 fe800000000000000000000000000001 00000400 00000001 00000000 00000003     eth0\n"
	if got := defaultRoutes(v4, v6); len(got) != 2 || got[0].gateway != "192.0.2.1" || got[0].metric != 100 || got[1].gateway != "fe80::1" {
		t.Errorf("%+v", got)
	}
	metric := func(n int) *int { return &n }
	list := sorted([]Card{{Name: "b", Up: true}, {Name: "a"}, {Name: "langsam", Up: true, Gateways: []string{"x"}, Metric: metric(600)}, {Name: "schnell", Up: true, Gateways: []string{"x"}, Metric: metric(100)}})
	if got := []string{list[0].Name, list[1].Name, list[2].Name, list[3].Name}; !slices.Equal(got, []string{"schnell", "b", "langsam", "a"}) || !list[0].Primary || list[2].Primary {
		t.Error(got)
	}
}

// ---- Mac ----

const profile = `{ "SPHardwareDataType": [ { "machine_name": "MacBook Pro", "boot_rom_version": "18000.1.2" } ],
  "SPDisplaysDataType": [ { "_name": "Apple M5", "sppci_model": "Apple M5", "sppci_cores": "10", "spdisplays_ndrvs": [
    { "_name": "Color LCD", "spdisplays_connection_type": "spdisplays_internal", "_spdisplays_pixels": "3024 x 1964", "_spdisplays_resolution": "1512 x 982 @ 120.00Hz" },
    { "_name": "Muster 27", "_spdisplays_pixels": "3840 x 2160", "_spdisplays_resolution": "1920 x 1080 @ 59.94Hz" } ] } ],
  "SPMemoryDataType": [ { "SPMemoryDataType": "16 GB", "dimm_type": "LPDDR5", "dimm_manufacturer": "Hynix" } ] }`

func TestMacHardware(t *testing.T) {
	if g := macGpus(profile); len(g) != 1 || g[0].Name != "Apple M5 (10 Kerne)" {
		t.Errorf("%+v", g)
	}
	m := macMonitors(profile)
	if len(m) != 2 || m[0].Name != "Integriertes Display" || *m[0].Width != 3024 || *m[0].RefreshHz != 120 || *m[0].Connection != "intern" || m[1].Name != "Muster 27" || *m[1].RefreshHz != 60 || m[1].Connection != nil {
		t.Errorf("%+v", m)
	}
	if r := macMemory(profile); len(r) != 1 || r[0].CapacityBytes != 16<<30 || *r[0].Type != "LPDDR5" {
		t.Errorf("%+v", r)
	}
	if sys.Val(macFirmware(profile)) != "18000.1.2" {
		t.Error("Firmware")
	}
	r := macMemory(`{ "SPMemoryDataType": [ { "_name": "Slots", "_items": [ { "_name": "DIMM0", "dimm_size": "8 GB", "dimm_speed": "2667 MHz" }, { "_name": "DIMM1", "dimm_size": "empty" } ] } ] }`)
	if len(r) != 1 || r[0].Slot != "DIMM0" || *r[0].SpeedMhz != 2667 {
		t.Errorf("%+v", r)
	}
	for _, broken := range []string{"", "kein JSON", "[]", "{}"} {
		if len(macGpus(broken)) != 0 {
			t.Error(broken)
		}
	}
}

func TestMacNetzwerk(t *testing.T) {
	const ports = "\nHardware Port: Ethernet Adapter (en3)\nDevice: en3\nEthernet Address: 02:00:00:00:00:03\n\nHardware Port: Wi-Fi\nDevice: en0\nEthernet Address: 02:00:00:00:00:01\n"
	const way = "   route to: default\ndestination: default\n       mask: default\n    gateway: 192.0.2.1\n  interface: en0\n      flags: <UP,GATEWAY>\n"
	const dns = "DNS configuration\n\nresolver #1\n  search domain[0] : example.org\n  nameserver[0] : 192.0.2.53\n  nameserver[1] : 192.0.2.54\n  if_index : 14 (en0)\n\nresolver #2\n  domain   : local\n  nameserver[0] : 198.51.100.1\n"
	list := macCards([]Card{{Name: "en3", Type: "ethernet"}, {Name: "en0", Type: "ethernet"}}, ports, way, dns)
	if c := list[0]; c.Name != "en0" || *c.Description != "Wi-Fi" || c.Type != "wireless" || !c.Primary || !slices.Equal(c.Gateways, []string{"192.0.2.1"}) || !slices.Equal(c.Dns, []string{"192.0.2.53", "192.0.2.54"}) {
		t.Errorf("%+v", c)
	}
	if list[1].Primary || len(list[1].Gateways) != 0 {
		t.Errorf("%+v", list[1])
	}
	// Über ein VPN ist das Gateway keine Adresse.
	if c := macCards([]Card{{Name: "en0"}}, "", "gateway: link#22\ninterface: en0", "")[0]; len(c.Gateways) != 0 {
		t.Errorf("%+v", c)
	}
	for name, hidden := range map[string]bool{"en0": false, "utun3": false, "awdl0": true, "bridge0": true, "ap1": true} {
		if internalCard.MatchString(name) != hidden {
			t.Error(name)
		}
	}
}

func TestMacAngaben(t *testing.T) {
	if !*macLaptop("Mac17,2", " -InternalBattery-0 (id=1234)\t80%; discharging") || !*macLaptop("MacBookPro18,1", "") || *macLaptop("Mac16,10", "Now drawing from 'AC Power'") || macLaptop("", "") != nil {
		t.Error("Notebook")
	}
	if parseBoot("{ sec = 1798000000, usec = 123456 } Tue Dec 22 21:07:01 2026").Unix() != 1798000000 || !parseBoot("unbekannt").IsZero() {
		t.Error("Startzeit")
	}
	if sys.Find(quotedEnd, `    "IOPlatformSerialNumber" = "C02TEST"`) != "C02TEST" {
		t.Error("Seriennummer")
	}
}

func TestEcht(t *testing.T) {
	if os.Getenv("BASTION_TEST_REAL") == "" {
		t.Skip("BASTION_TEST_REAL nicht gesetzt")
	}
	ctx := context.Background()
	t.Log(sys.JSON(linuxDetails(ctx)))
	t.Log(sys.JSON(linuxHardware(ctx)))
	t.Log(sys.JSON(networkCards(cards())))
}
