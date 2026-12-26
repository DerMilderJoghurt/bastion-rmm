//go:build unix

package bmc

import (
	"context"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"slices"
	"strconv"
	"time"
)

// cardError: Die Fernwartungskarte war nicht zu lesen. Der Text ist für die Oberfläche.
type cardError struct {
	text  string
	other bool // auf diesem Weg antwortet dort niemand, der andere könnte trotzdem gehen
	// certificate: Die Karte zeigt dieses Zertifikat, erwartet war ein anderes.
	certificate string
}

func (e cardError) Error() string { return e.text }

func refused(err error) bool { var e cardError; return !errors.As(err, &e) || !e.other }

// Measure fragt HPE iLO, Dell iDRAC, Fujitsu iRMC, Lenovo XClarity, Supermicro und alle anderen, die Redfish, IPMI 2.0 oder SNMP sprechen.
// Es liest nur und ändert nichts.
func Measure(ctx context.Context, in map[string]string) Reading {
	m, err := read(ctx, in)
	if err != nil {
		return failed(err)
	}
	return judge(m, in, time.Now().UTC(), time.Local)
}

func failed(err error) Reading {
	var known cardError
	if errors.As(err, &known) && known.certificate != "" {
		// Das muss sich jemand ansehen, also gleich eine Warnung. Den neuen Fingerabdruck liest der Server aus der letzten Zeile.
		return Reading{Message: known.text, Values: map[string]float64{}, Status: Warning, Detail: certificateLine + known.certificate}
	}
	// Ob die Hardware in Ordnung ist, weiß dann niemand. Ein Ausfall ist das nicht.
	return Reading{Message: err.Error(), Values: map[string]float64{}, Status: Unknown}
}

func read(ctx context.Context, in map[string]string) (*machine, error) {
	host, user, password, way := in["address"], in["user"], in["password"], in["way"]
	if own, err := netip.ParseAddr(host); host == "" || host == "localhost" || err == nil && own.Unmap().IsLoopback() {
		return nil, cardError{text: "Bitte die Adresse der Fernwartungskarte eintragen."}
	}
	login := snmpLogin{in["snmp"], in["community"], user, password, in["auth"], in["privacy"], in["cipher"]}
	// Ohne Benutzer oder Community bleibt der Weg zu.
	open := login.community != ""
	if login.version == "3" {
		open = user != ""
	}
	switch {
	case way == "snmp" && login.version != "3" && !open:
		return nil, cardError{text: "Bitte die SNMP-Community der Fernwartungskarte eintragen."}
	case user == "" && (way == "redfish" || way == "ribcl" || way == "ipmi" || !open):
		return nil, cardError{text: "Bitte den Benutzer der Fernwartungskarte eintragen."}
	}
	address, found := resolve(ctx, host)
	if !found {
		return nil, cardError{text: "Der Name " + host + " ließ sich nicht auflösen"}
	}
	// Ein eigener Port gehört zum gewählten Weg, sonst zu dem, mit dem Bastion anfängt.
	own, _ := strconv.Atoi(in["port"])
	port := func(usual int, of string) netip.AddrPort {
		if own > 0 && own < 65536 && (way == of || of == "redfish" && !slices.Contains([]string{"ipmi", "snmp", "ribcl"}, way)) {
			usual = own
		}
		return netip.AddrPortFrom(address, uint16(usual))
	}
	redfish := func() (*machine, error) { return overWeb(ctx, port(443, "redfish"), in, true, way != "redfish") }
	ipmi := func() (*machine, error) { return overIpmi(ctx, port(623, "ipmi"), user, password) }
	snmp := func() (*machine, error) { return overSnmp(ctx, port(161, "snmp"), login) }
	switch way {
	case "redfish":
		return redfish()
	case "ribcl":
		return overWeb(ctx, port(443, "ribcl"), in, false, true)
	case "ipmi":
		return ipmi()
	case "snmp":
		return snmp()
	}
	// iLO probiert schon der erste Weg, und ohne Benutzer bleibt nur SNMP.
	var ways []func() (*machine, error)
	if user != "" {
		ways = append(ways, redfish, ipmi)
	}
	if open {
		ways = append(ways, snmp)
	}
	var silent error
	for _, read := range ways {
		m, err := read()
		if err == nil || refused(err) {
			return m, err
		}
		if silent == nil {
			silent = err
		}
	}
	if len(ways) > 1 {
		silent = cardError{text: silent.Error() + ". Auch auf den anderen Wegen antwortet sie nicht."}
	}
	return nil, silent
}

// overWeb nimmt Redfish und, bei iLO 2 bis 4 ohne Redfish, deren eigene Schnittstelle am selben Port.
func overWeb(ctx context.Context, to netip.AddrPort, in map[string]string, json, xml bool) (*machine, error) {
	c := newCard(ctx, to, in["user"], in["password"], in["certificate"])
	defer c.close()
	var missing error
	if json {
		m, err := c.redfish()
		// Ohne Verbindung hilft auch die andere Schnittstelle nicht.
		if err == nil || refused(err) || !xml || c.seen == "" {
			return m, err
		}
		missing = err
	}
	if m, err := c.ribcl(); m != nil || err != nil {
		return m, err
	}
	if missing == nil {
		missing = cardError{text: fmt.Sprintf("An Port %d antwortet kein iLO", to.Port())}
	}
	return nil, missing
}

// resolve nimmt IPv4 zuerst.
func resolve(ctx context.Context, host string) (netip.Addr, bool) {
	if address, err := netip.ParseAddr(host); err == nil {
		return address, true
	}
	found, _ := net.DefaultResolver.LookupNetIP(ctx, "ip", host)
	for i := range found {
		found[i] = found[i].Unmap()
	}
	if i := slices.IndexFunc(found, netip.Addr.Is4); i > 0 {
		return found[i], true
	}
	if len(found) == 0 {
		return netip.Addr{}, false
	}
	return found[0], true
}
