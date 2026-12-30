//go:build unix

package screen

import (
	"context"
	"crypto/ecdh"
	"crypto/rand"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"testing"
	"time"
)

const sealSession = "0190a0b0-0000-7000-8000-000000000001"

// pair spielt den Browser: Er kennt danach dieselben Schlüssel.
func pair(t *testing.T, swap bool) (*sealed, *seal, *browser, error) {
	t.Helper()
	key, err := identity(t.TempDir())
	if err != nil {
		t.Fatal(err)
	}
	b, own := newBrowser(), must(ecdh.P256().GenerateKey(rand.Reader))
	pub := own.PublicKey().Bytes()
	commit := sha256.Sum256(pub)
	say := func(h hello) { data, _ := json.Marshal(h); b.in <- append([]byte{msgHandshake}, data...) }
	say(hello{V: 1, Commit: base64.StdEncoding.EncodeToString(commit[:])})
	shown := pub
	if swap {
		shown = must(ecdh.P256().GenerateKey(rand.Reader)).PublicKey().Bytes()
	}
	say(hello{V: 1, Pub: base64.StdEncoding.EncodeToString(shown)})
	ctx, stop := context.WithTimeout(context.Background(), 5*time.Second)
	defer stop()
	c, code, err := handshake(ctx, sealSession, key, b)
	if err != nil {
		return nil, nil, b, err
	}
	var answer hello
	_ = json.Unmarshal(b.last(msgHandshake)[1:], &answer)
	theirs, _ := base64.StdEncoding.DecodeString(answer.Pub)
	secret := must(own.ECDH(must(ecdh.P256().NewPublicKey(theirs))))
	salt := sha256.Sum256(slicesOf([]byte("0190a0b0000070008000000000000001"), pub, theirs))
	far := must(newSeal(secret, salt[:], false))
	if far.code != code || len(code) != 6 {
		t.Fatalf("Code %q statt %q", code, far.code)
	}
	return c.(*sealed), far, b, nil
}

func must[T any](v T, err error) T {
	if err != nil {
		panic(err)
	}
	return v
}

func TestSeal(t *testing.T) {
	agent, far, b, err := pair(t, false)
	if err != nil {
		t.Fatal(err)
	}
	_ = agent.Send(msgStatus, []byte("geheim"))
	if b.got("geheim") {
		t.Fatal("unverschlüsselt gesendet")
	}
	if data, err := far.open(b.last(msgSealed)); err != nil || string(data[1:]) != "geheim" {
		t.Fatal(string(data), err)
	}
	first := far.close([]byte{0x14, 1})
	b.in <- first
	if data, err := agent.Receive(context.Background()); err != nil || data[0] != 0x14 {
		t.Fatal(data, err)
	}
	for _, bad := range [][]byte{first, {0x14, 1}, append(far.close([]byte{1})[:12], make([]byte, 20)...)} { // wiederholt, unverschlüsselt, verändert
		b.in <- bad
		if _, err := agent.Receive(context.Background()); err == nil {
			t.Fatal("angenommen", bad)
		}
	}
	if _, _, _, err := pair(t, true); err == nil {
		t.Fatal("vertauschter Schlüssel angenommen")
	}
}

func TestIdentityStays(t *testing.T) {
	folder := t.TempDir()
	if !must(identity(folder)).Equal(must(identity(folder))) {
		t.Fatal("neuer Schlüssel")
	}
}

func TestAllows(t *testing.T) {
	control, view := order{Deny: []int{msgInputLock}}, order{ViewOnly: true}
	if !control.allows(0x14) || control.allows(msgInputLock) || view.allows(0x14) || !view.allows(0x10) || !view.allows(msgRecord) {
		t.Fatal("falsche Rechte")
	}
}

// Dieselben Werte prüft RemoteSealTests.cs, damit beide Agents und der Browser gleich rechnen.
func TestSealKnownValues(t *testing.T) {
	secret, salt := make([]byte, 32), make([]byte, 32)
	for i := range secret {
		secret[i], salt[i] = byte(i), byte(255-i)
	}
	s, err := newSeal(secret, salt, true)
	if err != nil {
		t.Fatal(err)
	}
	if got := s.code + " " + hex.EncodeToString(s.close([]byte("Bastion"))); got != "356043 7f000000000000000158b16db0c8930ef640337651d1c5cd28c82bbee274acee" {
		t.Error(got)
	}
}
