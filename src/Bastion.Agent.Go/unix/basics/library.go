//go:build unix

package basics

import (
	"context"
	_ "embed"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"net/url"
	"os"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"syscall"
	"time"
	"unicode/utf16"

	"bastion-agent/unix/sys"
)

// Skripte aus der Bibliothek (ab 0.106.0): Eingaben, PowerShell 7 und die Rechte des angemeldeten Benutzers.

const (
	libraryScript = 100_000
	libraryPart   = 30_000
	stars         = "***"
	// Kürzere Kennwörter kommen in jedem Text vor, die Ausgabe wäre danach unlesbar.
	shortestSecret = 3
)

type (
	scriptValue struct {
		Name  string `json:"name"`
		Type  string `json:"type"`
		Value string `json:"value"`
	}
	// scriptSetup ist ScriptSetupDto.
	scriptSetup struct {
		Edition string        `json:"edition"`
		Bits    int           `json:"bits"`
		User    bool          `json:"user"`
		Values  []scriptValue `json:"values"`
		// Return sind Variablen, deren Wert zurückkommen soll, All meint alle, die das Skript selbst setzt (ab 0.108.0).
		Return []string `json:"return"`
		All    bool     `json:"all"`
	}
)

var (
	//go:embed library_start.ps1
	startScript string
	inputName   = regexp.MustCompile(`^[A-Za-z_][A-Za-z0-9_]{0,63}$`)
	// Damit ließe sich ändern, wie das Skript startet. Der Server lehnt noch mehr Namen ab (ScriptNames).
	reservedNames = []string{"PATH", "HOME", "USER", "LOGNAME", "SHELL", "IFS", "ENV", "BASH_ENV", "BASHOPTS", "SHELLOPTS", "PS4", "PROMPT_COMMAND", "PSMODULEPATH"}
)

func parseSetup(text string) (*scriptSetup, error) {
	if text == "" {
		return nil, nil
	}
	setup := &scriptSetup{Bits: 64}
	if json.Unmarshal([]byte(text), setup) != nil {
		return nil, errors.New("Der Auftrag ist unvollständig.")
	}
	for _, v := range setup.Values {
		upper := strings.ToUpper(v.Name)
		if !inputName.MatchString(v.Name) || slices.Contains(reservedNames, upper) || strings.HasPrefix(upper, "BASTION") || strings.HasPrefix(upper, "LD_") || strings.HasPrefix(upper, "DYLD_") {
			return nil, fmt.Errorf("Die Eingabe „%s“ hat einen Namen, der nicht geht.", v.Name)
		}
	}
	return setup, nil
}

// split zerlegt ein Skript in Stücke, denn auch unter Linux ist eine einzelne Variable begrenzt.
func split(text string) []string {
	runes, parts := []rune(text), []string{}
	for len(runes) > 0 {
		n := min(libraryPart, len(runes))
		parts, runes = append(parts, string(runes[:n])), runes[n:]
	}
	return parts
}

func encodedCommand(text string) string {
	var data []byte
	for _, unit := range utf16.Encode([]rune(text)) {
		data = append(data, byte(unit), byte(unit>>8))
	}
	return base64.StdEncoding.EncodeToString(data)
}

// variables sind die Eingaben für bash.
func (s *scriptSetup) variables() (list []string) {
	if s != nil {
		for _, v := range s.Values {
			list = append(list, v.Name+"="+sys.Clean(v.Value))
		}
	}
	return list
}

// encoded sind die Eingaben für library_start.ps1. Base64, weil PowerShell 7 aus JSON sonst von selbst Datumswerte macht.
func (s *scriptSetup) encoded() string {
	list := []map[string]string{}
	for _, v := range s.Values {
		list = append(list, map[string]string{"n": v.Name, "t": v.Type, "v": base64.StdEncoding.EncodeToString([]byte(v.Value))})
	}
	return sys.JSON(list)
}

// mask macht Kennwörter unkenntlich, soweit sie sich erkennen lassen: wörtlich, in JSON, in einer Adresse und als Base64.
func (s *scriptSetup) mask(text string) string {
	if s == nil || text == "" {
		return text
	}
	var forms []string
	for _, v := range s.Values {
		if v.Type != "password" || len([]rune(v.Value)) < shortestSecret {
			continue
		}
		quoted, _ := json.Marshal(v.Value)
		wide, _ := base64.StdEncoding.DecodeString(encodedCommand(v.Value))
		forms = append(forms, v.Value, string(quoted[1:len(quoted)-1]), strings.ReplaceAll(strings.ReplaceAll(v.Value, `\`, `\\`), `"`, `\"`), url.PathEscape(v.Value), url.QueryEscape(v.Value),
			base64.StdEncoding.EncodeToString([]byte(v.Value)), base64.StdEncoding.EncodeToString(wide))
	}
	// Das längste zuerst, sonst bliebe von einem Kennwort, das ein anderes enthält, der Rest stehen.
	slices.SortFunc(forms, func(a, b string) int { return len(b) - len(a) })
	for _, form := range forms {
		text = strings.ReplaceAll(text, form, stars)
	}
	return text
}

func findPwsh() string {
	return sys.First("/usr/bin/pwsh", "/usr/local/bin/pwsh", "/opt/microsoft/powershell/7/pwsh", "/opt/homebrew/bin/pwsh", "/snap/bin/pwsh")
}

var errNobody = errors.New("Niemand ist angemeldet. Das Skript soll als angemeldeter Benutzer laufen.")

// userRights sind Rechte und Umgebung des Benutzers, der am Gerät arbeitet.
func userRights(ctx context.Context) (*syscall.Credential, []string, error) {
	name := ""
	if sys.Mac {
		_, name = sys.Stdout(ctx, 5*time.Second, "/usr/bin/stat", "-f", "%Su", "/dev/console")
	} else if list := sys.Read(ctx, 5*time.Second, "loginctl", "list-sessions", "--no-legend"); list != "" {
		args := []string{"show-session"}
		for _, line := range sys.Lines(list) {
			if fields := strings.Fields(line); len(fields) > 0 {
				args = append(args, fields[0])
			}
		}
		name = bestUser(sys.Read(ctx, 5*time.Second, "loginctl", append(args, "-p", "Name", "-p", "Class", "-p", "State", "-p", "Type")...))
	}
	if name = strings.TrimSpace(name); name == "" || name == "root" && sys.Mac || name == "loginwindow" || name == "_mbsetupuser" {
		return nil, nil, errNobody
	}
	rights, home, err := sys.Rights(name)
	if err != nil {
		return nil, nil, fmt.Errorf("Der angemeldete Benutzer „%s“ ließ sich nicht nachschlagen.", name)
	}
	env := []string{"HOME=" + home, "USER=" + name, "LOGNAME=" + name, "PATH=/usr/local/bin:/usr/bin:/bin:/opt/homebrew/bin"}
	if lang := os.Getenv("LANG"); lang != "" {
		env = append(env, "LANG="+lang)
	}
	if folder := "/run/user/" + strconv.FormatUint(uint64(rights.Uid), 10); sys.IsDir(folder) {
		env = append(env, "XDG_RUNTIME_DIR="+folder)
		if sys.Exists(folder + "/bus") {
			env = append(env, "DBUS_SESSION_BUS_ADDRESS=unix:path="+folder+"/bus")
		}
	}
	return rights, env, nil
}

// bestUser wählt aus der Ausgabe von „loginctl show-session“, bevorzugt wer am Bildschirm sitzt.
func bestUser(output string) string {
	name, best := "", 0
	for _, block := range strings.Split(strings.ReplaceAll(output, "\r\n", "\n"), "\n\n") {
		values := map[string]string{}
		for _, line := range sys.Lines(block) {
			if k, v, ok := strings.Cut(line, "="); ok {
				values[k] = v
			}
		}
		if values["Class"] != "user" || values["Name"] == "" || values["State"] == "closing" {
			continue
		}
		rank := 1
		if values["State"] == "active" {
			rank++
		}
		if values["Type"] == "x11" || values["Type"] == "wayland" {
			rank += 2
		}
		if rank > best {
			name, best = values["Name"], rank
		}
	}
	return name
}
