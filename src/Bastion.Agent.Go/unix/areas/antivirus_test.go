//go:build unix

package areas

import (
	"context"
	"testing"
	"time"
)

func TestVirenscannerDienste(t *testing.T) {
	units := unitStates("  mdatp.service loaded active running Microsoft Defender\n● sentinelone.service loaded failed failed SentinelOne\n  ds_agent.service not-found inactive dead ds_agent.service\n")
	list := linuxScanners(units)
	eq(t, len(list), 2)
	eq(t, list[0].ID+" "+list[0].State, "defender running")
	eq(t, list[1].ID+" "+list[1].State, "sentinelone off")
	eq(t, len(linuxScanners(map[string]bool{"ssh": true})), 0)
}

func TestClamAvVersion(t *testing.T) {
	v, d, at := clamAbout("ClamAV 1.4.1/27862/Sun Dec  7 09:12:44 2026\n")
	eq(t, v, "1.4.1")
	eq(t, d, "27862")
	if at == nil || at.Local().Day() != 7 || at.Local().Hour() != 9 {
		t.Fatalf("Datum %v", at)
	}
	// Ohne Definitionen nennt ClamAV nur die Version.
	v, d, at = clamAbout("ClamAV 1.0.7")
	eq(t, v+d, "1.0.7")
	eq(t, at == nil, true)
}

func TestClamAvFunde(t *testing.T) {
	list := clamFound("/tmp/a: b/eicar.com: Eicar-Signature FOUND\n/tmp/ok: OK\nLibClamAV Warning: x\n", time.Now())
	eq(t, len(list), 1)
	eq(t, list[0].Files[0], "/tmp/a: b/eicar.com")
	eq(t, list[0].Name, "Eicar-Signature")
	eq(t, list[0].State, "open")
	for _, c := range []struct {
		code, found int
		ok          bool
	}{{0, 0, true}, {1, 2, true}, {2, 0, true}, {-1, 0, false}} {
		_, ok := clamEnd(c.code, c.found, "")
		eq(t, ok, c.ok)
	}
}

func TestMacVirenscanner(t *testing.T) {
	root := t.TempDir()
	write(t, root, "Applications/Sophos/Sophos Endpoint.app/Contents/Info.plist", `<plist version="1.0"><dict><key>CFBundleShortVersionString</key><string>10.5</string></dict></plist>`)
	write(t, root, "Library/Apple/System/Library/CoreServices/XProtect.bundle/Contents/Info.plist", `<plist version="1.0"><dict><key>CFBundleShortVersionString</key><string>5310</string></dict></plist>`)
	list := macScanners(context.Background(), root)
	eq(t, len(list), 2)
	eq(t, list[0].Name+" "+list[0].Version, "Sophos 10.5")
	eq(t, list[1].ID+" "+list[1].Definitions, "xprotect 5310")
}
