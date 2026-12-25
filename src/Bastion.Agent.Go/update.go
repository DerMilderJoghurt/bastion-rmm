package main

import (
	"archive/tar"
	"compress/gzip"
	"context"
	"crypto/ed25519"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"golang.org/x/sys/unix"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
)

// Eigene Updates wie beim .NET-Agent: Signatur prüfen, laden, die neue Version neben der laufenden testen, tauschen. Eine Kopie der alten
// Version wacht danach, bis die neue ihr Inventar abgeliefert hat, und tauscht sonst zurück.

const (
	updatePatience = 10 * time.Minute // so lange hat die neue Version Zeit
	updateGiveUp   = 24 * time.Hour   // so lange wartet der Wächter auf einen Server, den auch die alte Version nicht erreicht
	prepareLimit   = 30 * time.Minute
	holdLimit      = 20 * time.Minute // so lange wartet der Tausch auf eine laufende Installation
	trialLimit     = 45 * time.Second
	trialOk        = "trial:ok"
	trialError     = "trial:error "
)

type updater struct {
	cfg   *config
	agent *agent
	mu    sync.Mutex
	busy  *updateRun
}

type updateRun struct {
	version    string
	since      time.Time
	cancel     context.CancelFunc
	done       chan struct{}
	installing bool
}

type attempt struct {
	Version  string
	Utc      time.Time
	Count    int
	Transfer bool
}

type probation struct {
	From, To, Installed string
	Utc                 time.Time
}

func newUpdater(c *config, a *agent) *updater { return &updater{cfg: c, agent: a} }

func (c *config) updateFile(name string) string { return c.path("update", name) }

func readJSON[T any](path string) *T {
	data, err := os.ReadFile(path)
	if err != nil {
		return nil
	}
	v := new(T)
	if json.Unmarshal(data, v) != nil {
		return nil
	}
	return v
}

func writeJSON(path string, v any) error {
	data, err := json.Marshal(v)
	if err != nil {
		return err
	}
	return writeFile(path, data, 0o600)
}

func (c *config) probation() *probation { return readJSON[probation](c.updateFile("probation.json")) }
func (c *config) confirmUpdate()        { os.Remove(c.updateFile("probation.json")) }

func (u *updater) report(version, stage, message string) {
	_ = u.agent.Invoke(nil, "ReportAgentUpdate", updateReport{version, stage, tool.Optional(message)})
}

// offered nimmt ein Angebot des Servers an. Ein hängendes Update weicht einem neuen, von Hand gestartet nach zwei Minuten.
func (u *updater) offered(offer updateOffer) {
	u.mu.Lock()
	before := u.busy
	if before != nil {
		limit := prepareLimit + 5*time.Minute
		if offer.Now {
			limit = 2 * time.Minute
		}
		if before.installing || time.Since(before.since) < limit {
			u.mu.Unlock()
			logs.Info("Update", "Angebot für %s übergangen: Das Update auf %s läuft schon", offer.Version, before.version)
			return
		}
		logs.Warn("Update", "Das Update auf %s läuft zu lange ohne Ergebnis und wird abgebrochen", before.version)
		before.cancel()
	}
	ctx, cancel := context.WithTimeout(u.agent.stopped, prepareLimit)
	run := &updateRun{version: offer.Version, since: time.Now(), cancel: cancel, done: make(chan struct{})}
	u.busy = run
	u.mu.Unlock()
	defer func() {
		cancel()
		close(run.done)
		u.mu.Lock()
		if u.busy == run {
			u.busy = nil
		}
		u.mu.Unlock()
	}()
	if before != nil {
		select {
		case <-before.done:
		case <-time.After(time.Minute):
		}
	}
	err := u.apply(ctx, run, offer)
	if err == nil || u.agent.stopped.Err() != nil {
		return
	}
	u.mu.Lock()
	replaced := u.busy != run
	u.mu.Unlock()
	if replaced {
		return
	}
	if errors.Is(err, context.DeadlineExceeded) {
		err = fmt.Errorf("Laden und Testen dauerten länger als %.0f Minuten.", prepareLimit.Minutes())
	}
	logs.Warn("Update", "Update auf %s fehlgeschlagen: %v", offer.Version, err)
	u.report(offer.Version, "failed", err.Error())
}

func validOffer(offer *updateOffer, key *string) bool {
	public, err := base64.StdEncoding.DecodeString(tool.Value(key))
	if err != nil || len(public) != ed25519.PublicKeySize {
		return false
	}
	signature, err := base64.StdEncoding.DecodeString(offer.Signature)
	payload := fmt.Sprintf("bastion-agent-update:v1\n%s\n%s\n%s", strings.ToLower(offer.RuntimeIdentifier), offer.Version, strings.ToLower(offer.Sha256))
	return err == nil && ed25519.Verify(public, []byte(payload), signature)
}

func (u *updater) apply(ctx context.Context, run *updateRun, offer updateOffer) error {
	c := u.cfg
	if c.AutoUpdate != nil && !*c.AutoUpdate {
		logs.Info("Update", "Update auf %s verfügbar, eigene Updates sind abgeschaltet", offer.Version)
		return nil
	}
	if !tool.ValidVersion(offer.Version) || tool.CompareVersions(offer.Version, version) <= 0 {
		return nil
	}
	if !strings.EqualFold(offer.RuntimeIdentifier, ownRid()) {
		logs.Debug("Update", "Das Angebot ist für %s, hier läuft %s", offer.RuntimeIdentifier, ownRid())
		return nil
	}
	state := c.loadState()
	if state == nil || !validOffer(&offer, state.UpdatePublicKey) {
		logs.Warn("Update", "Update auf %s abgelehnt: Signatur ungültig oder kein Schlüssel gemerkt", offer.Version)
		return nil
	}
	installed := c.program()
	if filepath.Base(installed) != programName {
		logs.Info("Update", "Update auf %s übersprungen: Der Agent läuft nicht als installiertes Programm", offer.Version)
		return nil
	}
	last := c.lastAttempt(offer.Version)
	if next := last.next(); !offer.Now && time.Now().Before(next) {
		logs.Info("Update", "Update auf %s wurde schon versucht, nächster Versuch frühestens %s", offer.Version, next.Format("02.01. 15:04"))
		return nil
	}
	last.Count++
	last.Version, last.Utc, last.Transfer = offer.Version, time.Now().UTC(), false
	if err := writeJSON(c.updateFile("attempt.json"), last); err != nil {
		return err // Ohne diesen Merker drohte eine Schleife aus Versuchen.
	}

	logs.Info("Update", "Aktualisiere Agent von %s auf %s", version, offer.Version)
	u.report(offer.Version, "downloading", "")
	old := programSize(installed)
	if free := freeSpace(filepath.Dir(installed)); free >= 0 && free < max(old, 4<<20)+offer.SizeBytes+1<<20 {
		return fmt.Errorf("Zu wenig freier Speicher in %s (%.1f MB).", filepath.Dir(installed), float64(free)/(1<<20))
	}
	pack := c.updateFile("package")
	defer os.Remove(pack)
	begun := time.Now()
	if err := download(ctx, c, "/api/agent/update/"+strings.ToLower(offer.RuntimeIdentifier), pack, offer.Sha256); err != nil {
		if !errors.Is(err, errChecksum) {
			// Es lag nicht am Paket, deshalb zählt der Versuch nicht.
			last.Count--
			last.Transfer = true
			_ = writeJSON(c.updateFile("attempt.json"), last)
		}
		return err
	}
	logs.Info("Update", "Paket %s geladen in %.0f Sekunden", offer.Version, time.Since(begun).Seconds())
	staged := installed + ".new"
	defer os.Remove(staged)
	if err := unpackProgram(pack, staged); err != nil {
		return err
	}
	os.Remove(pack)

	u.report(offer.Version, "testing", "")
	if err := tryProgram(ctx, staged, offer.Version); err != nil {
		return err
	}
	logs.Info("Update", "Probeverbindung von %s bestanden, tausche das Programm", offer.Version)
	// Der Neustart risse eine laufende Installation mit.
	hold, stop := context.WithTimeout(ctx, holdLimit)
	release, ok := feature.BeforeUpdate(hold)
	stop()
	if !ok {
		last.Count--
		last.Transfer = true
		_ = writeJSON(c.updateFile("attempt.json"), last)
		return errors.New("Auf dem Gerät läuft noch eine Installation. Das Update folgt später.")
	}
	defer func() {
		if !u.agent.reexec.Load() {
			release()
		}
	}()
	u.report(offer.Version, "installing", "")
	u.mu.Lock()
	run.installing = ctx.Err() == nil
	u.mu.Unlock()
	if !run.installing {
		return ctx.Err()
	}
	previous := previousOf(installed)
	if err := duplicate(installed, previous); err != nil {
		return err
	}
	if err := writeJSON(c.updateFile("probation.json"), probation{version, offer.Version, installed, time.Now().UTC()}); err != nil {
		return err
	}
	if err := startGuard(c, previous); err != nil {
		c.confirmUpdate()
		return err
	}
	if err := os.Rename(staged, installed); err != nil {
		c.confirmUpdate()
		return err
	}
	syncFolder(filepath.Dir(installed))
	logs.Info("Update", "Agent %s installiert, starte neu", offer.Version)
	u.agent.reexec.Store(true)
	u.agent.leave()
	return nil
}

func (c *config) lastAttempt(version string) *attempt {
	if a := readJSON[attempt](c.updateFile("attempt.json")); a != nil && a.Version == version {
		return a
	}
	return &attempt{}
}

// next sagt, wann dieselbe Version wieder an der Reihe ist, damit ein kaputtes Paket keine Schleife auslöst.
func (a *attempt) next() time.Time {
	switch {
	case a.Version == "":
		return time.Time{}
	case a.Transfer:
		return a.Utc.Add(10 * time.Minute)
	case a.Count <= 1:
		return a.Utc.Add(time.Hour)
	case a.Count == 2:
		return a.Utc.Add(6 * time.Hour)
	}
	return a.Utc.Add(24 * time.Hour)
}

func programSize(path string) int64 {
	if info, err := os.Stat(path); err == nil {
		return info.Size()
	}
	return 0
}

// freeSpace liefert -1, wenn das System keine Auskunft gibt.
func freeSpace(dir string) int64 {
	var s unix.Statfs_t
	if unix.Statfs(dir, &s) != nil {
		return -1
	}
	return int64(s.Bavail) * int64(s.Bsize)
}

func previousOf(installed string) string { return installed + "-previous" }

// keepOld darf das bisherige Programm aufheben, bevor es nach einem gelungenen Update verschwindet.
var keepOld = func(previous string) {}

// duplicate legt eine zweite Datei mit demselben Inhalt an, wo es geht als weiteren Namen, der keinen Platz braucht.
func duplicate(from, to string) error {
	os.Remove(to)
	if os.Link(from, to) == nil {
		return nil
	}
	in, err := os.Open(from)
	if err != nil {
		return err
	}
	defer in.Close()
	return writeProgram(in, to)
}

func writeProgram(from io.Reader, to string) error {
	os.Remove(to) // ein laufendes Programm lässt sich nicht überschreiben
	out, err := os.OpenFile(to, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o755)
	if err != nil {
		return err
	}
	_ = out.Chmod(0o755)
	_, err = io.Copy(out, from)
	if err == nil {
		err = out.Sync()
	}
	if closing := out.Close(); err == nil {
		err = closing
	}
	if err != nil {
		os.Remove(to)
	}
	return err
}

func syncFolder(dir string) {
	if f, err := os.Open(dir); err == nil {
		_ = f.Sync()
		f.Close()
	}
}

func unpackProgram(pack, target string) error {
	file, err := os.Open(pack)
	if err != nil {
		return err
	}
	defer file.Close()
	gz, err := gzip.NewReader(file)
	if err != nil {
		return err
	}
	archive := tar.NewReader(gz)
	for {
		entry, err := archive.Next()
		if err == io.EOF {
			return fmt.Errorf("%s fehlt im Paket.", programName)
		}
		if err != nil {
			return err
		}
		if entry.Typeflag == tar.TypeReg && strings.TrimPrefix(entry.Name, "./") == programName {
			return writeProgram(archive, target)
		}
	}
}

// ---- Test der neuen Version neben der laufenden ----

func tryProgram(ctx context.Context, exe, expected string) error {
	text, err := runProgram(ctx, time.Minute, exe, "version")
	if err != nil {
		return fmt.Errorf("Die neue Version startet nicht: %w", err)
	}
	if reported := strings.TrimSpace(text); reported != expected {
		return fmt.Errorf("Das neue Programm meldet Version „%s“ statt %s.", tool.Clip(reported, 50), expected)
	}
	text, err = runProgram(ctx, trialLimit+45*time.Second, exe, "trial-connection")
	if problem := trialResult(text, err); problem != "" {
		return fmt.Errorf("Test neben der laufenden Version nicht bestanden: %s", problem)
	}
	return nil
}

func runProgram(ctx context.Context, limit time.Duration, exe, command string) (string, error) {
	ctx, stop := context.WithTimeout(ctx, limit)
	defer stop()
	return tool.OutputContext(ctx, exe, command)
}

func trialResult(text string, err error) string {
	line := ""
	for _, l := range tool.SplitLines(text) {
		if strings.HasPrefix(l, "trial:") {
			line = strings.TrimSpace(l)
		}
	}
	switch {
	case line == trialOk && err == nil:
		return ""
	case strings.HasPrefix(line, trialError):
		return line[len(trialError):]
	}
	return fmt.Sprintf("Die neue Version ist beim Testen abgestürzt (%v).", err)
}

func trialCommand(c *config) int {
	if err := tryConnection(c); err != nil {
		fmt.Println(trialError + strings.Join(strings.Fields(err.Error()), " "))
		return 1
	}
	fmt.Println(trialOk)
	return 0
}

// tryConnection meldet sich mit den Zugangsdaten des Geräts am Server, ohne den laufenden Agent abzulösen.
func tryConnection(c *config) error {
	state := c.loadState()
	if state == nil {
		return errors.New("Keine Zugangsdaten gefunden.")
	}
	ctx, stop := context.WithTimeout(context.Background(), trialLimit)
	defer stop()
	h, err := dialHub(ctx, c, state, trialPath, func(string, []json.RawMessage) (any, error) { return nil, nil })
	if err != nil {
		if ctx.Err() != nil {
			return errors.New("Der Server hat nicht rechtzeitig geantwortet.")
		}
		return err
	}
	defer h.close()
	var key string
	if err := h.invoke(&key, "Check", version); err != nil {
		return err
	}
	if state.UpdatePublicKey != nil && *state.UpdatePublicKey != key {
		return errors.New("Der Server meldet einen anderen Update-Schlüssel als gemerkt.")
	}
	return nil
}

// ---- Nach dem Start ----

// started räumt Reste auf. Ist diese Version noch auf Probe, muss der Wächter laufen, auch nach einem Neustart des Geräts.
func (u *updater) started() {
	c, installed := u.cfg, u.cfg.program()
	if filepath.Base(installed) != programName {
		return
	}
	os.Remove(installed + ".new")
	p, previous := c.probation(), previousOf(installed)
	if p != nil && p.To != version {
		c.confirmUpdate() // von Hand installiert oder schon zurückgetauscht
		p = nil
	}
	if p == nil {
		if !guardRunning(c) {
			os.Remove(previous)
		}
		return
	}
	if tool.Exists(previous) && !guardRunning(c) {
		if err := startGuard(c, previous); err != nil {
			logs.Warn("Update", "Wächter für das Update nicht gestartet: %v", err)
		}
	}
}

// connected meldet dem Server, wenn der Wächter zurückgetauscht hat.
func (u *updater) connected() {
	file := u.cfg.updateFile("result.json")
	if r := readJSON[updateReport](file); r != nil {
		if u.agent.Invoke(nil, "ReportAgentUpdate", r) == nil {
			os.Remove(file)
		}
	}
}

// delivered läuft nach dem ersten abgelieferten Inventar: Die neue Version hat übernommen, die alte kann weg.
func (u *updater) delivered() {
	c := u.cfg
	p := c.probation()
	if p == nil || p.To != version {
		return
	}
	c.confirmUpdate()
	keepOld(previousOf(p.Installed))
	logs.Info("Update", "Agent %s hat übernommen, %s wird entfernt", p.To, p.From)
	u.report(p.To, "done", "")
	os.Remove(previousOf(p.Installed))
	if c.ProgramCopy != "" {
		if err := duplicateFile(p.Installed, c.ProgramCopy); err != nil {
			logs.Error("Update", "%s nicht aktualisiert, nach einem Neustart des Geräts läuft wieder %s: %v", c.ProgramCopy, p.From, err)
		}
	}
}

// duplicateFile ersetzt eine Kopie des Programms auf einem anderen Laufwerk.
func duplicateFile(from, to string) error {
	in, err := os.Open(from)
	if err != nil {
		return err
	}
	defer in.Close()
	if err := writeProgram(in, to+".new"); err != nil {
		return err
	}
	return os.Rename(to+".new", to)
}

// ---- Wächter ----

func guardRunning(c *config) bool {
	data, err := os.ReadFile(c.updateFile("guard.pid"))
	if err != nil {
		return false
	}
	pid, _ := strconv.Atoi(strings.TrimSpace(string(data)))
	return pid > 1 && isAgentProcess(pid)
}

func startGuard(c *config, previous string) error {
	os.Remove(c.updateFile("guard.pid"))
	if err := detached(c, previous, "guard-update"); err != nil {
		return fmt.Errorf("Der Wächter startet nicht: %w", err)
	}
	for range 60 {
		if guardRunning(c) {
			return nil
		}
		time.Sleep(500 * time.Millisecond)
	}
	return errors.New("Der Wächter für das Update startet nicht.")
}

// detached startet ein Programm, das den Agent überlebt. Der Zwischenschritt „detach“ sorgt dafür, dass kein beendeter Prozess liegen bleibt.
// Ihn macht immer die eigene Programmdatei: Nach dem Wechsel vom .NET-Agent ist der Wächter dessen Programm, und das kennt ihn nicht.
func detached(c *config, exe string, args ...string) error {
	cmd := exec.Command(c.program(), append([]string{"detach", exe}, args...)...)
	cmd.Env = append(os.Environ(), "BASTION_DATA_DIR="+c.dir)
	cmd.Dir = "/"
	return cmd.Run()
}

func detachCommand(args []string) int {
	if len(args) < 2 {
		return 1
	}
	leaveGroup()
	cmd := exec.Command(args[0], args[1:]...)
	cmd.Dir = "/"
	cmd.SysProcAttr = &syscall.SysProcAttr{Setsid: true}
	if err := cmd.Start(); err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	return 0
}

// guardCommand läuft aus der Datei der alten Version.
func guardCommand(c *config) int {
	p := c.probation()
	if p == nil {
		return 0
	}
	leaveGroup()
	if writeFile(c.updateFile("guard.pid"), []byte(strconv.Itoa(os.Getpid())), 0o644) != nil {
		return 1
	}
	begun := time.Now()
	for time.Since(begun) < updateGiveUp {
		time.Sleep(2 * time.Second)
		if now := c.probation(); now == nil || now.To != p.To {
			return 0 // bestätigt
		}
		if time.Since(begun) < patience() {
			continue
		}
		if err := tryConnection(c); err != nil {
			// Auch die alte Version kommt nicht durch, dann liegt es nicht am Update.
			logs.Info("Update", "Server nicht erreichbar, warte weiter: %v", err)
			time.Sleep(time.Minute)
			continue
		}
		if c.probation() == nil {
			return 0
		}
		return rollBack(c, p)
	}
	return 1
}

// patience lässt sich zum Testen verkürzen.
func patience() time.Duration {
	if d, err := time.ParseDuration(os.Getenv("BASTION_UPDATE_PATIENCE")); err == nil {
		return d
	}
	return updatePatience
}

func rollBack(c *config, p *probation) int {
	logs.Warn("Update", "Agent %s meldet sich nicht beim Server, zurück auf %s", p.To, p.From)
	fresh := p.Installed + ".new"
	if err := duplicate(previousOf(p.Installed), fresh); err != nil {
		logs.Error("Update", "Zurücktauschen gescheitert: %v", err)
		return 1
	}
	if err := os.Rename(fresh, p.Installed); err != nil {
		logs.Error("Update", "Zurücktauschen gescheitert: %v", err)
		return 1
	}
	syncFolder(filepath.Dir(p.Installed))
	_ = writeJSON(c.updateFile("result.json"), updateReport{p.To, "rolledback", tool.Ptr(fmt.Sprintf("Version %s hat sich nach dem Wechsel %.0f Minuten lang nicht beim Server gemeldet. %s läuft wieder.", p.To, updatePatience.Minutes(), p.From))})
	c.confirmUpdate()
	// Die Dienstverwaltung startet den Agent von selbst wieder. Hat sie schon aufgegeben, hilft ein Neustart des Dienstes.
	old := otherInstance(c)
	stopProcess(old, 15*time.Second)
	for range 30 {
		time.Sleep(time.Second)
		if pid := otherInstance(c); pid != 0 && pid != old {
			return 0
		}
	}
	if err := installedService(c).restart(); err != nil {
		logs.Error("Update", "Der Dienst startet nicht: %v", err)
		return 1
	}
	return 0
}

// stopProcess beendet einen Prozess, notfalls nach der Wartezeit hart.
func stopProcess(pid int, patience time.Duration) {
	if pid <= 1 {
		return
	}
	_ = syscall.Kill(pid, syscall.SIGTERM)
	for until := time.Now().Add(patience); time.Now().Before(until); time.Sleep(200 * time.Millisecond) {
		if !isAgentProcess(pid) {
			return
		}
	}
	_ = syscall.Kill(pid, syscall.SIGKILL)
	time.Sleep(200 * time.Millisecond)
}
