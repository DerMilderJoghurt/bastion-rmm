//go:build unix

package discovery

import (
	"bytes"
	"compress/gzip"
	"context"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"hash"
	"io"
	"io/fs"
	"net"
	"net/http"
	"slices"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"github.com/pkg/sftp"
	"golang.org/x/crypto/ssh"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

// sshAccess ist der Zugang zu einem Gerät ohne Agent. HostKey ist sein bekannter Schlüssel als „Art SHA256:Fingerabdruck“. Weicht er ab,
// endet die Verbindung vor der Anmeldung. OldMethods lässt auch Verfahren zu, die als unsicher gelten.
type sshAccess struct {
	Port                 int
	User                 string
	Password, PrivateKey string
	Passphrase, HostKey  string
	OldMethods           bool
}

// sshOrder sind mehrere Schritte in einer Anmeldung. Zugangsdaten und Befehle darin dürfen nie ins Log. Mit Terminal schreibt der Agent die
// Befehle nacheinander in ein Terminal, viele Switches können nur das.
type sshOrder struct {
	Host     string
	Access   *sshAccess
	Steps    []sshStep
	Terminal bool
}

// sshStep ist ein Befehl (run) oder eine Datei, die der Agent vom Gerät holt (get) oder zum Gerät schickt (put). MayDrop heißt, dass die
// Verbindung dabei abreißen darf, etwa bei einem Neustart.
type sshStep struct {
	Kind, Text        string
	Seconds, MaxBytes int
	MayDrop           bool
	File, Sha256      string
}

type sshAnswer struct {
	State, Message        string
	Ip, HostKey, Software *string
	Results               []sshResult
	Banner                *string
}

type sshResult struct {
	Output    string
	Exit      *int
	Error     *string
	Truncated bool
	Sha256    *string
	Size      *int64
}

const (
	sshOk          = "ok"
	sshUnresolved  = "unresolved"
	sshUnreachable = "unreachable"
	sshHostKey     = "hostkey"
	sshLogin       = "login"
	sshKey         = "key"
	sshMethods     = "methods"
	sshFailed      = "failed"

	sshParallel = 8
	sshConnect  = 15 * time.Second
	// Kürzer als die Wartezeit des Servers, damit der den Grund erfährt.
	sshLimit      = 225 * time.Second
	sshMaxSeconds = 180
	sshMaxSteps   = 120
	sshMaxBytes   = 4 << 20
	sshMaxTotal   = 5 << 20
	sshMaxFile    = 64 << 20
	sshFilePath   = "/api/agent/ssh/"
	sshDropped    = "Die Verbindung ist abgerissen."
	sshTooSlow    = "Der Befehl wurde nicht rechtzeitig fertig."
)

var (
	sshSlots   = make(chan struct{}, sshParallel)
	errHostKey = errors.New("anderer Schlüssel")
	errTooBig  = errors.New("Die Datei ist zu groß.")
)

// serverAccess ist der Zugang zum eigenen Server, um Dateien auszutauschen.
type serverAccess func() (*http.Client, string, http.Header, error)

func sshAction(ctx context.Context, h feature.Host, r feature.Request) feature.Result {
	var order sshOrder
	if json.Unmarshal([]byte(r.Args["order"]), &order) != nil || !order.valid() {
		return feature.Failed(badOrder)
	}
	ctx, stop := context.WithTimeout(ctx, sshLimit)
	defer stop()
	files := serverAccess(func() (*http.Client, string, http.Header, error) {
		if s, ok := h.(interface {
			Server() (*http.Client, string, http.Header, error)
		}); ok {
			return s.Server()
		}
		return nil, "", nil, errors.New("kein Zugang zum Server")
	})
	result := sshAnswer{State: sshFailed, Message: "Das Gerät antwortet zu langsam, die Abfrage wurde nicht fertig.", Results: []sshResult{}}
	select {
	case sshSlots <- struct{}{}:
		result = runSsh(ctx, order, files)
		<-sshSlots
	case <-ctx.Done():
	}
	// Weder Befehle noch Ausgaben, nur wie es ausging.
	logs.Debug(source, "SSH: %s, %d von %d Schritten", result.State, len(result.Results), len(order.Steps))
	text := packJSON(result)
	return feature.Result{Ok: result.State == sshOk, Message: result.Message, Output: &text}
}

// packJSON packt die Antwort (gzip und Base64). Ausgaben voller Zeilenumbrüche und Sonderzeichen passen sonst nicht in eine Nachricht.
func packJSON(value any) string {
	var packed bytes.Buffer
	w := gzip.NewWriter(&packed)
	io.WriteString(w, sys.JSON(value))
	w.Close()
	return base64.StdEncoding.EncodeToString(packed.Bytes())
}

func (o *sshOrder) valid() bool {
	if o.Host == "" || o.Access == nil || o.Access.User == "" || o.Access.Port < 1 || o.Access.Port > 65535 || len(o.Steps) == 0 || len(o.Steps) > sshMaxSteps {
		return false
	}
	return !slices.ContainsFunc(o.Steps, func(s sshStep) bool {
		switch s.Kind {
		case "run":
			return s.Text == ""
		case "get":
			return s.Text == "" || s.File == ""
		case "put":
			return s.Text == "" || s.File == "" || len(s.Sha256) != 64
		}
		return true
	})
}

func (s *sshStep) limit() time.Duration {
	return time.Duration(max(1, min(s.Seconds, sshMaxSeconds))) * time.Second
}

func runSsh(ctx context.Context, order sshOrder, files serverAccess) (result sshAnswer) {
	result.Results = []sshResult{}
	done := func(state, message string) sshAnswer {
		result.State, result.Message = state, message
		return result
	}
	ip, ok := resolve(ctx, order.Host)
	if !ok {
		return done(sshUnresolved, unresolved)
	}
	result.Ip = sys.Ptr(ip.String())
	config, err := order.Access.config(func(key string) { result.HostKey = &key })
	if missing := (*ssh.PassphraseMissingError)(nil); errors.As(err, &missing) {
		return done(sshKey, "Der private Schlüssel ist mit einem Kennwort geschützt. Bitte trag es ein.")
	} else if err != nil {
		return done(sshKey, "Der private Schlüssel ist nicht lesbar oder sein Kennwort stimmt nicht.")
	}
	client, err := dialSsh(ctx, net.JoinHostPort(ip.String(), strconv.Itoa(order.Access.Port)), config)
	if err != nil {
		return done(order.Access.explain(err))
	}
	defer client.Close()
	result.Software = sys.Ptr(string(client.ServerVersion()))
	gone := make(chan struct{})
	go func() { client.Wait(); close(gone) }()
	isGone := func() bool {
		select {
		case <-gone:
			return true
		case <-time.After(20 * time.Millisecond):
			return false
		}
	}
	var transfer *sftp.Client
	defer func() {
		if transfer != nil {
			transfer.Close()
		}
	}()
	var terminal *sshTerminal
	if order.Terminal {
		if terminal, err = newSshTerminal(client); err != nil {
			return done(sshFailed, "Das Gerät öffnet kein Terminal.")
		}
		defer terminal.close()
		banner := terminal.open(ctx, order.Access)
		result.Banner = &banner
	}
	left := sshMaxTotal
	for _, step := range order.Steps {
		most := min(max(1, min(step.MaxBytes, sshMaxBytes)), left)
		limited, stop := context.WithTimeout(ctx, step.limit())
		var part sshResult
		switch {
		case step.Kind != "run":
			if transfer == nil {
				transfer, err = openSftp(limited, client)
			}
			if err != nil {
				part.Error, err = sys.Ptr("Das Gerät bietet keine Dateiübertragung (SFTP) an."), nil
			} else if step.Kind == "get" {
				part = getFile(limited, transfer, step, files)
			} else {
				part = putFile(limited, transfer, step, files)
			}
		case terminal != nil:
			part = terminal.run(limited, step.Text, most)
		default:
			part = execSsh(limited, client, step.Text, most)
		}
		slow := limited.Err() != nil
		stop()
		if ctx.Err() != nil {
			return done(sshFailed, "Das Gerät antwortet zu langsam, die Abfrage wurde nicht fertig.")
		}
		dropped := isGone() || terminal != nil && terminal.isClosed()
		if step.MayDrop && (dropped || slow) {
			part.Error = nil
		}
		result.Results = append(result.Results, part)
		left -= len(part.Output)
		if step.MayDrop && dropped {
			break
		}
		if dropped && len(result.Results) < len(order.Steps) {
			return done(sshFailed, sshDropped)
		}
		if left <= 0 {
			return done(sshFailed, "Das Gerät hat zu viel auf einmal geantwortet.")
		}
	}
	return done(sshOk, "")
}

// fingerprint ist „Art SHA256:Fingerabdruck“, wie es auch OpenSSH zeigt.
func fingerprint(key ssh.PublicKey) string {
	sum := sha256.Sum256(key.Marshal())
	return key.Type() + " SHA256:" + base64.RawStdEncoding.EncodeToString(sum[:])
}

func (a *sshAccess) config(seen func(string)) (*ssh.ClientConfig, error) {
	var methods []ssh.AuthMethod
	if a.PrivateKey != "" {
		text := []byte(strings.TrimSpace(strings.ReplaceAll(a.PrivateKey, "\r", "")) + "\n")
		var signer ssh.Signer
		var err error
		if a.Passphrase == "" {
			signer, err = ssh.ParsePrivateKey(text)
		} else if signer, err = ssh.ParsePrivateKeyWithPassphrase(text, []byte(a.Passphrase)); err != nil {
			// Ein Kennwort zu einem Schlüssel, der keins hat, schadet nicht.
			if plain, failed := ssh.ParsePrivateKey(text); failed == nil {
				signer, err = plain, nil
			}
		}
		if err != nil {
			return nil, err
		}
		methods = append(methods, ssh.PublicKeys(signer))
	}
	if a.Password != "" || len(methods) == 0 {
		methods = append(methods, ssh.Password(a.Password), ssh.KeyboardInteractive(func(_, _ string, questions []string, echos []bool) ([]string, error) {
			// Viele Geräte fragen das Kennwort nur so ab. Beantwortet wird, was verdeckt eingegeben würde.
			answers := make([]string, len(questions))
			for i := range questions {
				if !echos[i] {
					answers[i] = a.Password
				}
			}
			return answers, nil
		}))
	}
	good, old := ssh.SupportedAlgorithms(), ssh.InsecureAlgorithms()
	hostKeys, exchanges, ciphers, macs := good.HostKeys, good.KeyExchanges, good.Ciphers, good.MACs
	if a.OldMethods {
		hostKeys, exchanges = append(hostKeys, old.HostKeys...), append(exchanges, old.KeyExchanges...)
		ciphers, macs = append(ciphers, old.Ciphers...), append(macs, old.MACs...)
	}
	// Zertifikate prüft hier niemand. Mit bekanntem Schlüssel nur dessen Art aushandeln: Ein Gerät hat mehrere, und jeder hat einen anderen Fingerabdruck.
	// Der .NET-Agent fragt auch zuerst nach Ed25519.
	kind, _, _ := strings.Cut(a.HostKey, " ")
	slices.SortStableFunc(hostKeys, func(x, y string) int { return hostKeyRank(x) - hostKeyRank(y) })
	hostKeys = slices.DeleteFunc(hostKeys, func(n string) bool {
		return strings.Contains(n, "-cert-") || kind != "" && n != kind && !(kind == ssh.KeyAlgoRSA && strings.HasPrefix(n, "rsa-sha2-"))
	})
	return &ssh.ClientConfig{
		Config: ssh.Config{KeyExchanges: exchanges, Ciphers: ciphers, MACs: macs},
		User:   a.User, Auth: methods, HostKeyAlgorithms: hostKeys, Timeout: sshConnect, ClientVersion: "SSH-2.0-Bastion",
		HostKeyCallback: func(_ string, _ net.Addr, key ssh.PublicKey) error {
			shown := fingerprint(key)
			seen(shown)
			if a.HostKey != "" && a.HostKey != shown {
				return errHostKey
			}
			return nil
		},
	}, nil
}

func hostKeyRank(name string) int {
	return slices.IndexFunc([]string{ssh.KeyAlgoED25519, "ecdsa-", "rsa-", ""}, func(p string) bool { return strings.HasPrefix(name, p) })
}

func dialSsh(ctx context.Context, address string, config *ssh.ClientConfig) (*ssh.Client, error) {
	ctx, stop := context.WithTimeout(ctx, sshConnect)
	defer stop()
	conn, err := (&net.Dialer{}).DialContext(ctx, "tcp", address)
	if err != nil {
		return nil, err
	}
	// Bricht auch ab, wenn das Gerät mitten in der Anmeldung verstummt.
	conn.SetDeadline(time.Now().Add(sshConnect))
	link, channels, requests, err := ssh.NewClientConn(conn, address, config)
	if err != nil {
		conn.Close()
		return nil, err
	}
	conn.SetDeadline(time.Time{})
	return ssh.NewClient(link, channels, requests), nil
}

func (a *sshAccess) explain(err error) (state, message string) {
	var timeout net.Error
	var negotiation *ssh.AlgorithmNegotiationError
	switch {
	case errors.Is(err, errHostKey):
		return sshHostKey, "Das Gerät zeigt einen anderen SSH-Schlüssel als bisher. Bastion hat sich nicht angemeldet."
	case errors.As(err, &negotiation):
		if a.HostKey != "" && strings.Contains(err.Error(), "host key") {
			return sshHostKey, "Das Gerät bietet den bekannten SSH-Schlüssel nicht mehr an. Bastion hat sich nicht angemeldet."
		}
		if a.OldMethods {
			return sshMethods, "Das Gerät bietet kein Verfahren an, das Bastion kennt."
		}
		return sshMethods, "Das Gerät bietet nur Verfahren an, die als unsicher gelten. Schalte „Alte Verfahren zulassen“ ein, wenn es nichts Besseres kann."
	// Die Bibliothek stolpert, wenn das Gerät die Rückfrage nach dem Kennwort gleich ablehnt (51 = Anmeldung abgelehnt).
	case strings.Contains(err.Error(), "unable to authenticate"), strings.Contains(err.Error(), "unexpected message type 51"):
		if a.PrivateKey == "" {
			return sshLogin, "Benutzer oder Kennwort stimmt nicht."
		}
		return sshLogin, "Das Gerät nimmt weder den Schlüssel noch das Kennwort an."
	case errors.Is(err, syscall.ECONNREFUSED):
		return sshUnreachable, fmt.Sprintf("An Port %d nimmt das Gerät keine Verbindung an. Ist SSH dort eingeschaltet?", a.Port)
	case errors.Is(err, context.DeadlineExceeded), errors.As(err, &timeout) && timeout.Timeout():
		return sshUnreachable, fmt.Sprintf("Port %d antwortet nicht rechtzeitig.", a.Port)
	case errors.Is(err, io.EOF), errors.Is(err, syscall.ECONNRESET):
		return sshUnreachable, "Das Gerät hat die Verbindung beim Anmelden beendet."
	}
	return sshUnreachable, "Das Gerät ist über SSH nicht erreichbar."
}

// limitedText sammelt höchstens max Bytes und nimmt den Rest an, ohne ihn zu behalten, sonst bliebe der Befehl stehen.
type limitedText struct {
	sync.Mutex
	bytes bytes.Buffer
	max   int
	cut   bool
}

func (l *limitedText) Write(p []byte) (int, error) {
	l.Lock()
	defer l.Unlock()
	take := min(len(p), l.max-l.bytes.Len())
	l.bytes.Write(p[:take])
	l.cut = l.cut || take < len(p)
	return len(p), nil
}

func (l *limitedText) result() sshResult {
	l.Lock()
	defer l.Unlock()
	return sshResult{Output: strings.ReplaceAll(strings.ToValidUTF8(l.bytes.String(), "\uFFFD"), "\x00", ""), Truncated: l.cut}
}

func execSsh(ctx context.Context, client *ssh.Client, text string, most int) sshResult {
	type opened struct {
		session *ssh.Session
		err     error
	}
	opening := make(chan opened, 1)
	go func() { s, err := client.NewSession(); opening <- opened{s, err} }()
	var session *ssh.Session
	select {
	case o := <-opening:
		if o.err != nil {
			return sshResult{Error: sys.Ptr(sshDropped)}
		}
		session = o.session
	case <-ctx.Done():
		return sshResult{Error: sys.Ptr(sshTooSlow)}
	}
	defer session.Close()
	output, failures := &limitedText{max: most}, &limitedText{max: 4096}
	session.Stdout, session.Stderr = output, failures
	ended := make(chan error, 1)
	go func() { ended <- session.Run(text) }()
	var err error
	select {
	case err = <-ended:
	case <-ctx.Done():
		session.Signal(ssh.SIGTERM)
		result := output.result()
		result.Error = sys.Ptr(sshTooSlow)
		return result
	}
	result := output.result()
	var exit *ssh.ExitError
	var silent *ssh.ExitMissingError
	switch {
	case err == nil:
		result.Exit = sys.Ptr(0)
	case errors.As(err, &exit):
		result.Exit = sys.Ptr(exit.ExitStatus())
		if why := []rune(strings.TrimSpace(failures.result().Output)); len(why) > 0 {
			result.Error = sys.Ptr(string(why[:min(len(why), 500)]))
		}
	case errors.As(err, &silent):
		// Das Gerät nennt keinen Rückgabewert, oder die Verbindung ist weg. Das prüft der Aufrufer.
	default:
		result.Error = sys.Ptr(sshDropped)
	}
	return result
}

const (
	noExchange = "Die Datei ließ sich nicht mit dem Bastion-Server austauschen."
	wrongSum   = "Die Prüfsumme der Datei stimmt nicht."
)

func openSftp(ctx context.Context, client *ssh.Client) (*sftp.Client, error) {
	type opened struct {
		client *sftp.Client
		err    error
	}
	opening := make(chan opened, 1)
	go func() { c, err := sftp.NewClient(client); opening <- opened{c, err} }()
	select {
	case o := <-opening:
		return o.client, o.err
	case <-ctx.Done():
		return nil, ctx.Err()
	}
}

// counting rechnet beim Lesen die Prüfsumme mit und hört auf, wenn es zu viel wird oder ctx endet.
type counting struct {
	ctx   context.Context
	inner io.Reader
	hash  hash.Hash
	size  int64
	err   error
}

func newCounting(ctx context.Context, inner io.Reader) *counting {
	return &counting{ctx: ctx, inner: inner, hash: sha256.New()}
}

func (c *counting) Read(p []byte) (int, error) {
	if err := c.ctx.Err(); err != nil {
		return 0, err
	}
	n, err := c.inner.Read(p)
	c.hash.Write(p[:n])
	if c.size += int64(n); c.size > sshMaxFile {
		c.err = errTooBig
		return n, errTooBig
	}
	if err != nil && err != io.EOF {
		c.err = err
	}
	return n, err
}

func (c *counting) sum() string { return hex.EncodeToString(c.hash.Sum(nil)) }

func (c *counting) result() sshResult {
	return sshResult{Sha256: sys.Ptr(c.sum()), Size: sys.Ptr(c.size)}
}

func fileFailure(err error) sshResult {
	text := "Das Gerät hat die Datei abgelehnt."
	switch {
	case errors.Is(err, errTooBig):
		text = errTooBig.Error()
	case errors.Is(err, fs.ErrNotExist):
		text = "Diese Datei oder ihren Ordner gibt es am Gerät nicht."
	case errors.Is(err, fs.ErrPermission):
		text = "Dem Benutzer fehlt am Gerät das Recht für diese Datei."
	case errors.Is(err, context.DeadlineExceeded):
		text = "Die Übertragung wurde nicht rechtzeitig fertig."
	}
	return sshResult{Error: &text}
}

func exchange(ctx context.Context, files serverAccess, method, file string, body io.Reader) (*http.Response, error) {
	client, base, login, err := files()
	if err != nil {
		return nil, err
	}
	request, err := http.NewRequestWithContext(ctx, method, base+sshFilePath+file, body)
	if err != nil {
		return nil, err
	}
	request.Header = login.Clone()
	if body != nil {
		request.Header.Set("Content-Type", "application/octet-stream")
	}
	answer, err := client.Do(request)
	if err != nil {
		return nil, err
	}
	if answer.StatusCode < 200 || answer.StatusCode > 299 {
		answer.Body.Close()
		return nil, errors.New(answer.Status)
	}
	return answer, nil
}

func getFile(ctx context.Context, c *sftp.Client, step sshStep, files serverAccess) sshResult {
	file, err := c.Open(step.Text)
	if err != nil {
		return fileFailure(err)
	}
	defer file.Close()
	counted := newCounting(ctx, file)
	answer, err := exchange(ctx, files, http.MethodPost, step.File, counted)
	if counted.err != nil {
		return fileFailure(counted.err)
	} else if err != nil {
		return sshResult{Error: sys.Ptr(noExchange)}
	}
	answer.Body.Close()
	return counted.result()
}

func putFile(ctx context.Context, c *sftp.Client, step sshStep, files serverAccess) sshResult {
	answer, err := exchange(ctx, files, http.MethodGet, step.File, nil)
	if err != nil {
		return sshResult{Error: sys.Ptr(noExchange)}
	}
	defer answer.Body.Close()
	file, err := c.Create(step.Text)
	if err != nil {
		return fileFailure(err)
	}
	counted := newCounting(ctx, answer.Body)
	_, err = io.Copy(file, counted)
	if closing := file.Close(); err == nil {
		err = closing
	}
	if err != nil {
		c.Remove(step.Text)
		return fileFailure(err)
	}
	if !strings.EqualFold(counted.sum(), step.Sha256) {
		c.Remove(step.Text)
		return sshResult{Error: sys.Ptr(wrongSum)}
	}
	return counted.result()
}
