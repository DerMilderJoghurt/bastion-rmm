//go:build unix

package window

import (
	"cmp"
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"net"
	"net/url"
	"os"
	"os/exec"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/desk"
	"bastion-agent/unix/sys"
	"bastion-agent/unix/tools"
)

// Dieser Rechner als PC eines Technikers: Der Agent baut SSH, RDP und VPN zu anderen Geräten selbst auf und startet dafür „Bastion Connect“.
// Welcher PC das ist, zeigt der Link aus dem Menü „VPN“. Das geht erst, wenn jemand hier am Bildschirm zugestimmt hat. Die Zustimmung liegt auf
// diesem Rechner, der Server allein kann sie nicht erteilen. Endet der Agent, schließt sich die Eingabe des Programms: Es beendet das VPN.

const (
	linkSource = "Bastion-Links"
	maxLinks   = 20
	maxLink    = 2048
	notLinked  = "not-linked"
	ownMode    = "own" // nichts aufbauen, nur fragen, ob das ein Computer dieses Benutzers werden soll
	claimTime  = 24 * time.Hour
)

var (
	askTime     = 38 * time.Second
	toolWait    = 35 * time.Second
	askToolWait = 12 * time.Second
	claimPause  = 15 * time.Second
	// Thumbprint ist das von Hand hinterlegte Zertifikat des Servers, das Hauptpaket setzt es.
	Thumbprint = func() string { return "" }
	// findConnect ist für Tests austauschbar.
	findConnect = func() string { return tools.Find(tools.Connect, tools.ConnectFile) }
	// ownWindow: Ab dieser Version kennt Bastion Connect die Frage „Soll das ein Computer von … werden?“.
	ownWindow = func() bool { return tools.AtLeast(tools.Version(tools.Connect), 1, 21, 0) }
	// atScreen startet Bastion Connect am Bildschirm und wartet auf die Antwort.
	atScreen = func(ctx context.Context, u desk.User, limit time.Duration, args ...string) int {
		code, _ := desk.Run(ctx, u, limit, findConnect(), args...)
		return code
	}
)

type (
	// link sagt, wer diesen PC als eigenen nutzen darf: der Bastion-Benutzer und das Konto, das zugestimmt hat. Die Namen stehen so auch in
	// der Datei des .NET-Agents.
	link struct{ UserId, UserName, Account string }

	linkInfo struct {
		UserId   string `json:"userId"`
		UserName string `json:"userName"`
		Mode     string `json:"mode"`
		Label    string `json:"label"`
		Device   string `json:"device"`
	}
	ownComputer struct {
		sync.Mutex
		asking atomic.Bool
	}
	// screen ist die Sitzung des Menschen an diesem PC. Der Dienst kommt von sich aus nicht auf den Bildschirm: Das Programm, das der Browser
	// mit dem Link gestartet hat, bleibt verbunden und führt dort aus, was hier gebraucht wird.
	screen struct {
		conn    net.Conn
		account string
	}
)

var own ownComputer

func (o *ownComputer) load() (list []link) {
	sys.Load(file("own-computer.json"), &list)
	return list
}

func (o *ownComputer) save(list []link) error {
	return sys.Save(file("own-computer.json"), sys.List(list))
}

func (o *ownComputer) linked(account string) bool {
	o.Lock()
	defer o.Unlock()
	return slices.ContainsFunc(o.load(), func(l link) bool { return same(l.Account, account) })
}

func (o *ownComputer) without(user string) []link {
	return slices.DeleteFunc(o.load(), func(l link) bool { return l.UserId == user })
}

func unlink(user string) sys.Result {
	own.Lock()
	defer own.Unlock()
	if err := own.save(own.without(user)); err != nil {
		return sys.Fail(err.Error())
	}
	return sys.Ok("Die Verknüpfung ist aufgehoben.")
}

// run startet Bastion Connect in der Sitzung. Mit wait kommt der Rückgabewert.
func (s *screen) run(wait time.Duration, args ...string) (int, error) {
	order, _ := json.Marshal(struct {
		Run  []string `json:"run"`
		Wait bool     `json:"wait"`
	}{args, wait > 0})
	limit := wait + 10*time.Second
	_ = s.conn.SetWriteDeadline(time.Now().Add(limit))
	gone := errors.New("Bastion Connect auf diesem PC antwortet nicht mehr.")
	if _, err := s.conn.Write(append(order, '\n')); err != nil {
		return -1, gone
	}
	line, err := readLine(s.conn, 256, limit)
	if err != nil {
		return -1, gone
	}
	answer := struct{ Code int }{1}
	if sys.Unmarshal([]byte(line), &answer) != nil {
		return -1, gone
	}
	if wait == 0 && answer.Code != 0 {
		return answer.Code, errors.New("Bastion Connect ließ sich nicht starten.")
	}
	return answer.Code, nil
}

// openLink nimmt einen Link an, den der Browser an Bastion Connect gegeben hat.
func openLink(ctx context.Context, conn *net.UnixConn, c caller) {
	text, err := readLine(conn, maxLink, 5*time.Second)
	if err != nil {
		return
	}
	own.follow(ctx, text, &screen{conn, c.account})
}

var ticketPattern = regexp.MustCompile(`^[0-9a-f]{64}$`)

// ticketOf: Nur das Ticket zählt. Was damit geht, sagt der Server, bei dem dieser Agent angemeldet ist.
func ticketOf(text string) string {
	u, err := url.Parse(text)
	if err != nil || u.Scheme != "bastion-connect" || strings.Trim(u.Host+u.Path, "/") != "open" {
		return ""
	}
	for _, part := range strings.Split(u.RawQuery, "&") {
		if ticket, ok := strings.CutPrefix(part, "ticket="); ok {
			if ticketPattern.MatchString(ticket) {
				return ticket
			}
			return ""
		}
	}
	return ""
}

// follow: Ein Link aus dem Menü „VPN“ ging in dieser Sitzung auf, hier sitzt also der Techniker. Beim ersten Mal fragt der Agent am Bildschirm
// nach: Ein untergeschobener Link soll niemanden in ein fremdes Netz bringen.
func (o *ownComputer) follow(ctx context.Context, text string, at *screen) {
	ticket, server := ticketOf(text), online()
	if ticket == "" || !server.Connected() || o.asking.Swap(true) { // eine Rückfrage nach der anderen
		return
	}
	defer o.asking.Store(false)
	if err := o.answerLink(ctx, server, ticket, at); err != nil {
		logs.Warn(linkSource, "Bastion-Link nicht ausgeführt: %v", err)
	}
}

func (o *ownComputer) answerLink(ctx context.Context, server server, ticket string, at *screen) error {
	var info *linkInfo
	if err := server.Invoke(&info, "ConnectLinkOpened", ticket); err != nil {
		return err
	}
	if info == nil {
		logs.Info(linkSource, "Bastion-Link abgelehnt: abgelaufen oder nicht von diesem Server")
		return nil
	}
	refuse := func(why string) error { return server.Invoke(nil, "ConnectLinkAnswered", ticket, nil, why) }
	o.Lock()
	known := slices.ContainsFunc(o.load(), func(l link) bool { return l.UserId == info.UserId && same(l.Account, at.account) })
	o.Unlock()
	if !known {
		logs.Info(linkSource, "Rückfrage am Bildschirm für %s: %s", info.UserName, info.Mode)
		if !ask(ctx, at, *info) {
			logs.Info(linkSource, "%s hat %s nicht zugestimmt oder nicht geantwortet", at.account, info.UserName)
			if info.Mode == ownMode {
				return refuse("Am Computer wurde nicht zugestimmt.")
			}
			return refuse("An deinem PC wurde nicht zugestimmt.")
		}
		if err := o.remember(info.UserId, info.UserName, at.account); err != nil {
			return err
		}
	}
	// Der Server bietet darauf das Zusatzprogramm an.
	if err := server.Invoke(nil, "ConnectLinkAnswered", ticket, at.account, nil); err != nil {
		return err
	}
	if info.Mode == ownMode {
		return nil
	}
	if got := o.open(ctx, sys.Args{"userId": info.UserId, "mode": info.Mode, "ticket": ticket}, at); !got.Ok {
		return refuse(got.Message)
	}
	return nil
}

func (o *ownComputer) remember(user, name, account string) error {
	o.Lock()
	defer o.Unlock()
	list := append(o.without(user), link{user, name, account})
	if err := o.save(list[max(0, len(list)-maxLinks):]); err != nil {
		return err
	}
	logs.Info(linkSource, "PC mit Bastion-Benutzer %s verknüpft, bestätigt von %s", name, account)
	return nil
}

// link: Jemand hat dieses Gerät in Bastion als eigenen Computer ausgesucht. Ob es das wird, entscheidet, wer hier gerade am Bildschirm
// angemeldet ist. Ohne Antwort bleibt es beim Nein. Output nennt das Konto, das zugestimmt hat.
func (o *ownComputer) link(ctx context.Context, args sys.Args) sys.Result {
	user, name := args["userId"], args["userName"]
	if user == "" || strings.TrimSpace(name) == "" {
		return sys.Fail("Ungültiger Auftrag.")
	}
	seconds, err := strconv.Atoi(args["seconds"])
	if err != nil {
		seconds = 60
	}
	until := time.Now().Add(time.Duration(min(max(seconds, 15), 120)) * time.Second)
	if o.asking.Swap(true) {
		return sys.Fail("An diesem Gerät steht gerade schon eine Rückfrage.")
	}
	defer o.asking.Store(false)
	at := who(ctx)
	if at == nil || at.Key == 0 {
		return sys.Fail("Am Gerät ist gerade niemand angemeldet.")
	}
	if !waitOwn(ctx) {
		return sys.Fail("Auf dem Gerät wird das Fenster für die Rückfrage noch geladen. Bitte gleich noch einmal versuchen.")
	}
	logs.Info(linkSource, "Rückfrage am Bildschirm: %s möchte dieses Gerät als eigenen Computer, gefragt wird %s", name, at.Account)
	left := max(time.Until(until), 5*time.Second)
	switch code := atScreen(ctx, *at, left+3*time.Second, "ask", ownQuestion(name, at.Account, left)); code {
	case 10:
	case 11:
		logs.Info(linkSource, "%s hat %s nicht zugestimmt oder nicht geantwortet", at.Account, name)
		return sys.Fail("Am Gerät wurde nicht zugestimmt.")
	default:
		logs.Warn(linkSource, "Das Fenster für die Rückfrage ging nicht auf (%d)", code)
		return sys.Fail("Auf dem Gerät ließ sich das Fenster für die Rückfrage nicht öffnen.")
	}
	if err := o.remember(user, name, at.Account); err != nil {
		return sys.Fail(err.Error())
	}
	return sys.Result{Ok: true, Message: "Das ist jetzt ein Computer dieses Benutzers.", Output: sys.Ptr(at.Account)}
}

func waitOwn(ctx context.Context) bool {
	for until := time.Now().Add(askToolWait); ; {
		if ownWindow() && findConnect() != "" {
			return true
		}
		if !time.Now().Before(until) || !pause(ctx, 500*time.Millisecond) {
			return false
		}
	}
}

func ownQuestion(user, account string, limit time.Duration) string {
	host, _ := os.Hostname()
	question, _ := json.Marshal(map[string]any{"user": printable(user), "device": strings.TrimSuffix(host, ".local"), "kind": ownMode, "account": printable(account), "seconds": int(limit.Seconds())})
	return base64.StdEncoding.EncodeToString(question)
}

// ---- Bei der Installation hieß es „Das ist mein Computer“ ----

func claimFile() string { return file("own-claim.json") }

type (
	pendingClaim struct{ UntilUtc time.Time }
	claimAnswer  struct {
		State    string  `json:"state"`
		UserId   *string `json:"userId"`
		UserName *string `json:"userName"`
		Message  *string `json:"message"`
	}
)

func claimPending(now time.Time) bool {
	if !sys.IsFile(claimFile()) {
		return false
	}
	var claim pendingClaim
	if sys.Load(claimFile(), &claim) && claim.UntilUtc.After(now) && !claim.UntilUtc.After(now.Add(claimTime)) {
		return true
	}
	_ = remove(claimFile())
	logs.Info(linkSource, "Eintragen als eigener Computer aufgegeben, die Frist nach der Installation ist vorbei")
	return false
}

// claim läuft, solange die Verbindung steht und die Vormerkung gilt. Eine Rückfrage gibt es nicht: Wer den Befehl hier ausgeführt hat, saß am Gerät.
func (o *ownComputer) claim(ctx context.Context) {
	for claimPending(time.Now()) {
		if u := who(ctx); u != nil && u.Key != 0 {
			done, err := o.claimOnce(u.Account)
			if err != nil {
				logs.Warn(linkSource, "Eintragen als eigener Computer nicht möglich, nächster Versuch mit der nächsten Verbindung: %v", err)
				return
			}
			if done {
				return
			}
		}
		if !pause(ctx, claimPause) {
			return
		}
	}
}

func (o *ownComputer) claimOnce(account string) (done bool, err error) {
	var answer claimAnswer
	if err := online().Invoke(&answer, "ClaimOwnComputer", account); err != nil {
		return false, err
	}
	switch {
	case answer.State == "linked" && sys.Val(answer.UserId) != "":
		if err := o.remember(*answer.UserId, sys.Val(answer.UserName), account); err != nil {
			return false, err
		}
	case answer.State == "later":
		return false, nil
	default:
		logs.Warn(linkSource, "Dieses Gerät wird kein eigener Computer: %s", cmp.Or(sys.Val(answer.Message), answer.State))
	}
	return true, remove(claimFile())
}

func printable(s string) string {
	return sys.UserText(strings.Map(func(r rune) rune {
		if r < ' ' || r >= 0x7F && r < 0xA0 {
			return -1
		}
		return r
	}, s), 80)
}

// ask ist die Rückfrage im Fenster von Bastion Connect. Ohne Antwort gilt sie als abgelehnt.
func ask(ctx context.Context, at *screen, info linkInfo) bool {
	if waitTool(ctx, askToolWait) == "" || !tools.AtLeast(tools.Version(tools.Connect), 1, 1, 0) {
		return false
	}
	if info.Mode == ownMode {
		if !waitOwn(ctx) {
			return false
		}
		code, err := at.run(askTime, "ask", ownQuestion(info.UserName, at.account, askTime-2*time.Second))
		if code != 10 && code != 11 {
			logs.Info(linkSource, "Eigenes Fenster für die Rückfrage nicht möglich (%d, %v)", code, err)
		}
		return code == 10
	}
	question, _ := json.Marshal(map[string]string{"user": printable(info.UserName), "label": printable(info.Label), "device": printable(info.Device)})
	code, err := at.run(askTime, "ask", base64.StdEncoding.EncodeToString(question))
	if code != 10 && code != 11 {
		logs.Info(linkSource, "Eigenes Fenster für die Rückfrage nicht möglich (%d, %v)", code, err)
	}
	return code == 10
}

// waitTool: Direkt nach dem Verknüpfen lädt der Agent das Programm erst noch herunter.
func waitTool(ctx context.Context, limit time.Duration) string {
	for until := time.Now().Add(limit); ; {
		if tool := findConnect(); tool != "" || !time.Now().Before(until) || !pause(ctx, 500*time.Millisecond) {
			return tool
		}
	}
}

func (o *ownComputer) open(ctx context.Context, args sys.Args, from *screen) sys.Result {
	mode, ticket := args["mode"], args["ticket"]
	if !slices.Contains([]string{"ssh", "rdp", "device", "network"}, mode) || !ticketPattern.MatchString(ticket) {
		return sys.Fail("Ungültiger Auftrag.")
	}
	o.Lock()
	list := o.load()
	o.Unlock()
	i := slices.IndexFunc(list, func(l link) bool { return l.UserId == args["userId"] })
	if i < 0 {
		return sys.Result{Message: "Dieser PC ist nicht mit deinem Bastion-Benutzer verknüpft.", Output: sys.Ptr(notLinked)}
	}
	// Nur für das Konto, das zugestimmt hat, und nur über das Programm, das in seiner Sitzung wartet.
	if from == nil || !same(from.account, list[i].Account) {
		return sys.Fail("„" + list[i].Account + "“ ist an diesem PC gerade nicht angemeldet.")
	}
	tool := waitTool(ctx, toolWait)
	if tool == "" {
		return sys.Fail("Das Zusatzprogramm für diesen PC wird noch geladen. Bitte gleich noch einmal versuchen.")
	}
	_, base, _, err := access()
	if err != nil {
		return sys.Fail(err.Error())
	}
	order, _ := json.Marshal(map[string]string{"server": strings.TrimRight(base, "/"), "mode": mode, "ticket": ticket, "thumbprint": Thumbprint()})
	if mode == "ssh" || mode == "rdp" {
		if _, err := from.run(0, "direct", base64.StdEncoding.EncodeToString(order)); err != nil {
			return sys.Fail(err.Error())
		}
	} else if err := startVpn(tool, order, from); err != nil {
		return sys.Fail(err.Error())
	}
	return sys.Ok("Verbindung wird aufgebaut.")
}

// startVpn: Mehrere VPNs laufen nebeneinander, jedes als eigener Prozess. Er endet mit seiner Verbindung: getrennt in Bastion, am Symbol neben
// der Uhr oder weil der Agent endet und sich damit die Eingabe schließt.
func startVpn(tool string, order []byte, at *screen) error {
	vpn := exec.Command(tool, "agent")
	vpn.Dir = "/"
	input, err := vpn.StdinPipe()
	if err != nil {
		return err
	}
	if err := vpn.Start(); err != nil {
		return errors.New("Bastion Connect ließ sich nicht starten.")
	}
	go func() { _ = vpn.Wait() }() // schließt auch die Eingabe
	if _, err := input.Write(order); err != nil {
		return errors.New("Bastion Connect ließ sich nicht starten.")
	}
	if tools.AtLeast(tools.Version(tools.Connect), 1, 1, 0) {
		if _, err := at.run(0, "tray"); err != nil {
			logs.Info(linkSource, "Symbol neben der Uhr nicht gestartet: %v", err) // das VPN läuft auch ohne
		}
	}
	return nil
}
