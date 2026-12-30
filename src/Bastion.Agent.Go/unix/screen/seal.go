//go:build unix

package screen

import (
	"bytes"
	"context"
	"crypto/aes"
	"crypto/cipher"
	"crypto/ecdh"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/hkdf"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"crypto/x509"
	"encoding/base64"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync"

	"bastion-agent/feature"
)

// Ende-zu-Ende-Verschlüsselung zwischen Browser und Agent, siehe docs/FERNWARTUNG-VERSCHLUESSELUNG.md. Dasselbe in C#: Remote/RemoteSeal.cs, im
// Browser: wwwroot/js/remote-seal.js. Alle drei müssen gleich rechnen.
const (
	msgHandshake = 0x7E
	msgSealed    = 0x7F
	sealLabel    = "bastion-e2e-1"
	sealOverhead = 1 + 8 + 16
)

var errSeal = errors.New("Die Nachricht passt nicht zur Verschlüsselung.")

type seal struct {
	out, in        cipher.AEAD
	sent, received uint64
	// code: sechs Ziffern, die auf beiden Seiten gleich sein müssen.
	code string
}

func newSeal(secret, salt []byte, agent bool) (*seal, error) {
	key := func(purpose string, size int) []byte {
		k, err := hkdf.Key(sha256.New, secret, salt, sealLabel+" "+purpose, size)
		if err != nil {
			panic(err) // nur bei unsinniger Länge
		}
		return k
	}
	box := func(purpose string) (cipher.AEAD, error) {
		block, err := aes.NewCipher(key(purpose, 32))
		if err != nil {
			return nil, err
		}
		return cipher.NewGCM(block)
	}
	mine, theirs := "agent", "browser"
	if !agent {
		mine, theirs = theirs, mine
	}
	out, err := box(mine)
	if err != nil {
		return nil, err
	}
	in, err := box(theirs)
	return &seal{out: out, in: in, code: fmt.Sprintf("%06d", binary.BigEndian.Uint32(key("code", 4))%1_000_000)}, err
}

// close verschlüsselt. Der Zähler muss in der Reihenfolge des Versands steigen.
func (s *seal) close(message []byte) []byte {
	s.sent++
	var nonce [12]byte
	binary.BigEndian.PutUint64(nonce[4:], s.sent)
	result := make([]byte, 9, len(message)+sealOverhead)
	result[0] = msgSealed
	copy(result[1:], nonce[4:])
	return s.out.Seal(result, nonce[:], message, nil)
}

// open schlägt fehl, wenn jemand etwas geändert, wiederholt, weggelassen oder unverschlüsselt dazwischengeschoben hat.
func (s *seal) open(message []byte) ([]byte, error) {
	if len(message) < sealOverhead || message[0] != msgSealed || binary.BigEndian.Uint64(message[1:]) != s.received+1 {
		return nil, errSeal
	}
	var nonce [12]byte
	copy(nonce[4:], message[1:9])
	data, err := s.in.Open(nil, nonce[:], message[9:], nil)
	if err != nil {
		return nil, errSeal
	}
	s.received++
	return data, nil
}

// sealed ist der Kanal zum Browser, bei dem alles verschlüsselt ist.
type sealed struct {
	feature.Channel
	gate sync.Mutex
	*seal
}

func (c *sealed) SendRaw(data []byte) error {
	c.gate.Lock()
	defer c.gate.Unlock()
	return c.Channel.SendRaw(c.close(data))
}
func (c *sealed) Send(kind byte, data []byte) error { return c.SendRaw(append([]byte{kind}, data...)) }
func (c *sealed) SendID(kind byte, id uint32, data []byte) error {
	return c.SendRaw(append(binary.LittleEndian.AppendUint32([]byte{kind}, id), data...))
}
func (c *sealed) SendText(string) error { return errSeal } // gibt es bei der Fernwartung nicht
func (c *sealed) Receive(ctx context.Context) ([]byte, error) {
	data, err := c.Channel.Receive(ctx)
	if err != nil {
		return nil, err
	}
	return c.open(data)
}

// ---- Schlüsselaustausch ----

type hello struct {
	V      int    `json:"v"`
	Commit string `json:"commit,omitempty"`
	Pub    string `json:"pub,omitempty"`
	Id     string `json:"id,omitempty"`
	Sig    string `json:"sig,omitempty"`
}

func readHello(ctx context.Context, c feature.Channel) (h hello, err error) {
	data, err := c.Receive(ctx)
	if err != nil {
		return h, err
	}
	if len(data) == 0 || data[0] != msgHandshake || len(data) > 4096 {
		return h, errors.New("Der Browser hat den Schlüsselaustausch nicht begonnen.")
	}
	if json.Unmarshal(data[1:], &h) != nil {
		return h, errors.New("Der Schlüsselaustausch ist unlesbar.")
	}
	return h, nil
}

// handshake antwortet auf die Zusage des Browsers und bekommt erst danach dessen Schlüssel zu sehen. So kann niemand dazwischen den Code
// hinrechnen. Kann der Browser nicht verschlüsseln, bleibt der Kanal, wie er ist.
func handshake(ctx context.Context, session string, identity *ecdsa.PrivateKey, c feature.Channel) (feature.Channel, string, error) {
	first, err := readHello(ctx, c)
	if err != nil {
		return nil, "", err
	}
	if first.V == 0 {
		return c, "", nil
	}
	commit, err := base64.StdEncoding.DecodeString(first.Commit)
	if first.V != 1 || err != nil || len(commit) != sha256.Size {
		return nil, "", errors.New("Unbekannte Verschlüsselung.")
	}
	own, err := ecdh.P256().GenerateKey(rand.Reader)
	if err != nil {
		return nil, "", err
	}
	session = strings.ToLower(strings.ReplaceAll(session, "-", ""))
	pub := own.PublicKey().Bytes()
	digest := sha256.Sum256(slicesOf([]byte(sealLabel+session), commit, pub))
	r, s, err := ecdsa.Sign(rand.Reader, identity, digest[:])
	if err != nil {
		return nil, "", err
	}
	signature := make([]byte, 64)
	r.FillBytes(signature[:32])
	s.FillBytes(signature[32:])
	public, err := identity.PublicKey.ECDH()
	if err != nil {
		return nil, "", err
	}
	b64 := base64.StdEncoding.EncodeToString
	answer, _ := json.Marshal(hello{V: 1, Pub: b64(pub), Id: b64(public.Bytes()), Sig: b64(signature)})
	if err := c.Send(msgHandshake, answer); err != nil {
		return nil, "", err
	}
	second, err := readHello(ctx, c)
	if err != nil {
		return nil, "", err
	}
	theirs, _ := base64.StdEncoding.DecodeString(second.Pub)
	if sum := sha256.Sum256(theirs); subtle.ConstantTimeCompare(sum[:], commit) != 1 {
		return nil, "", errors.New("Der Schlüssel des Browsers passt nicht zu seiner Zusage.")
	}
	other, err := ecdh.P256().NewPublicKey(theirs)
	if err != nil {
		return nil, "", err
	}
	secret, err := own.ECDH(other)
	if err != nil {
		return nil, "", err
	}
	salt := sha256.Sum256(slicesOf([]byte(session), theirs, pub))
	box, err := newSeal(secret, salt[:], true)
	if err != nil {
		return nil, "", err
	}
	return &sealed{Channel: c, seal: box}, box.code, nil
}

func slicesOf(parts ...[]byte) []byte { return bytes.Join(parts, nil) }

// identity ist der Schlüssel des Geräts. Daran erkennt der Browser es wieder. Er liegt neben den Zugangsdaten, nur für root lesbar.
func identity(folder string) (*ecdsa.PrivateKey, error) {
	path := filepath.Join(folder, "remote.key")
	if text, err := os.ReadFile(path); err == nil {
		if der, err := base64.StdEncoding.DecodeString(strings.TrimSpace(string(text))); err == nil {
			if key, err := x509.ParsePKCS8PrivateKey(der); err == nil {
				if known, ok := key.(*ecdsa.PrivateKey); ok && known.Curve == elliptic.P256() {
					return known, nil
				}
			}
		}
		// beschädigt: neuer Schlüssel, der Browser fragt dann nach
	}
	fresh, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		return nil, err
	}
	der, err := x509.MarshalPKCS8PrivateKey(fresh)
	if err != nil {
		return nil, err
	}
	file, err := os.CreateTemp(folder, "remote.key.*")
	if err != nil {
		return nil, err
	}
	_, err = file.WriteString(base64.StdEncoding.EncodeToString(der))
	err = errors.Join(err, file.Close())
	if err == nil {
		err = os.Rename(file.Name(), path)
	}
	if err != nil {
		os.Remove(file.Name())
		return nil, err
	}
	return fresh, nil
}
