//go:build unix

package window

import (
	"context"
	"encoding/json"
	"fmt"
	"os"
	"slices"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
	"bastion-agent/unix/tools"
)

// actionPause: So oft darf ein Benutzer dieselbe Aktion auslösen.
const actionPause = time.Minute

// Bereiche des Fensters.
const (
	partDevice   = "device"
	partHardware = "hardware"
	partSoftware = "software"
	partUpdates  = "updates"
	partRemote   = "remote"
	partVpn      = "vpn"
	partChat     = "chat"
	partKiosk    = "kiosk"
	partActions  = "actions"
	partHome     = "home"
)

type (
	// Rules ist die Regel für das Agent-Fenster samt Firmenangaben (AgentInterfaceDto).
	Rules struct {
		Enabled      bool     `json:"enabled"`
		Sections     []string `json:"sections"`
		UserUpdates  bool     `json:"userUpdates"`
		Company      string   `json:"company"`
		Color        string   `json:"color"`
		Logo         *string  `json:"logo"`
		PublicIp     *string  `json:"publicIp"`
		QuietReboots []string `json:"quietReboots"`
		Pinned       bool     `json:"pinned"`
		Desktop      bool     `json:"desktop"`
		StartMenu    bool     `json:"startMenu"`
		Title        *string  `json:"title"`
		Subtitle     *string  `json:"subtitle"`
		IconDark     *string  `json:"iconDark"`
		IconLight    *string  `json:"iconLight"`
	}
	windowState struct {
		// Quit: Das Fenster soll sich beenden, es ist ausgeschaltet oder der Agent wird entfernt.
		Quit bool `json:"quit"`
		// Program ist die aktuelle Programmdatei. Läuft eine ältere, beendet sie sich und der Agent startet die neue.
		Program          *string         `json:"program"`
		Sections         []string        `json:"sections"`
		CanInstall       bool            `json:"canInstall"`
		Company          string          `json:"company"`
		Color            string          `json:"color"`
		LogoId           string          `json:"logoId"`
		Version          string          `json:"version"`
		Host             string          `json:"host"`
		Online           bool            `json:"online"`
		Inventory        *time.Time      `json:"inventory"`
		InventoryRunning bool            `json:"inventoryRunning"`
		Updates          *updateSummary  `json:"updates"`
		Remote           []runningRemote `json:"remote"`
		Shared           bool            `json:"shared"`
		Unread           int             `json:"unread"`
		Pinned           bool            `json:"pinned"`
		Title            string          `json:"title"`
		Subtitle         string          `json:"subtitle"`
		IconId           string          `json:"iconId"`
	}
	updateSummary struct {
		Scanned  *time.Time `json:"scanned"`
		Pending  int        `json:"pending"`
		Job      *string    `json:"job"`
		Progress int        `json:"progress"`
		Error    *string    `json:"error"`
		Reboot   bool       `json:"reboot"`
	}
	runningRemote struct {
		Id    string    `json:"id"`
		User  string    `json:"user"`
		Since time.Time `json:"since"`
	}
	deviceInfo struct {
		Os           string  `json:"os"`
		OsVersion    string  `json:"osVersion"`
		Architecture string  `json:"architecture"`
		Cpu          string  `json:"cpu"`
		Memory       int64   `json:"memory"`
		Details      any     `json:"details"`
		Hardware     any     `json:"hardware"`
		Drives       any     `json:"drives"`
		Network      any     `json:"network"`
		PublicIp     *string `json:"publicIp"`
		Account      string  `json:"account"`
	}
	softwareRow struct {
		Name      string  `json:"name"`
		Version   *string `json:"version"`
		Publisher *string `json:"publisher"`
		Source    string  `json:"source"`
	}
	updateRow struct {
		Title    string     `json:"title"`
		Kb       *string    `json:"kb"`
		Category *string    `json:"category"`
		Status   string     `json:"status"`
		Date     *time.Time `json:"date"`
		Size     *int64     `json:"size"`
	}
	updateLists struct {
		Source  *string     `json:"source"`
		Pending []updateRow `json:"pending"`
		History []updateRow `json:"history"`
	}
	image struct {
		Data *string `json:"data"`
	}
)

var (
	rules atomic.Pointer[Rules]
	// updates ist die Paketverwaltung, für Tests austauschbar.
	updates = interface {
		Peek() pkgs.State
		Action(context.Context, sys.Request) sys.Result
	}(pkgs.Updates)
	rebootPending = pkgs.RebootPending
	hostName      = func() string { h, _ := os.Hostname(); h, _, _ = strings.Cut(h, "."); return h }
	agentVersion  = func() string {
		if h := current.Load(); h != nil {
			return (*h).Version()
		}
		return ""
	}
	recent = struct {
		sync.Mutex
		inventory, scan time.Time
		running         bool
	}{}
	collecting atomic.Bool
)

// configure übernimmt die Regel vom Server. Sie liegt auf dem Gerät, damit das Fenster auch ohne Verbindung geht.
func configure(r *Rules) {
	rules.Store(r)
	if err := sys.Save(file("interface.json"), r); err != nil {
		logs.Warn(source, "Regel für das Agent-Fenster nicht gespeichert: %v", err)
	}
}

func loadRules() {
	var r *Rules
	if sys.Load(file("interface.json"), &r) && r != nil {
		rules.CompareAndSwap(nil, r)
	}
}

func rule() Rules {
	if r := rules.Load(); r != nil {
		return *r
	}
	return Rules{}
}

func enabled() bool { return rule().Enabled && !Uninstalling() }

func shows(section string) bool { return enabled() && slices.Contains(rule().Sections, section) }

func canInstall() bool { return shows(partUpdates) && rule().UserUpdates && !sys.Mac }

func (r Rules) iconId() string {
	if r.IconDark == nil && r.IconLight == nil {
		return ""
	}
	both := sys.Val(r.IconDark) + "|" + sys.Val(r.IconLight)
	return idOf(&both)
}

// handle beantwortet alles, was gleich fertig ist.
func handle(ctx context.Context, r request, c caller) any {
	number := func() int64 {
		n, err := strconv.ParseInt(r.Id, 10, 64)
		if err != nil || n < 0 {
			return 0
		}
		return n
	}
	switch r.Op {
	case "state":
		if r.Id == partChat { // Das eigene Chat-Fenster gibt es auch ohne Agent-Fenster.
			return chatOnly(c)
		}
		return state(ctx, c)
	case "logo":
		if r.Id == partChat {
			_, _, logo := chat.look()
			return image{logo}
		}
		if enabled() {
			return image{rule().Logo}
		}
		return image{}
	case "icons":
		return map[string]*string{"dark": rule().IconDark, "light": rule().IconLight}
	case "device":
		if shows(partDevice) || shows(partHardware) {
			return deviceFor(c)
		}
	case "software":
		if shows(partSoftware) {
			return softwareFor(c)
		}
	case "updates":
		if shows(partUpdates) {
			return listUpdates()
		}
	case "inventory":
		if shows(partDevice) {
			return refresh(ctx, c)
		}
	case "scan":
		if shows(partUpdates) {
			return scan(ctx, c)
		}
	case "install":
		if canInstall() {
			return install(ctx, c)
		}
	case "kiosk":
		return kiosk(c)
	case "kioskstart":
		return startKiosk(c, r.Id, r.Text)
	case "home":
		return home(c)
	case "report":
		return reportProblem(c)
	case "restartplan":
		return planRestart(c, r.Id)
	case "quiet":
		return setQuiet(c, r.Id)
	case "actions":
		return actions()
	case "actionstart":
		return startAction(c, r.Id, r.Text)
	case "endremote":
		return Visitors.end(ctx, r.Id, c, shows(partRemote))
	// Frage und Meldung zur Fernwartung gibt es unabhängig vom Agent-Fenster.
	case "remote":
		return Visitors.stateFor(ctx, c)
	case "remotelogo":
		return image{Visitors.logoFor(ctx, c)}
	case "answer":
		return Visitors.answer(r.Id, c)
	case "chat":
		if v := chat.view(c, number(), enabled(), r.Text == "active"); v != nil {
			return v
		}
	case "chatread":
		chat.seen(c, number(), true)
		return yes
	case "chatnotice":
		return chat.notice(c)
	case "chatopen":
		return chat.open(c, enabled())
	case "chattyping":
		return chat.userTypes(c, enabled())
	case "chatlater":
		return chat.later(c, number())
	case "chatlock": // Meldung auf dem Sperrbildschirm, nur unter Windows
		return chatNotice{Quit: true}
	// Nachrichten an den Benutzer gibt es ebenfalls ohne Agent-Fenster.
	case "notice":
		return board.view(c)
	case "noticelogo":
		return image{board.logo(c, r.Id)}
	case "noticeok":
		return board.confirm(c, r.Id)
	case "noticereply":
		return board.reply(c, r.Id, enabled())
	}
	return no("denied")
}

func chatOnly(c caller) windowState {
	if !chat.shows(c.account, enabled()) || Uninstalling() {
		return windowState{Quit: true}
	}
	company, color, logo := chat.look()
	r := rule()
	return windowState{Sections: []string{partChat}, Company: company, Color: color, LogoId: idOf(logo), Version: agentVersion(), Host: hostName(), Online: online().Connected(),
		Unread: chat.unread(c.account), Title: sys.Val(r.Title), Subtitle: sys.Val(r.Subtitle), IconId: r.iconId()}
}

func state(ctx context.Context, c caller) windowState {
	if !enabled() {
		return windowState{Quit: true}
	}
	collectOnce()
	r := rule()
	sections := []string{}
	for _, s := range r.Sections {
		if s == partVpn && !own.linked(c.account) || s == partKiosk && !tools.AtLeast(tools.Version(tools.Connect), 1, 19, 0) || s == partActions && !tools.AtLeast(tools.Version(tools.Connect), 1, 22, 0) ||
			s == partHome && !tools.AtLeast(tools.Version(tools.Connect), 1, 24, 0) {
			continue
		}
		sections = append(sections, s)
	}
	if chat.shows(c.account, true) && tools.AtLeast(tools.Version(tools.Connect), 1, 12, 0) {
		sections = append(sections, partChat)
	}
	s := windowState{Sections: sections, CanInstall: canInstall(), Company: r.Company, Color: r.Color, LogoId: idOf(r.Logo), Version: agentVersion(), Host: hostName(), Online: online().Connected(),
		Unread: chat.unread(c.account), Pinned: r.Pinned, Title: sys.Val(r.Title), Subtitle: sys.Val(r.Subtitle), IconId: r.iconId()}
	if !sys.Mac {
		s.Program = sys.Str(tools.Find(tools.Connect, tools.ConnectFile))
	}
	if _, at := parts.Last("details"); !at.IsZero() {
		s.Inventory = &at
	}
	recent.Lock()
	s.InventoryRunning = recent.running
	recent.Unlock()
	if shows(partUpdates) {
		u := updates.Peek()
		s.Updates = &updateSummary{Scanned: u.ScannedUtc, Pending: len(system(u.Available)), Job: u.Job, Progress: u.Progress, Error: u.LastError}
		if u.RebootPending {
			_, why := rebootPending()
			s.Updates.Reboot = slices.ContainsFunc(why, func(x string) bool { return !slices.Contains(r.QuietReboots, x) })
		}
	}
	if shows(partRemote) {
		s.Remote = []runningRemote{}
		for _, v := range Visitors.running(ctx, c) {
			s.Remote = append(s.Remote, runningRemote{v.Id, v.User, v.Since})
		}
	}
	return s
}

// collectOnce liest die Angaben für das Fenster, wenn ohne Verbindung zum Server noch niemand gesammelt hat.
func collectOnce() {
	if _, at := parts.Last("details"); !at.IsZero() || collecting.Swap(true) {
		return
	}
	go func() {
		for _, field := range []string{"details", "hardware", "network", "software"} {
			if s, ok := feature.FindSection(field); ok {
				_, _ = s.Collect()
			}
		}
	}()
}

func deviceFor(c caller) any {
	details, at := parts.Last("details")
	if at.IsZero() {
		return struct{}{}
	}
	// Wer zuletzt angemeldet war, geht andere Benutzer nichts an.
	var shown map[string]any
	if data, err := json.Marshal(details); err == nil && json.Unmarshal(data, &shown) == nil && shown != nil {
		shown["lastUser"] = nil
	}
	hardware, _ := parts.Last("hardware")
	network, _ := parts.Last("network")
	base := Device()
	return deviceInfo{base.Os, base.OsVersion, base.Architecture, base.Cpu, base.Memory, shown, hardware, base.Drives, network, rule().PublicIp, c.account}
}

// sameUser: Programme, die nur für ein anderes Konto installiert sind, gehen diesen Benutzer nichts an.
func sameUser(owner, account string) bool {
	last := func(s string) string { return s[strings.LastIndexByte(s, '\\')+1:] }
	return strings.EqualFold(last(owner), last(account))
}

func softwareFor(c caller) []softwareRow {
	list := []softwareRow{}
	known, _ := parts.Last("software")
	all, _ := known.([]pkgs.Software)
	for _, s := range all {
		if s.User == nil || sameUser(*s.User, c.account) {
			list = append(list, softwareRow{s.Name, s.Version, s.Publisher, s.Source})
		}
	}
	return list
}

// system sind die Updates des Betriebssystems. Alles andere trägt eine Quelle.
func system(list []pkgs.Update) (found []pkgs.Update) {
	for _, u := range list {
		if sys.Val(u.Source) == "" {
			found = append(found, u)
		}
	}
	return found
}

func listUpdates() updateLists {
	rows := func(list []pkgs.Update) []updateRow {
		found := []updateRow{}
		for _, u := range list {
			found = append(found, updateRow{u.Title, u.Kb, u.Category, u.Status, u.Date, u.SizeBytes})
		}
		return found
	}
	u := updates.Peek()
	return updateLists{u.Source, rows(system(u.Available)), rows(u.History)}
}

// refresh lässt das Gerät neu inventarisieren.
func refresh(ctx context.Context, c caller) result {
	h := current.Load()
	if h == nil || !online().Connected() {
		return no("offline")
	}
	recent.Lock()
	defer recent.Unlock()
	now := clock()
	switch {
	case now.Sub(recent.inventory) < actionPause:
		return no("wait")
	case recent.running:
		return no("busy")
	}
	recent.inventory, recent.running = now, true
	asked := time.Now()
	(*h).WantInventory()
	go func() {
		defer func() { recent.Lock(); recent.running = false; recent.Unlock() }()
		for range 180 {
			if !pause(context.WithoutCancel(ctx), time.Second) {
				return
			}
			if _, at := parts.Last("network"); at.After(asked) {
				tellServer("inventory", c, "", nil)
				return
			}
		}
		logs.Warn(source, "Inventar aus dem Agent-Fenster nicht gemeldet")
	}()
	return yes
}

func scan(ctx context.Context, c caller) result {
	recent.Lock()
	if clock().Sub(recent.scan) < actionPause {
		recent.Unlock()
		return no("wait")
	}
	recent.scan = clock()
	recent.Unlock()
	return begin(ctx, sys.Args{"op": "scan"}, "updates.scan", c, "")
}

// install spielt alle ausstehenden Updates des Systems ein, keine Programme aus anderen Paketquellen. Neu gestartet wird nie von selbst.
func install(ctx context.Context, c caller) result {
	pending := system(updates.Peek().Available)
	if len(pending) == 0 {
		return no("none")
	}
	ids := make([]string, len(pending))
	for i, p := range pending {
		ids[i] = p.Id
	}
	return begin(ctx, sys.Args{"op": "install", "ids": strings.Join(ids, ",")}, "updates.install", c, fmt.Sprintf("%d Updates", len(pending)))
}

func begin(ctx context.Context, args sys.Args, action string, c caller, details string) result {
	got := updates.Action(context.WithoutCancel(ctx), sys.Request{Kind: "updates.action", Args: args, User: c.account})
	if !got.Ok {
		if updates.Peek().Job != nil {
			return no("busy")
		}
		return no(got.Message)
	}
	var job *string
	if id, ok := strings.CutPrefix(sys.Val(got.Output), sys.JobPrefix); ok {
		job = &id
	}
	tellServer(action, c, details, job)
	return yes
}

// tellServer meldet, was jemand im Fenster ausgelöst hat. Für Tests austauschbar.
var tellServer = func(action string, c caller, details string, job *string) {
	if server := online(); server.Connected() {
		go func() {
			if err := server.Invoke(nil, "ReportInterfaceAction", action, c.account, details, job); err != nil {
				logs.Debug(source, "Aktion aus dem Agent-Fenster nicht gemeldet: %v", err)
			}
		}()
	}
}
