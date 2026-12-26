package main

import "testing"

func TestParseIfconfig(t *testing.T) {
	list := parseIfconfig(`igc0: flags=1008843<UP,BROADCAST,RUNNING,SIMPLEX,MULTICAST,LOWER_UP> metric 0 mtu 1500
	description: WAN (wan)
	ether 02:00:00:00:00:01
	inet 198.51.100.20 netmask 0xffffff00 broadcast 198.51.100.255
	media: Ethernet autoselect (2500Base-T <full-duplex>)
	status: active
igc1: flags=1008802<BROADCAST,SIMPLEX,MULTICAST> metric 0 mtu 1500
	ether 02:00:00:00:00:02
	media: Ethernet autoselect
	status: no carrier
em0: flags=1008843<UP,BROADCAST,RUNNING,SIMPLEX,MULTICAST,LOWER_UP> metric 0 mtu 1500
	media: Ethernet autoselect (100baseTX <half-duplex>)
	status: active
lo0: flags=1008049<UP,LOOPBACK,RUNNING,MULTICAST,LOWER_UP> metric 0 mtu 16384
pflog0: flags=20100<PROMISC,PPROMISC> metric 0 mtu 33152
wg1: flags=10080c1<UP,RUNNING,NOARP,MULTICAST,LOWER_UP> metric 0 mtu 1420
`)
	if len(list) != 5 {
		t.Fatalf("%d Schnittstellen", len(list))
	}
	wan, off, slow, lo, wg := list[0], list[1], list[2], list[3], list[4]
	if wan.Speed != 2_500_000_000 || wan.Status != "up" || !*wan.FullDuplex || *wan.Mac != "02:00:00:00:00:01" || wan.Type != portEthernet {
		t.Error("WAN:", wan)
	}
	if off.Enabled || off.Status != "down" || off.Speed != 0 || off.FullDuplex != nil {
		t.Error("aus:", off)
	}
	if slow.Speed != 100_000_000 || *slow.FullDuplex {
		t.Error("halbduplex:", slow)
	}
	if lo.Type != portLoopback || wg.Type != portTunnel || wg.Status != "up" {
		t.Error("lo, wg:", lo, wg)
	}
}

func TestPortCounters(t *testing.T) {
	bsd, err := parseNetstatPorts([]byte(`{"statistics":{"interface":[
		{"name":"igc0","network":"<Link#1>","received-errors":3,"dropped-packets":4,"received-bytes":1000,"send-errors":5,"sent-bytes":2000},
		{"name":"igc0","network":"198.51.100.0/24","received-bytes":9,"sent-bytes":9}]}}`))
	if want := (portCount{1000, 2000, 3, 5, 4}); err != nil || bsd["igc0"] != want {
		t.Error("FreeBSD:", bsd, err)
	}
	mac := parseNetstatText(`Name       Mtu   Network       Address            Ipkts Ierrs     Ibytes    Opkts Oerrs     Obytes  Coll
lo0        16384 <Link#1>                        7     0         70        7     0         70     0
en0        1500  <Link#6>    02:00:00:00:00:06  11     1        110       12     2        120     0
en0        1500  192.0.2         192.0.2.7        11     -        999       12     -        999     -
en5*       1500  <Link#9>    02:00:00:00:00:09   0     0          0        0     0          0     0
`)
	if want := (portCount{in: 110, out: 120, inErrors: 1, outErrors: 2}); mac["en0"] != want || mac["lo0"].in != 70 {
		t.Error("macOS:", mac)
	}
	if portIndex("igc0") != portIndex("igc0") || portIndex("igc0") == portIndex("igc1") {
		t.Error("Nummern")
	}
}
