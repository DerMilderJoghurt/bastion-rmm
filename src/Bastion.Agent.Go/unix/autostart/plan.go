//go:build unix

package autostart

import (
	"bytes"
	"encoding/base64"
	"encoding/json"
	"fmt"
	"regexp"
	"slices"
	"strings"
	"time"
	"unicode/utf16"

	"bastion-agent/unix/sys"
)

// Arten von Zeitplänen und Benutzer mit besonderer Bedeutung.
const (
	once, interval, daily, weekly, monthly, boot, logon, manual, cron, keep = "once", "interval", "daily", "weekly", "monthly", "boot", "logon", "manual", "cron", "keep"

	asSystem, asSignedIn = "system", "users"
)

// Plan ist eine geplante Aufgabe, wie der Dialog sie anlegt und bearbeitet. Reihenfolge und Namen der Felder sind dieselben wie beim .NET-Agent:
// Beide erkennen ihre Aufgaben an diesem Text wieder.
type Plan struct {
	Name      string  `json:"name"`
	Kind      string  `json:"kind"`
	Command   *string `json:"command,omitempty"` // nil = beim Bearbeiten unverändert lassen
	Arguments *string `json:"arguments,omitempty"`
	Folder    *string `json:"folder,omitempty"`
	User      string  `json:"user"`
	Time      string  `json:"time,omitempty"` // „HH:mm“ am Gerät
	Date      string  `json:"date,omitempty"` // „yyyy-MM-dd“ bei „Einmalig“
	Minutes   int     `json:"minutes,omitempty"`
	Weekdays  []int   `json:"weekdays,omitempty"` // 1 = Montag bis 7 = Sonntag
	Days      []int   `json:"days,omitempty"`
	Cron      string  `json:"cron,omitempty"`
	Text      *string `json:"text,omitempty"`
	UserText  *string `json:"userText,omitempty"`
	Hint      *string `json:"hint,omitempty"`
}

var (
	planName = regexp.MustCompile(`^[^\\/:*?"<>|\p{C}]{1,120}$`)
	planCron = regexp.MustCompile(`^(?:@(?:reboot|hourly|daily|midnight|weekly|monthly|yearly|annually)|(?:[0-9A-Za-z*/,\-]+ ){4}[0-9A-Za-z*/,\-]+)$`)
	planUser = regexp.MustCompile(`^[^\p{C}"/:;|=,+*?<>\[\]]{1,120}$`)
	planTime = regexp.MustCompile(`^([01]\d|2[0-3]):[0-5]\d$`)
)

func parsePlan(text string) *Plan {
	p := Plan{User: asSystem}
	if text == "" || json.Unmarshal([]byte(text), &p) != nil || p.Kind == "" || p.User == "" {
		return nil
	}
	return &p
}

func (p Plan) command() string { return sys.Val(p.Command) }

// problem sagt, was an den Angaben fehlt oder nicht stimmt. Beim Bearbeiten darf unverändert bleiben, was Bastion nicht abbilden kann.
func (p Plan) problem(existing bool) string {
	timed := planTime.MatchString(p.Time)
	within := func(list []int, most int) bool {
		return len(list) > 0 && len(list) <= most && slices.Min(list) >= 1 && slices.Max(list) <= most
	}
	switch {
	case !existing && (!planName.MatchString(p.Name) || strings.TrimSpace(p.Name) != p.Name || strings.HasSuffix(p.Name, ".")):
		return `Bitte einen Namen angeben, höchstens 120 Zeichen und ohne \ / : * ? " < > |.`
	case p.Command == nil && !existing, p.Command != nil && strings.TrimSpace(*p.Command) == "":
		return "Bitte einen Befehl angeben."
	case length(p.command()) > 4000 || hasControl(p.command()):
		return "Programm und Befehl dürfen höchstens 4000 Zeichen und keine Zeilenumbrüche enthalten."
	case p.User == keep && !existing, p.User == asSignedIn, !planUser.MatchString(p.User):
		return "Bitte einen gültigen Benutzer angeben."
	}
	if (p.Kind == daily || p.Kind == weekly || p.Kind == monthly) && !timed {
		return "Bitte eine Uhrzeit angeben."
	}
	bad := false
	text := "Bitte einen Zeitplan wählen."
	switch p.Kind {
	case boot, daily:
	case keep:
		bad = !existing
	case manual, logon:
		bad, text = true, "Diesen Zeitplan gibt es nur unter Windows."
	case interval:
		bad, text = p.Minutes < 1 || p.Minutes > 44640, "Bitte einen Abstand wählen."
	case once:
		_, err := time.Parse(time.DateOnly, p.Date)
		if bad, text = !timed || err != nil, "Bitte Tag und Uhrzeit angeben."; sys.Mac {
			bad, text = true, "Einmalige Aufgaben kennt macOS nicht."
		}
	case weekly:
		bad, text = !within(p.Weekdays, 7), "Bitte mindestens einen Wochentag wählen."
	case monthly:
		bad, text = !within(p.Days, 31), "Bitte die Tage im Monat angeben, zum Beispiel 1 oder 1, 15."
	case cron:
		bad, text = !existing || sys.Mac || !planCron.MatchString(p.Cron), "Der Zeitplan passt nicht zur Schreibweise von cron, zum Beispiel 0 3 * * 1-5."
	default:
		bad = true
	}
	if bad {
		return text
	}
	return ""
}

// clean lässt weg, was nicht zum gewählten Zeitplan gehört. Tage sortiert und ohne Doppelte.
func (p Plan) clean() Plan {
	next := Plan{Name: p.Name, Kind: p.Kind, User: strings.TrimSpace(p.User), Arguments: filled(p.Arguments), Folder: filled(p.Folder)}
	if p.Command != nil {
		next.Command = sys.Ptr(strings.TrimSpace(*p.Command))
	}
	switch p.Kind {
	case once:
		next.Time, next.Date = p.Time, p.Date
	case daily:
		next.Time = p.Time
	case weekly:
		next.Time, next.Weekdays = p.Time, sorted(p.Weekdays)
	case monthly:
		next.Time, next.Days = p.Time, sorted(p.Days)
	case interval:
		next.Minutes = p.Minutes
	case cron:
		next.Cron = p.Cron
	}
	return next
}

func filled(s *string) *string { return sys.Str(strings.TrimSpace(sys.Val(s))) }

func sorted(list []int) []int { return slices.Compact(slices.Sorted(slices.Values(list))) }

// changed übernimmt Änderungen an einer Aufgabe. Der Name bleibt, denn nach ihm heißt die Datei.
func (p Plan) changed(next Plan) Plan {
	next.Name = p.Name
	if next.Command == nil {
		next.Command = p.Command
	}
	if next.User == keep {
		next.User = p.User
	}
	if next.Kind == keep || next.Kind == cron {
		next.Kind, next.Time, next.Date, next.Minutes, next.Weekdays, next.Days, next.Cron = p.Kind, p.Time, p.Date, p.Minutes, p.Weekdays, p.Days, ""
	}
	return next
}

func (p Plan) clock() (hour, minute int) {
	_, _ = fmt.Sscanf(p.Time, "%d:%d", &hour, &minute)
	return
}

// ---- Beschreibung der Aufgabe in der Datei ----

// encode schreibt die Angaben des Dialogs so, wie es der .NET-Agent tut, Zeichen für Zeichen. So kann nach einem Wechsel in beide Richtungen
// jeder von beiden die Aufgaben des anderen bearbeiten.
func (p Plan) encode() string {
	var raw bytes.Buffer
	enc := json.NewEncoder(&raw)
	enc.SetEscapeHTML(false)
	_ = enc.Encode(p)
	var b strings.Builder
	quoted := false
	for _, r := range strings.TrimSpace(raw.String()) {
		switch {
		case quoted && r == '"':
			b.WriteString("u0022")
		case !quoted && strings.ContainsRune("&'+<>`\x7f", r), r > 0x7f:
			if quoted {
				b.WriteByte('\\')
			}
			for _, unit := range utf16.Encode([]rune{r}) {
				fmt.Fprintf(&b, `\u%04X`, unit)
			}
		default:
			b.WriteRune(r)
		}
		quoted = !quoted && r == '\\'
	}
	return base64.StdEncoding.EncodeToString([]byte(b.String()))
}

// decode liest die Aufgabe aus der Zeile hinter marker. Sie gilt nur, wenn die Datei sonst genau so aussieht, wie Bastion sie schreiben würde.
// Wer sie von Hand ändert, behält seine Fassung.
func decode(text, marker string, write func(Plan) string) *Plan {
	_, rest, ok := strings.Cut(text, marker)
	end := strings.IndexAny(rest, " \n")
	if !ok || end < 0 {
		return nil
	}
	data, err := base64.StdEncoding.DecodeString(rest[:end])
	if err != nil {
		return nil
	}
	if p := parsePlan(string(data)); p != nil && write(*p) == text {
		return p
	}
	return nil
}

func length(s string) int { return len(utf16.Encode([]rune(s))) }

func hasControl(texts ...string) bool { return slices.ContainsFunc(texts, sys.HasControl) }

var umlauts = strings.NewReplacer("ä", "ae", "ö", "oe", "ü", "ue", "ß", "ss")
var notSlug = regexp.MustCompile(`[^a-z0-9]+`)

// slug ist der Teil eines Dateinamens aus dem Namen der Aufgabe.
func slug(name string) string {
	s := strings.Trim(notSlug.ReplaceAllString(umlauts.Replace(strings.ToLower(name)), "-"), "-")
	if len(s) > 60 {
		s = strings.TrimRight(s[:60], "-")
	}
	if s == "" {
		return "aufgabe"
	}
	return s
}
