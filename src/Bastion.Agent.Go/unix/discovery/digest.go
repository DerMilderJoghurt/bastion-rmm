//go:build unix

package discovery

import (
	"bytes"
	"crypto/md5"
	"crypto/rand"
	"encoding/hex"
	"fmt"
	"io"
	"net/http"
	"regexp"
	"strings"
	"sync"
)

// digestLogin meldet sich per Digest an (RFC 2617, MD5), so verlangt es TR-064. Das Kennwort geht dabei nie im Klartext hinaus.
type digestLogin struct {
	user, password string
	next           http.RoundTripper

	mu           sync.Mutex
	realm, nonce string
	opaque       string
	qop          bool
	count        int
}

func (d *digestLogin) RoundTrip(r *http.Request) (*http.Response, error) {
	var body []byte
	if r.Body != nil {
		var err error
		body, err = io.ReadAll(r.Body)
		r.Body.Close()
		if err != nil {
			return nil, err
		}
	}
	send := func() (*http.Response, error) {
		again := r.Clone(r.Context())
		if r.Body != nil {
			again.Body = io.NopCloser(bytes.NewReader(body))
		}
		if h := d.header(r.Method, r.URL.RequestURI()); h != "" {
			again.Header.Set("Authorization", h)
		}
		return d.next.RoundTrip(again)
	}
	reply, err := send()
	if err != nil || reply.StatusCode != http.StatusUnauthorized || !d.challenge(reply.Header) {
		return reply, err
	}
	_, _ = io.Copy(io.Discard, io.LimitReader(reply.Body, 1<<16))
	reply.Body.Close()
	return send()
}

var digestPart = regexp.MustCompile(`(\w+)=(?:"([^"]*)"|([^\s,]+))`)

// challenge merkt sich, was das Gerät für die Anmeldung verlangt. false = nichts, was sich beantworten lässt, oder die Anmeldung war falsch.
func (d *digestLogin) challenge(h http.Header) bool {
	for _, value := range h.Values("WWW-Authenticate") {
		scheme, rest, _ := strings.Cut(strings.TrimSpace(value), " ")
		if !strings.EqualFold(scheme, "Digest") {
			continue
		}
		parts := map[string]string{}
		for _, m := range digestPart.FindAllStringSubmatch(rest, -1) {
			parts[strings.ToLower(m[1])] = m[2] + m[3]
		}
		if a := parts["algorithm"]; a != "" && !strings.EqualFold(a, "MD5") || parts["nonce"] == "" {
			continue
		}
		d.mu.Lock()
		defer d.mu.Unlock()
		// Dieselbe Aufgabe noch einmal heißt: Benutzer oder Kennwort stimmt nicht.
		if d.nonce == parts["nonce"] && d.count > 0 && !strings.EqualFold(parts["stale"], "true") {
			return false
		}
		d.realm, d.nonce, d.opaque, d.count = parts["realm"], parts["nonce"], parts["opaque"], 0
		d.qop = strings.Contains(parts["qop"], "auth")
		return true
	}
	return false
}

func (d *digestLogin) header(method, uri string) string {
	d.mu.Lock()
	defer d.mu.Unlock()
	if d.nonce == "" {
		return ""
	}
	d.count++
	random := make([]byte, 8)
	_, _ = rand.Read(random)
	client, count := hex.EncodeToString(random), fmt.Sprintf("%08x", d.count)
	first, second := md5Hex(d.user+":"+d.realm+":"+d.password), md5Hex(method+":"+uri)
	quoted := func(s string) string { return strings.NewReplacer(`\`, `\\`, `"`, `\"`).Replace(s) }
	h := fmt.Sprintf(`Digest username="%s", realm="%s", nonce="%s", uri="%s", algorithm=MD5`, quoted(d.user), quoted(d.realm), d.nonce, uri)
	if d.qop {
		h += fmt.Sprintf(`, qop=auth, nc=%s, cnonce="%s", response="%s"`, count, client, md5Hex(strings.Join([]string{first, d.nonce, count, client, "auth", second}, ":")))
	} else {
		h += fmt.Sprintf(`, response="%s"`, md5Hex(first+":"+d.nonce+":"+second))
	}
	if d.opaque != "" {
		h += fmt.Sprintf(`, opaque="%s"`, d.opaque)
	}
	return h
}

func md5Hex(s string) string {
	sum := md5.Sum([]byte(s))
	return hex.EncodeToString(sum[:])
}
