//go:build unix

package basics

import (
	"context"
	"fmt"
	"os"
	"regexp"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

const maxName = 63

var (
	nameChars = regexp.MustCompile(`^[A-Za-z0-9-]+$`)
	digits    = regexp.MustCompile(`^[0-9]+$`)
	word      = regexp.MustCompile(`\S+`)
)

// nameProblem sagt, was am Namen nicht stimmt. Erlaubt ist nur, was überall funktioniert, auch im DNS.
func nameProblem(name string) string {
	switch {
	case name == "":
		return "Bitte einen Namen eingeben."
	case len([]rune(name)) > maxName:
		return fmt.Sprintf("Der Name darf höchstens %d Zeichen haben.", maxName)
	case !nameChars.MatchString(name):
		return "Erlaubt sind nur Buchstaben ohne Umlaute, Ziffern und Bindestriche."
	case name[0] == '-' || name[len(name)-1] == '-':
		return "Der Name darf nicht mit einem Bindestrich beginnen oder enden."
	case digits.MatchString(name):
		return "Der Name darf nicht nur aus Ziffern bestehen."
	}
	return ""
}

// computerName ändert den Namen im Betriebssystem. Er gilt sofort, neu gestartet wird hier nie.
func computerName(ctx context.Context, r sys.Request) sys.Result {
	name := r.Args["name"]
	if problem := nameProblem(name); problem != "" {
		return sys.Fail(problem)
	}
	if sys.IsDir("/etc/pve") {
		return sys.Fail("Bei Proxmox VE hängen VMs, Container und Cluster am Namen des Knotens. Bitte nach der Anleitung von Proxmox umbenennen.")
	}
	if sys.Mac {
		// Name in den Systemeinstellungen, Name im lokalen Netz (….local) und Hostname im Terminal.
		for _, key := range []string{"ComputerName", "LocalHostName", "HostName"} {
			if code, out := sys.Run(ctx, 30*time.Second, "/usr/sbin/scutil", "--set", key, name); code != 0 {
				return sys.Fail(fmt.Sprintf("macOS hat den Namen nicht geändert (%s): %s", key, strings.TrimSpace(out)))
			}
		}
		return sys.Ok("Der Computer heißt jetzt „" + name + "“.")
	}
	old, _ := os.Hostname()
	if code, out := sys.Run(ctx, 30*time.Second, "hostnamectl", "set-hostname", name); code != 0 {
		return sys.Fail("hostnamectl hat den Namen nicht geändert: " + strings.TrimSpace(out))
	}
	return sys.Ok("Der Computer heißt jetzt „" + name + "“." + renameFiles("/etc", old, name))
}

// renameFiles zieht den Namen in den Dateien nach und sagt, was dabei nicht ging.
func renameFiles(etc, old, name string) (notes string) {
	hosts := etc + "/hosts"
	// Debian trägt den eigenen Namen dort ein. Bliebe der alte stehen, dauert zum Beispiel jedes sudo ein paar Sekunden.
	if data, err := os.ReadFile(hosts); err == nil {
		if fresh := hostsFor(string(data), old, name); fresh != string(data) {
			// Kein Austausch der Datei: In Containern ist sie einzeln eingehängt.
			if err := os.WriteFile(hosts, []byte(fresh), 0o644); err != nil {
				notes = " In " + hosts + " steht noch der alte Name: " + err.Error()
			}
		}
	} else if !os.IsNotExist(err) {
		notes = " In " + hosts + " steht noch der alte Name: " + err.Error()
	}
	// Auf gemieteten Servern setzt cloud-init den Namen beim Start zurück, solange es das nicht lassen soll.
	if cloud := etc + "/cloud"; sys.IsDir(cloud) && !sys.Exists(cloud+"/cloud-init.disabled") {
		err := os.MkdirAll(cloud+"/cloud.cfg.d", 0o755)
		if err == nil {
			err = os.WriteFile(cloud+"/cloud.cfg.d/99-bastion-hostname.cfg", []byte("# Bastion: Der Computername wurde von Hand geändert und bleibt so.\npreserve_hostname: true\n"), 0o644)
		}
		if err != nil {
			notes += " cloud-init kann den Namen beim nächsten Start zurücksetzen."
		}
	}
	return notes
}

// hostsFor ersetzt den alten Namen in den Zeilen für das Gerät selbst (127.x und ::1). Kurzname und voller Name bleiben getrennt.
func hostsFor(text, old, name string) string {
	short, _, _ := strings.Cut(old, ".")
	if short == "" {
		return text
	}
	lines := strings.Split(text, "\n")
	for i, line := range lines {
		if !strings.HasPrefix(line, "127.") && !strings.HasPrefix(line, "::1") {
			continue
		}
		body, rest := line, ""
		if at := strings.IndexByte(line, '#'); at >= 0 {
			body, rest = line[:at], line[at:]
		}
		from := strings.IndexAny(body, " \t\r")
		if from < 0 {
			continue
		}
		lines[i] = body[:from] + word.ReplaceAllStringFunc(body[from:], func(w string) string {
			if strings.EqualFold(w, short) {
				return name
			}
			if len(w) > len(short) && w[len(short)] == '.' && strings.EqualFold(w[:len(short)], short) {
				return name + w[len(short):]
			}
			return w
		}) + rest
	}
	return strings.Join(lines, "\n")
}
