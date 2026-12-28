//go:build unix

package areas

import (
	"cmp"
	"context"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

// Reiter „Virenscanner“ (ab 0.100.0). Unter Linux steuert Bastion ClamAV, macOS bringt XProtect mit und prüft selbst. Virenscanner anderer
// Hersteller erkennt der Agent am Dienst oder am Programm, was sie gerade tun, wissen nur sie selbst.

type avFact struct {
	Label string `json:"label"`
	Value string `json:"value"`
}

type avProduct struct {
	ID             string     `json:"id"`
	Name           string     `json:"name"`
	Maker          string     `json:"maker,omitempty"`
	Version        string     `json:"version,omitempty"`
	State          string     `json:"state"`
	Realtime       *bool      `json:"realtime,omitempty"`
	Definitions    string     `json:"definitions,omitempty"`
	DefinitionsUtc *time.Time `json:"definitionsUtc,omitempty"`
	Outdated       *bool      `json:"outdated,omitempty"`
	Source         string     `json:"source,omitempty"`
	Why            string     `json:"why,omitempty"`
	Can            []string   `json:"can,omitempty"`
	Facts          []avFact   `json:"facts,omitempty"`
}

type avThreat struct {
	ID       string    `json:"id"`
	Threat   string    `json:"threat"`
	Name     string    `json:"name"`
	Severity int       `json:"severity"`
	FoundUtc time.Time `json:"foundUtc"`
	State    string    `json:"state"`
	Files    []string  `json:"files"`
	By       string    `json:"by,omitempty"`
}

type avScan struct {
	Product    string     `json:"product"`
	Kind       string     `json:"kind"`
	StartedUtc time.Time  `json:"startedUtc"`
	Path       string     `json:"path,omitempty"`
	EndedUtc   *time.Time `json:"endedUtc,omitempty"`
	Result     string     `json:"result,omitempty"`
	Ok         bool       `json:"ok"`
}

type avState struct {
	Products []avProduct `json:"products"`
	Threats  []avThreat  `json:"threats"`
	Searched []string    `json:"searched"`
	Scan     *avScan     `json:"scan,omitempty"`
}

// avVendor ist ein Virenscanner eines anderen Herstellers: Dienste unter Linux, Programme unter macOS.
type avVendor struct {
	id, name, maker string
	services, apps  []string
}

var avVendors = []avVendor{
	{"defender", "Microsoft Defender für Endpunkt", "Microsoft", []string{"mdatp"}, []string{"Microsoft Defender.app", "Microsoft Defender ATP.app"}},
	{"crowdstrike", "CrowdStrike Falcon", "CrowdStrike", []string{"falcon-sensor"}, []string{"Falcon.app"}},
	{"sentinelone", "SentinelOne", "SentinelOne", []string{"sentinelone"}, []string{"SentinelOne/SentinelOne Extensions.app"}},
	{"sophos", "Sophos", "Sophos", []string{"sophos-spl", "sav-protect"}, []string{"Sophos/Sophos Endpoint.app", "Sophos Endpoint.app", "Sophos Home.app"}},
	{"eset", "ESET", "ESET", []string{"eea", "efs", "esets"}, []string{"ESET Endpoint Security.app", "ESET Endpoint Antivirus.app", "ESET Cyber Security.app"}},
	{"kaspersky", "Kaspersky Endpoint Security", "Kaspersky", []string{"kesl", "kesl-supervisor"}, []string{"Kaspersky Endpoint Security.app"}},
	{"bitdefender", "Bitdefender Endpoint Security Tools", "Bitdefender", []string{"bdsec", "bdsec-scan"}, []string{"Endpoint Security for Mac.app", "Bitdefender/Bitdefender Antivirus for Mac.app"}},
	{"trend", "Trend Micro Deep Security", "Trend Micro", []string{"ds_agent"}, []string{"TrendMicroSecurity.app"}},
	{"trellix", "Trellix", "Trellix", []string{"mfetpd"}, []string{"Trellix Endpoint Security for Mac.app"}},
	{"withsecure", "WithSecure", "WithSecure", []string{"fsma2", "f-secure-linuxsecurity-fsma"}, []string{"WithSecure/WithSecure.app"}},
	{"malwarebytes", "Malwarebytes", "Malwarebytes", []string{"mbdaemon"}, []string{"Malwarebytes.app"}},
	{"avast", "Avast", "Gen Digital", []string{"avast"}, []string{"Avast.app"}},
	{"norton", "Norton", "Gen Digital", nil, []string{"Norton 360.app", "Norton.app"}},
}

const (
	avArea = "sys.antivirus"
	// So lange darf eine Prüfung mit ClamAV dauern.
	clamLimit = 24 * time.Hour
	avThreats = 300
)

var avNow = struct {
	sync.Mutex
	scan   *avScan
	cancel context.CancelFunc
}{}

func avFile() string { return filepath.Join(sys.DataDir(), "antivirus-found.json") }

func antivirus(ctx context.Context) (any, error) {
	state := avState{Products: []avProduct{}, Threats: []avThreat{}}
	if sys.Mac {
		state.Products = append(state.Products, macScanners(ctx, "/")...)
		state.Searched = []string{"XProtect: fest in macOS eingebaut", "Programme bekannter Hersteller unter „Programme“"}
	} else {
		units := unitStates(sys.Read(ctx, toolLimit, "systemctl", "list-units", "--type=service", "--all", "--no-legend", "--no-pager", "--plain"))
		clam := clamAv(ctx, units)
		if clam != nil {
			state.Products = append(state.Products, *clam)
		}
		others := linuxScanners(units)
		state.Products = append(others, state.Products...)
		found := "keiner gefunden"
		if len(others) > 0 {
			var names []string
			for _, p := range others {
				names = append(names, p.Name)
			}
			found = strings.Join(names, ", ")
		}
		state.Searched = []string{"ClamAV: " + map[bool]string{true: "installiert", false: "nicht installiert"}[clam != nil], "Dienste bekannter Hersteller: " + found}
	}
	avNow.Lock()
	if avNow.scan != nil && (avNow.scan.EndedUtc == nil || time.Since(*avNow.scan.EndedUtc) < 24*time.Hour) {
		copied := *avNow.scan
		state.Scan = &copied
	}
	avNow.Unlock()
	var kept []avThreat
	if sys.Load(avFile(), &kept) {
		for i := range kept {
			// ClamAV fasst Dateien nicht an. Ob ein Fund noch offen ist, zeigt nur die Datei selbst.
			if len(kept[i].Files) > 0 && !sys.Exists(kept[i].Files[0]) {
				kept[i].State = "removed"
			}
		}
		state.Threats = sys.List(kept)
	}
	return state, nil
}

// unitStates liest „name.service loaded active running …“, Name → läuft.
func unitStates(text string) map[string]bool {
	units := map[string]bool{}
	for _, line := range sys.Lines(text) {
		f := strings.Fields(strings.TrimLeft(line, "● "))
		if len(f) >= 4 && f[1] == "loaded" {
			units[strings.TrimSuffix(f[0], ".service")] = f[2] == "active"
		}
	}
	return units
}

func linuxScanners(units map[string]bool) []avProduct {
	list := []avProduct{}
	for _, v := range avVendors {
		for _, s := range v.services {
			runs, there := units[s]
			if !there {
				continue
			}
			p := avProduct{ID: v.id, Name: v.name, Maker: v.maker, State: "running", Source: "Dienst", Facts: []avFact{{"Dienst", s + " läuft"}, {"Echtzeitschutz", "Nicht bekannt, das zeigt nur die Konsole des Herstellers"}, {"Steuerung aus Bastion", "Keine, das geht nur in der Konsole des Herstellers."}}}
			if !runs {
				p.State, p.Why, p.Facts = "off", "Das Programm ist installiert, sein Dienst läuft aber nicht.", []avFact{{"Dienst", s + " läuft nicht"}}
			}
			list = append(list, p)
			break
		}
	}
	return list
}

var clamVersion = regexp.MustCompile(`ClamAV (\d[\w.\-]*)(?:/(\d+)/(.+))?`)

// clamAv beschreibt ClamAV, nil = nicht installiert.
func clamAv(ctx context.Context, units map[string]bool) *avProduct {
	scan := clamFile("clamscan")
	if scan == "" {
		return nil
	}
	service := func(names ...string) (string, bool, bool) {
		for _, n := range names {
			if runs, there := units[n]; there {
				return n, runs, true
			}
		}
		return "", false, false
	}
	p := &avProduct{ID: "clamav", Name: "ClamAV", Maker: "Cisco Talos", State: "demand", Source: "Programm und Dienst", Can: []string{"scan", "update"}, Realtime: sys.Ptr(false), Why: "ClamAV prüft unter Linux nur, wenn jemand es startet. Das ist auf vielen Servern so gewollt."}
	p.Version, p.Definitions, p.DefinitionsUtc = clamAbout(sys.Read(ctx, toolLimit, scan, "--version"))
	if p.DefinitionsUtc != nil {
		p.Outdated = sys.Ptr(time.Since(*p.DefinitionsUtc) > 7*24*time.Hour)
	}
	if name, runs, there := service("clamav-freshclam", "freshclam"); there {
		p.Facts = append(p.Facts, avFact{"Dienst " + name, map[bool]string{true: "Läuft, holt die Definitionen", false: "Läuft nicht, die Definitionen veralten"}[runs]})
	} else {
		p.Facts = append(p.Facts, avFact{"Definitionen von selbst holen", "Nein, dafür fehlt der Dienst freshclam"})
	}
	if name, runs, there := service("clamav-clamonacc", "clamonacc", "clamd-clamonacc"); there && runs {
		p.State, p.Realtime, p.Why = "active", sys.Ptr(true), ""
		p.Facts = append(p.Facts, avFact{"Echtzeitschutz", "An (" + name + ")"})
	} else {
		p.Facts = append(p.Facts, avFact{"Echtzeitschutz", "Aus (clamonacc läuft nicht)"})
	}
	p.Facts = append(p.Facts, avFact{"Steuerung aus Bastion", "Prüfen und aktualisieren"})
	return p
}

// clamAbout liest „ClamAV 1.4.1/27862/Sun Dec 27 09:12:44 2026“.
func clamAbout(text string) (version, definitions string, at *time.Time) {
	m := clamVersion.FindStringSubmatch(text)
	if m == nil {
		return "", "", nil
	}
	if t, err := time.ParseInLocation("Mon Jan 2 15:04:05 2006", strings.Join(strings.Fields(m[3]), " "), time.Local); err == nil {
		at = sys.Ptr(t.UTC())
	}
	return m[1], m[2], at
}

func clamFile(name string) string {
	return sys.First("/usr/bin/"+name, "/usr/local/bin/"+name, "/opt/homebrew/bin/"+name, "/usr/sbin/"+name)
}

func macScanners(ctx context.Context, root string) []avProduct {
	list := []avProduct{}
	for _, v := range avVendors {
		for _, app := range v.apps {
			path := filepath.Join(root, "Applications", app)
			if !sys.IsDir(path) {
				continue
			}
			info := plist.ReadFile(filepath.Join(path, "Contents", "Info.plist"))
			list = append(list, avProduct{ID: v.id, Name: v.name, Maker: v.maker, Version: info.Text("CFBundleShortVersionString"), State: "running", Source: "Installiertes Programm", Why: "Bastion sieht nur, dass das Programm installiert ist. Ob es gerade schützt, zeigt es selbst.",
				Facts: []avFact{{"Steuerung aus Bastion", "Keine, das geht nur in der Konsole des Herstellers."}}})
			break
		}
	}
	x := avProduct{ID: "xprotect", Name: "XProtect", Maker: "Apple", State: "active", Source: "macOS (fest eingebaut)", Realtime: sys.Ptr(true)}
	// Ab macOS 15 liegt die aktuelle Fassung in einem geschützten Ordner.
	for _, folder := range []string{"var/protected/xprotect/XProtect.bundle", "Library/Apple/System/Library/CoreServices/XProtect.bundle", "System/Library/CoreServices/XProtect.bundle"} {
		file := filepath.Join(root, folder, "Contents", "Info.plist")
		info, err := os.Stat(file)
		if err != nil {
			continue
		}
		x.Definitions = plist.ReadFile(file).Text("CFBundleShortVersionString")
		x.DefinitionsUtc = sys.Ptr(info.ModTime().UTC())
		break
	}
	x.Facts = []avFact{}
	for _, r := range macSecurity(ctx) {
		if title, _ := r["title"].(string); title == "Gatekeeper" || title == "Systemschutz (SIP)" {
			state, _ := r["state"].(string)
			x.Facts = append(x.Facts, avFact{title, state})
		}
	}
	x.Facts = append(x.Facts, avFact{"Steuerung aus Bastion", "Keine, macOS aktualisiert und prüft selbst"})
	return append(list, x)
}

// ---- Aufträge ----

type avOrder struct {
	Kind, Path, Product string
}

var scanLabels = map[string]string{"quick": "Schnellprüfung", "full": "Vollständige Prüfung", "path": "Prüfung eines Ordners", "update": "Aktualisierung der Definitionen"}

func changeAntivirus(ctx context.Context, op string, data []byte, by string) sys.Result {
	order, err := decode[avOrder](data)
	if err != nil {
		return sys.Fail(err.Error())
	}
	if clamFile("clamscan") == "" {
		return sys.Fail("Auf diesem Gerät gibt es keinen Virenscanner, den Bastion steuern kann.")
	}
	switch op {
	case "scan":
		var folders []string
		switch order.Kind {
		case "path":
			path := strings.TrimSpace(order.Path)
			if !filepath.IsAbs(path) || sys.HasControl(path) || slices.Contains(strings.Split(path, "/"), "..") {
				return sys.Fail("Bitte den ganzen Pfad angeben, zum Beispiel „/srv/daten“.")
			}
			if !sys.Exists(path) {
				return sys.Fail("Diesen Ordner oder diese Datei gibt es auf dem Gerät nicht.")
			}
			folders = []string{path}
		case "full":
			folders = []string{"/"}
		default:
			order.Kind = "quick"
			for _, f := range []string{"/home", "/root", "/tmp", "/var/tmp", "/var/www", "/srv", "/opt"} {
				if sys.IsDir(f) {
					folders = append(folders, f)
				}
			}
		}
		return startScan(ctx, order, folders)
	case "update":
		return updateClam(ctx)
	case "cancel":
		avNow.Lock()
		defer avNow.Unlock()
		if avNow.cancel == nil {
			return sys.Fail("Es läuft gerade keine Prüfung, die sich abbrechen lässt.")
		}
		avNow.scan.Result = "Aus Bastion abgebrochen."
		avNow.cancel()
		return sys.Ok("Prüfung abgebrochen.")
	}
	return sys.Fail("Diese Aktion kennt der Agent nicht.")
}

func startScan(ctx context.Context, order avOrder, folders []string) sys.Result {
	avNow.Lock()
	defer avNow.Unlock()
	if avNow.cancel != nil {
		return sys.Fail("Auf dem Gerät läuft schon eine Prüfung, seit " + avNow.scan.StartedUtc.Local().Format("15:04") + " Uhr.")
	}
	run, cancel := context.WithTimeout(context.WithoutCancel(ctx), clamLimit)
	path := ""
	if order.Kind == "path" {
		path = folders[0]
	}
	avNow.scan, avNow.cancel = &avScan{Product: "ClamAV", Kind: order.Kind, Path: path, StartedUtc: time.Now().UTC(), Ok: true}, cancel
	args := append([]string{"--recursive", "--infected", "--no-summary", "--exclude-dir=^/(proc|sys|dev|run)($|/)", "--"}, folders...)
	go func() {
		defer cancel()
		// Mit niedriger Priorität, damit der Server weiterarbeiten kann.
		file, all := clamFile("clamscan"), args
		if nice := sys.First("/usr/bin/nice"); nice != "" {
			file, all = nice, append([]string{"-n", "15", file}, args...)
		}
		code, out, errs := sys.Command{File: file, Args: all}.Split(run)
		found := clamFound(out, time.Now().UTC())
		if len(found) > 0 {
			keepFound(found)
		}
		avNow.Lock()
		defer avNow.Unlock()
		avNow.scan.EndedUtc, avNow.cancel = sys.Ptr(time.Now().UTC()), nil
		if avNow.scan.Result == "" {
			avNow.scan.Result, avNow.scan.Ok = clamEnd(code, len(found), errs)
		}
	}()
	return sys.Ok(scanLabels[order.Kind] + " läuft.")
}

// clamEnd: 0 = nichts gefunden, 1 = Funde, 2 = Fehler, etwa bei einzelnen unlesbaren Dateien.
func clamEnd(code, found int, errs string) (string, bool) {
	switch {
	case found == 1:
		return "Beendet mit 1 Fund. Er steht unter „Funde“.", true
	case found > 1:
		return fmt.Sprintf("Beendet mit %d Funden. Sie stehen unter „Funde“.", found), true
	case code == 0:
		return "Ohne Fund beendet.", true
	case code == 2:
		return "Ohne Fund beendet, einzelne Dateien ließen sich nicht lesen.", true
	}
	return "Die Prüfung ist abgebrochen. " + sys.Short(sys.LastLine(errs), 200), false
}

// clamFound liest Zeilen wie „/tmp/eicar.com: Eicar-Signature FOUND“.
func clamFound(out string, at time.Time) []avThreat {
	list := []avThreat{}
	for _, line := range sys.Lines(out) {
		line, ok := strings.CutSuffix(strings.TrimSpace(line), " FOUND")
		i := strings.LastIndex(line, ": ")
		if !ok || i < 1 {
			continue
		}
		list = append(list, avThreat{ID: strconv.FormatInt(at.Unix(), 36) + "-" + strconv.Itoa(len(list)), Name: line[i+2:], Threat: line[i+2:], FoundUtc: at, State: "open", Files: []string{line[:i]}, By: "eine Prüfung mit ClamAV"})
		if len(list) == avThreats {
			break
		}
	}
	return list
}

// keepFound hebt die Funde über einen Neustart hinweg auf, je Datei nur den neuesten.
func keepFound(found []avThreat) {
	var kept []avThreat
	sys.Load(avFile(), &kept)
	all := append(slices.Clone(found), slices.DeleteFunc(kept, func(k avThreat) bool {
		return slices.ContainsFunc(found, func(f avThreat) bool { return f.Files[0] == cmp.Or(k.Files...) })
	})...)
	_ = sys.Save(avFile(), all[:min(len(all), avThreats)])
}

func updateClam(ctx context.Context) sys.Result {
	units := unitStates(sys.Read(ctx, toolLimit, "systemctl", "list-units", "--type=service", "--all", "--no-legend", "--no-pager", "--plain"))
	for _, name := range []string{"clamav-freshclam", "freshclam"} {
		if units[name] {
			// Der Dienst hält die Dateien gesperrt. Auf dieses Signal hin sucht er sofort.
			if code, out := sys.Run(ctx, toolLimit, "systemctl", "kill", "--signal=SIGUSR1", name); code != 0 {
				return sys.Fail("Der Dienst freshclam hat nicht reagiert: " + sys.LastLine(out))
			}
			return sys.Ok("freshclam sucht jetzt nach neuen Definitionen. Das dauert meist wenige Minuten.")
		}
	}
	file := clamFile("freshclam")
	if file == "" {
		return sys.Fail("Das Programm freshclam fehlt auf dem Gerät, darüber holt ClamAV seine Definitionen.")
	}
	if code, out := sys.Run(ctx, 3*time.Minute, file, "--stdout"); code != 0 {
		return sys.Fail("freshclam konnte die Definitionen nicht holen: " + sys.LastLine(out))
	}
	return sys.Ok("Definitionen aktualisiert.")
}
