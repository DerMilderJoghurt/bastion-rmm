//go:build unix

package discovery

import (
	"bytes"
	"compress/gzip"
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"net/http"
	"net/netip"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
	"bastion-agent/unix/sys"
)

// routerFeatures ist, was sich am Router steuern lässt und wie es gerade steht. OwnForwardsOnly: Portfreigaben nimmt der Router nur für das
// Gerät an, das sie einträgt. So ist es bei der FRITZ!Box.
type routerFeatures struct {
	Actions         []string
	Wlans           []routerWlan
	Update          *routerUpdate
	Forwards        []routerForward
	Plugs           []routerPlug
	OwnForwardsOnly bool
}

// routerWlan: Index ist die Stelle des WLANs in der Beschreibung des Routers, ab 0. Band ist die Frequenz, so wie der Router sie nennt.
type routerWlan struct {
	Index          int
	Name           *string
	Enabled, Guest bool
	Band, Channel  *string
}

type routerUpdate struct {
	Available      bool
	Version, State *string
}

type routerForward struct {
	RemoteHost   *string
	ExternalPort int64
	Protocol     string
	InternalPort int64
	Client       *string
	Enabled      bool
	Description  *string
}

// routerPlug ist eine schaltbare Steckdose, die am Router angemeldet ist. On fehlt = unbekannt, Watts fehlt = misst nicht.
type routerPlug struct {
	Id      string
	Name    *string
	Present bool
	On      *bool
	Watts   *float64
}

// routerCommand steuert einen Router. Es enthält Zugangsdaten und darf nie ins Log.
type routerCommand struct {
	Host   string
	Access *tr064Access
	Action string
	Args   map[string]string
	Step   string // run, confirm oder cancel
	Token  *string
}

// routerAnswer: State ist done, failed, confirm (jemand muss am Router bestätigen) oder waiting (noch nicht bestätigt). Methods sagt, wie
// sich bestätigen lässt, File ist eine Sicherung, mit gzip gepackt.
type routerAnswer struct {
	State, Message string
	Token          *string
	Methods        []string
	File           *string
}

const (
	// Gepackt und als Base64 muss die Sicherung in eine Nachricht an den Server passen (4 MB).
	maxBackup = 2 << 20
	maxRange  = 64
	addLimit  = 22 * time.Second

	alreadyDisconnecting = 707
	needsConfirmation    = 866
)

var macPattern = regexp.MustCompile(`^([0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}$`)

// knownActions: Aktion in Bastion, Dienst und Aktionen des Routers, die es dafür alle braucht. Neustart, Neuverbinden, WLAN und
// Portfreigaben gehören zum Standard, der Rest sind Erweiterungen der FRITZ!Box.
var knownActions = []struct {
	action          string
	services, needs []string
}{
	{"reboot", []string{"DeviceConfig"}, []string{"Reboot"}},
	{"reconnect", []string{"WANPPPConnection", "WANIPConnection"}, []string{"ForceTermination", "RequestConnection"}},
	{"wlan", []string{"WLANConfiguration"}, []string{"SetEnable", "GetInfo"}},
	{"wake", []string{"Hosts"}, []string{"X_AVM-DE_WakeOnLANByMACAddress"}},
	{"block", []string{"X_AVM-DE_HostFilter"}, []string{"DisallowWANAccessByIP"}},
	{"update.search", []string{"UserInterface"}, []string{"X_AVM-DE_CheckUpdate", "GetInfo"}},
	{"update.install", []string{"UserInterface"}, []string{"X_AVM-DE_DoUpdate", "GetInfo"}},
	{"backup", []string{"DeviceConfig"}, []string{"X_AVM-DE_GetConfigFile"}},
	{"forward.add", []string{"WANPPPConnection", "WANIPConnection"}, []string{"AddPortMapping"}},
	{"forward.remove", []string{"WANPPPConnection", "WANIPConnection"}, []string{"DeletePortMapping", "GetGenericPortMappingEntry"}},
	{"plug", []string{"X_AVM-DE_Homeauto"}, []string{"SetSwitch", "GetGenericDeviceInfos"}},
}

// ---- Was geht und wie steht es ----

func (c *routerClient) features(ctx context.Context, part func(func() error)) {
	// Je Art reicht ein Dienst: Die WLANs eines Routers haben alle dieselben Aktionen.
	offered := map[string]map[string]bool{}
	var mu sync.Mutex
	var group sync.WaitGroup
	asked := map[string]bool{}
	for _, k := range knownActions {
		for _, name := range k.services {
			s := c.first(name)
			if s == nil || asked[name] {
				continue
			}
			asked[name] = true
			group.Go(func() {
				actions := c.actions(ctx, *s)
				mu.Lock()
				offered[name] = actions
				mu.Unlock()
			})
		}
	}
	group.Wait()
	if ctx.Err() != nil {
		return
	}
	var can []string
	for _, k := range knownActions {
		if slices.ContainsFunc(k.services, func(s string) bool {
			return !slices.ContainsFunc(k.needs, func(n string) bool { return !offered[s][n] })
		}) {
			can = append(can, k.action)
		}
	}
	if len(can) == 0 {
		return
	}
	f := &routerFeatures{Actions: can, OwnForwardsOnly: slices.ContainsFunc(c.services, func(s service) bool { return strings.Contains(s.kind, "X_AVM-DE") })}
	c.info.Features = f
	if slices.Contains(can, "wlan") {
		part(func() (err error) { f.Wlans, err = c.wlans(ctx, offered["WLANConfiguration"]); return })
	}
	if slices.Contains(can, "update.search") {
		part(func() (err error) { f.Update, err = c.update(ctx); return })
	}
	if slices.Contains(can, "forward.remove") {
		part(func() (err error) { f.Forwards, err = c.forwards(ctx); return })
	}
	if slices.Contains(can, "plug") {
		part(func() (err error) { f.Plugs, err = c.plugs(ctx); return })
	}
}

func (c *routerClient) actions(ctx context.Context, s service) map[string]bool {
	at := c.address(s.scpd)
	if at == nil || s.scpd == "" {
		return nil
	}
	_, body, err := fetch(ctx, c.http, at)
	if err != nil {
		return nil
	}
	return actionNames(parseXML(string(body)))
}

func actionNames(root *element) map[string]bool {
	names := map[string]bool{}
	for _, e := range root.all("action") {
		names[e.child("name").value()] = true
	}
	return names
}

func (c *routerClient) wlans(ctx context.Context, actions map[string]bool) ([]routerWlan, error) {
	services := c.every("WLANConfiguration")
	var list []routerWlan
	for i, s := range services[:min(len(services), maxWlans)] {
		info, err := c.call(ctx, &s, "GetInfo")
		var more fields
		if err == nil && info != nil && actions["X_AVM-DE_GetWLANExtInfo"] {
			more, err = c.call(ctx, &s, "X_AVM-DE_GetWLANExtInfo")
		}
		if err != nil {
			return nil, err
		}
		if info == nil {
			continue
		}
		band := info.text("NewX_AVM-DE_FrequencyBand")
		if band == nil {
			band = more.text("NewX_AVM-DE_FrequencyBand")
		}
		list = append(list, routerWlan{i, info.text("NewSSID"), info.flag("NewEnable"), more["NewX_AVM-DE_APType"] == "guest", band, info.text("NewChannel")})
	}
	return sys.List(list), nil
}

func (c *routerClient) update(ctx context.Context) (*routerUpdate, error) {
	info, err := c.call(ctx, c.first("UserInterface"), "GetInfo")
	if err != nil || info == nil {
		return nil, err
	}
	return &routerUpdate{info.flag("NewUpgradeAvailable"), info.text("NewX_AVM-DE_Version"), info.text("NewX_AVM-DE_UpdateState")}, nil
}

func (c *routerClient) forwards(ctx context.Context) ([]routerForward, error) {
	list := []routerForward{}
	line, _, err := c.wan(ctx)
	if err != nil {
		return nil, err
	}
	for i := 0; line != nil && i < maxForwards; i++ {
		m, err := c.call(ctx, line, "GetGenericPortMappingEntry", "NewPortMappingIndex", strconv.Itoa(i))
		if err != nil {
			return nil, err
		}
		// Hinter dem letzten Eintrag antwortet der Router mit einem Fehler.
		if m == nil {
			break
		}
		external, internal := m.number("NewExternalPort"), m.number("NewInternalPort")
		if external != nil && internal != nil && *external <= 65535 && *internal <= 65535 {
			list = append(list, routerForward{m.text("NewRemoteHost"), *external, sys.Val(m.text("NewProtocol")), *internal, m.text("NewInternalClient"), m.flag("NewEnabled"), m.text("NewPortMappingDescription")})
		}
	}
	return list, nil
}

func (c *routerClient) plugs(ctx context.Context) ([]routerPlug, error) {
	list := []routerPlug{}
	for i := range maxPlugs {
		d, err := c.call(ctx, c.first("X_AVM-DE_Homeauto"), "GetGenericDeviceInfos", "NewIndex", strconv.Itoa(i))
		if err != nil {
			return nil, err
		}
		if d == nil {
			break
		}
		id := d.text("NewAIN")
		if d["NewSwitchIsEnabled"] != "ENABLED" || id == nil {
			continue
		}
		plug := routerPlug{Id: *id, Name: d.text("NewDeviceName"), Present: d["NewPresent"] == "CONNECTED"}
		if state := d["NewSwitchState"]; state == "ON" || state == "OFF" {
			plug.On = sys.Ptr(state == "ON")
		}
		if power := d.number("NewMultimeterPower"); power != nil && d["NewMultimeterIsEnabled"] == "ENABLED" && d["NewMultimeterIsValid"] == "VALID" {
			plug.Watts = sys.Ptr(float64(*power) / 100)
		}
		list = append(list, plug)
	}
	return list, nil
}

// ---- Steuern ----

// controlAction steuert einen Router. Der Server prüft Recht und Eingaben, der Agent prüft sie noch einmal.
func controlAction(ctx context.Context, _ feature.Host, r feature.Request) feature.Result {
	var command routerCommand
	if json.Unmarshal([]byte(r.Args["command"]), &command) != nil || command.Host == "" || command.Access == nil || command.Action == "" || command.Args == nil {
		return feature.Failed(badOrder)
	}
	ctx, stop := context.WithTimeout(ctx, deviceLimit)
	defer stop()
	ip, ok := resolve(ctx, command.Host)
	if !ok {
		return feature.Failed(unresolved)
	}
	reply := controlRouter(ctx, ip, command, tr064Port)
	result := answer(reply.Message, reply)
	result.Ok = reply.State != "failed"
	return result
}

func controlRouter(ctx context.Context, ip netip.Addr, command routerCommand, port int) routerAnswer {
	if command.Access.Password == "" {
		return refused("Zum Steuern braucht Bastion Benutzer und Kennwort des Routers. Trag sie unter „Bearbeiten“ ein.")
	}
	reply, err := runCommand(ctx, ip, command, port)
	switch code := routerFailure(0); {
	case err == nil:
		return reply
	case errors.Is(err, errDenied):
		return refused("Der Router lehnt die Anmeldung ab. Stimmen Benutzer und Kennwort, und darf der Benutzer die Einstellungen ändern?")
	case errors.As(err, &code):
		return refused(explainCode(int(code)))
	case ctx.Err() != nil:
		return refused("Der Router antwortet zu langsam. Ob die Aktion noch ausgeführt wurde, zeigt „Jetzt aktualisieren“.")
	}
	return refused("Der Router hat die Verbindung abgebrochen. Ob die Aktion noch ausgeführt wurde, zeigt „Jetzt aktualisieren“.")
}

func runCommand(ctx context.Context, ip netip.Addr, command routerCommand, port int) (routerAnswer, error) {
	found, problem := findRouter(ctx, ip, port)
	if found == nil {
		return refused(problem), nil
	}
	plain := found.open(nil, 0)
	secure := 0
	if info, _ := plain.call(ctx, plain.first("DeviceInfo:1"), "GetSecurityPort"); info != nil {
		if n := info.number("NewSecurityPort"); n != nil && *n > 0 && *n <= 65535 {
			secure = int(*n)
		}
	}
	plain.close()
	c := found.open(command.Access, secure)
	c.token = sys.Val(command.Token)
	// Das Neuverbinden läuft nach der Antwort weiter und schließt die Verbindungen dann selbst.
	keep := false
	defer func() {
		if !keep {
			c.close()
		}
	}()
	switch command.Step {
	case "cancel":
		_, err := c.call(ctx, c.first("X_AVM-DE_Auth"), "SetConfig", "NewAction", "stop")
		return finished("Abgebrochen."), err
	case "confirm":
		if wait, err := c.confirmed(ctx); wait != nil || err != nil {
			return sys.Val(wait), err
		}
	}
	reply, err := c.execute(ctx, command)
	if code := routerFailure(0); errors.As(err, &code) && code == needsConfirmation && c.token == "" {
		return c.ask(ctx)
	}
	keep = err == nil && command.Action == "reconnect" && reply.State == "done"
	return reply, err
}

func refused(message string) routerAnswer  { return routerAnswer{State: "failed", Message: message} }
func finished(message string) routerAnswer { return routerAnswer{State: "done", Message: message} }

func explainCode(code int) string {
	switch code {
	case 401, 602:
		return "Das kann dieser Router nicht."
	case 402, 600, 601:
		return "Der Router nimmt diese Angaben nicht an."
	case 606:
		return "Dem Benutzer fehlt am Router das Recht dafür."
	case 501:
		return "Der Router konnte die Aktion nicht ausführen. In seiner jetzigen Betriebsart geht sie vielleicht nicht."
	case 713, 714:
		return "Den Eintrag gibt es am Router nicht mehr. „Jetzt aktualisieren“ holt den neuen Stand."
	case 718:
		return "Der Port ist schon für ein anderes Gerät freigegeben."
	case 729:
		return "Der Router lehnt die Freigabe ab, weil sie sich mit einer anderen überschneidet."
	case 820:
		return "Der Router meldet einen internen Fehler."
	case needsConfirmation:
		return "Der Router verlangt weiter eine Bestätigung. Bitte versuch es noch einmal."
	case 867:
		return "Der Router sperrt Bestätigungen nach zu vielen Versuchen, das kann bis zu 60 Minuten dauern."
	case 868:
		return "Am Router läuft gerade eine andere Bestätigung. Versuch es in zwei Minuten noch einmal."
	case 880:
		return "Für dieses Gerät lässt der Router das nicht zu."
	case 0:
		return "Die Antwort des Routers war nicht lesbar."
	}
	return fmt.Sprintf("Der Router hat die Aktion abgelehnt (Fehler %d).", code)
}

// ---- Bestätigung an der FRITZ!Box ----

func (c *routerClient) ask(ctx context.Context) (routerAnswer, error) {
	s := c.first("X_AVM-DE_Auth")
	if s == nil {
		return refused(explainCode(needsConfirmation)), nil
	}
	reply, err := c.invoke(ctx, *s, "SetConfig", "NewAction", "start")
	if err != nil {
		return routerAnswer{}, err
	}
	token := reply.text("NewToken")
	if token == nil {
		return refused(stateError(reply["NewState"])), nil
	}
	methods := []string{}
	for m := range strings.SplitSeq(reply["NewMethods"], ",") {
		if m = strings.TrimSpace(m); m != "" {
			methods = append(methods, m)
		}
	}
	if len(methods) == 0 {
		methods = append(methods, "button")
	}
	return routerAnswer{State: "confirm", Message: "Der Router verlangt eine Bestätigung vor Ort.", Token: token, Methods: methods}, nil
}

// confirmed liefert nichts, wenn bestätigt ist.
func (c *routerClient) confirmed(ctx context.Context) (*routerAnswer, error) {
	s := c.first("X_AVM-DE_Auth")
	if s == nil || c.token == "" {
		return sys.Ptr(refused(explainCode(needsConfirmation))), nil
	}
	reply, err := c.invoke(ctx, *s, "GetState")
	if err != nil {
		return nil, err
	}
	switch reply["NewState"] {
	case "authenticated":
		return nil, nil
	case "waitingforauth":
		return &routerAnswer{State: "waiting", Message: "Wartet auf die Bestätigung."}, nil
	}
	return sys.Ptr(refused(stateError(reply["NewState"]))), nil
}

func stateError(state string) string {
	switch state {
	case "anotherauthprocess":
		return explainCode(868)
	case "blocked":
		return explainCode(867)
	case "stopped":
		return "Die Bestätigung ist abgelaufen oder wurde abgebrochen."
	}
	return "Die Bestätigung am Router ist fehlgeschlagen."
}

// ---- Die einzelnen Aktionen ----

// use ruft eine Aktion des ersten passenden Dienstes auf.
func (c *routerClient) use(ctx context.Context, name, action string, args ...string) (fields, error) {
	s := c.first(name)
	if s == nil {
		return nil, routerFailure(401)
	}
	return c.invoke(ctx, *s, action, args...)
}

func bit(on bool) string {
	if on {
		return "1"
	}
	return "0"
}

func (c *routerClient) execute(ctx context.Context, command routerCommand) (routerAnswer, error) {
	arg, none := command.Args, routerAnswer{}
	on := arg["on"] == "1"
	// done meldet Erfolg, wenn der Aufruf davor geklappt hat.
	done := func(_ fields, err error) func(yes, no string) (routerAnswer, error) {
		return func(yes, no string) (routerAnswer, error) {
			if err != nil {
				return none, err
			}
			if !on {
				yes = no
			}
			return finished(yes), nil
		}
	}
	same := func(text string) (string, string) { return text, text }
	switch command.Action {
	case "reboot":
		return done(c.use(ctx, "DeviceConfig", "Reboot"))(same("Der Router startet neu. Das dauert einige Minuten, so lange ist das Netz dort ohne Internet."))

	case "reconnect":
		line, _, err := c.wan(ctx)
		if err != nil {
			return none, err
		}
		if line == nil {
			return refused("Der Router meldet keine Internetverbindung, die sich neu aufbauen lässt."), nil
		}
		go c.reconnect(*line)
		return finished("Die Internetverbindung wird gleich getrennt und neu aufgebaut."), nil

	case "wlan":
		all := c.every("WLANConfiguration")
		index, err := strconv.Atoi(arg["index"])
		if err != nil || index < 0 || index >= min(len(all), maxWlans) {
			return none, routerFailure(714)
		}
		// Sonst käme niemand mehr heran, um es wieder einzuschalten. Das Gastnetz ist davon nicht betroffen.
		if !on && onWlan(localAddress(c.base.Host)) {
			more, err := c.call(ctx, &all[index], "X_AVM-DE_GetWLANExtInfo")
			if err != nil {
				return none, err
			}
			if more["NewX_AVM-DE_APType"] != "guest" {
				return refused("Das überwachende Gerät ist selbst über WLAN verbunden. Schaltest du es aus, erreicht Bastion den Router nicht mehr."), nil
			}
		}
		return done(c.invoke(ctx, all[index], "SetEnable", "NewEnable", bit(on)))("Das WLAN ist eingeschaltet.", "Das WLAN ist ausgeschaltet.")

	case "wake":
		if !macPattern.MatchString(arg["mac"]) {
			return none, routerFailure(402)
		}
		return done(c.use(ctx, "Hosts", "X_AVM-DE_WakeOnLANByMACAddress", "NewMACAddress", strings.ToUpper(arg["mac"])))(same("Das Wecksignal ist gesendet."))

	case "block":
		ip, ok := fullAddress(arg["ip"])
		if !ok {
			return none, routerFailure(402)
		}
		if _, own := ownAddresses()[ip]; own && on {
			return refused("Das ist das überwachende Gerät. Ohne Internet verliert Bastion die Verbindung und könnte die Sperre nicht mehr aufheben."), nil
		}
		return done(c.use(ctx, "X_AVM-DE_HostFilter", "DisallowWANAccessByIP", "NewIPv4Address", ip.String(), "NewDisallow", bit(on)))(
			"Das Internet ist für das Gerät gesperrt.", "Das Internet ist für das Gerät wieder frei.")

	case "update.search":
		if _, err := c.use(ctx, "UserInterface", "X_AVM-DE_CheckUpdate"); err != nil {
			return none, err
		}
		for range 10 {
			if err := pause(ctx, 2*time.Second); err != nil {
				return none, err
			}
			update, err := c.update(ctx)
			switch {
			case err != nil:
				return none, err
			case update == nil || sys.Val(update.State) == "Started":
				continue
			case sys.Val(update.State) == "Error":
				return refused("Der Router konnte nicht nach Updates suchen."), nil
			case update.Available:
				return finished("Ein Update ist verfügbar."), nil
			}
			return finished("Die Software ist aktuell."), nil
		}
		return finished("Der Router sucht noch. „Jetzt aktualisieren“ zeigt später das Ergebnis."), nil

	case "update.install":
		update, err := c.update(ctx)
		if err != nil {
			return none, err
		}
		if update == nil || !update.Available {
			return refused("Der Router kennt kein neues Update. Such zuerst danach."), nil
		}
		started, err := c.use(ctx, "UserInterface", "X_AVM-DE_DoUpdate")
		if err != nil {
			return none, err
		}
		if started["NewX_AVM-DE_UpdateState"] == "Error" {
			return refused("Der Router konnte das Update nicht starten."), nil
		}
		return finished("Das Update läuft. Der Router startet dabei neu, das kann zehn Minuten dauern."), nil

	case "backup":
		return c.backup(ctx, arg["password"])

	case "forward.add", "forward.remove":
		return c.changeForward(ctx, command.Action == "forward.add", arg)

	case "plug":
		state := map[bool]string{true: "ON", false: "OFF"}[on]
		return done(c.use(ctx, "X_AVM-DE_Homeauto", "SetSwitch", "NewAIN", arg["id"], "NewSwitchState", state))("Die Steckdose ist eingeschaltet.", "Die Steckdose ist ausgeschaltet.")
	}
	return refused("Diese Aktion kennt der Agent nicht. Ist er aktuell?"), nil
}

func pause(ctx context.Context, d time.Duration) error {
	select {
	case <-time.After(d):
		return nil
	case <-ctx.Done():
		return ctx.Err()
	}
}

// forward sind Portfreigaben ab external. TR-064 kennt nur einzelne Ports, darum bekommt der Router je Port einen Eintrag.
type forward struct {
	line                      service
	remote, protocol          string
	external, internal, count int
	client, description       string
}

func (c *routerClient) changeForward(ctx context.Context, add bool, arg map[string]string) (routerAnswer, error) {
	line, _, err := c.wan(ctx)
	if err != nil {
		return routerAnswer{}, err
	}
	if line == nil {
		return routerAnswer{}, routerFailure(401)
	}
	port := func(name string) int {
		n, err := strconv.Atoi(arg[name])
		if err != nil || n < 1 || n > 65535 {
			return 0
		}
		return n
	}
	f := forward{line: *line, remote: arg["remote"], protocol: "TCP", external: port("external"), internal: port("internal"), count: 1, client: arg["client"]}
	if arg["protocol"] == "UDP" {
		f.protocol = "UDP"
	}
	if arg["count"] != "" && arg["count"] != "1" {
		f.count = port("count")
	}
	if f.external == 0 || f.count == 0 || f.count > maxRange {
		return routerAnswer{}, routerFailure(402)
	}
	if !add {
		return c.removeForwards(ctx, f)
	}
	if f.client == "" {
		f.client = localAddress(c.base.Host).String()
	}
	if ip, ok := fullAddress(f.client); !ok || f.internal == 0 || f.external+f.count-1 > 65535 || f.internal+f.count-1 > 65535 {
		return routerAnswer{}, routerFailure(402)
	} else {
		f.client = ip.String()
	}
	f.remote, f.description = "", tool.FirstOf(sys.Val(clipped(arg["description"])), "Bastion")
	return c.addForwards(ctx, f)
}

// addForwards trägt alle Ports ein oder keinen: Geht es mittendrin nicht weiter, verschwinden die schon eingetragenen wieder.
func (c *routerClient) addForwards(ctx context.Context, f forward) (routerAnswer, error) {
	// Der Rest der Zeit reicht dann noch zum Aufräumen.
	limited, stop := context.WithTimeout(ctx, addLimit)
	defer stop()
	added, reason := 0, ""
	for ; added < f.count; added++ {
		_, err := c.invoke(limited, f.line, "AddPortMapping", "NewRemoteHost", "", "NewExternalPort", strconv.Itoa(f.external+added), "NewProtocol", f.protocol,
			"NewInternalPort", strconv.Itoa(f.internal+added), "NewInternalClient", f.client, "NewEnabled", "1", "NewPortMappingDescription", f.description, "NewLeaseDuration", "0")
		if err == nil {
			continue
		}
		code := routerFailure(0)
		refusal := errors.As(err, &code)
		switch {
		case added == 0 && (refusal || errors.Is(err, errDenied)):
			return routerAnswer{}, err
		case refusal:
			reason = explainCode(int(code))
		case errors.Is(err, errDenied):
			reason = "Der Router lehnt die Anmeldung ab."
		default:
			reason = "Der Router antwortet nicht oder zu langsam."
		}
		reason = fmt.Sprintf("Port %d: %s", f.external+added, reason)
		// Ohne Antwort kann der Eintrag trotzdem da sein.
		if !refusal && !errors.Is(err, errDenied) {
			added++
		}
		break
	}
	if reason == "" {
		// Nachsehen, ob der Router wirklich dieses Ziel eingetragen hat und nicht das Gerät, das ihn gefragt hat.
		entry, _ := c.call(limited, &f.line, "GetSpecificPortMappingEntry", "NewRemoteHost", "", "NewExternalPort", strconv.Itoa(f.external), "NewProtocol", f.protocol)
		actual := sys.Val(entry.text("NewInternalClient"))
		if actual == "" || actual == f.client {
			if f.count == 1 {
				return finished("Die Portfreigabe ist eingetragen."), nil
			}
			return finished(fmt.Sprintf("%d Portfreigaben sind eingetragen.", f.count)), nil
		}
		reason = fmt.Sprintf("Der Router hat als Ziel %s statt %s eingetragen.", actual, f.client)
	}
	left := c.remove(ctx, f, 0, min(added, f.count))
	if left == 0 {
		return refused(reason + " Es ist nichts freigegeben."), nil
	}
	return refused(fmt.Sprintf("%s %d Ports ab %d sind vielleicht noch freigegeben, bitte in der Liste entfernen.", reason, left, f.external)), nil
}

func (c *routerClient) removeForwards(ctx context.Context, f forward) (routerAnswer, error) {
	// Der erste Port meldet, woran es liegt, zum Beispiel an einer fehlenden Bestätigung.
	err := c.removeOne(ctx, f, 0)
	if f.count > 1 && isMissing(err) {
		err = nil
	}
	if err != nil {
		return routerAnswer{}, err
	}
	if f.count == 1 {
		return finished("Die Portfreigabe ist entfernt."), nil
	}
	if left := c.remove(ctx, f, 1, f.count); left > 0 {
		return refused(fmt.Sprintf("%d von %d Portfreigaben ließen sich nicht entfernen. „Jetzt aktualisieren“ zeigt, welche.", left, f.count)), nil
	}
	return finished(fmt.Sprintf("%d Portfreigaben sind entfernt.", f.count)), nil
}

func isMissing(err error) bool {
	code := routerFailure(0)
	return errors.As(err, &code) && (code == 713 || code == 714)
}

func (c *routerClient) removeOne(ctx context.Context, f forward, i int) error {
	_, err := c.invoke(ctx, f.line, "DeletePortMapping", "NewRemoteHost", f.remote, "NewExternalPort", strconv.Itoa(f.external+i), "NewProtocol", f.protocol)
	return err
}

// remove sagt, wie viele vielleicht noch da sind.
func (c *routerClient) remove(ctx context.Context, f forward, from, to int) (left int) {
	for i := from; i < to; i++ {
		if err := c.removeOne(ctx, f, i); ctx.Err() != nil {
			return left + to - i
		} else if err != nil && !isMissing(err) {
			left++
		}
	}
	return left
}

// reconnect trennt erst nach der Antwort: Danach ist auch der Weg zu Bastion kurz weg. Wieder verbinden geht über das lokale Netz.
func (c *routerClient) reconnect(line service) {
	defer c.close()
	ctx, stop := context.WithTimeout(context.Background(), 2*time.Minute)
	defer stop()
	_ = pause(ctx, 2*time.Second)
	code := routerFailure(0)
	if _, err := c.invoke(ctx, line, "ForceTermination"); err != nil && !(errors.As(err, &code) && code == alreadyDisconnecting) {
		logs.Warn(source, "Neuverbinden des Routers fehlgeschlagen: %v", err)
		return
	}
	// Viele Router wählen sich von selbst wieder ein. Die anderen brauchen den Anstoß, notfalls mehrmals.
	for range 8 {
		if pause(ctx, 5*time.Second) != nil {
			break
		}
		if state, _ := c.call(ctx, &line, "GetInfo"); state["NewConnectionStatus"] == "Connected" {
			return
		}
		_, _ = c.call(ctx, &line, "RequestConnection")
	}
	logs.Warn(source, "Der Router hat die Internetverbindung nach dem Trennen nicht wieder aufgebaut")
}

func (c *routerClient) backup(ctx context.Context, password string) (routerAnswer, error) {
	if password == "" {
		return refused("Die Sicherung braucht ein Kennwort."), nil
	}
	// Kennwort und Datei nie unverschlüsselt durch das Netz.
	if c.control.Scheme != "https" {
		return refused("Der Router bietet keine verschlüsselte Verbindung für die Sicherung an."), nil
	}
	reply, err := c.use(ctx, "DeviceConfig", "X_AVM-DE_GetConfigFile", "NewX_AVM-DE_Password", password)
	if err != nil {
		return routerAnswer{}, err
	}
	// Der Router nennt hier oft seinen Namen statt der Adresse. Geholt wird immer nur von dem Gerät, das gefragt wurde.
	named, err := c.control.Parse(reply["NewX_AVM-DE_ConfigFileUrl"])
	if err != nil || reply["NewX_AVM-DE_ConfigFileUrl"] == "" {
		return routerAnswer{}, routerFailure(0)
	}
	status, content, err := fetch(ctx, c.http, onControl(c.control, named))
	defer clear(content)
	switch {
	case status == http.StatusUnauthorized || status == http.StatusForbidden:
		return routerAnswer{}, errDenied
	case err != nil && status >= 300:
		return refused("Der Router hat die Sicherung nicht herausgegeben."), nil
	case err != nil:
		return routerAnswer{}, err
	case len(content) == 0:
		return refused("Die Sicherung des Routers war leer."), nil
	}
	var packed bytes.Buffer
	zip := gzip.NewWriter(&packed)
	_, _ = zip.Write(content)
	_ = zip.Close()
	if packed.Len() > maxBackup {
		return refused("Die Sicherung ist zu groß."), nil
	}
	result := finished("Die Sicherung ist fertig.")
	result.File = sys.Ptr(base64.StdEncoding.EncodeToString(packed.Bytes()))
	return result, nil
}

// ---- Eigene Adresse ----

// localAddress ist die Adresse, mit der dieses Gerät den Router erreicht.
func localAddress(router string) netip.Addr {
	c, err := net.Dial("udp4", router)
	if err != nil {
		return netip.Addr{}
	}
	defer c.Close()
	return c.LocalAddr().(*net.UDPAddr).AddrPort().Addr().Unmap()
}

func onWlan(ip netip.Addr) bool {
	cards, _ := net.Interfaces()
	for _, card := range cards {
		if slices.ContainsFunc(ip4s(card), func(a address) bool { return a.ip == ip }) && isWlan(card.Name) {
			return true
		}
	}
	return false
}

// isWlan: Unter Linux verrät es der Ordner der Karte, FreeBSD nennt WLAN-Karten immer wlan, und der Mac listet sie auf.
func isWlan(card string) bool {
	switch {
	case sys.Linux:
		return tool.IsDir("/sys/class/net/"+card+"/wireless") || tool.Exists("/sys/class/net/"+card+"/phy80211")
	case sys.Mac:
		return macWifi(tool.OutputLines(10*time.Second, "networksetup", "-listallhardwareports"), card)
	}
	return strings.HasPrefix(card, "wlan")
}

// macWifi: „Hardware Port: Wi-Fi“, in der Zeile darunter „Device: en0“.
func macWifi(lines []string, card string) bool {
	wifi := false
	for _, line := range lines {
		if port, ok := strings.CutPrefix(line, "Hardware Port: "); ok {
			wifi = port == "Wi-Fi" || port == "AirPort"
		} else if device, ok := strings.CutPrefix(line, "Device: "); ok && wifi && device == card {
			return true
		}
	}
	return false
}
