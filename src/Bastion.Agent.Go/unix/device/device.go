//go:build unix

// Package device sammelt Angaben zum Gerät selbst: Hersteller, Firmware, Speicher, Bildschirme, Grafik und Netzwerkkarten.
package device

import (
	"cmp"
	"context"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"runtime"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

// VirtualKind ist die Art des Geräts aus VirtualKinds.cs, der Kern setzt sie. Leer = nicht festgestellt.
var VirtualKind = func() string { return "" }

const limit = 15 * time.Second

func init() {
	// NAS und Router beschreibt der Kern, sie haben ihre eigenen Quellen.
	if sys.Appliance() {
		return
	}
	nothing := func(context.Context) (any, error) { return json.RawMessage("null"), nil }
	details, collect := linuxDetails, linuxHardware
	if sys.Mac {
		details, collect = macDetails, macHardware
		parts.Section("drives", "drives", func(context.Context) (any, error) { return Drives(), nil })
	}
	parts.Section("details", "", func(ctx context.Context) (any, error) { return details(ctx), nil })
	parts.Section("network", "network", func(context.Context) (any, error) { return networkCards(cards()), nil })
	parts.Section("hardware", "hardware", func(ctx context.Context) (any, error) { return collect(ctx), nil })
	// „server“ heißt am Server: Windows Server mit Rollen und Features.
	parts.Health("server", nothing)
	parts.Health("desktop", func(ctx context.Context) (any, error) {
		if sys.Mac {
			return nothing(ctx)
		}
		return HasDesktop(), nil
	})
	feature.OnStart(watchDesktop)
}

var (
	sessionFolders = []string{"/usr/share/xsessions", "/usr/share/wayland-sessions"}
	desktopCheck   = time.Minute
)

// watchDesktop meldet gleich, wenn jemand eine grafische Oberfläche nachinstalliert oder entfernt. Mit dem Inventar bietet der Server dann
// den Bildschirmteil und das Agent-Fenster an, ohne Neustart des Agents.
func watchDesktop(ctx context.Context, h feature.Host) {
	if sys.Mac {
		return
	}
	tick := time.NewTicker(desktopCheck)
	defer tick.Stop()
	for before := HasDesktop(); ; {
		select {
		case <-ctx.Done():
			return
		case <-tick.C:
		}
		if now := HasDesktop(); now != before {
			before = now
			if now {
				logs.Info("Gerät", "Eine grafische Oberfläche ist dazugekommen")
			} else {
				logs.Info("Gerät", "Die grafische Oberfläche wurde entfernt")
			}
			h.WantInventory()
		}
	}
}

// HasDesktop: Nur mit einer grafischen Oberfläche gibt es Fernwartung und das Fenster des Agents.
func HasDesktop() bool {
	if sys.Mac {
		return true
	}
	for _, folder := range sessionFolders {
		if found, _ := filepath.Glob(folder + "/*.desktop"); len(found) > 0 {
			return true
		}
	}
	return false
}

type details struct {
	Manufacturer     *string    `json:"manufacturer"`
	Model            *string    `json:"model"`
	SerialNumber     *string    `json:"serialNumber"`
	Domain           *string    `json:"domain"`
	DeviceType       string     `json:"deviceType"`
	LastUser         *string    `json:"lastUser"`
	BootTimeUtc      *time.Time `json:"bootTimeUtc"`
	OsBuild          *string    `json:"osBuild"`
	OsDisplayVersion *string    `json:"osDisplayVersion"`
	TimeZone         *string    `json:"timeZone"`
	IsLaptop         *bool      `json:"isLaptop"`
	Virtualization   *string    `json:"virtualization"`
}

type hardware struct {
	Firmware *firmware  `json:"firmware"`
	Adapters []Card     `json:"adapters"`
	Memory   []module   `json:"memory"`
	Monitors []monitor  `json:"monitors"`
	Gpus     []graphics `json:"gpus"`
}

type firmware struct {
	Cpu           *string `json:"cpu"`
	LogicalCores  int     `json:"logicalCores"`
	PhysicalCores int     `json:"physicalCores"`
	Sockets       int     `json:"sockets"`
	Architecture  string  `json:"architecture"`
	BiosVendor    *string `json:"biosVendor"`
	BiosVersion   *string `json:"biosVersion"`
	BiosDate      *string `json:"biosDate"`
	BoardVendor   *string `json:"boardVendor"`
	BoardModel    *string `json:"boardModel"`
	BoardSerial   *string `json:"boardSerial"`
	ChassisType   *int    `json:"chassisType"`
	MachineId     *string `json:"machineId"`
}

type module struct {
	Slot          string  `json:"slot"`
	CapacityBytes int64   `json:"capacityBytes"`
	Type          *string `json:"type"`
	SpeedMhz      *int    `json:"speedMhz"`
	Manufacturer  *string `json:"manufacturer"`
	PartNumber    *string `json:"partNumber"`
}

type monitor struct {
	Name         string   `json:"name"`
	Width        *int     `json:"width"`
	Height       *int     `json:"height"`
	RefreshHz    *int     `json:"refreshHz"`
	Manufacturer *string  `json:"manufacturer"`
	Connection   *string  `json:"connection"`
	Serial       *string  `json:"serial"`
	DiagonalInch *float64 `json:"diagonalInch"`
}

type graphics struct {
	Name        string  `json:"name"`
	Driver      *string `json:"driver"`
	MemoryBytes *int64  `json:"memoryBytes"`
}

// Drive ist DriveDto.
type Drive struct {
	Name       string  `json:"name"`
	Label      *string `json:"label"`
	Format     *string `json:"format"`
	TotalBytes int64   `json:"totalBytes"`
	FreeBytes  int64   `json:"freeBytes"`
	IsSystem   bool    `json:"isSystem"`
	Ssd        bool    `json:"ssd"`
	Kind       *string `json:"kind"`
}

// answered macht aus einer leeren Liste „nicht bekannt“, wenn beim Lesen etwas nicht geantwortet hat.
func answered[T any](ctx context.Context, read func(context.Context) []T) []T {
	inner, gap := sys.Watch(ctx)
	list := read(inner)
	if gap() {
		sys.Note(ctx)
		if len(list) == 0 {
			return nil
		}
	}
	return sys.List(list)
}

// Typische Platzhalter aus BIOS und DMI, je nach Hersteller verschieden groß geschrieben.
var junk = []string{"to be filled by o.e.m.", "to be filled by oem", "default string", "system serial number", "system product name", "none", "0", "not specified", "unknown"}

// line liest eine kurze Angabe aus einer Datei.
func line(path string) string { return strings.TrimSpace(sys.File(path)) }

func clean(s string) *string {
	s = strings.TrimSpace(sys.Clean(s))
	if s == "" || slices.Contains(junk, strings.ToLower(s)) {
		return nil
	}
	return &s
}

// ZoneName ist der Name der Zeitzone, wie ihn das System gerade eingestellt hat.
func ZoneName() string {
	if name := strings.TrimPrefix(os.Getenv("TZ"), ":"); name != "" && !strings.HasPrefix(name, "/") {
		return name
	}
	if link, err := os.Readlink("/etc/localtime"); err == nil {
		if name := zoneOf(link); name != "" {
			return name
		}
	}
	if name := line("/etc/timezone"); name != "" && !strings.ContainsAny(name, "\n ") {
		return name
	}
	return "UTC"
}

func zoneOf(link string) string {
	const folder = "/zoneinfo/"
	if at := strings.LastIndex(link, folder); at >= 0 {
		return link[at+len(folder):]
	}
	return ""
}

// zoneLabel schreibt den Abstand zu UTC dazu: „Europe/Berlin (UTC+01:00)“.
func zoneLabel(name string, now time.Time) string {
	zone, err := time.LoadLocation(name)
	if err != nil {
		zone = time.Local
	}
	return name + " (UTC" + now.In(zone).Format("-07:00") + ")"
}

// boot rundet auf die Sekunde, sonst wäre die Startzeit bei jedem Inventar eine andere.
func boot(at time.Time) *time.Time {
	if at.IsZero() {
		return nil
	}
	return sys.Ptr(at.UTC().Truncate(time.Second))
}

func architecture() string {
	return cmp.Or(map[string]string{"amd64": "X64", "386": "X86", "arm64": "ARM64"}[runtime.GOARCH], strings.ToUpper(runtime.GOARCH))
}

func number(s string) *int {
	n, err := strconv.Atoi(strings.TrimSpace(s))
	if err != nil {
		return nil
	}
	return &n
}

// ---- EDID: So stellt sich ein Bildschirm vor ----

func parseEdid(e []byte) *monitor {
	if len(e) < 128 || e[0] != 0 || e[1] != 0xff || e[7] != 0 {
		return nil
	}
	m := &monitor{}
	id := int(e[8])<<8 | int(e[9])
	maker := []byte{byte('A' - 1 + id>>10&31), byte('A' - 1 + id>>5&31), byte('A' - 1 + id&31)}
	if !slices.ContainsFunc(maker, func(b byte) bool { return b < 'A' || b > 'Z' }) {
		m.Manufacturer = sys.Ptr(string(maker))
	}
	for o := 54; o <= 108; o += 18 {
		if e[o] == 0 && e[o+1] == 0 {
			text, _, _ := strings.Cut(string(e[o+5:o+18]), "\n")
			text = strings.Map(func(r rune) rune {
				if r > 126 || r < 32 {
					return -1
				}
				return r
			}, text)
			if text = strings.TrimSpace(text); text != "" && e[o+3] == 0xfc {
				m.Name = text
			} else if text != "" && e[o+3] == 0xff {
				m.Serial = &text
			}
			continue
		}
		if m.Width != nil {
			continue
		}
		n := func(i int) int { return int(e[o+i]) }
		clock := (n(1)<<8 | n(0)) * 10_000
		width, blankWidth := n(2)|n(4)>>4<<8, n(3)|n(4)&15<<8
		height, blankHeight := n(5)|n(7)>>4<<8, n(6)|n(7)&15<<8
		if width > 0 && height > 0 {
			m.Width, m.Height = &width, &height
		}
		if total := (width + blankWidth) * (height + blankHeight); total > 0 {
			m.RefreshHz = sys.Ptr((clock + total/2) / total)
		}
	}
	if e[21] > 0 && e[22] > 0 {
		m.DiagonalInch = diagonal(int(e[21]), int(e[22]))
	}
	if n := uint32(e[12]) | uint32(e[13])<<8 | uint32(e[14])<<16 | uint32(e[15])<<24; m.Serial == nil && n != 0 && n != 0x01010101 {
		m.Serial = sys.Ptr(fmt.Sprint(n))
	}
	return m
}
