//go:build unix

package areas

import (
	"cmp"
	"context"
	"net"
	"net/url"
	"regexp"
	"slices"
	"strings"
	"unicode/utf8"

	"bastion-agent/unix/sys"
)

// Drucker unter Linux und auf dem Mac, beides CUPS.

// printer ist PrinterDto.
type printer struct {
	Name       string  `json:"name"`
	Driver     *string `json:"driver"`
	Port       *string `json:"port"`
	Default    bool    `json:"default"`
	Shared     bool    `json:"shared"`
	Status     *string `json:"status"`
	DefaultFor *string `json:"defaultFor"`
	ShareName  *string `json:"shareName"`
	Address    *string `json:"address"`
	Location   *string `json:"location"`
	Comment    *string `json:"comment"`
	Jobs       *int    `json:"jobs"`
	Paused     *bool   `json:"paused"`
	Locked     *string `json:"locked"`
}

const lpstat, stopped = "/usr/bin/lpstat", "Angehalten"

func printers(ctx context.Context) []printer {
	if !sys.Exists(lpstat) {
		return nil
	}
	// Ohne laufenden Druckdienst nennt lpstat gar keine Drucker.
	if strings.Contains(tool(ctx, lpstat, "-r"), "not running") {
		sys.Note(ctx)
	}
	list := parsePrinters(tool(ctx, lpstat, "-p"), tool(ctx, lpstat, "-v"), tool(ctx, lpstat, "-d"))
	jobs := map[string]int{}
	for _, line := range sys.Lines(tool(ctx, lpstat, "-o")) {
		job, _, _ := strings.Cut(line, " ")
		if at := strings.LastIndex(job, "-"); at > 0 {
			jobs[job[:at]]++
		}
	}
	for i := range list {
		p := &list[i]
		p.options(tool(ctx, "/usr/bin/lpoptions", "-p", p.Name))
		p.Jobs = sys.Ptr(jobs[p.Name])
	}
	slices.SortStableFunc(list, func(a, b printer) int {
		if a.Default != b.Default {
			return map[bool]int{true: -1, false: 1}[a.Default]
		}
		return cmp.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name))
	})
	return list
}

func parsePrinters(names, devices, standard string) []printer {
	list := []printer{}
	_, normal, _ := strings.Cut(standard, ":")
	for _, line := range sys.Lines(names) {
		line, ok := strings.CutPrefix(line, "printer ")
		name, rest, more := strings.Cut(line, " ")
		if !ok || !more {
			continue
		}
		status := "Bereit"
		if strings.Contains(rest, "disabled") {
			status = stopped
		} else if strings.Contains(rest, "now printing") {
			status = "Druckt"
		}
		list = append(list, printer{Name: name, Port: sys.Str(withoutLogin(deviceOf(devices, name))), Default: name == strings.TrimSpace(normal), Status: &status})
	}
	return list
}

func deviceOf(devices, name string) string {
	for _, line := range sys.Lines(devices) {
		if uri, ok := strings.CutPrefix(line, "device for "+name+":"); ok {
			return strings.TrimSpace(uri)
		}
	}
	return ""
}

// withoutLogin: In der Adresse eines Druckers können Anmeldedaten stehen.
func withoutLogin(uri string) string {
	scheme, rest, ok := strings.Cut(uri, "://")
	if !ok {
		return uri
	}
	end := strings.IndexByte(rest, '/')
	if end < 0 {
		end = len(rest)
	}
	return scheme + "://" + rest[strings.LastIndexByte(rest[:end], '@')+1:]
}

var (
	lpOption = regexp.MustCompile(`([\w-]+)=(?:'((?:[^'\\]|\\.)*)'|((?:[^\s\\]|\\.)*))`)
	escaped  = regexp.MustCompile(`\\(.)`)
)

// options ergänzt Treiber, Standort, Beschreibung und Freigabe aus „lpoptions“: printer-info='Empfang vorne' printer-is-shared=true …
func (p *printer) options(text string) {
	all := map[string]string{}
	for _, m := range lpOption.FindAllStringSubmatch(text, -1) {
		all[m[1]] = strings.TrimSpace(escaped.ReplaceAllString(m[2]+m[3], "$1"))
	}
	p.Driver, p.Location, p.Comment = sys.Str(all["printer-make-and-model"]), sys.Str(all["printer-location"]), sys.Str(all["printer-info"])
	if p.Shared = all["printer-is-shared"] == "true"; p.Shared {
		p.ShareName = &p.Name
	}
	p.Address = sys.Str(printerHost(sys.Val(p.Port)))
	if sys.Val(p.Status) == stopped {
		p.Paused = sys.Ptr(true)
	}
}

// printerHost: „ipp://192.0.2.20:631/ipp/print“ → 192.0.2.20, leer bei USB und anderem.
func printerHost(uri string) string {
	u, err := url.Parse(uri)
	if err != nil || !slices.Contains([]string{"ipp", "ipps", "http", "https", "socket", "lpd"}, u.Scheme) {
		return ""
	}
	if host := u.Hostname(); !strings.HasSuffix(strings.ToLower(host), ".local") && !strings.Contains(host, "._") {
		return host
	}
	return ""
}

// withHost tauscht nur den Rechner, Anmeldedaten und Anschluss bleiben.
func withHost(uri, host string) string {
	scheme, rest, _ := strings.Cut(uri, "://")
	end := strings.IndexAny(rest, "/?")
	if end < 0 {
		end = len(rest)
	}
	part := rest[:end]
	at := strings.LastIndexByte(part, '@') + 1
	port := ""
	if from := max(at, strings.IndexByte(part, ']')); strings.IndexByte(part[from:], ':') >= 0 {
		port = part[from+strings.IndexByte(part[from:], ':'):]
	}
	if strings.Contains(host, ":") {
		host = "[" + host + "]"
	}
	return scheme + "://" + part[:at] + host + port + rest[end:]
}

// ---- Ändern ----

// printerOrder ist PrinterOrder. Port ist der bisherige Anschluss: Hat er sich geändert, tut der Agent nichts.
type printerOrder struct {
	Old, Name, Port, ShareName, Address, Location, Comment string
	Shared                                                 bool
}

type printerDetail struct {
	Printer     printer  `json:"printer"`
	Drivers     []string `json:"drivers"`
	CanRename   bool     `json:"canRename"`
	CanShare    bool     `json:"canShare"`
	Address     *string  `json:"address"`
	OtherOnPort []string `json:"otherOnPort"`
	Hint        *string  `json:"hint"`
}

func (o printerOrder) problem() string {
	switch {
	case o.Old == "" || len(o.Old) > 300:
		return "Der Drucker fehlt."
	case o.Name == "":
		return "Der Name fehlt."
	case utf8.RuneCountInString(o.Name) > 220 || sys.HasControl(o.Name) || strings.ContainsAny(o.Name, `\,!`):
		return `Der Name darf höchstens 220 Zeichen haben und keines dieser Zeichen enthalten: \ , !`
	case o.Shared && o.ShareName != "" && nameProblem(o.ShareName) != "":
		return "Freigabename: " + nameProblem(o.ShareName)
	case o.Address != "" && !isHost(o.Address):
		return "Das ist keine gültige IP-Adresse und kein gültiger Name."
	}
	for _, text := range []string{o.Location, o.Comment} {
		if utf8.RuneCountInString(text) > 255 || sys.HasControl(strings.NewReplacer("\n", "", "\r", "").Replace(text)) {
			return "Standort oder Kommentar sind zu lang oder enthalten Steuerzeichen."
		}
	}
	return ""
}

var dnsName = regexp.MustCompile(`^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$`)

// isHost: IP-Adresse oder DNS-Name, ohne Anschluss und ohne Pfad.
func isHost(host string) bool {
	return net.ParseIP(host) != nil || len(host) < 254 && strings.Trim(host, "0123456789.") != "" && dnsName.MatchString(host)
}

func changePrinter(ctx context.Context, op string, data []byte, _ string) sys.Result {
	find := func(name string) *printer {
		all := printers(ctx)
		if i := slices.IndexFunc(all, func(p printer) bool { return p.Name == name }); i >= 0 {
			return &all[i]
		}
		return nil
	}
	if op == "save" {
		o, err := decode[printerOrder](data)
		if err != nil {
			return sys.Fail(err.Error())
		}
		if problem := o.problem(); problem != "" {
			return sys.Fail(problem)
		}
		now := find(o.Old)
		if now == nil {
			return sys.Fail("Den Drucker „" + o.Old + "“ gibt es auf dem Gerät nicht mehr.")
		}
		if o.Port != "" && sys.Val(now.Port) != o.Port {
			return sys.Fail("Der Drucker hängt inzwischen am Anschluss „" + sys.Val(now.Port) + "“. Bitte neu ansehen.")
		}
		return savePrinter(ctx, o, now)
	}
	ask, err := decode[struct{ Name string }](data)
	if err != nil || ask.Name == "" {
		return sys.Fail("Der Drucker fehlt.")
	}
	p := find(ask.Name)
	switch {
	case p == nil && op == "delete":
		return sys.Ok("Der Drucker „" + ask.Name + "“ war schon gelöscht.")
	case p == nil:
		return sys.Fail("Den Drucker „" + ask.Name + "“ gibt es auf dem Gerät nicht mehr.")
	case op == "inspect":
		return sys.Data("", printerDetail{Printer: *p, Drivers: []string{}, CanShare: true, Address: p.Address, OtherOnPort: []string{},
			Hint: sys.Ptr("Name und Treiber lassen sich unter Linux und auf dem Mac nur ändern, indem man den Drucker neu einrichtet.")})
	}
	return simplePrinter(ctx, op, p.Name)
}

func cupsTool(name string) string { return cmp.Or(sys.First("/usr/sbin/"+name), "/usr/bin/"+name) }

func cupsSays(code int, out, done string) sys.Result {
	if code != 0 {
		return sys.Fail("CUPS meldet: " + strings.TrimSpace(out))
	}
	return sys.Ok(done)
}

func savePrinter(ctx context.Context, o printerOrder, now *printer) sys.Result {
	if o.Name != o.Old {
		return sys.Fail("CUPS kann einen Drucker nicht umbenennen.")
	}
	args := []string{"-p", now.Name, "-D", o.Comment, "-L", o.Location, "-o", "printer-is-shared=" + map[bool]string{true: "true", false: "false"}[o.Shared]}
	if host := sys.Val(now.Address); host != "" && o.Address != "" && !strings.EqualFold(o.Address, host) {
		// In der vollen Adresse können Anmeldedaten stehen, die der Agent nicht meldet. Sie bleiben erhalten.
		full := cmp.Or(deviceOf(tool(ctx, lpstat, "-v", now.Name), now.Name), sys.Val(now.Port))
		args = append(args, "-v", withHost(full, o.Address))
	}
	code, out := sys.Run(ctx, toolLimit, cupsTool("lpadmin"), args...)
	return cupsSays(code, out, "Drucker „"+o.Name+"“ geändert.")
}

var testPages = []string{"/usr/share/cups/data/default-testpage.pdf", "/usr/share/cups/data/testprint", "/System/Library/Frameworks/ApplicationServices.framework/Versions/A/Frameworks/PrintCore.framework/Versions/A/Resources/PrinterTestPage.pdf"}

func simplePrinter(ctx context.Context, op, name string) sys.Result {
	var file, done string
	var args []string
	switch op {
	case "delete":
		file, args, done = cupsTool("lpadmin"), []string{"-x", name}, "Drucker „"+name+"“ gelöscht."
	case "default":
		file, args, done = cupsTool("lpadmin"), []string{"-d", name}, "„"+name+"“ ist jetzt der Standarddrucker."
	case "test":
		page := sys.First(testPages...)
		if page == "" {
			return sys.Fail("Auf dem Gerät liegt keine Testseite von CUPS.")
		}
		file, args, done = "/usr/bin/lp", []string{"-d", name, "-t", "Bastion Testseite", page}, "Testseite an „"+name+"“ geschickt."
	case "purge":
		file, args, done = cupsTool("cancel"), []string{"-a", name}, "Warteschlange von „"+name+"“ geleert."
	case "pause":
		file, args, done = cupsTool("cupsdisable"), []string{name}, "„"+name+"“ ist angehalten. Neue Aufträge warten, bis du ihn fortsetzt."
	case "resume":
		file, args, done = cupsTool("cupsenable"), []string{name}, "„"+name+"“ druckt wieder."
	default:
		return sys.Fail("Unbekannte Aktion.")
	}
	code, out := sys.Run(ctx, toolLimit, file, args...)
	return cupsSays(code, out, done)
}
