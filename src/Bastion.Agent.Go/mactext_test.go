package main

import (
	"fmt"
	"testing"

	"bastion-agent/tool"
)

func TestMacNetzwerk(t *testing.T) {
	list := parseMacRoutes(`Routing tables

Internet:
Destination        Gateway            Flags               Netif Expire
default            192.0.2.1          UGScg                 en0
10/8               link#22            UCS                 utun4      !
127                127.0.0.1          UCS                   lo0
192.0.2            link#14            UCS                   en0      !
192.0.2.1/32       link#14            UCS                   en0      !
192.0.2.7          0:11:22:33:44:55   UHLWIi                en0   1138
224.0.0/4          link#14            UmCS                  en0      !
`)
	got := ""
	for _, r := range list {
		got += fmt.Sprintf("%s %s %s;", r.Target, tool.Value(r.Gateway), tool.Value(r.Interface))
	}
	if got != "0.0.0.0/0 192.0.2.1 en0;10.0.0.0/8  utun4;192.0.2.0/24  en0;192.0.2.1/32  en0;" {
		t.Fatal(got)
	}
	receive, send, ok := parseMacBytes(`Name       Mtu   Network       Address            Ipkts Ierrs     Ibytes    Opkts Oerrs     Obytes  Coll
lo0        16384 <Link#1>                        1000     0        100     1000     0        100     0
en0        1500  <Link#14>   00:11:22:33:44:55   5000     0       7000     4000     0       3000     0
en0        1500  192.0.2       192.0.2.7         5000     -       7000     4000     -       3000     -
en5*       1500  <Link#15>                          1     0          5        1     0          6     0
utun4      1380  <Link#22>                          9     0         99        9     0         99     0
`)
	if !ok || receive != 7005 || send != 3006 {
		t.Fatal(receive, send)
	}
}

func TestMacPortsUndLaufwerke(t *testing.T) {
	list := parseLsof("p1\nclaunchd\nf7\nn*:22\nf8\nn[::1]:631\np9\ncControlCenter\nn127.0.0.1:5000\nn192.0.2.7:5000->192.0.2.8:1\nn*:*\n", "TCP")
	got := ""
	for _, p := range list {
		got += fmt.Sprintf("%s %d %s %v;", tool.Value(p.Process), p.Port, p.Address, p.Local)
	}
	if got != "launchd 22 0.0.0.0 false;launchd 631 [::1] true;ControlCenter 5000 127.0.0.1 true;" {
		t.Fatal(got)
	}
	read, write, ok := parseMacDisks(`"Statistics" = {"Operations (Write)"=9,"Latency Time (Write)"=0,"Bytes (Read)"=4096,"Errors (Write)"=0,"Bytes (Write)"=512}
"Statistics" = {"Bytes (Read)"=4,"Bytes (Write)"=8}`)
	if !ok || read != 4100 || write != 520 {
		t.Fatal(read, write)
	}
}

func TestMacProzesse(t *testing.T) {
	times := map[int]int64{}
	list := parseMacProcesses(`    1 root              21504   5:03.12 /sbin/launchd
  612 _windowserver    201024 123:45.67 /System/Library/PrivateFrameworks/SkyLight.framework/Resources/WindowServer
  900 anna muster      512000   0:01.50 /Applications/Google Chrome.app/Contents/MacOS/Google Chrome
`, times)
	if len(list) != 3 || list[0].Name != "launchd" || list[1].Name != "WindowServer" || *list[2].User != "anna muster" || list[2].Name != "Google Chrome" || list[2].Memory != 512000<<10 || times[1] != 30312 || times[900] != 150 {
		t.Fatal(list, times)
	}
	if used := (macPages{wired: 10, purgeable: 5, compressed: 20, internal: 100}).used(16384); used != 125*16384 {
		t.Fatal(used)
	}
}
