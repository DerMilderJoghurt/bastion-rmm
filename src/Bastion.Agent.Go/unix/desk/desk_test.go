//go:build unix

package desk

import (
	"strings"
	"testing"
)

func TestXServer(t *testing.T) {
	gdm := parseX(strings.Fields("/usr/lib/xorg/Xorg vt2 -displayfd 3 -auth /run/user/1000/gdm/Xauthority -nolisten tcp"), 1000)
	if gdm.display != "" || gdm.auth != "/run/user/1000/gdm/Xauthority" || gdm.vt != 2 || gdm.user != 1000 {
		t.Error(gdm)
	}
	light := parseX(strings.Fields("/usr/lib/xorg/Xorg -core :0 -seat seat0 -auth /var/run/lightdm/root/:0 -nolisten tcp vt7 -novtswitch"), 0)
	if light.display != ":0" || light.auth != "/var/run/lightdm/root/:0" || light.vt != 7 {
		t.Error(light)
	}
	if parseX([]string{"/usr/bin/Xwayland", ":0"}, 1000) != nil || parseX(nil, 0) != nil {
		t.Error("Xwayland")
	}
	x := func(display string, vt int, program string) xServer {
		return xServer{display: display, vt: vt, program: program}
	}
	if got := chooseX([]xServer{x(":0", 7, "Xorg"), x(":1", 2, "Xorg"), x(":5", 0, "Xvnc")}, 2); got.display != ":1" {
		t.Error(got)
	}
	if got := chooseX([]xServer{x(":0", 7, "Xorg"), x(":9", 0, "Xvfb"), x(":5", 0, "Xvnc")}, 1); got.display != ":5" {
		t.Error(got)
	}
	if chooseX([]xServer{x("", 2, "Xorg")}, 2) != nil {
		t.Error("ohne Anzeige")
	}
}

func TestSitzungen(t *testing.T) {
	s := parseSession("4", "User=1000\nName=erika\nType=wayland\nClass=user\nActive=yes\nLeader=1234\n")
	if *s != (session{"4", "erika", "wayland", "user", 1000, true}) {
		t.Error(s)
	}
	if parseSession("4", "Name=erika") != nil {
		t.Error("unvollständig")
	}
	list := []session{{id: "1", kind: "tty", active: true}, {id: "2", kind: "x11", class: "greeter", active: true}, {id: "3", kind: "wayland", class: "user"}, {id: "4", kind: "x11", class: "user", active: true}}
	if got := chooseSession(list); got.id != "4" {
		t.Error(got)
	}
	if got := chooseSession(list[:3]); got.id != "2" {
		t.Error(got)
	}
	if chooseSession(list[:1]) != nil {
		t.Error("nur Text")
	}
}

func TestNamen(t *testing.T) {
	if got := gecos("erika:x:1000:1000:Erika Beispiel,,,:/home/erika:/bin/bash\n"); got != "Erika Beispiel" {
		t.Error(got)
	}
	if gecos("kaputt") != "" {
		t.Error("kaputt")
	}
	for text, want := range map[string]bool{"501\n": true, "0": false, "": false} {
		if _, ok := parseMacUser(text); ok != want {
			t.Error(text)
		}
	}
}
