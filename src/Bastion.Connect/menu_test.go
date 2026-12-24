package main

import (
	"testing"
	"time"
)

func TestTrayMenu(t *testing.T) {
	if m := trayMenu(nil); len(m) != 1 || !m[0].Disabled {
		t.Errorf("ohne VPN: %+v", m)
	}
	one := OpenVPN{Slot: 0}
	one.Device, one.Address = "SRV-01", "198.18.7.9"
	two := OpenVPN{Slot: 3}
	two.Device, two.Address = "SRV-02", "198.18.8.4"
	m := trayMenu([]OpenVPN{one, two})
	if len(m) != 4 || m[0].Label != "SRV-01   198.18.7.9" || m[3].ID != menuStopAll {
		t.Fatalf("zwei VPNs: %+v", m)
	}
	seen := map[int]bool{} // jede Nummer nur einmal, sonst trifft ein Klick das falsche VPN
	var walk func([]MenuItem)
	walk = func(items []MenuItem) {
		for _, i := range items {
			if i.ID != 0 && seen[i.ID] {
				t.Errorf("Nummer %d doppelt", i.ID)
			}
			seen[i.ID] = true
			walk(i.Children)
		}
	}
	walk(m)
	if !seen[menuStop+3] || !seen[menuCopy+3] {
		t.Error("Trennen oder Kopieren fehlt")
	}
}

func TestUsageEndsAfterTheLastConnection(t *testing.T) {
	u := newUsage()
	now := time.Now()
	if u.over(now.Add(time.Minute)) || !u.over(now.Add(firstUse+time.Second)) {
		t.Error("Zeit bis zur ersten Verbindung falsch")
	}
	end := u.start()
	if u.over(now.Add(time.Hour)) {
		t.Error("offene Verbindung beendet")
	}
	end()
	if u.over(time.Now().Add(5*time.Second)) || !u.over(time.Now().Add(afterUse+time.Second)) {
		t.Error("Nachlauf falsch")
	}
}

func TestSamePath(t *testing.T) {
	const exe = `C:\Program Files\Bastion\tools\connect\BastionConnect.exe`
	for stored, want := range map[string]bool{
		exe: true, `c:\program files\bastion\TOOLS\connect\bastionconnect.exe`: true,
		`{6D809377-6AF0-444B-8957-A3773F02200E}\Bastion\tools\connect\BastionConnect.exe`: true,
		`{6D809377-6AF0-444B-8957-A3773F02200E}\Anderes\BastionConnect.exe`:               false,
		`{6D809377-6AF0-444B-8957-A3773F02200E}\BastionConnect.exe`:                       false,
		`C:\Anderes\BastionConnect.exe`:                                                   false, "": false, "{": false,
	} {
		if samePath(stored, exe) != want {
			t.Error(stored)
		}
	}
}
