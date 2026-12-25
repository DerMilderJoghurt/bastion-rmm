package main

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"bastion-agent/tool"
)

// Die Beispiele entsprechen dem Aufbau der echten Ausgaben, mit erfundenen Werten.

func text(v any) string { data, _ := json.Marshal(v); return string(data) }

func same(t *testing.T, what string, got any, want string) {
	t.Helper()
	s, ok := got.(string)
	if !ok {
		s = text(got)
	}
	if s != want {
		t.Errorf("%s:\n  ist  %s\n  soll %s", what, s, want)
	}
}

// ---- FreeBSD ----

func TestFreeBSDRoutes(t *testing.T) {
	list := parseNetstatRoutes([]byte(`{"statistics":{"route-information":{"route-table":{"rt-family":[
		{"address-family":"Internet","rt-entry":[
			{"destination":"default","gateway":"192.0.2.1","flags":"UGS","nhop":7,"mtu":1500,"interface-name":"igb0"},
			{"destination":"10.10.0.0/24","gateway":"link#2","flags":"U","interface-name":"igb1"},
			{"destination":"10.10.0.1","gateway":"link#5","flags":"UHS","interface-name":"lo0"},
			{"destination":"10.50.0.0/24","gateway":"10.10.0.2","flags":"UGS","interface-name":"igb1"},
			{"destination":"198.51.100.9","gateway":"192.0.2.1","flags":"UGHS","interface-name":"igb0"},
			{"destination":"127.0.0.1","gateway":"link#5","flags":"UH","interface-name":"lo0"}]},
		{"address-family":"Internet6","rt-entry":[
			{"destination":"default","gateway":"fe80::1%igb0","flags":"UGS","interface-name":"igb0"},
			{"destination":"2001:db8:1::/64","gateway":"link#2","flags":"U","interface-name":"igb1"},
			{"destination":"fe80::%igb1/64","gateway":"link#2","flags":"U","interface-name":"igb1"}]}]}}}}`))
	var short []string
	for _, r := range list {
		short = append(short, r.Target+">"+tool.Value(r.Gateway)+">"+tool.Value(r.Interface))
	}
	same(t, "Routen", strings.Join(short, " "), "0.0.0.0/0>192.0.2.1>igb0 10.10.0.0/24>>igb1 10.50.0.0/24>10.10.0.2>igb1 198.51.100.9>192.0.2.1>igb0 ::/0>fe80::1>igb0 2001:db8:1::/64>>igb1")
	if parseNetstatRoutes([]byte("netstat: Fehler")) != nil {
		t.Error("Fehlertext gelesen")
	}
}

func TestFreeBSDCounters(t *testing.T) {
	in, out, ok := parseNetstatBytes([]byte(`{"statistics":{"interface":[
		{"name":"igb0","mtu":1500,"network":"<Link#1>","address":"02:00:00:00:00:01","received-packets":10,"received-bytes":1000,"sent-packets":5,"sent-bytes":500},
		{"name":"igb0","network":"192.0.2.0/24","address":"192.0.2.5","received-bytes":900,"sent-bytes":400},
		{"name":"igb1","network":"<Link#2>","received-bytes":20,"sent-bytes":30},
		{"name":"igb1.20","network":"<Link#8>","received-bytes":7,"sent-bytes":7},
		{"name":"vlan0.20","network":"<Link#8>","received-bytes":7,"sent-bytes":7},
		{"name":"lo0","network":"<Link#5>","received-bytes":99,"sent-bytes":99},
		{"name":"wg1","network":"<Link#9>","received-bytes":99,"sent-bytes":99}]}}`))
	if in != 1020 || out != 530 || !ok {
		t.Error("Netz:", in, out, ok)
	}
	read, write, ok := parseIostat(`                        extended device statistics  
device       r/i         w/i         kr/i         kw/i qlen   tsvc_t/i      sb/i  
ada0       12345.0     67890.0     100.5       200.0    0       512.3     100.1 
nvd0           1.0         1.0       3.0         4.0    0         0.0       0.0 
pass0          1.0         0.0      50.0        50.0    0         0.0       0.0 
`)
	if read != 103*1024 || write != 204*1024 || !ok {
		t.Error("Platte:", read, write, ok)
	}
	for in, want := range map[string]int64{"0:00.05": 5, "12:34.56": 75456, "1-02:03:04": 9378400, "1:02:03,50": 372350, "600:00.00": 3600000} {
		if got := cpuTicks(in); got != want {
			t.Errorf("Zeit %s: %d statt %d", in, got, want)
		}
	}
}

func TestFreeBSDPorts(t *testing.T) {
	var got []string
	for _, p := range parseSockstat(`USER     COMMAND    PID   FD PROTO LOCAL ADDRESS         FOREIGN ADDRESS      
root     lighttpd   51234 5  tcp4   *:443                 *:*
root     lighttpd   51234 6  tcp6   *:443                 *:*
unbound  unbound    60001 5  udp4   127.0.0.1:53          *:*
root     sshd       700   4  tcp6   ::1:22                *:*
root     mein prog  701   4  tcp4   10.10.0.1:8080        *:*
root     ntpd       800   21 udp6   fe80::1%igb0:123      *:*
root     syslogd    900   7  udp4   *:*                   *:*
?        ?          ?     ?  tcp4   10.10.0.1:9000        *:*
0     ntpd       53793 23 udp6  [fe80::1:2%vtnet0]:123 *:*
0     ntpd       53793 27 udp6  [::1]:123             *:*
0     ntpd       53793 24 udp6  [fe80::5054:ff:fe00:2 *:*
`) {
		got = append(got, fmt.Sprintf("%s %s:%d %s %t", p.Protocol, p.Address, p.Port, tool.Value(p.Process), p.Local))
	}
	same(t, "Ports", strings.Join(got, "\n"), `TCP 0.0.0.0:443 lighttpd false
TCP [::]:443 lighttpd false
UDP 127.0.0.1:53 unbound true
TCP [::1]:22 sshd true
TCP 10.10.0.1:8080 mein prog false
UDP [fe80::1%igb0]:123 ntpd false
TCP 10.10.0.1:9000 ? false
UDP [fe80::1:2%vtnet0]:123 ntpd false
UDP [::1]:123 ntpd true`)
}

func TestFreeBSDSmallThings(t *testing.T) {
	for in, want := range map[string]int64{
		"\tmedia: Ethernet autoselect (1000baseT <full-duplex>)": 1_000_000_000,
		"\tmedia: Ethernet autoselect (10Gbase-T <full-duplex>)": 10_000_000_000,
		"\tmedia: Ethernet autoselect (2500Base-T)":              2_500_000_000,
		"\tmedia: Ethernet autoselect":                           0,
	} {
		if got := mediaSpeed(in); got != want {
			t.Errorf("%s: %d", in, got)
		}
	}
	for in, want := range map[string]string{
		"/sbin/shutdown -r now": "restart", "shutdown -p now": "shutdown", "/sbin/reboot": "restart", "/bin/sh /usr/local/etc/rc.reboot": "", "/sbin/halt -p": "shutdown",
		"busybox reboot": "restart", "shutdown: -r now": "restart", "sshd: reboot [priv]": "", "vi shutdown -r": "",
	} {
		if got := shutdownFrom([]string{"", "/sbin/init", in}); got != want {
			t.Errorf("%s: %q statt %q", in, got, want)
		}
	}
}

// ---- OPNsense und pfSense ----

const sampleConfig = `<?xml version="1.0"?>
<opnsense>
  <system><hostname>fw</hostname><domain>beispiel.test</domain><firmware><plugins>os-wireguard, os-fehlt</plugins></firmware></system>
  <interfaces>
    <wan><if>igb0</if><descr>Internet</descr><enable>1</enable><ipaddr>dhcp</ipaddr><ipaddrv6>dhcp6</ipaddrv6></wan>
    <lan><if>igb1</if><enable>1</enable><ipaddr>10.10.0.1</ipaddr><subnet>24</subnet><ipaddrv6>track6</ipaddrv6></lan>
    <opt1><if>igb1_vlan20</if><descr>Gäste</descr><ipaddr>10.20.0.1</ipaddr></opt1>
    <lo0><internal_dynamic>1</internal_dynamic><descr>Loopback</descr><enable>1</enable><if>lo0</if><ipaddr>127.0.0.1</ipaddr><virtual>1</virtual></lo0>
    <wireguard><internal_dynamic>1</internal_dynamic><if>wireguard</if><virtual>1</virtual></wireguard>
  </interfaces>
  <gateways><gateway_item><name>ALT</name><gateway>10.10.0.9</gateway><interface>lan</interface><disabled>1</disabled></gateway_item></gateways>
  <openvpn><openvpn-server><vpnid>1</vpnid><description>Einwahl</description></openvpn-server></openvpn>
  <ipsec><phase1><ikeid>1</ikeid><descr>Filiale</descr><remote-gateway>198.51.100.7</remote-gateway></phase1></ipsec>
  <OPNsense>
    <wireguard>
      <client><clients><client uuid="a"><name>Notebook</name><pubkey>PUBKEYAAAAAAAAAA=</pubkey><psk>geheim</psk></client></clients></client>
      <server><servers><server uuid="b"><name>Heim</name><instance>1</instance><privkey>geheim</privkey></server></servers></server>
    </wireguard>
    <Gateways><gateway_item uuid="c"><name>WAN_DHCP</name><interface>wan</interface><gateway>dynamic</gateway><defaultgw>1</defaultgw></gateway_item></Gateways>
    <OpenVPN><Instances><Instance uuid="d-1"><enabled>1</enabled><role>client</role><description>Zentrale</description></Instance></Instances></OpenVPN>
    <Swanctl><Connections><Connection uuid="e-1"><enabled>0</enabled><description>Alt</description><remote_addrs>198.51.100.8</remote_addrs></Connection></Connections></Swanctl>
  </OPNsense>
</opnsense>`

func sample(t *testing.T) *node {
	t.Helper()
	c, err := parseXML(strings.NewReader(sampleConfig))
	if err != nil {
		t.Fatal(err)
	}
	return c
}

func TestFirewallInterfaces(t *testing.T) {
	var got []string
	for _, i := range interfacesOf(sample(t)) {
		got = append(got, fmt.Sprintf("%s|%s|%s|%s|%t|%t", i.key, i.label, i.device, addressKind(i.v4, i.v6), i.enabled, i.outside))
	}
	same(t, "Schnittstellen", strings.Join(got, "\n"), `wan|Internet|igb0|DHCP, DHCPv6|true|true
lan|LAN|igb1|Fest, IPv6 folgt einer Schnittstelle|true|false
opt1|Gäste|igb1_vlan20|Fest|false|false
lo0|Loopback|lo0|Fest|true|false`)
}

func TestFirewallGateways(t *testing.T) {
	labels := map[string]string{"wan": "Internet", "lan": "LAN"}
	for _, answer := range []string{
		`{"WAN_DHCP":{"name":"WAN_DHCP","address":"192.0.2.1","status":"none","loss":"0.0 %","stddev":"0.5 ms","delay":"12.3 ms"},"WAN2_PPPOE":{"status":"force_down","loss":"100.0 %","stddev":"0.0 ms","delay":"0.0 ms"}}`,
		`{"dpinger":{"WAN_DHCP":{"status":"none","delay":"12.3 ms","stddev":"0.5 ms","loss":"0.0 %","monitorip":"192.0.2.1"},"WAN2_PPPOE":{"status":"down","delay":"0.0 ms","stddev":"0.0 ms","loss":"100.0 %"}}}`,
	} {
		same(t, "Gateways", gatewayRows(sample(t), parseGateways([]byte(answer)), labels), `[{"about":"","address":"192.0.2.1","default":"Ja","delay":"12,3 ms","interface":"Internet","jitter":"0,5 ms","loss":"0 %","state":"Erreichbar","title":"WAN_DHCP","tone":"ok"},`+
			`{"about":"","address":"10.10.0.9","interface":"LAN","state":"Ausgeschaltet","title":"ALT","tone":""},`+
			`{"about":"","address":"","delay":"0,0 ms","interface":"wan2","jitter":"0,0 ms","loss":"100 %","state":"Ausgefallen","title":"WAN2_PPPOE","tone":"bad"}]`)
	}
	s, ok := parsePinger("WAN_DHCP 12345 678 25\n")
	if !ok || s.delay != 12.345 || s.status != "loss" {
		t.Errorf("%+v", s)
	}
	if _, ok := parsePinger(""); ok {
		t.Error("leere Antwort")
	}
}

func TestFirewallVpn(t *testing.T) {
	c, now := sample(t), time.Unix(1_800_000_000, 0)
	peers := parseWireguard("wg1\tPUBKEYAAAAAAAAAA=\t198.51.100.20:51820\nwg1\tUNBEKANNTBBBBBB=\t(none)\n",
		"wg1\tPUBKEYAAAAAAAAAA=\t1799999950\nwg1\tUNBEKANNTBBBBBB=\t0\n", "wg1\tPUBKEYAAAAAAAAAA=\t111\t222\nwg1\tUNBEKANNTBBBBBB=\t0\t0\n")
	wire := text(wireguardRows(c, peers, now))
	same(t, "WireGuard", wire, `[{"kind":"WireGuard","last":"2027-01-15T07:59:10Z","received":111,"remote":"198.51.100.20:51820","sent":222,"state":"Verbunden","title":"Notebook","tone":"ok","tunnel":"Heim"},`+
		`{"kind":"WireGuard","received":0,"remote":"","sent":0,"state":"Noch nie verbunden","title":"UNBEKANN…","tone":"","tunnel":"Heim"}]`)

	open := text(openvpnRows(c, []byte(`{"server":{"1":{"status":"ok","client_list":[{"common_name":"nutzer","real_address":"198.51.100.30:4000","bytes_received":"10","bytes_sent":"20","connected_since__time_t_":"1799999000"}]}},
		"client":{"d-1":{"status":"connected","real_address":"198.51.100.40","bytes_received":5000000,"bytes_sent":"7"}}}`)))
	same(t, "OpenVPN", open, `[{"kind":"OpenVPN, Server","state":"1 verbunden","title":"Einwahl","tone":"ok","tunnel":"Einwahl"},`+
		`{"kind":"OpenVPN, Einwahl","last":"2027-01-15T07:43:20Z","received":10,"remote":"198.51.100.30:4000","sent":20,"state":"Verbunden","title":"nutzer","tone":"ok","tunnel":"Einwahl"},`+
		`{"kind":"OpenVPN, Client","received":5000000,"remote":"198.51.100.40","sent":7,"state":"Verbunden","title":"Zentrale","tone":"ok","tunnel":"Zentrale"}]`)
	// PHP macht aus einer leeren Zuordnung eine Liste.
	if rows := openvpnRows(c, []byte(`{"server":{"1":{"status":"ok","client_list":[{"common_name":"UNDEF","username":"nutzer","real_address":"udp6:198.51.100.30:4000"}]}}}`)); rows[1]["title"] != "nutzer" || rows[1]["remote"] != "198.51.100.30:4000" {
		t.Error("Einwahl ohne Zertifikat", rows)
	}
	if rows := openvpnRows(c, []byte(`[]`)); len(rows) != 2 || rows[0]["state"] != "Läuft nicht" {
		t.Error(text(rows))
	}
	if rows := openvpnRows(c, []byte(`{"server":[],"client":{"d-1":{"status":"connected"}}}`)); rows[1]["state"] != "Verbunden" {
		t.Error("leere Liste neben Verbindungen:", text(rows))
	}

	sec := text(ipsecRows(c, `con1: #3, ESTABLISHED, IKEv2, aabbccdd_i* 11223344_r
  local  'fw' @ 192.0.2.5[4500]
  remote '198.51.100.7' @ 198.51.100.7[4500]
  AES_CBC-256/HMAC_SHA2_256_128/PRF_HMAC_SHA2_256/MODP_2048
  established 100s ago, reauth in 9000s
  con1: #5, reqid 1, INSTALLED, TUNNEL, ESP:AES_GCM_16-256
    installed 100s ago, rekeying in 3000s, expires in 3500s
    in  c1234567,   1500 bytes,    10 packets,     2s ago
    out c7654321,   2500 bytes,    12 packets,     2s ago
    local  10.10.0.0/24
    remote 10.30.0.0/24
`))
	same(t, "IPsec", sec, `[{"kind":"IPsec","received":1500,"remote":"198.51.100.7","sent":2500,"state":"Verbunden","title":"Filiale","tone":"ok","tunnel":"con1"},`+
		`{"kind":"IPsec","remote":"198.51.100.8","state":"Ausgeschaltet","title":"Alt","tone":"","tunnel":"e-1"}]`)
	if strings.Contains(wire+open+sec, "geheim") {
		t.Error("Schlüssel in der Ausgabe")
	}
}

func TestFirewallPluginsAndUpdates(t *testing.T) {
	same(t, "Plugins", pluginRows("os-wireguard\t2.0\tWireGuard\tOPNsense\t0\nos-acme-client\t4.1\tACME\tOPNsense\t0\n", "os-", map[string]string{"os-acme-client": "4.2"}, "os-wireguard, os-fehlt"),
		`[{"about":"WireGuard","ident":"os-wireguard","source":"OPNsense","state":"Aktuell","title":"wireguard","tone":"ok","version":"2.0"},`+
			`{"about":"ACME","ident":"os-acme-client","newer":"4.2","source":"OPNsense","state":"Update auf 4.2","title":"acme-client","tone":"warn","version":"4.1"},`+
			`{"ident":"os-fehlt","state":"Fehlt","title":"fehlt","tone":"bad"}]`)
	got := baseSets([]pkgUpdate{{"curl", "8.1", "8.2"}, {"opnsense-update", "26.7", "26.7.11_3"}}, "26.7", "26.7.11")
	if fmt.Sprint(got) != "[{base 26.7 26.7.11}]" {
		t.Errorf("Grundsystem: %v", got)
	}
	if got = baseSets([]pkgUpdate{{"opnsense-update", "26.7_1", "26.7_2"}}, "26.7", "26.7"); got != nil {
		t.Errorf("nur neue Revision: %v", got)
	}
}

func TestPkgProblem(t *testing.T) {
	for text, want := range map[string]string{
		"Updating OPNsense repository catalogue...\npkg: https://updates.beispiel.test/meta.txz: Host does not resolve\npkg: Repository OPNsense cannot be opened": "Der Name des Update-Servers lässt sich nicht auflösen",
		"pkg: erster\npkg: letzter Grund\nError updating repositories!":                                                                                            "pkg: letzter Grund",
		"": "pkg: exit status 1",
	} {
		if got := pkgProblem(text, errors.New("exit status 1")); got != want {
			t.Errorf("%q: %q", text, got)
		}
	}
}

func TestFirewallServices(t *testing.T) {
	list, err := parseFirewallServices([]byte(`[{"id":"","locked":true,"running":1,"description":"System Configuration Daemon","name":"configd","status":"configd is running as pid 321."},
		{"id":"d-1","running":0,"description":"OpenVPN Zentrale","name":"openvpn","status":"openvpn is not running."}]`))
	if err != nil || len(list) != 2 || list[0].Status != "running" || list[0].Pid != 321 || list[1].Status != "stopped" || list[1].Name != "openvpn:d-1" || !validService.MatchString(list[1].Name) {
		t.Errorf("%+v %v", list, err)
	}
	if _, err := parseFirewallServices([]byte("Execute error")); err == nil {
		t.Error("Fehlertext gelesen")
	}
}

func TestFirewallHistoryHasNoSecrets(t *testing.T) {
	r := revisionRow([]byte(`<opnsense><system><password>geheim</password></system><revision><username>root@10.10.0.5</username><time>1800000000.1234</time><description>/firewall_rules_edit.php made changes</description></revision></opnsense>`), "Aktuell", "ok")
	if r["title"] != "/firewall_rules_edit.php made changes" || r["account"] != "root@10.10.0.5" || fmt.Sprint(r["changed"]) != "2027-01-15 08:00:00 +0000 UTC" || strings.Contains(text(r), "geheim") {
		t.Error(text(r))
	}
}

// ---- Dienste und Programme anderer Systeme ----

func TestSystemd(t *testing.T) {
	list := parseSystemd("ssh.service loaded active running OpenBSD Secure Shell server\n● kaputt.service loaded failed failed Kaputt\ngetty@tty1.service loaded active running Getty on tty1\n",
		"ssh.service enabled enabled\nkaputt.service disabled enabled\ngetty@.service enabled enabled\naus.service masked enabled\n")
	var got []string
	for _, s := range list {
		got = append(got, strings.Join([]string{s.Name, s.DisplayName, s.Status, s.StartType}, "|"))
	}
	same(t, "systemd", strings.Join(got, "\n"), "ssh.service|OpenBSD Secure Shell server|running|auto\nkaputt.service|Kaputt|failed|manual\ngetty@tty1.service|Getty on tty1|running|manual\naus.service|aus.service|stopped|disabled")
}

func TestOpenRC(t *testing.T) {
	root := t.TempDir()
	put := func(path, content string, mode os.FileMode) {
		path = filepath.Join(root, path)
		_ = os.MkdirAll(filepath.Dir(path), 0o755)
		if err := os.WriteFile(path, []byte(content), mode); err != nil {
			t.Fatal(err)
		}
	}
	put("init.d/sshd", "#!/sbin/openrc-run\ndescription=\"OpenBSD Secure Shell server\"\n", 0o755)
	put("init.d/aus", "#!/sbin/openrc-run\n", 0o755)
	put("init.d/functions.sh", "#!/bin/sh\n", 0o755)
	put("run/started/sshd", "", 0o644)
	put("run/sshd.pid", "77\n", 0o644)
	put("run/daemons/sshd/001", "exec=/usr/sbin/sshd\npidfile="+root+"/run/sshd.pid\n", 0o644)
	put("levels/default/sshd", "", 0o644)
	list := openrcServices(root+"/init.d", root+"/run", root+"/levels")
	if len(list) != 2 || list[0].Name != "aus" || list[0].Status != "stopped" || list[1].Status != "running" || list[1].Pid != 77 || list[1].StartType != "auto" || tool.Value(list[1].Description) != "OpenBSD Secure Shell server" {
		t.Error(text(list))
	}
}

func TestProcd(t *testing.T) {
	list, err := parseProcd([]byte(`{"dnsmasq":{"instances":{"cfg01411c":{"running":true,"pid":1234}}},"firewall":{}}`), []string{"dnsmasq", "firewall", "uhttpd"}, []string{"/etc/rc.d/S19dnsmasq", "/etc/rc.d/S19firewall"})
	if err != nil || len(list) != 3 || list[0].Status != "running" || list[0].Pid != 1234 || list[0].StartType != "auto" || list[1].Description == nil || list[2].StartType != "manual" {
		t.Error(text(list), err)
	}
}

func TestSysvScripts(t *testing.T) {
	for script, want := range map[string]bool{"case \"$1\" in\n  start)\n  ;;\n  status)\n": true, "case $1 in\n'start')\n  ;;\n\"status\")\n": true, "  start|restart)\n  status|info)\n": true, "echo start\n": false} {
		if sysvStart.MatchString(script) != want || sysvStatus.MatchString(script) != want {
			t.Errorf("%q", script)
		}
	}
}

func TestPackages(t *testing.T) {
	if got := parsePkgVersion("curl-8.1.0                         <   needs updating (remote has 8.2.0)\nnginx-1.26.0_1,3  <   needs updating (index has 1.28.0,3)\n"); len(got) != 2 || got[1] != [3]string{"nginx", "1.26.0_1,3", "1.28.0,3"} {
		t.Errorf("pkg: %q", got)
	}
	if got := parseApkVersion("Installed:                                Available:\nbusybox-1.36.1-r15                      < 1.36.1-r19 \nlibcrypto3-3.1.4-r5 < 3.1.8-r0\n"); len(got) != 2 || got[1] != [3]string{"libcrypto3", "3.1.4-r5", "3.1.8-r0"} {
		t.Errorf("apk: %q", got)
	}
	if got := parseApt("Inst curl [8.1-1] (8.1-2 Debian-Security:13/stable-security [amd64])\nInst neu (1.0 Debian:13/stable [amd64])\nConf curl (8.1-2 Debian-Security:13/stable-security [amd64])\n"); len(got) != 1 || got[0] != [3]string{"curl", "8.1-1", "8.1-2"} {
		t.Errorf("apt: %q", got)
	}
}

func TestDetectSystem(t *testing.T) {
	for want, files := range map[string]map[string]string{
		"opnsense": {"usr/local/opnsense/version/core": "{}", "bin/freebsd-version": ""},
		"pfsense":  {"etc/version": "2.8.0", "etc/platform": "pfSense", "conf/config.xml": "<pfsense/>", "usr/local/sbin/pfSsh.php": ""},
		"openwrt":  {"etc/openwrt_release": "DISTRIB_ID='OpenWrt'"},
		"synology": {"etc/synoinfo.conf": "", "etc.defaults/VERSION": "productversion=\"6.2.4\""},
		"qnap":     {"etc/config/uLinux.conf": "", "etc/config/qpkg.conf": ""},
		"unraid":   {"etc/unraid-version": "version=\"7.0.0\""},
	} {
		root := t.TempDir()
		for name, content := range files {
			_ = os.MkdirAll(filepath.Dir(filepath.Join(root, name)), 0o755)
			_ = os.WriteFile(filepath.Join(root, name), []byte(content), 0o755)
		}
		if got := detectSystem(root + "/"); got != want {
			t.Errorf("%s erkannt als %q", want, got)
		}
	}
}

func TestVirtualKind(t *testing.T) {
	type files map[string]string
	for want, f := range map[string]files{
		"docker":     {"/.dockerenv": "", "/sys/class/dmi/id/sys_vendor": "Dell Inc."},
		"lxc":        {"/proc/1/environ": "PATH=/bin\x00container=lxc\x00"},
		"kvm":        {"/sys/class/dmi/id/sys_vendor": "QEMU\n", "/proc/cpuinfo": "flags\t\t: fpu hypervisor\n"},
		"vm":         {"/proc/cpuinfo": "processor: 0\nflags\t\t: fpu hypervisor\n"},
		"none":       {"/sys/class/dmi/id/sys_vendor": "Dell Inc.", "/proc/cpuinfo": "flags : fpu\n"},
		"":           {"/proc/cpuinfo": "Hardware : BCM2835\n"},
		"virtualbox": {"/sys/class/dmi/id/product_name": "VirtualBox"},
	} {
		if got := linuxVirtualKind(func(p string) string { return f[p] }, func(p string) bool { _, ok := f[p]; return ok }); got != want {
			t.Errorf("%q statt %q", got, want)
		}
	}
	if bsdVirtualKind(false, "hv", "", "") != "hyperv" || bsdVirtualKind(false, "generic", "QEMU", "") != "kvm" || bsdVirtualKind(true, "none", "", "") != "container" || bsdVirtualKind(false, "none", "Deciso", "") != "none" {
		t.Error("FreeBSD")
	}
}

func TestRcServices(t *testing.T) {
	on := rcSettings([]string{"cron_enable=YES", "sshd_enable='yes'", "ntpd_enable=NO", "sendmail_enable=NONE", "PATH=/bin", "_enable_x=YES"})
	if len(on) != 2 || !on["cron_enable"] || !on["sshd_enable"] {
		t.Errorf("%v", on)
	}
	for script, want := range map[string]string{
		"#!/bin/sh\n. /etc/rc.subr\nname=\"cron\"\nrcvar=\"cron_enable\"": "cron_enable",
		"name=netif\nrcvar=\"${name}_enable\"\nload_rc_config $name":      "netif_enable",
		"name=\"nginx\" # Server\nrcvar=$(set_rcvar)":                     "nginx_enable",
		"name=\"root\"\nstart_cmd=\"root_start\"":                         "",
		"name=hostid\nrcvar=\nstart_cmd=x":                                "",
	} {
		if got := rcVariable(strings.Split(script, "\n")); got != want {
			t.Errorf("%q: %q statt %q", script, got, want)
		}
	}
}
