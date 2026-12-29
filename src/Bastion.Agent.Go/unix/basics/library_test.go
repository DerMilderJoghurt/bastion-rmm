//go:build unix

package basics

import (
	"strings"
	"testing"
	"time"

	"bastion-agent/unix/sys"
)

const testId = "0b6c1f0e-2f7e-4f0a-9d0b-6c5a4f1f2a11"

func setupOf(t *testing.T, text string) *scriptSetup {
	t.Helper()
	s, err := parseSetup(text)
	if err != nil {
		t.Fatal(err)
	}
	return s
}

func TestEingaben(t *testing.T) {
	s := setupOf(t, `{"edition":"7","values":[{"name":"Ordner","type":"text","value":"/tmp/a b; ls"},{"name":"Zugang","type":"password","value":"Geheim\"1"}]}`)
	r := command(testId, "bash", "echo \"$Ordner\"; echo \"$Zugang\" >&2; printf %s \"$Zugang\" | base64; env | grep BASTION; exit 2", 10*time.Second, s)
	if r.Output != "/tmp/a b; ls\n***" || r.Errors != "***" || *r.ExitCode != 2 || !strings.HasSuffix(r.Program, "sh") {
		t.Errorf("%+v", r)
	}
	if r := command(testId, "bash", "# "+strings.Repeat("ü", 95_000)+"\necho fertig", 10*time.Second, s); r.Output != "fertig" {
		t.Errorf("%.200s %v", r.Output, sys.Val(r.Problem))
	}
	for _, name := range []string{"1x", "a-b", "path", "LD_PRELOAD", "BASTION_X", ""} {
		if _, err := parseSetup(`{"values":[{"name":"` + name + `"}]}`); err == nil {
			t.Error(name)
		}
	}
}

func TestPowerShellSieben(t *testing.T) {
	if r := command(testId, "powershell", "'da'", 10*time.Second, &scriptSetup{Edition: "7", Bits: 32}); r.Problem == nil || r.Output != "" {
		t.Errorf("%+v", r)
	}
	if findPwsh() == "" {
		t.Skip("keine PowerShell 7")
	}
	s := setupOf(t, `{"edition":"7","values":[{"name":"Grenze","type":"number","value":"25"},{"name":"Alles","type":"bool","value":"true"},{"name":"Zugang","type":"password","value":"sehr geheim"},{"name":"Frei","type":"text","value":"2026-12-28T10:00:00"}]}`)
	r := command(testId, "powershell", "param([int]$Grenze, [switch]$Alles, [securestring]$Zugang)\n\"$Grenze $Alles $Frei\"\n[Net.NetworkCredential]::new('', $Zugang).Password\nexit 3", 60*time.Second, s)
	if r.Output != "25 True 2026-12-28T10:00:00\n***" || r.ExitCode == nil || *r.ExitCode != 3 {
		t.Errorf("%+v %s", r, sys.Val(r.Problem))
	}
}

func TestAngemeldeterBenutzer(t *testing.T) {
	const output = "Name=gdm\nType=wayland\nClass=greeter\nState=active\n\nName=eva\nType=tty\nClass=user\nState=active\n\nName=max\nType=wayland\nClass=user\nState=online\n"
	if name := bestUser(output); name != "max" {
		t.Error(name)
	}
	if bestUser("") != "" {
		t.Error("niemand")
	}
}
