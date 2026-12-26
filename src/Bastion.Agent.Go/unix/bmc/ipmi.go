//go:build unix

package bmc

import (
	"bytes"
	"context"
	"crypto/aes"
	"crypto/cipher"
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha1"
	"crypto/sha256"
	"encoding/binary"
	"errors"
	"fmt"
	"hash"
	"net"
	"net/netip"
	"os"
	"slices"
	"time"
)

// Sitzung über IPMI 2.0 (RMCP+, UDP 623) für ältere Karten ohne Redfish. Angemeldet wird mit dem kleinsten Recht „User“, das reicht zum Lesen.
// Aufbau nach der Spezifikation „IPMI v2.0 rev. 1.1“, Kapitel 13. Das Gegenstück steht in IpmiClient.cs.

const (
	mostUser     = 16
	mostPassword = 20

	pIpmi  = 0x00
	pOpen  = 0x10
	pRakp1 = 0x12
	pRakp3 = 0x14

	roleUser   = 0x02
	roleByName = 0x12 // Recht „User“, dazu die Bitte, den Benutzer nur am Namen zu suchen
)

var ipmiWaits = []time.Duration{2 * time.Second, 3 * time.Second, 4 * time.Second}

// suite: Cipher Suite 17 (SHA-256) und 3 (SHA-1), beide mit AES-128. Ältere oder unverschlüsselte Verfahren benutzt Bastion nicht.
type suite struct {
	auth, integrity byte
	hash            func() hash.Hash
	code            int
}

var suites = []suite{{3, 4, sha256.New, 16}, {1, 1, sha1.New, 12}}

func (s suite) sign(key []byte, parts ...[]byte) []byte {
	h := hmac.New(s.hash, key)
	for _, p := range parts {
		h.Write(p)
	}
	return h.Sum(nil)
}

type ipmiCard struct {
	ctx          context.Context
	conn         net.Conn
	port         uint16
	suite        suite
	mine, theirs [4]byte
	sequence     uint32
	request, tag byte
	k1, k2       []byte
}

func overIpmi(ctx context.Context, to netip.AddrPort, user, password string) (*machine, error) {
	c := &ipmiCard{ctx: ctx, port: to.Port()}
	conn, err := (&net.Dialer{}).DialContext(ctx, "udp", to.String())
	if err != nil {
		return nil, c.silent()
	}
	defer conn.Close()
	// Ein Abbruch weckt jedes Warten auf eine Antwort.
	defer context.AfterFunc(ctx, func() { _ = conn.SetReadDeadline(time.Now()) })()
	c.conn = conn
	if err := c.open([]byte(user), []byte(password)); err != nil {
		return nil, err
	}
	defer c.close()
	return readIpmi(c.command)
}

func (c *ipmiCard) silent() error {
	return cardError{text: fmt.Sprintf("Die Karte antwortet nicht über IPMI (UDP %d)", c.port), other: true}
}

var (
	errIpmiRefused = cardError{text: "Die Karte lehnt die Anmeldung über IPMI ab. Stimmen Benutzer und Kennwort, und darf der Benutzer IPMI über LAN benutzen?"}
	errIpmiFull    = cardError{text: "An der Karte sind schon zu viele angemeldet"}
	errIpmiSuite   = cardError{text: "Die Karte bietet kein sicheres Verfahren für IPMI an"}
)

// ---- Anmeldung ----

func (c *ipmiCard) open(name, secret []byte) error {
	if len(name) > mostUser {
		return cardError{text: fmt.Sprintf("IPMI erlaubt höchstens %d Zeichen für den Benutzer", mostUser)}
	}
	if len(secret) > mostPassword {
		return cardError{text: fmt.Sprintf("IPMI erlaubt höchstens %d Zeichen für das Kennwort", mostPassword)}
	}
	answered := false
	var last error
	for _, s := range suites {
		c.suite = s
		err := c.login(name, secret)
		if err == nil {
			return nil
		}
		if refused(err) {
			answered = true
		}
		if err != error(errIpmiSuite) {
			last = err
		}
	}
	switch {
	case last != nil && refused(last):
		return last
	case answered:
		return errIpmiSuite
	}
	return c.silent()
}

// login meldet errIpmiSuite, wenn die Karte dieses Verfahren nicht kann.
func (c *ipmiCard) login(name, secret []byte) error {
	next := func() byte { c.tag++; return c.tag }
	rand.Read(c.mine[:])
	c.mine[0] |= 1
	s := c.suite
	open, err := c.send(pOpen, slices.Concat([]byte{next(), 0, 0, 0}, c.mine[:], []byte{0, 0, 0, 8, s.auth, 0, 0, 0, 1, 0, 0, 8, s.integrity, 0, 0, 0, 2, 0, 0, 8, 1, 0, 0, 0}), c.tag)
	switch {
	case err != nil:
		return err
	case open[1] == 1:
		return errIpmiFull
	case open[1] != 0 || len(open) < 12:
		return errIpmiSuite
	}
	c.theirs = [4]byte(open[8:12])

	random := make([]byte, 16)
	rand.Read(random)
	who := append([]byte{roleByName, byte(len(name))}, name...)
	second, err := c.send(pRakp1, slices.Concat([]byte{next(), 0, 0, 0}, c.theirs[:], random, []byte{roleByName, 0, 0, byte(len(name))}, name), c.tag)
	switch {
	case err != nil:
		return err
	case second[1] == 1:
		return errIpmiFull
	case second[1] != 0 || len(second) < 40:
		return errIpmiRefused
	}
	other, guid, proof := second[8:24], second[24:40], second[40:]
	// Die Karte beweist zuerst, dass sie das Kennwort kennt. Stimmt das nicht, bekommt sie von Bastion nichts, was sich ausprobieren ließe.
	expected := s.sign(secret, c.mine[:], c.theirs[:], random, other, guid, who)
	if !hmac.Equal(expected, proof[:min(len(proof), len(expected))]) {
		return errIpmiRefused
	}
	sik := s.sign(secret, random, other, who)
	fourth, err := c.send(pRakp3, slices.Concat([]byte{next(), 0, 0, 0}, c.theirs[:], s.sign(secret, other, c.mine[:], who)), c.tag)
	if err != nil {
		return err
	}
	if fourth[1] != 0 || len(fourth) < 8+s.code || !hmac.Equal(s.sign(sik, random, c.theirs[:], guid)[:s.code], fourth[8:8+s.code]) {
		return errIpmiRefused
	}
	c.k1, c.k2, c.sequence = s.sign(sik, bytes.Repeat([]byte{1}, 20)), s.sign(sik, bytes.Repeat([]byte{2}, 20))[:16], 0
	// Die Sitzung beginnt bei manchen Karten mit weniger Rechten.
	_, _, err = c.command(0x06, 0x3B, 0, roleUser)
	return err
}

func (c *ipmiCard) close() {
	// Auch nach einem Abbruch abmelden. Auf die Antwort kommt es nicht mehr an.
	_, _ = c.conn.Write(c.wrap(pIpmi, c.message(0x06, 0x3C, 0, c.theirs[:])))
}

// ---- Befehle ----

func (c *ipmiCard) message(function, command, lun byte, data []byte) []byte {
	c.request = (c.request + 1) & 0x3F
	head := []byte{0x20, function<<2 | lun}
	body := append([]byte{0x81, c.request << 2, command}, data...)
	return slices.Concat(head, []byte{checksum(head)}, body, []byte{checksum(body)})
}

func checksum(b []byte) (sum byte) {
	for _, x := range b {
		sum -= x
	}
	return sum
}

// command ist ein Befehl. Code 0 = in Ordnung.
func (c *ipmiCard) command(function, command, lun byte, data ...byte) (byte, []byte, error) {
	message := c.message(function, command, lun, data)
	answer, err := c.send(pIpmi, message, c.request)
	if err != nil {
		return 0, nil, err
	}
	return answer[6], answer[7 : len(answer)-1], nil
}

// ---- Pakete ----

// send wartet auf die Antwort mit der Nummer mark, das ist die laufende Nummer des Befehls oder der Anmeldung.
func (c *ipmiCard) send(kind byte, payload []byte, mark byte) ([]byte, error) {
	answer := kind
	if kind != pIpmi {
		answer++
	}
	buffer := make([]byte, 2048)
	for _, wait := range ipmiWaits {
		if c.ctx.Err() != nil {
			return nil, c.ctx.Err()
		}
		end := time.Now().Add(wait)
		_, err := c.conn.Write(c.wrap(kind, payload))
		for err == nil {
			_ = c.conn.SetReadDeadline(end)
			var n int
			if n, err = c.conn.Read(buffer); err != nil {
				break
			}
			got := c.unwrap(buffer[:n], answer)
			if kind == pIpmi && len(got) >= 8 && got[4]>>2 == mark && got[5] == payload[5] || kind != pIpmi && len(got) >= 2 && got[0] == mark {
				return got, nil
			}
		}
		// „Port nicht erreichbar“ kommt sofort zurück. Ein neuer Versuch schadet nicht, die Karte startet vielleicht gerade.
		if !errors.Is(err, os.ErrDeadlineExceeded) {
			select {
			case <-time.After(500 * time.Millisecond):
			case <-c.ctx.Done():
			}
		}
	}
	if c.k1 == nil {
		return nil, c.silent()
	}
	return nil, cardError{text: "Die Karte hat mitten in der Abfrage aufgehört zu antworten"}
}

func (c *ipmiCard) wrap(kind byte, payload []byte) []byte {
	var session, sequence [4]byte
	safe := kind == pIpmi && c.k1 != nil
	if safe {
		c.sequence++
		payload, kind, session = c.encrypt(payload), kind|0xC0, c.theirs
		binary.LittleEndian.PutUint32(sequence[:], c.sequence)
	}
	packet := slices.Concat([]byte{0x06, 0, 0xFF, 0x07, 0x06, kind}, session[:], sequence[:], []byte{byte(len(payload)), byte(len(payload) >> 8)}, payload)
	if !safe {
		return packet
	}
	// Der geprüfte Teil beginnt nach den vier Bytes von RMCP und geht mit den zwei Bytes am Ende auf ein Vielfaches von vier auf.
	pad := (4 - (len(packet)-4+2)%4) % 4
	packet = append(packet, bytes.Repeat([]byte{0xFF}, pad)...)
	packet = append(packet, byte(pad), 0x07)
	return append(packet, c.suite.sign(c.k1, packet[4:])[:c.suite.code]...)
}

func (c *ipmiCard) unwrap(p []byte, kind byte) []byte {
	if len(p) < 16 || p[3] != 0x07 || p[4] != 0x06 || p[5]&0x3F != kind {
		return nil
	}
	length := int(p[14]) | int(p[15])<<8
	if len(p) < 16+length {
		return nil
	}
	payload := slices.Clone(p[16 : 16+length])
	if kind != pIpmi || c.k1 == nil {
		if p[5]&0xC0 != 0 {
			return nil
		}
		return payload
	}
	// In einer Sitzung zählt nur, was verschlüsselt und unterschrieben ist.
	if p[5]&0xC0 != 0xC0 || [4]byte(p[6:10]) != c.mine || len(p) < 16+length+2+c.suite.code {
		return nil
	}
	end := len(p) - c.suite.code
	if !hmac.Equal(c.suite.sign(c.k1, p[4:end])[:c.suite.code], p[end:]) {
		return nil
	}
	return c.decrypt(payload)
}

func (c *ipmiCard) encrypt(plain []byte) []byte {
	pad := (16 - (len(plain)+1)%16) % 16
	full := slices.Clone(plain)
	for i := range pad {
		full = append(full, byte(i+1))
	}
	full = append(full, byte(pad))
	out := make([]byte, 16+len(full))
	rand.Read(out[:16])
	block, _ := aes.NewCipher(c.k2)
	cipher.NewCBCEncrypter(block, out[:16]).CryptBlocks(out[16:], full)
	return out
}

func (c *ipmiCard) decrypt(data []byte) []byte {
	if len(data) < 32 || len(data)%16 != 0 {
		return nil
	}
	block, _ := aes.NewCipher(c.k2)
	plain := make([]byte, len(data)-16)
	cipher.NewCBCDecrypter(block, data[:16]).CryptBlocks(plain, data[16:])
	pad := int(plain[len(plain)-1])
	if pad >= len(plain) {
		return nil
	}
	return plain[:len(plain)-1-pad]
}
