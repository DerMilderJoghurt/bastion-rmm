//go:build unix

package pkgs

import (
	"bytes"
	"context"
	"encoding/json"
	"encoding/xml"
	"errors"
	"fmt"
	"io"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/fetch"
	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

// Weitere Updates auf dem Mac: macOS über softwareupdate, Apps ohne Homebrew im Vergleich mit dessen Katalog und Apps mit
// eigenem Updater (Sparkle). Microsoft-Programme laufen über mau.go. Der App Store ist nicht dabei.

const (
	catalogUrl = "https://formulae.brew.sh/api/cask.json"
	maxCatalog = 60 << 20
	maxFeed    = 2 << 20
	maxFeeds   = 60
)

// ---------- macOS ----------

type systemUpdate struct {
	label, title, version string
	restart               bool
}

var (
	labelLine = regexp.MustCompile(`^\*\s*(?:Label:\s*)?(.+)$`)
	fieldName = regexp.MustCompile(`(?:^|, )([A-Z][A-Za-z]+): `)
	noLabel   = regexp.MustCompile(`[^A-Za-z0-9.+_-]+`)
)

// „softwareupdate --list“: je Update eine Zeile „* Label: …“ und darunter „Title: …, Version: …, Size: …, Recommended: YES, Action: restart,“.
func parseSoftwareUpdate(output string) []systemUpdate {
	var list []systemUpdate
	label := ""
	for _, line := range sys.Lines(output) {
		line = strings.TrimSpace(line)
		if m := labelLine.FindStringSubmatch(line); m != nil {
			label = strings.TrimSpace(m[1])
			continue
		}
		if label == "" || !strings.HasPrefix(line, "Title:") {
			continue
		}
		fields := map[string]string{}
		found := fieldName.FindAllStringSubmatchIndex(line, -1)
		for i, m := range found {
			end := len(line)
			if i+1 < len(found) {
				end = found[i+1][0]
			}
			fields[line[m[2]:m[3]]] = strings.TrimSpace(strings.TrimSuffix(line[m[1]:end], ","))
		}
		action := fields["Action"]
		list = append(list, systemUpdate{label, or(fields["Title"], label), fields["Version"], action == "restart" || action == "shut down"})
		label = ""
	}
	return list
}

func systemId(label string) string {
	return "macos:" + strings.Trim(noLabel.ReplaceAllString(label, "-"), "-")
}

func systemUpdates(ctx context.Context) ([]systemUpdate, error) {
	code, out := sys.Run(ctx, 10*time.Minute, "/usr/sbin/softwareupdate", "--list")
	if code != 0 {
		return nil, fmt.Errorf("softwareupdate meldet %d.", code)
	}
	return parseSoftwareUpdate(out), nil
}

func (u systemUpdate) extra() Extra {
	x := Extra{Id: systemId(u.label), Name: u.title, Source: "macos", Available: sys.Str(u.version), RebootRequired: u.restart}
	if u.restart {
		x.Note = sys.Ptr("Dieses Update braucht das Kennwort des Benutzers und einen Neustart. Bitte am Mac unter Systemeinstellungen, Allgemein, Softwareupdate installieren.")
	} else {
		x.Action = sys.Ptr("install")
	}
	return x
}

func installSystem(ctx context.Context, id string, log *sys.Output) error {
	// Frisch suchen: Die Bezeichnung kommt von macOS und nicht aus dem Auftrag.
	list, err := systemUpdates(ctx)
	if err != nil {
		return err
	}
	i := slices.IndexFunc(list, func(u systemUpdate) bool { return systemId(u.label) == id })
	if i < 0 {
		return errors.New("macOS bietet dieses Update nicht mehr an.")
	}
	if list[i].restart {
		return errors.New("Dieses Update geht nur am Mac selbst, es braucht das Kennwort und einen Neustart.")
	}
	label := list[i].label
	if code, _ := (sys.Command{File: "/usr/sbin/softwareupdate", Args: []string{"--install", label}, Timeout: time.Hour}).Stream(ctx, log.Add); code != 0 {
		return fmt.Errorf("softwareupdate meldet %d.", code)
	}
	list, err = systemUpdates(ctx)
	if err == nil && slices.ContainsFunc(list, func(u systemUpdate) bool { return u.label == label }) {
		return errors.New("macOS bietet das Update weiter an, es wurde nicht eingespielt.")
	}
	return err
}

// ---------- Installierte Apps ----------

type macApp struct {
	path, name, bundle, version, build, feed string
	store                                    bool // aus dem App Store, der aktualisiert sie selbst
	cask, software                           string
}

func macApps() []macApp {
	var list []macApp
	for _, s := range macSoftware() {
		if s.Location == nil || !isApp(*s.Location) {
			continue
		}
		info := plist.ReadFile(filepath.Join(*s.Location, "Contents", "Info.plist"))
		a := macApp{path: *s.Location, name: s.Name, bundle: info.Text("CFBundleIdentifier"), version: info.Text("CFBundleShortVersionString"), build: info.Text("CFBundleVersion"),
			feed: info.Text("SUFeedURL"), store: sys.IsFile(filepath.Join(*s.Location, "Contents", "_MASReceipt", "receipt")), software: s.Id}
		if token, ok := strings.CutPrefix(s.Id, "cask|"); ok {
			a.cask = token
		}
		if !strings.HasPrefix(a.bundle, "com.apple.") {
			list = append(list, a)
		}
	}
	return list
}

// ---------- Katalog von Homebrew ----------

// catalogApp ist, was der Vergleich braucht: Dateiname der App, Kennungen und ob ein Installationspaket nötig ist.
type catalogApp struct {
	token, version, file string
	bundles              map[string]bool // in Kleinbuchstaben
	simple               bool
}

func parseCatalog(data []byte) ([]catalogApp, error) {
	var casks []*struct {
		Token      string
		Version    *string
		Deprecated bool
		Disabled   bool
		Artifacts  []map[string]json.RawMessage
	}
	if err := sys.Unmarshal(data, &casks); err != nil {
		return nil, err
	}
	var list []catalogApp
	for _, c := range casks {
		// Nebenlinien wie firefox@beta und Einträge ohne feste Version taugen nicht zum Vergleich.
		if c == nil || c.Deprecated || c.Disabled || strings.Contains(c.Token, "@") || !ValidName(c.Token) || c.Version == nil || *c.Version == "latest" {
			continue
		}
		version, _, _ := strings.Cut(*c.Version, ",")
		a := catalogApp{token: c.Token, version: version, bundles: map[string]bool{}, simple: true}
		files := map[string]bool{}
		for _, artifact := range c.Artifacts {
			for kind, value := range artifact {
				var items []json.RawMessage
				_ = sys.Unmarshal(value, &items)
				switch kind {
				case "app":
					for _, item := range items {
						var file string
						if sys.Unmarshal(item, &file) == nil && file != "" {
							if file = filepath.Base(file); a.file == "" {
								a.file = file
							}
							files[strings.ToLower(file)] = true
						}
					}
				case "pkg", "installer", "preflight", "postflight", "suite":
					a.simple = false
				case "uninstall":
					for _, item := range items {
						var entry map[string]json.RawMessage
						if sys.Unmarshal(item, &entry) == nil {
							for _, id := range stringsOf(entry["quit"]) {
								a.bundles[strings.ToLower(id)] = true
							}
						}
					}
				}
			}
		}
		if len(files) == 1 {
			list = append(list, a)
		}
	}
	return list, nil
}

func stringsOf(raw json.RawMessage) []string {
	var one string
	if sys.Unmarshal(raw, &one) == nil && one != "" {
		return []string{one}
	}
	var items []json.RawMessage
	_ = sys.Unmarshal(raw, &items)
	var list []string
	for _, item := range items {
		var s string
		if sys.Unmarshal(item, &s) == nil {
			list = append(list, s)
		}
	}
	return list
}

var catalogKept struct {
	sync.Mutex
	apps map[string][]catalogApp
	at   time.Time
}

// catalog liefert die Einträge nach Dateiname in Kleinbuchstaben.
func catalog(ctx context.Context) (map[string][]catalogApp, error) {
	catalogKept.Lock()
	defer catalogKept.Unlock()
	if catalogKept.apps != nil && time.Since(catalogKept.at) < 20*time.Hour {
		return catalogKept.apps, nil
	}
	data, err := fetch.Get(ctx, catalogUrl, maxCatalog, 5*time.Minute)
	if err == nil {
		var list []catalogApp
		if list, err = parseCatalog(data); err == nil {
			catalogKept.apps, catalogKept.at = byFile(list), time.Now()
			return catalogKept.apps, nil
		}
	}
	return nil, fmt.Errorf("Der Katalog von Homebrew ist nicht erreichbar: %w", err)
}

func byFile(list []catalogApp) map[string][]catalogApp {
	found := map[string][]catalogApp{}
	for _, a := range list {
		key := strings.ToLower(a.file)
		found[key] = append(found[key], a)
	}
	return found
}

// match ist der passende Eintrag zu einer App ohne Homebrew; nil bei keinem oder mehreren Treffern und wenn die Kennung nicht passt.
func match(a macApp, files map[string][]catalogApp) *catalogApp {
	var hit *catalogApp
	for _, c := range files[strings.ToLower(filepath.Base(a.path))] {
		if len(c.bundles) == 0 || a.bundle != "" && c.bundles[strings.ToLower(a.bundle)] {
			if hit != nil {
				return nil
			}
			hit = &c
		}
	}
	return hit
}

func outdated(a macApp, entry *catalogApp) bool {
	return newer(entry.version, a.version) && entry.version != a.build
}

// ---------- Versionen ----------

// looseParts liest nur reine Zahlenversionen, ein „v“ davor ist erlaubt. „1.2b3“ ergibt nil, ein falscher Treffer wäre
// schlimmer als keiner.
func looseParts(version string) []int64 {
	text, _, _ := strings.Cut(strings.TrimLeft(strings.TrimSpace(version), "vV"), " ")
	if text == "" {
		return nil
	}
	var list []int64
	for _, part := range regexp.MustCompile(`[._-]`).Split(text, -1) {
		n, err := strconv.ParseInt(part, 10, 64)
		if err != nil || part[0] == '+' {
			return nil
		}
		list = append(list, n)
	}
	return list
}

// newer: candidate ist sicher neuer. Lässt sich eine der beiden nicht lesen, gilt sie nicht als neuer.
func newer(candidate, installed string) bool {
	a, b := looseParts(candidate), looseParts(installed)
	if a == nil || b == nil {
		return false
	}
	for i := range max(len(a), len(b)) {
		var x, y int64
		if i < len(a) {
			x = a[i]
		}
		if i < len(b) {
			y = b[i]
		}
		if x != y {
			return x > y
		}
	}
	return false
}

// bothReadable: Beide lassen sich lesen, also ließe sich auch „aktuell“ sicher sagen.
func bothReadable(a, b string) bool { return looseParts(a) != nil && looseParts(b) != nil }

// ---------- Sparkle ----------

// parseAppcast nennt die neueste Version aus der Update-Liste einer App; Vorabversionen (eigener Kanal) und solche für
// neueres macOS zählen nicht.
func parseAppcast(data []byte, macos string) (build, shown string, err error) {
	const sparkle = "http://www.andymatuschak.org/xml-namespaces/sparkle"
	type item struct {
		Channel   string `xml:"http://www.andymatuschak.org/xml-namespaces/sparkle channel"`
		Minimum   string `xml:"http://www.andymatuschak.org/xml-namespaces/sparkle minimumSystemVersion"`
		Version   string `xml:"http://www.andymatuschak.org/xml-namespaces/sparkle version"`
		Short     string `xml:"http://www.andymatuschak.org/xml-namespaces/sparkle shortVersionString"`
		Enclosure struct {
			Attrs []xml.Attr `xml:",any,attr"`
		} `xml:"enclosure"`
	}
	dec := xml.NewDecoder(bytes.NewReader(data))
	for range 100_000 {
		token, err := dec.Token()
		if err != nil {
			if errors.Is(err, io.EOF) {
				return build, shown, nil
			}
			return "", "", err
		}
		start, ok := token.(xml.StartElement)
		if !ok || start.Name.Local != "item" {
			continue
		}
		var i item
		if err := dec.DecodeElement(&i, &start); err != nil {
			return "", "", err
		}
		attr := func(name string) string {
			for _, a := range i.Enclosure.Attrs {
				if a.Name.Space == sparkle && a.Name.Local == name {
					return a.Value
				}
			}
			return ""
		}
		if strings.TrimSpace(i.Channel) != "" || newer(i.Minimum, macos) {
			continue
		}
		if system := attr("os"); system != "" && system != "macos" {
			continue
		}
		b := strings.TrimSpace(or(i.Version, attr("version")))
		if b == "" {
			continue
		}
		if build == "" || newer(b, build) {
			build, shown = b, or(strings.TrimSpace(or(i.Short, attr("shortVersionString"))), b)
		}
	}
	return build, shown, nil
}

// MacVersion ist die Version von macOS, etwa 15.2.
func MacVersion() string {
	return plist.ReadFile("/System/Library/CoreServices/SystemVersion.plist").Text("ProductVersion")
}

// appUpdates sucht neuere Fassungen der Apps ohne Homebrew. compared bekommt die Kennungen aller Apps, deren neueste
// Version bekannt ist, auch der aktuellen.
func appUpdates(ctx context.Context, brewOutdated map[string]bool, notes *[]string, compared map[string]bool) []Extra {
	recoverApps(holding(), "/Applications")
	var list []Extra
	files, err := catalog(ctx)
	if err != nil {
		*notes = append(*notes, err.Error())
	}
	brew := BrewPath() != ""
	var feeds []macApp
	for _, a := range macApps() {
		// App-Store-Apps meldet der App Store, was Homebrew schon als veraltet kennt, steht dort.
		if a.store || a.cask != "" && brewOutdated[a.cask] {
			continue
		}
		// Word, Teams und Co. meldet Microsoft AutoUpdate. Edge gehört nicht dazu und wird wie jede andere App verglichen.
		if mauCovers(a.name) {
			compared[a.software] = true
			continue
		}
		if a.cask == "" && files != nil {
			if entry := match(a, files); entry != nil {
				if bothReadable(entry.version, a.version) {
					compared[a.software] = true
				}
				if outdated(a, entry) {
					x := Extra{Id: "adopt:" + entry.token, Name: a.name, Source: "brewadopt", Version: sys.Str(a.version), Available: &entry.version, App: &a.software}
					switch {
					case !brew:
						x.Note = sys.Ptr("Mit Homebrew ließe sich diese App über Bastion aktualisieren, es ist hier aber nicht installiert.")
					case !entry.simple:
						x.Note = sys.Ptr("Diese App bringt ein eigenes Installationsprogramm mit und lässt sich nicht übernehmen.")
					default:
						x.Action = sys.Ptr("adopt")
					}
					list = append(list, x)
				}
				continue
			}
		}
		if a.feed != "" && len(feeds) < maxFeeds {
			feeds = append(feeds, a)
		}
	}
	macos := MacVersion()
	found := make([]*Extra, len(feeds))
	var mu sync.Mutex
	var all sync.WaitGroup
	slots := make(chan struct{}, 4)
	for i, a := range feeds {
		all.Go(func() {
			slots <- struct{}{}
			defer func() { <-slots }()
			// Eine einzelne App mit kaputter oder unerlaubter Adresse ist kein Fehler des Suchlaufs.
			data, err := fetch.Get(ctx, a.feed, maxFeed, 15*time.Second)
			if err != nil {
				return
			}
			build, shown, err := parseAppcast(data, macos)
			if err != nil || build == "" {
				return
			}
			if bothReadable(build, a.build) {
				mu.Lock()
				compared[a.software] = true
				mu.Unlock()
			}
			if newer(build, a.build) {
				found[i] = &Extra{Id: "sparkle:" + a.bundle, Name: a.name, Source: "sparkle", Version: sys.Str(or(a.version, a.build)), Available: &shown,
					Note: sys.Ptr("Die App aktualisiert sich selbst, sobald sie am Mac geöffnet wird."), App: &a.software}
			}
		})
	}
	all.Wait()
	for _, x := range found {
		if x != nil {
			list = append(list, *x)
		}
	}
	return list
}

// adoptApp übernimmt eine App in Homebrew. --adopt lehnt eine ältere Version ab, deshalb ersetzt Homebrew das Programm
// (--force). Einstellungen und Daten liegen außerhalb des Programms und bleiben.
func adoptApp(ctx context.Context, token string, log *sys.Output, quit quitMode) error {
	recoverApps(holding(), "/Applications")
	if !ValidName(token) {
		return errors.New("Ungültiger Paketname.")
	}
	log.Line("Der Katalog von Homebrew wird geprüft …")
	files, err := catalog(ctx)
	if err != nil {
		return err
	}
	var a macApp
	var entry *catalogApp
	for _, candidate := range macApps() {
		if candidate.cask == "" && !candidate.store {
			if hit := match(candidate, files); hit != nil && hit.token == token {
				a, entry = candidate, hit
				break
			}
		}
	}
	if entry == nil || !entry.simple {
		return errors.New("Diese App ist nicht mehr da oder lässt sich nicht übernehmen.")
	}
	if !outdated(a, entry) {
		return errors.New("Diese App ist inzwischen aktuell.")
	}
	if filepath.Dir(a.path) != "/Applications" {
		return fmt.Errorf("%s liegt nicht direkt im Ordner „Programme“. Homebrew würde eine zweite App daneben anlegen.", a.name)
	}
	log.Line(fmt.Sprintf("%s %s wird durch Version %s ersetzt.", a.name, a.version, entry.version))
	if quit == quitLeave && isRunning(ctx, a.path) {
		return fmt.Errorf("%s ist gerade geöffnet. Bitte erst schließen oder „Beenden, aktualisieren, starten“ wählen.", a.name)
	}
	// Erst laden, dann beenden: So ist die App nur kurz zu, und ohne Verbindung bleibt sie offen.
	code, out, err := streamBrew(ctx, log, "fetch", "--cask", token)
	if err != nil {
		return err
	}
	if code != 0 {
		return fmt.Errorf("brew meldet %d: %s", code, sys.LastLine(out))
	}
	return withQuit(ctx, a.name, macControl(a.path), quit, func() error {
		// Ein Dienst oder ein anderer Benutzer kann die App noch offen halten.
		if quit != quitLeave && isRunning(ctx, a.path) {
			return fmt.Errorf("%s läuft noch im Hintergrund. Es wurde nichts geändert.", a.name)
		}
		// Homebrew findet den Platz leer vor und muss die alte App nicht selbst löschen, dafür fehlte ihm oft das Recht.
		return SwapApp(a.path, func() error {
			code, out, err := streamBrew(ctx, log, "install", "--cask", "--force", token)
			if err != nil {
				return err
			}
			if code == 0 {
				return nil
			}
			if text := explainMac(out); text != "" {
				return errors.New(text)
			}
			return fmt.Errorf("brew meldet %d: %s", code, sys.LastLine(out))
		}, log.Line)
	}, log.Line)
}

func isRunning(ctx context.Context, bundle string) bool {
	_, out := sys.Run(ctx, 15*time.Second, "/bin/ps", "-axo", "comm=")
	return slices.ContainsFunc(sys.Lines(out), func(l string) bool { return strings.HasPrefix(l, bundle+"/") })
}

// ---------- Verlauf ----------

const macHistory = "/Library/Receipts/InstallHistory.plist"

// parseMacHistory liest System-Updates aus InstallHistory.plist. Programme aus dem App Store und fremde Pakete zählen nicht.
func parseMacHistory(data []byte) []Update {
	entries, _ := plist.Parse(data).([]any)
	var list []Update
	for _, e := range entries {
		d, _ := e.(plist.Dict)
		switch d.Text("processName") {
		case "softwareupdated", "macOS Installer", "softwareupdate":
		default:
			continue
		}
		name, version := d.Text("displayName"), d.Text("displayVersion")
		var at time.Time
		switch v := d["date"].(type) {
		case time.Time:
			at = v
		case string:
			at, _ = time.Parse(time.RFC3339, v)
		}
		if name == "" || at.IsZero() {
			continue
		}
		title := name
		if version != "" && !strings.Contains(name, version) {
			title += " " + version
		}
		list = append(list, Update{Id: title, Title: title, Category: sys.Ptr("Update"), Status: "installed", Date: sys.Ptr(at.UTC())})
	}
	return newest(list, 200)
}
