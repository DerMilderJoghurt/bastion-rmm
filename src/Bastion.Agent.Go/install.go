package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
)

// Installation und Deinstallation. Endet mit denselben Zahlen wie install.sh des .NET-Agents, die Anleitung in Bastion erklärt sie.
const (
	exitUsage     = 1
	exitRights    = 2
	exitDevice    = 3
	exitToken     = 5
	exitPackage   = 6
	exitFailed    = 7
	exitOffline   = 8
	uninstallMark = "uninstalling"
)

type installError struct {
	code int
	text string
}

func (e *installError) Error() string { return e.text }

func failed(code int, format string, args ...any) error {
	return &installError{code, fmt.Sprintf(format, args...)}
}

func finish(err error) int {
	if err == nil {
		return 0
	}
	code := exitUsage
	var e *installError
	if errors.As(err, &e) {
		code = e.code
	}
	fmt.Fprintf(os.Stderr, "Fehler %d: %v\n", code, err)
	return code
}

var tokenShape = regexp.MustCompile(`^[A-Za-z0-9_.~+/=-]{8,200}$`)

func installCommand(args []string) int {
	set := flag.NewFlagSet("install", flag.ContinueOnError)
	force := set.Bool("force", false, "auch dann neu installieren, wenn der Agent schon läuft")
	dir := set.String("dir", "", "Ordner für Programm und Daten, sonst je nach System")
	set.Usage = func() {
		fmt.Fprintln(os.Stderr, "Aufruf: bastion-agent install [--force] [--dir ORDNER] https://rmm.example.de TOKEN [FINGERABDRUCK]")
	}
	if set.Parse(args) != nil {
		return exitUsage
	}
	if set.NArg() < 2 || set.NArg() > 3 {
		set.Usage()
		return exitUsage
	}
	if os.Geteuid() != 0 {
		return finish(failed(exitRights, "Bitte als root ausführen."))
	}
	return finish(install(set.Arg(0), set.Arg(1), set.Arg(2), *dir, *force))
}

func install(server, token, thumbprint, dir string, force bool) error {
	base, err := (&config{AllowInsecureHTTP: true}).server(server)
	if err != nil {
		return failed(exitUsage, "%v", err)
	}
	if !tokenShape.MatchString(token) {
		return failed(exitUsage, "Das Token ist ungültig.")
	}
	thumbprint = hexOnly(thumbprint)
	if thumbprint != "" && len(thumbprint) != 64 {
		return failed(exitUsage, "Der Fingerabdruck des Zertifikats muss 64 Zeichen haben (SHA-256).")
	}
	p, err := newPlace(dir)
	if err != nil {
		return failed(exitDevice, "%v", err)
	}
	c, service := p.config(), p.service()
	old, _ := loadConfigFrom(p.data)
	state := c.loadState()
	existed := tool.Exists(p.program) && service.exists()
	sameServer := state != nil && sameAddress(state.ServerURL, base.String())
	fresh := false
	if sameServer {
		if fresh, err = forgotten(state, base, thumbprint); err != nil {
			return failed(exitFailed, "%v", err)
		}
		if fresh {
			fmt.Println("Der bisherige Eintrag dieses Geräts ist in Bastion gelöscht. Der Agent wird neu angemeldet.")
		}
	}
	if !force && !fresh && existed && sameServer && hexOnly(old.ServerCertificateThumbprint) == thumbprint {
		if otherInstance(c) != 0 {
			fmt.Println("Der Bastion Agent ist schon installiert und läuft. Nichts zu tun.")
			return nil
		}
		fmt.Println("Der Bastion Agent ist schon installiert, läuft aber nicht. Er wird gestartet ...")
		if service.restart() == nil && waitRunning(c, 0) {
			fmt.Println("Der Bastion Agent läuft wieder.")
			return nil
		}
		fmt.Println("Er startet nicht und wird deshalb neu installiert.")
	}
	if insideAgent(c) {
		return failed(exitFailed, "Aus der Shell von Bastion heraus geht das nicht, sie endet mit dem Agent. Bitte direkt am Gerät oder per SSH ausführen.")
	}

	fmt.Printf("Installiere den Bastion Agent %s nach %s ...\n", version, filepath.Dir(p.program))
	undo, err := p.backup(existed)
	if err != nil {
		return failed(exitFailed, "Der vorhandene Agent ließ sich nicht sichern: %v", err)
	}
	if existed {
		removeGuard(p) // sonst startet er den Agent mitten im Austausch. Der neue Agent legt ihn wieder an.
	}
	moving := state != nil && (fresh || !sameServer)
	err = func() error {
		staged := p.program + ".new"
		if err := os.MkdirAll(filepath.Dir(p.program), 0o755); err != nil {
			return err
		}
		self, err := os.Open(c.program())
		if err != nil {
			return err
		}
		defer self.Close()
		if err := writeProgram(self, staged); err != nil {
			return fmt.Errorf("Das Programm ließ sich nicht nach %s kopieren: %w", filepath.Dir(p.program), err)
		}
		if text, err := tool.Output(time.Minute, staged, "version"); err != nil || strings.TrimSpace(text) != version {
			os.Remove(staged)
			return fmt.Errorf("Das Programm startet in %s nicht (%v). Mit --dir geht ein anderer Ordner.", filepath.Dir(p.program), err)
		}
		if err := os.MkdirAll(p.data, 0o700); err != nil {
			return err
		}
		_ = os.Chmod(p.data, 0o700)
		os.Remove(filepath.Join(p.data, uninstallMark))
		fields := *p.fresh(old)
		fields.ServerURL, fields.EnrollmentToken, fields.ServerCertificateThumbprint, fields.AllowInsecureHTTP = base.String(), token, thumbprint, base.Scheme == "http"
		if err := fields.save(); err != nil {
			return err
		}
		c.AllowInsecureHTTP, c.ServerCertificateThumbprint, c.LogDirectory = fields.AllowInsecureHTTP, thumbprint, fields.LogDirectory
		if moving {
			os.Remove(c.path("state.json")) // gilt nur für den bisherigen Server oder ein gelöschtes Gerät
		}
		c.confirmUpdate()
		if err := os.Rename(staged, p.program); err != nil {
			return err
		}
		if fields.ProgramCopy != "" {
			if err := os.MkdirAll(filepath.Dir(fields.ProgramCopy), 0o755); err != nil {
				return err
			}
			if err := duplicateFile(p.program, fields.ProgramCopy); err != nil {
				return err
			}
		}
		if err := service.install(); err != nil {
			return fmt.Errorf("Der Dienst ließ sich nicht einrichten: %w", err)
		}
		before := otherInstance(c)
		if err := service.restart(); err != nil {
			return fmt.Errorf("Der Dienst startet nicht: %w", err)
		}
		if !waitRunning(c, before) {
			return errors.New("Der Agent startet nicht." + lastProblem(c))
		}
		return nil
	}()
	if err != nil {
		undo()
		return failed(exitFailed, "%v", err)
	}

	fmt.Println("Warte auf die Verbindung zum Server ...")
	problem, code := waitForServer(c)
	if code == 0 {
		p.forget()
		fmt.Printf("Fertig. Der Bastion Agent %s ist mit %s verbunden.\n", version, base)
		if p.note != "" {
			fmt.Println(p.note)
		}
		return nil
	}
	if moving {
		undo() // sonst bliebe das Gerät ganz ohne Verbindung
	} else {
		p.forget()
	}
	if code == exitToken {
		return failed(code, "Der Server hat das Installations-Token abgelehnt. Bitte in Bastion ein neues erzeugen.")
	}
	return failed(code, "Der Agent %s hat sich in zwei Minuten nicht mit %s verbunden. %s Log: %s", version, base, problem, c.logFolder())
}

// forgotten: Der Kunde oder Standort des alten Agents wurde gelöscht. Mit seinen Zugangsdaten würde er sich gleich wieder deinstallieren.
// Ist der Server nicht erreichbar oder älter, geht es weiter wie bisher.
func forgotten(state *agentState, base *url.URL, thumbprint string) (bool, error) {
	ctx, stop := context.WithTimeout(context.Background(), time.Minute)
	defer stop()
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, strings.TrimRight(base.String(), "/")+reinstallPath, nil)
	if err != nil {
		return false, nil
	}
	request.Header.Set("X-Bastion-Agent-Id", state.AgentID)
	request.Header.Set("X-Bastion-Agent-Secret", state.AgentSecret)
	response, err := (&config{AllowInsecureHTTP: base.Scheme == "http", ServerCertificateThumbprint: thumbprint}).client().Do(request)
	if err != nil {
		return false, nil
	}
	defer response.Body.Close()
	answer, _ := io.ReadAll(io.LimitReader(response.Body, 64))
	if response.StatusCode != http.StatusOK {
		return false, nil
	}
	if string(answer) == "busy" {
		return false, errors.New("Der bisherige Agent deinstalliert sich gerade. Bitte in ein paar Minuten noch einmal versuchen.")
	}
	return string(answer) == "removed", nil
}

func sameAddress(a, b string) bool {
	clean := func(s string) string {
		s = strings.ToLower(strings.TrimRight(s, "/"))
		if u, err := url.Parse(s); err == nil && u.Scheme == "https" && u.Port() == "443" {
			u.Host = u.Hostname()
			return u.String()
		}
		return s
	}
	return clean(a) == clean(b)
}

// insideAgent erkennt eine Shell von Bastion: Sie endet mit dem Dienst und mit ihr die Installation.
func insideAgent(c *config) bool { return os.Getenv(shellMark) != "" && otherInstance(c) != 0 }

func waitRunning(c *config, before int) bool {
	for range 60 {
		time.Sleep(500 * time.Millisecond)
		if pid := otherInstance(c); pid != 0 && pid != before {
			time.Sleep(2 * time.Second) // einer, der gleich wieder abstürzt, zählt nicht
			return otherInstance(c) == pid
		}
	}
	return false
}

// waitForServer prüft mit einer zweiten Verbindung, ob der Server das Gerät wirklich annimmt.
func waitForServer(c *config) (problem string, code int) {
	for until := time.Now().Add(2 * time.Minute); time.Now().Before(until); time.Sleep(2 * time.Second) {
		if c.loadState() != nil {
			err := tryConnection(c)
			if err == nil {
				return "", 0
			}
			problem = err.Error() + "."
			continue
		}
		if problem = lastProblem(c); strings.Contains(problem, "Enrollment-Token wurde vom Server abgelehnt") {
			return problem, exitToken
		}
	}
	return problem, exitOffline
}

func lastProblem(c *config) string {
	c.openLog(true)
	lines, _ := logs.Before("", 1, "warn", "")
	if len(lines) == 0 {
		return ""
	}
	first, _, _ := strings.Cut(lines[0], "\n")
	if _, text, ok := strings.Cut(first, ": "); ok {
		return strings.TrimSpace(text)
	}
	return first
}

// backup hebt auf, was die Installation ersetzt. undo stellt es wieder her.
func (p *place) backup(existed bool) (undo func(), err error) {
	c, service := p.config(), p.service()
	files := append([]string{c.file, c.path("state.json")}, service.paths()...)
	kept := map[string][]byte{}
	modes := map[string]os.FileMode{}
	for _, f := range files {
		if data, err := os.ReadFile(f); err == nil {
			kept[f] = data
			if info, err := os.Stat(f); err == nil {
				modes[f] = info.Mode().Perm()
			}
		} else if !os.IsNotExist(err) {
			return nil, err
		}
	}
	old := p.program + ".setup-old"
	if tool.Exists(p.program) {
		if err := duplicate(p.program, old); err != nil {
			return nil, err
		}
	}
	return func() {
		os.Remove(p.program + ".new")
		if !existed {
			removeGuard(p)
			service.stop()
			service.remove()
			p.removeFiles()
			return
		}
		fmt.Fprintln(os.Stderr, "Der vorherige Agent kommt zurück ...")
		for _, f := range files {
			if data, ok := kept[f]; ok {
				_ = writeFile(f, data, modes[f])
			} else {
				os.Remove(f)
			}
		}
		if tool.Exists(old) {
			_ = os.Rename(old, p.program)
		}
		if service.restart() == nil && waitRunning(c, 0) {
			fmt.Fprintln(os.Stderr, "Der vorherige Agent läuft wieder.")
		} else {
			fmt.Fprintln(os.Stderr, "Der vorherige Agent startet nicht.")
		}
	}, nil
}

func (p *place) forget() { os.Remove(p.program + ".setup-old") }

// ---- Deinstallation ----

func uninstallCommand(c *config, args []string) int {
	set := flag.NewFlagSet("uninstall", flag.ContinueOnError)
	yes := set.Bool("yes", false, "ohne Rückfrage")
	wait := set.Bool("report", false, "")
	if set.Parse(args) != nil {
		return exitUsage
	}
	if os.Geteuid() != 0 {
		return finish(failed(exitRights, "Bitte als root ausführen."))
	}
	if !*yes && !confirmed("Den Bastion Agent restlos entfernen? [j/N] ") {
		fmt.Println("Abgebrochen.")
		return exitRights
	}
	// Endet mit dem Agent auch die Shell, in der das hier läuft, geht es trotzdem weiter.
	ignoreHangup()
	leaveGroup()
	p := placeOf(c)
	ticket := c.loadRemoval()
	_ = os.WriteFile(c.path(uninstallMark), nil, 0o600) // daran erkennt der endende Agent, was er dem Server meldet
	c.confirmUpdate()                                   // sonst holt der Wächter eines eben installierten Updates den Agent zurück
	service := p.service()
	removeGuard(p) // zuerst, sonst startet er den Agent wieder
	service.stop()
	stopProcess(supervisor(c), 15*time.Second)
	pid := otherInstance(c)
	stopProcess(pid, 10*time.Second)
	service.remove()
	var others []removalLeft
	for _, reason := range feature.Uninstall() {
		fmt.Fprintln(os.Stderr, "Beim Aufräumen ging etwas schief: "+reason)
		others = append(others, removalLeft{leftOther, reason})
	}
	p.removeFiles()
	left, log := p.remains(service, pid)
	code := 0
	if len(left) > 0 {
		names := make([]string, len(left))
		for i, l := range left {
			names[i] = l.Detail
		}
		fmt.Fprintln(os.Stderr, "Nicht alles ließ sich entfernen: "+strings.Join(append(names, log...), ", "))
		code = 1
	} else {
		fmt.Println("Der Bastion Agent ist restlos entfernt.")
	}
	if ticket != nil {
		// Von Hand gestartet soll niemand lange auf einen Server warten, den es vielleicht nicht mehr gibt.
		patience := 10 * time.Second
		if *wait {
			patience = 30 * time.Minute
		}
		if err := ticket.report(c, append(left, others...), &code, log, patience); err != nil {
			fmt.Fprintln(os.Stderr, "Bastion ließ sich das Ergebnis nicht melden: "+err.Error())
		}
	}
	return code
}

func confirmed(question string) bool {
	terminal, err := os.OpenFile("/dev/tty", os.O_RDWR, 0)
	if err != nil {
		fmt.Fprintln(os.Stderr, "Hier kann niemand antworten. Ohne Rückfrage geht es mit --yes.")
		return false
	}
	defer terminal.Close()
	_, _ = io.WriteString(terminal, question)
	answer := make([]byte, 100)
	n, _ := terminal.Read(answer)
	return n > 0 && strings.ContainsRune("jJyY", rune(answer[0]))
}

// removesItself: Der Agent läuft als installierter Dienst und kann sich selbst entfernen.
func removesItself(c *config) bool {
	return filepath.Base(c.program()) == programName && installedService(c).exists()
}

func startUninstall(c *config) error {
	c.confirmUpdate()
	if system() == "homeassistant" {
		if err := os.Remove(c.path("state.json")); err != nil {
			return err
		}
		return haRemove()
	}
	if !removesItself(c) {
		logs.Warn("Agent", "Der Agent läuft nicht als installierter Dienst, nur die Zugangsdaten sind gelöscht")
		return os.Remove(c.path("state.json"))
	}
	if err := detached(c, c.program(), "uninstall", "--yes"); err != nil {
		return err
	}
	// Zugangsdaten sofort weg, selbst wenn die Deinstallation scheitert: Der Agent kann sich so nicht mehr anmelden.
	return os.Remove(c.path("state.json"))
}
