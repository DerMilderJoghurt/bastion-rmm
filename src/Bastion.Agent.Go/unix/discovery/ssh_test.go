//go:build unix

package discovery

import (
	"bytes"
	"context"
	"crypto/ed25519"
	"crypto/rand"
	"crypto/rsa"
	"crypto/sha256"
	"encoding/hex"
	"encoding/pem"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/pkg/sftp"
	"golang.org/x/crypto/ssh"
)

// fakeDevice ist ein SSH-Server, der sich wie ein Netzwerkgerät verhält: einzelne Befehle, ein Terminal mit „-- MORE --“ und SFTP.
type fakeDevice struct {
	port    int
	hostKey string
	logins  int
}

const fakePassword = "geheim-123"

func startDevice(t *testing.T, change func(*ssh.ServerConfig), keys ...ssh.Signer) *fakeDevice {
	t.Helper()
	d := &fakeDevice{}
	config := &ssh.ServerConfig{
		PasswordCallback: func(c ssh.ConnMetadata, password []byte) (*ssh.Permissions, error) {
			d.logins++
			if c.User() == "leser" && string(password) == fakePassword {
				return nil, nil
			}
			return nil, fmt.Errorf("falsch")
		},
		ServerVersion: "SSH-2.0-Beispiel_1.0",
	}
	if change != nil {
		change(config)
	}
	if len(keys) == 0 {
		keys = []ssh.Signer{newKey(t)}
	}
	for _, key := range keys {
		config.AddHostKey(key)
	}
	d.hostKey = fingerprint(keys[0].PublicKey())
	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { listener.Close() })
	d.port = listener.Addr().(*net.TCPAddr).Port
	go func() {
		for {
			conn, err := listener.Accept()
			if err != nil {
				return
			}
			go serveDevice(conn, config)
		}
	}()
	return d
}

func newKey(t *testing.T) ssh.Signer {
	t.Helper()
	_, private, err := ed25519.GenerateKey(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	signer, err := ssh.NewSignerFromKey(private)
	if err != nil {
		t.Fatal(err)
	}
	return signer
}

func serveDevice(conn net.Conn, config *ssh.ServerConfig) {
	server, channels, requests, err := ssh.NewServerConn(conn, config)
	if err != nil {
		return
	}
	go ssh.DiscardRequests(requests)
	for incoming := range channels {
		channel, requests, err := incoming.Accept()
		if err != nil {
			return
		}
		go func() {
			for r := range requests {
				switch r.Type {
				case "exec":
					r.Reply(true, nil)
					var command struct{ Text string }
					ssh.Unmarshal(r.Payload, &command)
					go func() {
						exit := uint32(0)
						switch command.Text {
						case "reboot":
							server.Close()
							return
						case "wrong":
							io.WriteString(channel.Stderr(), "unbekannter Befehl\n")
							exit = 127
						case "slow":
							io.WriteString(channel, "Anfang\n")
							time.Sleep(5 * time.Second)
						case "big":
							channel.Write(bytes.Repeat([]byte("x"), 300_000))
						default:
							io.WriteString(channel, "Antwort auf "+command.Text+"\x00\n")
						}
						channel.SendRequest("exit-status", false, ssh.Marshal(struct{ Code uint32 }{exit}))
						channel.Close()
					}()
				case "subsystem":
					r.Reply(true, nil)
					go func() {
						if s, err := sftp.NewServer(channel); err == nil {
							s.Serve()
						}
						channel.Close()
					}()
				case "shell":
					r.Reply(true, nil)
					go fakeTerminal(channel)
				default:
					r.Reply(true, nil)
				}
			}
		}()
	}
}

// fakeTerminal: Begrüßung mit Tastendruck, Echo, Farben und Blättern, das sich selbst löscht.
func fakeTerminal(c ssh.Channel) {
	read := func() byte {
		var b [1]byte
		if _, err := io.ReadFull(c, b[:]); err != nil {
			return 0
		}
		return b[0]
	}
	io.WriteString(c, "\r\nBeispiel Switch 24G\r\nPress any key to continue")
	read()
	io.WriteString(c, "\r\x1b[2K\r\n\x1b[1;24r\x1b[24;1HSW-Keller# ")
	var line []byte
	for {
		b := read()
		switch b {
		case 0:
			return
		case '\r':
			io.WriteString(c, "\r\n")
			switch string(line) {
			case "show version":
				io.WriteString(c, "Image stamp: 16.11\r\nUp Time  : 12 days\r\n")
			case "show all":
				for i := range 50 {
					fmt.Fprintf(c, "Zeile %d #\r\n", i)
					if i == 20 {
						io.WriteString(c, "-- MORE --, next page: Space, next line: Enter, quit: Control-C")
						read()
						io.WriteString(c, "\r"+strings.Repeat(" ", 64)+"\r")
					}
				}
			case "exit":
				c.Close()
				return
			}
			line = nil
			io.WriteString(c, "SW-Keller# ")
		default:
			line = append(line, b)
			c.Write([]byte{b})
		}
	}
}

func (d *fakeDevice) order(steps ...sshStep) sshOrder {
	for i := range steps {
		if steps[i].Seconds == 0 {
			steps[i].Seconds = 10
		}
		if steps[i].MaxBytes == 0 {
			steps[i].MaxBytes = 256 << 10
		}
	}
	return sshOrder{Host: "127.0.0.1", Access: &sshAccess{Port: d.port, User: "leser", Password: fakePassword}, Steps: steps}
}

func command(text string) sshStep { return sshStep{Kind: "run", Text: text} }

func TestSshCommands(t *testing.T) {
	d := startDevice(t, nil)
	slow := command("slow")
	slow.Seconds = 1
	small := command("big")
	small.MaxBytes = 1000
	a := runSsh(context.Background(), d.order(command("eins"), command("wrong"), slow, small, command("zwei")), nil)
	if a.State != sshOk || len(a.Results) != 5 || *a.HostKey != d.hostKey || *a.Software != "SSH-2.0-Beispiel_1.0" || *a.Ip != "127.0.0.1" {
		t.Fatalf("%+v", a)
	}
	if r := a.Results[0]; r.Output != "Antwort auf eins\n" || *r.Exit != 0 || r.Error != nil {
		t.Errorf("eins: %+v", r)
	}
	if r := a.Results[1]; *r.Exit != 127 || *r.Error != "unbekannter Befehl" {
		t.Errorf("wrong: %+v", r)
	}
	if r := a.Results[2]; r.Output != "Anfang\n" || r.Error == nil || *r.Error != sshTooSlow {
		t.Errorf("slow: %+v", r)
	}
	if r := a.Results[3]; len(r.Output) != 1000 || !r.Truncated {
		t.Errorf("big: %d %v", len(r.Output), r.Truncated)
	}
	if a.Results[4].Output != "Antwort auf zwei\n" {
		t.Errorf("zwei: %+v", a.Results[4])
	}
}

func TestSshLogin(t *testing.T) {
	d := startDevice(t, nil)
	wrong := d.order(command("eins"))
	wrong.Access.Password = "falsch"
	if a := runSsh(context.Background(), wrong, nil); a.State != sshLogin || strings.Contains(a.Message, "falsch") || len(a.Results) != 0 {
		t.Errorf("%+v", a)
	}
	// Mit anderem Schlüssel sendet der Agent kein Kennwort.
	before := d.logins
	other := d.order(command("eins"))
	other.Access.HostKey = fingerprint(newKey(t).PublicKey())
	if a := runSsh(context.Background(), other, nil); a.State != sshHostKey || a.HostKey == nil || *a.HostKey != d.hostKey || d.logins != before {
		t.Errorf("%+v, %d Anmeldungen", a, d.logins-before)
	}
	known := d.order(command("eins"))
	known.Access.HostKey = d.hostKey
	if a := runSsh(context.Background(), known, nil); a.State != sshOk {
		t.Errorf("%+v", a)
	}
	closed := d.order(command("eins"))
	closed.Access.Port = 1
	if a := runSsh(context.Background(), closed, nil); a.State != sshUnreachable {
		t.Errorf("%+v", a)
	}
}

func TestSshSeveralHostKeys(t *testing.T) {
	private, err := rsa.GenerateKey(rand.Reader, 2048)
	if err != nil {
		t.Fatal(err)
	}
	old, err := ssh.NewSignerFromKey(private)
	if err != nil {
		t.Fatal(err)
	}
	// Bekannt ist der RSA-Schlüssel, das Gerät hat inzwischen auch einen anderen. Verlangt wird weiter der bekannte.
	d := startDevice(t, nil, old, newKey(t))
	order := d.order(command("eins"))
	order.Access.HostKey = d.hostKey
	if a := runSsh(context.Background(), order, nil); a.State != sshOk || *a.HostKey != d.hostKey || !strings.HasPrefix(d.hostKey, "ssh-rsa SHA256:") {
		t.Errorf("%+v", a)
	}
}

func TestSshKeyLogin(t *testing.T) {
	_, private, _ := ed25519.GenerateKey(rand.Reader)
	signer, _ := ssh.NewSignerFromKey(private)
	d := startDevice(t, func(c *ssh.ServerConfig) {
		c.PasswordCallback = nil
		c.PublicKeyCallback = func(_ ssh.ConnMetadata, key ssh.PublicKey) (*ssh.Permissions, error) {
			if bytes.Equal(key.Marshal(), signer.PublicKey().Marshal()) {
				return nil, nil
			}
			return nil, fmt.Errorf("unbekannt")
		}
	})
	plain, _ := ssh.MarshalPrivateKey(private, "")
	locked, _ := ssh.MarshalPrivateKeyWithPassphrase(private, "", []byte("tür"))
	for _, c := range []struct{ key, passphrase, state string }{
		{string(pem.EncodeToMemory(plain)), "", sshOk},
		{strings.ReplaceAll(string(pem.EncodeToMemory(plain)), "\n", "\r\n"), "überflüssig", sshOk},
		{string(pem.EncodeToMemory(locked)), "tür", sshOk},
		{string(pem.EncodeToMemory(locked)), "", sshKey},
		{string(pem.EncodeToMemory(locked)), "falsch", sshKey},
		{"kein Schlüssel", "", sshKey},
	} {
		order := d.order(command("eins"))
		order.Access.Password, order.Access.PrivateKey, order.Access.Passphrase = "", c.key, c.passphrase
		if a := runSsh(context.Background(), order, nil); a.State != c.state {
			t.Errorf("%q: %s %s", c.passphrase, a.State, a.Message)
		}
	}
}

func TestSshKeyboardInteractive(t *testing.T) {
	d := startDevice(t, func(c *ssh.ServerConfig) {
		c.PasswordCallback = nil
		c.KeyboardInteractiveCallback = func(_ ssh.ConnMetadata, ask ssh.KeyboardInteractiveChallenge) (*ssh.Permissions, error) {
			if answers, err := ask("", "", []string{"Password: "}, []bool{false}); err == nil && answers[0] == fakePassword {
				return nil, nil
			}
			return nil, fmt.Errorf("falsch")
		}
	})
	if a := runSsh(context.Background(), d.order(command("eins")), nil); a.State != sshOk {
		t.Errorf("%+v", a)
	}
}

// OpenSSH kündigt die Rückfrage an und lehnt sie dann ohne Frage ab.
func TestSshRefusedQuestion(t *testing.T) {
	d := startDevice(t, func(c *ssh.ServerConfig) {
		c.KeyboardInteractiveCallback = func(ssh.ConnMetadata, ssh.KeyboardInteractiveChallenge) (*ssh.Permissions, error) {
			return nil, fmt.Errorf("falsch")
		}
	})
	order := d.order(command("eins"))
	order.Access.Password = "falsch"
	if a := runSsh(context.Background(), order, nil); a.State != sshLogin {
		t.Errorf("%+v", a)
	}
}

func TestSshOldMethods(t *testing.T) {
	d := startDevice(t, func(c *ssh.ServerConfig) { c.Ciphers = []string{ssh.InsecureCipherAES128CBC} })
	order := d.order(command("eins"))
	if a := runSsh(context.Background(), order, nil); a.State != sshMethods || !strings.Contains(a.Message, "Alte Verfahren") {
		t.Errorf("%+v", a)
	}
	order.Access.OldMethods = true
	if a := runSsh(context.Background(), order, nil); a.State != sshOk {
		t.Errorf("%+v", a)
	}
}

func TestSshDrop(t *testing.T) {
	d := startDevice(t, nil)
	restart := command("reboot")
	if a := runSsh(context.Background(), d.order(restart, command("eins")), nil); a.State != sshFailed || a.Message != sshDropped {
		t.Errorf("%+v", a)
	}
	restart.MayDrop = true
	if a := runSsh(context.Background(), d.order(command("eins"), restart), nil); a.State != sshOk || len(a.Results) != 2 || a.Results[1].Error != nil {
		t.Errorf("%+v", a)
	}
}

func TestSshTerminal(t *testing.T) {
	d := startDevice(t, nil)
	order := d.order(command("show version"), command("show all"), command("show version"))
	order.Terminal = true
	a := runSsh(context.Background(), order, nil)
	if a.State != sshOk || len(a.Results) != 3 || !strings.Contains(*a.Banner, "Beispiel Switch 24G") {
		t.Fatalf("%+v", a)
	}
	if want := "Image stamp: 16.11\nUp Time  : 12 days"; a.Results[0].Output != want || a.Results[2].Output != want {
		t.Errorf("%q, %q", a.Results[0].Output, a.Results[2].Output)
	}
	// „Zeile 7 #“ sieht aus wie eine Eingabezeile und ist keine.
	lines := strings.Split(a.Results[1].Output, "\n")
	if len(lines) != 50 || lines[0] != "Zeile 0 #" || lines[21] != "Zeile 21 #" || lines[49] != "Zeile 49 #" {
		t.Errorf("%d Zeilen: %q", len(lines), lines)
	}
}

func TestCleanTerminal(t *testing.T) {
	for raw, want := range map[string]string{
		"a\r\nb\r\n":                       "a\nb\n",
		"\x1b[1;24r\x1b[24;1HSW# ":         "SW# ",
		"--More--\r        \rGi0/1":        "Gi0/1",
		"--More--\b\b\b\b\b\b\b\bGi0/1   ": "Gi0/1",
		"\x1b]0;titel\x07x\x00y":           "xy",
	} {
		if got := cleanTerminal(raw); got != want {
			t.Errorf("%q: %q statt %q", raw, got, want)
		}
	}
}

func TestSshFiles(t *testing.T) {
	d := startDevice(t, nil)
	content := bytes.Repeat([]byte("Sicherung\n"), 50_000)
	sum := sha256.Sum256(content)
	hexSum := hex.EncodeToString(sum[:])
	var received []byte
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("X-Probe") != "ja" || r.URL.Path != sshFilePath+"datei-1" {
			w.WriteHeader(http.StatusNotFound)
		} else if r.Method == http.MethodPost {
			received, _ = io.ReadAll(r.Body)
		} else {
			w.Write(content)
		}
	}))
	defer server.Close()
	files := func() (*http.Client, string, http.Header, error) {
		return server.Client(), server.URL, http.Header{"X-Probe": {"ja"}}, nil
	}
	target := filepath.Join(t.TempDir(), "sicherung.rsc")
	put := sshStep{Kind: "put", Text: target, File: "datei-1", Sha256: hexSum}
	get := sshStep{Kind: "get", Text: target, File: "datei-1"}
	a := runSsh(context.Background(), d.order(put, get, command("eins")), files)
	if a.State != sshOk || a.Results[0].Error != nil || a.Results[1].Error != nil || *a.Results[1].Sha256 != hexSum || *a.Results[1].Size != int64(len(content)) || !bytes.Equal(received, content) {
		t.Fatalf("%+v", a)
	}
	put.Sha256 = strings.Repeat("0", 64)
	missing := get
	missing.Text = target + ".fehlt"
	foreign := get
	foreign.File = "datei-2"
	a = runSsh(context.Background(), d.order(foreign, put, missing), files)
	if *a.Results[0].Error != noExchange || *a.Results[1].Error != wrongSum || !strings.HasPrefix(*a.Results[2].Error, "Diese Datei") {
		t.Errorf("%q %q %q", *a.Results[0].Error, *a.Results[1].Error, *a.Results[2].Error)
	}
	if _, err := os.Stat(target); err == nil {
		t.Error("Datei mit falscher Prüfsumme ist geblieben")
	}
}
