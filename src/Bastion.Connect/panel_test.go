package main

import (
	"bufio"
	"encoding/json"
	"errors"
	"fmt"
	"image/png"
	"net"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"testing"
	"time"
)

type fakeHost struct {
	copied, launched string
	raised           bool
	brands           int
	told             []string
	files            []string
	picture          []byte
	posts            chan func()
}

func (h *fakeHost) invalidate()                         {}
func (h *fakeHost) post(f func())                       { h.posts <- f }
func (h *fakeHost) copyText(s string) bool              { h.copied = s; return true }
func (h *fakeHost) pasteText(f func(string))            { f(h.copied) }
func (h *fakeHost) launch(tool string) error            { h.launched = tool; return nil }
func (h *fakeHost) reveal(path string) error            { h.launched = path; return nil }
func (h *fakeHost) saveLook(bool, bool)                 {}
func (h *fakeHost) active() (bool, bool)                { return true, true }
func (h *fakeHost) raise()                              { h.raised = true }
func (h *fakeHost) hide()                               { h.raised = false }
func (h *fakeHost) branded()                            { h.brands++ }
func (h *fakeHost) notify(title, text string)           { h.told = append(h.told, text) }
func (h *fakeHost) pickFiles(f func([]string))          { f(h.files) }
func (h *fakeHost) pasteFiles(f func([]string, []byte)) { f(h.files, h.picture) }

const sampleState = `{"quit":false,"program":"x","sections":["device","hardware","software","search","tools","updates","remote","vpn"],"canInstall":true,"company":"Beispiel GmbH","color":"","version":"0.53.0",
"host":"PC-01","online":true,"inventory":"2026-01-05T08:10:00Z","updates":{"scanned":"2026-01-05T07:00:00Z","pending":2,"job":null,"progress":0,"error":null,"reboot":true},
"remote":[{"id":"a","user":"techniker","since":"2026-01-05T09:12:00Z"}]}`

const sampleDevice = `{"os":"Windows 11 Pro","osVersion":"10.0.26200","architecture":"x64","cpu":"13th Gen Intel(R) Core(TM) i7-1365U","memory":34359738368,"publicIp":"203.0.113.20","account":"BEISPIEL\\erika",
"details":{"manufacturer":"Beispiel","model":"Notebook 14 G5","serialNumber":"SN-0001","domain":"beispiel.local","osBuild":"26200","osDisplayVersion":"25H2","bootTimeUtc":"2026-01-05T06:55:00Z"},
"hardware":{"firmware":{"cpu":"","logicalCores":12,"physicalCores":10,"biosVendor":"Beispiel","biosVersion":"1.18","biosDate":"2025-10-01","boardVendor":"Beispiel","boardModel":"X14-MB","boardSerial":"MB-1"},
"adapters":[{"name":"Ethernet","description":"Intel(R) Ethernet Connection I219-LM","type":"ethernet","up":true,"primary":true,"mac":"02:00:00:12:34:56","addresses":["fe80::1","192.0.2.25"],"gateways":["192.0.2.1"],"dns":["192.0.2.10","192.0.2.11"]},
{"name":"WLAN","description":"Wi-Fi 6E AX211","type":"wireless","up":false,"addresses":[],"gateways":[],"dns":[]}],
"memory":[{"slot":"DIMM A","type":"DDR5","manufacturer":"Beispiel","capacityBytes":17179869184,"speedMhz":5600},{"slot":"DIMM B","type":"DDR5","manufacturer":"Beispiel","capacityBytes":17179869184,"speedMhz":5600}],
"gpus":[{"name":"Intel(R) Iris(R) Xe Graphics","memoryBytes":134217728}]},
"drives":[{"name":"C:","label":"Windows","totalBytes":1022411550720,"freeBytes":857325404160},{"name":"D:","label":"Daten","totalBytes":2000398934016,"freeBytes":240047872081},{"name":"","kind":"efi","totalBytes":104857600,"freeBytes":70000000}]}`

func samplePanel(t *testing.T) (*Panel, *fakeHost) {
	t.Setenv("XDG_CONFIG_HOME", t.TempDir()) // die gemerkte Reihenfolge der Dateisuche
	h := &fakeHost{posts: make(chan func(), 100)}
	p := newPanel(h, &agentClient{dial: func() (net.Conn, error) { return nil, errors.New("aus") }})
	p.mac, p.linux, p.tools = false, false, toolGroups
	p.state, p.alive, p.device = &AgentState{}, true, &DeviceInfo{}
	if err := json.Unmarshal([]byte(sampleState), p.state); err != nil {
		t.Fatal(err)
	}
	if err := json.Unmarshal([]byte(sampleDevice), p.device); err != nil {
		t.Fatal(err)
	}
	for i, n := range []string{"7-Zip 25.01 (x64)", "Beispiel Warenwirtschaft", "Git", "Microsoft Edge", "Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.44.35211", "Mozilla Firefox (x64 de)", "Notepad++ (64-bit x64)", "PuTTY release 0.83 (64-bit)", "VLC media player"} {
		p.apps = append(p.apps, Program{n, fmt.Sprintf("%d.4.%d", i+1, i*7), "Beispiel-Hersteller", []string{"msi", "exe"}[i%2]})
	}
	for i := range 300 {
		p.apps = append(p.apps, Program{fmt.Sprintf("Weiteres Programm %03d", i), "1.0", "Beispiel", "exe"})
	}
	d := time.Date(2026, 1, 4, 18, 30, 0, 0, time.UTC)
	p.updates = &UpdateLists{Source: "Windows Update", Pending: []Update{{Title: "2026-01 Kumulatives Update für Windows 11 Version 25H2 für x64-basierte Systeme (KB5070001)", Status: "downloaded"}, {Title: "Windows-Tool zum Entfernen bösartiger Software x64 (KB890830)", Status: "available"}},
		History: []Update{{Title: "Security Intelligence-Update für Microsoft Defender Antivirus (KB2267602)", Status: "installed", Date: &d}, {Title: "2025-12 .NET 10.0.1 Update (KB5069000)", Status: "failed", Date: &d}, {Title: "2025-12 Kumulatives Update (KB5068999)", Status: "pending", Date: &d}}}
	p.vpns = someVPNs(2)
	return p, h
}

func (p *Panel) clickOn(t *testing.T, id string) {
	t.Helper()
	i := slices.IndexFunc(p.hits, func(h hit) bool { return h.id == id })
	if i < 0 {
		t.Fatal("nicht anklickbar: ", id)
	}
	c := p.hits[i].r.Min.Add(p.hits[i].r.Size().Div(2))
	p.moved(c.X, c.Y)
	p.pressed(c.X, c.Y)
	p.released(c.X, c.Y)
	p.render(1000, 700, 1)
}

// Mit BASTION_UI_OUT=<Ordner> entstehen Bilder aller Bereiche.
func TestPanelShowsEverySection(t *testing.T) {
	out := os.Getenv("BASTION_UI_OUT")
	p, _ := samplePanel(t)
	for _, light := range []bool{false, true} {
		for _, company := range []string{"", "#7a1fa2"} {
			p.light, p.english, p.state.Color = light, light, company
			p.look = look(light, company)
			for _, s := range p.sections() {
				p.section = s
				for _, scale := range []float64{1, 1.5} {
					w, h := int(1000*scale), int(700*scale)
					img := p.render(w, h, scale)
					if img.Rect.Dx() != w || img.Rect.Dy() != h {
						t.Fatal("falsche Größe")
					}
					for _, x := range p.hits {
						if !x.r.In(img.Rect) || x.act == nil {
							t.Fatal(s, x.id, x.r)
						}
					}
					if out != "" && scale == 1.5 {
						f, _ := os.Create(filepath.Join(out, fmt.Sprintf("panel-%s-%v%s.png", s, map[bool]string{false: "dunkel", true: "hell"}[light], strings.TrimPrefix(company, "#"))))
						_ = png.Encode(f, img)
						f.Close()
					}
				}
			}
		}
	}
	p.render(int(panelMinW), int(panelMinH), 1) // kleinste Größe
	p.render(1, 1, 1)                           // beim Verkleinern in die Taskleiste
}

func TestPanelActions(t *testing.T) {
	p, h := samplePanel(t)
	p.render(1000, 700, 1)
	p.clickOn(t, "net-0")
	if h.copied != "192.0.2.25" {
		t.Fatal(h.copied)
	}
	p.clickOn(t, "nav-tools")
	p.clickOn(t, "tool-Taskmanager")
	if p.section != "tools" || h.launched != "Taskmanager" {
		t.Fatal(p.section, h.launched)
	}
	p.clickOn(t, "nav-software")
	p.wheel(-50)
	p.render(1000, 700, 1)
	if p.scroll["software"] != 1000 {
		t.Fatal("nicht gescrollt", p.scroll)
	}
	p.focusSearch()
	for _, r := range "firefox" {
		p.typed(r)
	}
	p.render(1000, 700, 1)
	if p.scroll["software"] != 0 || p.content > p.view {
		t.Fatal("Suche kürzt die Liste nicht", p.content)
	}
	p.backspace()
	if p.search["software"] != "firefo" {
		t.Fatal(p.search)
	}
	// Installieren braucht einen zweiten Klick und die Erlaubnis.
	p.clickOn(t, "nav-updates")
	p.clickOn(t, "install")
	if !p.confirm || !slices.ContainsFunc(p.hits, func(h hit) bool { return h.id == "install-now" }) {
		t.Fatal("keine Rückfrage")
	}
	p.state.CanInstall = false
	p.render(1000, 700, 1)
	if slices.ContainsFunc(p.hits, func(h hit) bool { return strings.HasPrefix(h.id, "install") }) {
		t.Fatal("Installieren ohne Erlaubnis angeboten")
	}
	p.next(1)
	p.render(1000, 700, 1)
	if p.tab == "" {
		t.Fatal("Tabulator wählt nichts aus")
	}
}

func TestPanelOnMac(t *testing.T) {
	p, h := samplePanel(t)
	p.mac, p.linux, p.tools = true, false, macToolGroups
	p.state.Sections = []string{"device", "hardware", "software", "tools", "updates"}
	p.updates.Pending = nil
	for _, s := range p.sections() {
		p.section = s
		img := p.render(1500, 1050, 1.5)
		if out := os.Getenv("BASTION_UI_OUT"); out != "" {
			f, _ := os.Create(filepath.Join(out, "mac-"+s+".png"))
			_ = png.Encode(f, img)
			f.Close()
		}
	}
	p.section = "tools"
	p.render(1000, 700, 1)
	p.clickOn(t, "tool-Aktivitätsanzeige")
	if h.launched != "Aktivitätsanzeige" {
		t.Fatal(h.launched)
	}
	p.clickOn(t, "nav-updates")
	if slices.ContainsFunc(p.hits, func(h hit) bool { return strings.HasPrefix(h.id, "install") || h.id == "scan" }) {
		t.Fatal("Installieren gibt es am Mac nicht")
	}
	p.clickOn(t, "mac-updates")
	if h.launched != "Softwareupdate" {
		t.Fatal(h.launched)
	}
	sections := len(p.sections())
	m := agentMenu(p, nil)
	if len(m) != 4+sections || m[2].ID != menuInventory || m[0].Label != "Beispiel GmbH" || m[1].ID != menuShow {
		t.Fatal(m)
	}
	for i, s := range p.sections() {
		if sectionOf(m[4+i].ID) != s {
			t.Fatal(s, m[4+i])
		}
	}
	if m := agentMenu(p, someVPNs(1)); len(m) != 6+sections || m[4+sections].ID != 0 {
		t.Fatal(m)
	}
}

func TestMenuJumpsToTheSection(t *testing.T) {
	p, h := samplePanel(t)
	p.open("tools")
	menuClick(menuSection+1, newWatcher(nil, nil), p.jump, nil)
	if p.section != "hardware" || !h.raised {
		t.Fatal(p.section, h.raised)
	}
	p.state.Sections = []string{"device"} // inzwischen ausgeschaltet
	if p.jump("tools"); p.section == "tools" {
		t.Fatal("ausgeschalteter Bereich")
	}
	if sectionOf(menuShow) != "" || sectionOf(menuVPN) != "" || sectionOf(menuSection+len(menuSections)) != "" {
		t.Fatal("fremde Nummer")
	}
	for _, s := range menuSections {
		if p.sectionTitle(s) == "" {
			t.Error(s)
		}
	}
}

func TestPanelOnLinux(t *testing.T) {
	p, h := samplePanel(t)
	p.linux = true
	installed := map[string]bool{"gnome-system-monitor": true, "gnome-control-center": true, "gnome-software": true, "gnome-disks": true, "baobab": true, "nautilus": true, "gnome-terminal": true}
	find := func(name string) (string, error) {
		if installed[name] {
			return "/usr/bin/" + name, nil
		}
		return "", os.ErrNotExist
	}
	p.tools = availableTools(find)
	if got := firstTool("Drucker", find); !slices.Equal(got, []string{"/usr/bin/gnome-control-center", "printers"}) {
		t.Fatal(got)
	}
	if firstTool("Protokolle", find) != nil || p.sectionTitle("updates") != "Updates" {
		t.Fatal("falsch für Linux")
	}
	for _, s := range p.sections() {
		p.section = s
		img := p.render(1500, 1050, 1.5)
		if out := os.Getenv("BASTION_UI_OUT"); out != "" {
			f, _ := os.Create(filepath.Join(out, "linux-"+s+".png"))
			_ = png.Encode(f, img)
			f.Close()
		}
	}
	p.section = "tools"
	p.render(1000, 700, 1)
	p.clickOn(t, "tool-Laufwerke verwalten")
	if h.launched != "Laufwerke verwalten" || slices.ContainsFunc(p.hits, func(h hit) bool { return h.id == "tool-Protokolle" }) {
		t.Fatal(h.launched)
	}
	if len(availableTools(func(string) (string, error) { return "", os.ErrNotExist })) != 0 {
		t.Fatal("ohne Programme keine Werkzeuge")
	}
}

func TestOpenVpnShowsWithoutItsSection(t *testing.T) {
	p, _ := samplePanel(t)
	p.state.Sections = []string{"device"}
	if !slices.Equal(p.sections(), []string{"device", "vpn"}) {
		t.Fatal(p.sections())
	}
	if p.vpns = nil; !slices.Equal(p.sections(), []string{"device"}) {
		t.Fatal(p.sections())
	}
}

func TestCompanyColorStaysReadable(t *testing.T) {
	for _, light := range []bool{false, true} {
		for _, c := range []string{"", "#000000", "#ffffff", "#ffff00", "#0000ff", "#14b8a6", "kaputt", "#zzzzzz"} {
			if l := look(light, c); contrast(l.brandText, l.card) < 4.5 || contrast(l.onBrand, l.brand) < 3 {
				t.Error(light, c, contrast(l.brandText, l.card), contrast(l.onBrand, l.brand))
			}
		}
	}
}

func TestEveryPanelTextIsTranslated(t *testing.T) {
	source, _ := os.ReadFile("panel.go")
	texts := []string{}
	for _, m := range regexp.MustCompile(`(?:p\.t\(|p\.group\(|placeholder\(|\{)"([^"]+)"`).FindAllStringSubmatch(string(source), -1) {
		texts = append(texts, m[1])
	}
	for name := range macTools {
		if !slices.ContainsFunc(macToolGroups, func(g toolGroup) bool { return slices.Contains(g.tools, name) }) {
			t.Error("nirgends angeboten:", name)
		}
	}
	for name := range linuxTools {
		if !slices.ContainsFunc(linuxToolGroups, func(g toolGroup) bool { return slices.Contains(g.tools, name) }) {
			t.Error("nirgends angeboten:", name)
		}
	}
	for _, g := range slices.Concat(toolGroups, macToolGroups, linuxToolGroups) {
		texts = append(append(texts, g.title), g.tools...)
		for _, tool := range g.tools {
			if glyphs[tool] == "" {
				t.Error("Symbol fehlt:", tool)
			}
		}
	}
	for _, text := range texts {
		if text[0] >= 'A' && text[0] <= 'Z' && text != "DE" && english[text] == "" {
			t.Error("nicht übersetzt:", text)
		}
	}
	if len(texts) < 60 {
		t.Fatal("zu wenige Texte gefunden", len(texts))
	}
}

func TestAgentClientReconnects(t *testing.T) {
	dials := 0
	c := &agentClient{dial: func() (net.Conn, error) {
		dials++
		a, b := net.Pipe()
		go func() { // beantwortet eine Frage, dann ist Schluss
			line, _ := bufio.NewReader(b).ReadString('\n')
			if strings.Contains(line, `"op":"scan"`) {
				fmt.Fprintln(b, `{"ok":false,"error":"wait"}`)
			} else {
				fmt.Fprintln(b, `{"ok":true}`)
			}
			b.Close()
		}()
		return a, nil
	}}
	if err := c.act("scan", ""); err == nil || err.Error() != "wait" {
		t.Fatal(err)
	}
	if err := c.act("inventory", ""); err == nil || err.Error() != "offline" {
		t.Fatal(err)
	}
	if err := c.act("inventory", ""); err != nil || dials != 2 {
		t.Fatal(err, dials)
	}
}

// Jeder Bereich des Fensters steht auch im Menü des Symbols, in derselben Reihenfolge.
func TestMenuKnowsEverySection(t *testing.T) {
	p, _ := samplePanel(t)
	p.state.Sections = []string{"home", "device", "hardware", "software", "kiosk", "actions", "search", "tools", "updates", "remote", "vpn", "chat"}
	m := agentMenu(p, nil)
	if len(m) != 4+len(p.state.Sections) || m[4].Label != "Übersicht" || sectionOf(m[4].ID) != "home" {
		t.Fatal(m)
	}
	for i, s := range p.state.Sections {
		if sectionOf(m[4+i].ID) != s || glyphs[m[4+i].Icon] == "" {
			t.Error(s, m[4+i])
		}
	}
}
