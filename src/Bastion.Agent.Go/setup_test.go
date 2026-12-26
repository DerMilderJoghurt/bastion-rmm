package main

import (
	"crypto/ed25519"
	"encoding/base64"
	"encoding/json"
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strings"
	"syscall"
	"testing"
	"time"

	"bastion-agent/feature"
)

func unixPipe(path string) error { return syscall.Mkfifo(path, 0o600) }

// Baut nur die Texte und lässt sh sie auf Schreibfehler prüfen, ausgeführt wird nichts.
func TestServiceFiles(t *testing.T) {
	for _, kind := range []string{"systemd", "openrc", "procd", "freebsd", "opnsense", "pfsense", "synology", "qnap", "unraid", "truenas", "sysv"} {
		p := &place{kind: kind, program: "/opt/Ordner mit Leerzeichen/bastion-agent", data: "/daten/it's", copy: "/boot/x/bastion-agent"}
		s := setupFor(p)
		if len(s.files) == 0 || len(s.restartCommand) == 0 || len(s.stopCommand) == 0 {
			t.Errorf("%s: %+v", kind, s)
		}
		files := s.files
		for _, g := range guardChoices(p) {
			files = append(files, g.files...)
		}
		for _, f := range files {
			if !strings.HasPrefix(f.text, "#!") {
				continue
			}
			cmd := exec.Command("sh", "-n")
			cmd.Stdin = strings.NewReader(f.text)
			if text, err := cmd.CombinedOutput(); err != nil {
				t.Errorf("%s %s: %s\n%s", kind, f.path, text, f.text)
			}
		}
	}
}

func TestLinesInSystemFiles(t *testing.T) {
	f := serviceFile{mark: "bastion-agent", text: "/bin/sh /boot/bastion-agent/start.sh &\n"}
	const own = "#!/bin/bash\n/usr/local/sbin/emhttp &\n"
	text := withLines(own, f)
	if text != own+f.text || withLines(text, f) != text || withoutLines(text, f.mark) != own {
		t.Errorf("%q", text)
	}
	if text := withLines("#!/bin/sh\nfoo\nexit 0\n", f); text != "#!/bin/sh\nfoo\n"+f.text+"exit 0\n" {
		t.Errorf("%q", text)
	}
	if text := withLines("", f); text != "#!/bin/sh\n"+f.text {
		t.Errorf("%q", text)
	}
}

func TestOffer(t *testing.T) {
	public, private, _ := ed25519.GenerateKey(nil)
	key := base64.StdEncoding.EncodeToString(public)
	o := updateOffer{Version: "1.2.3", RuntimeIdentifier: "go-linux-x64", Sha256: "ABCD"}
	o.Signature = base64.StdEncoding.EncodeToString(ed25519.Sign(private, []byte("bastion-agent-update:v1\ngo-linux-x64\n1.2.3\nabcd")))
	if !validOffer(&o, &key) {
		t.Error("gültige Signatur abgelehnt")
	}
	o.Version = "1.2.4"
	if validOffer(&o, &key) || validOffer(&o, nil) {
		t.Error("falsche Signatur angenommen")
	}
}

func TestAttempts(t *testing.T) {
	now := time.Now()
	for want, a := range map[time.Duration]*attempt{time.Hour: {Version: "1", Utc: now, Count: 1}, 6 * time.Hour: {Version: "1", Utc: now, Count: 2}, 24 * time.Hour: {Version: "1", Utc: now, Count: 7}, 10 * time.Minute: {Version: "1", Utc: now, Count: 3, Transfer: true}} {
		if got := a.next().Sub(now); got != want {
			t.Error(got, want)
		}
	}
	if !new(attempt).next().Before(now) {
		t.Error("erster Versuch wartet")
	}
}

func TestTrialResult(t *testing.T) {
	if got := trialResult("log\ntrial:ok\n", nil); got != "" {
		t.Error(got)
	}
	if got := trialResult("trial:error kaputt\n", errors.New("exit 1")); got != "kaputt" {
		t.Error(got)
	}
	if got := trialResult("", errors.New("exit 2")); got == "" {
		t.Error("Absturz nicht erkannt")
	}
}

func TestConfigKeepsOwnSettings(t *testing.T) {
	dir, off := t.TempDir(), false
	p := &place{program: "/x/bastion-agent", data: dir, logs: "/tmp/l", size: 1}
	c := p.fresh(&config{AutoUpdate: &off, LogMegabytes: 5})
	c.ServerURL, c.EnrollmentToken = "https://rmm.example.de", "abc"
	if err := c.save(); err != nil {
		t.Fatal(err)
	}
	got, err := loadConfigFrom(dir)
	if err != nil || got.ServerURL != c.ServerURL || *got.AutoUpdate || got.LogMegabytes != 5 || got.LogDirectory != "/tmp/l" {
		t.Errorf("%+v %v", got, err)
	}
	if info, _ := os.Stat(c.file); info.Mode().Perm() != 0o600 {
		t.Error(info.Mode())
	}
}

func TestInventorySums(t *testing.T) {
	i := &inventory{Drives: []drive{{Name: "/"}}, Snapshots: map[string]string{"sys.ports": "[]"}, Software: []software{{ID: "a"}}}
	i.extra = map[string]feature.Section{"roles": {Field: "roles", Sum: "roles.list"}}
	i.extraValues = map[string]any{"roles": []string{"web"}}
	i.Health, i.extraHealth = &health{}, map[string]any{"firewall": true}
	sums := i.sums()
	first := sums["roles.list"]
	if first == "" || sums["drives"] == "" || sums["drives"] == sums["sw.list"] {
		t.Error(sums)
	}
	i.extraValues["roles"] = []string{"mail"}
	if i.sums()["roles.list"] == first {
		t.Error("Änderung nicht bemerkt")
	}
	i.only([]string{"roles.list"})
	data, err := json.Marshal(i)
	var got map[string]any
	if err != nil || json.Unmarshal(data, &got) != nil {
		t.Fatal(err)
	}
	if got["roles"] == nil || got["drives"] != nil || got["software"] != nil || got["health"].(map[string]any)["firewall"] != true {
		t.Error(string(data))
	}
}

func TestShellEnvironment(t *testing.T) {
	got := shellEnvironment([]string{"PATH=/bin", "BASTION_ENROLLMENT_TOKEN=geheim", "HOME=/x"}, "/root", "/bin/sh")
	if slices.ContainsFunc(got, func(s string) bool { return strings.Contains(s, "geheim") }) || !slices.Contains(got, "PATH=/bin") || !slices.Contains(got, "HOME=/root") {
		t.Error(got)
	}
}

func TestOwnFolder(t *testing.T) {
	for path, want := range map[string]bool{"/": false, "": false, ".": false, "/root": false, "/data": false, "/var/lib": false, "/opt/data": false, "/opt/bastion-agent": true, "/opt/bastion-agent/data": true, "/x/.qpkg/BastionAgent/data": true, "/var/lib/bastion-agent": true} {
		if ownFolder(path) != want {
			t.Error(path)
		}
	}
}

// Wer dem .NET-Agent etwas in appsettings.json oder in die Umgebung geschrieben hat, behält es nach dem Umstieg.
func TestConfigReadsDotnetSettings(t *testing.T) {
	program, data := t.TempDir(), t.TempDir()
	defer func(old string) { ownProgram = old }(ownProgram)
	ownProgram = filepath.Join(program, "bastion-agent")
	write := func(file, text string) {
		if err := os.WriteFile(file, []byte(text), 0o600); err != nil {
			t.Fatal(err)
		}
	}
	write(filepath.Join(program, "appsettings.json"), "\xef\xbb\xbf"+`{"Logging":{"LogLevel":{"Default":"Information"}},"Bastion":{"ServerUrl":"","AllowInsecureHttp":true,"AutoUpdate":false}}`)
	write(filepath.Join(data, "config.json"), `{"Bastion":{"ServerUrl":"https://rmm.example.com","EnrollmentToken":"t"}}`)
	t.Setenv("BASTION_DATA_DIR", data)
	c, err := loadConfig()
	if err != nil || c.ServerURL != "https://rmm.example.com" || !c.AllowInsecureHTTP || c.AutoUpdate == nil || *c.AutoUpdate {
		t.Fatal(c, err)
	}
	t.Setenv("Bastion__ServerUrl", "https://other.example.com")
	t.Setenv("Bastion__AllowInsecureHttp", "false")
	if c, err = loadConfig(); err != nil || c.ServerURL != "https://other.example.com" || c.AllowInsecureHTTP {
		t.Fatal(c, err)
	}
}
