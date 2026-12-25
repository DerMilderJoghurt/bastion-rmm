//go:build unix

package discovery

import (
	"context"
	"net"
	"net/netip"
	"strings"
	"time"
	"unicode"
)

// netbiosQuery ist ein „Node Status Request“ für den Namen „*“. Windows, Samba und viele NAS antworten darauf mit ihrem Computernamen.
var netbiosQuery = []byte("\x42\x52\x00\x00\x00\x01\x00\x00\x00\x00\x00\x00\x20CKAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\x00\x00\x21\x00\x01")

func netbiosName(ctx context.Context, ip netip.Addr, timeout time.Duration) string {
	ctx, stop := context.WithTimeout(ctx, timeout)
	defer stop()
	c, err := new(net.Dialer).DialContext(ctx, "udp4", netip.AddrPortFrom(ip, 137).String())
	if err != nil {
		return ""
	}
	defer c.Close()
	until, _ := ctx.Deadline()
	_ = c.SetDeadline(until)
	if _, err = c.Write(netbiosQuery); err != nil {
		return ""
	}
	reply := make([]byte, 1500)
	n, err := c.Read(reply)
	if err != nil {
		return ""
	}
	return parseNetbios(reply[:n])
}

// parseNetbios: Der Eintrag mit Endung 0, der keine Gruppe ist, ist der Computername.
func parseNetbios(reply []byte) string {
	const first, entry, length = 57, 18, 15
	if len(reply) < first || reply[0] != netbiosQuery[0] || reply[1] != netbiosQuery[1] {
		return ""
	}
	for i, at := 0, first; i < int(reply[first-1]) && at+entry <= len(reply); i, at = i+1, at+entry {
		e := reply[at : at+entry]
		if e[length] != 0 || e[length+1]&0x80 != 0 {
			continue
		}
		name := strings.TrimRight(latin1(e[:length]), " \x00")
		if strings.ContainsFunc(name, unicode.IsControl) {
			return ""
		}
		return name
	}
	return ""
}

func latin1(raw []byte) string {
	r := make([]rune, len(raw))
	for i, b := range raw {
		r[i] = rune(b)
	}
	return string(r)
}
