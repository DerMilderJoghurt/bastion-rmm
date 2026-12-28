//go:build unix

// Package pkgs verwaltet Software unter Linux und auf dem Mac: installierte Programme, Paketquellen (apt, dnf, zypper,
// pacman, Flatpak, Snap, Homebrew, Microsoft AutoUpdate, dazu die der kleinen Systeme, siehe small.go), Updates, Installationen und Deinstallationen.
package pkgs

import (
	"context"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// Software ist SoftwareDto.
type Software struct {
	Id            string  `json:"id"`
	Name          string  `json:"name"`
	Version       *string `json:"version"`
	Publisher     *string `json:"publisher"`
	Location      *string `json:"location"`
	Source        string  `json:"source"`
	Scope         string  `json:"scope"`
	User          *string `json:"user"`
	Installed     *string `json:"installed"` // Tag als 2006-01-02
	SizeBytes     *int64  `json:"sizeBytes"`
	CanUninstall  bool    `json:"canUninstall"`
	FromSource    *string `json:"fromSource,omitempty"`
	SourceVersion *string `json:"sourceVersion,omitempty"`
	Detail        *string `json:"detail,omitempty"`
}

// App ist AppVersionDto: ein Programm aus einer Paketquelle. Available leer heißt aktuell.
type App struct {
	Name        string  `json:"name"`
	Id          string  `json:"id"`
	Version     string  `json:"version"`
	Available   *string `json:"available"`
	Source      string  `json:"source"`
	Installed   *bool   `json:"installed"`
	Description *string `json:"description"`
	Note        *string `json:"note"`
	Origin      *string `json:"origin,omitempty"`
	Classic     *bool   `json:"classic,omitempty"`
	Reboot      bool    `json:"-"` // Das Update startet das Gerät neu.
}

// Update ist UpdateDto.
type Update struct {
	Id             string     `json:"id"`
	Title          string     `json:"title"`
	Kb             *string    `json:"kb"`
	Category       *string    `json:"category"`
	Severity       *string    `json:"severity"`
	SizeBytes      *int64     `json:"sizeBytes"`
	Status         string     `json:"status"`
	Date           *time.Time `json:"date"`
	RebootRequired bool       `json:"rebootRequired"`
	Source         *string    `json:"source"`
	CurrentVersion *string    `json:"currentVersion"`
	NewVersion     *string    `json:"newVersion"`
	Reason         *string    `json:"reason"`
}

// Extra ist ExtraUpdateDto: ein Eintrag unter „Weitere Quellen“.
type Extra struct {
	Id             string  `json:"id"`
	Name           string  `json:"name"`
	Source         string  `json:"source"`
	Version        *string `json:"version"`
	Available      *string `json:"available"`
	Action         *string `json:"action"`
	Note           *string `json:"note"`
	RebootRequired bool    `json:"rebootRequired"`
	App            *string `json:"app"`
}

// Failure ist FailedUpdateDto.
type Failure struct {
	Id      string     `json:"id"`
	Title   string     `json:"title"`
	Source  *string    `json:"source"`
	Version *string    `json:"version"`
	Date    *time.Time `json:"date"`
	Reason  *string    `json:"reason"`
	Kb      *string    `json:"kb"`
	Open    bool       `json:"open"`
}

// RunState ist UpdateRunDto: ein Programm im laufenden oder letzten Auftrag.
type RunState struct {
	Id    string  `json:"id"`
	Name  string  `json:"name"`
	State string  `json:"state"`
	Text  *string `json:"text"`
}

// Job ist InstallJobDto.
type Job struct {
	Id          string     `json:"id"`
	Op          string     `json:"op"`
	Name        string     `json:"name"`
	Package     string     `json:"package"`
	Manager     string     `json:"manager"`
	Version     *string    `json:"version"`
	RunAs       string     `json:"runAs"`
	Status      string     `json:"status"`
	Output      string     `json:"output"`
	StartedUtc  time.Time  `json:"startedUtc"`
	FinishedUtc *time.Time `json:"finishedUtc"`
	ExitCode    *int       `json:"exitCode"`
	Message     *string    `json:"message"`
	// Place ist der Platz unter den wartenden, 0 = wartet nicht. Wait sagt, worauf es wartet, wenn es nicht an der Reihenfolge liegt.
	Place int     `json:"place"`
	Wait  *string `json:"wait"`
	// Items sind die Kennungen darin, nil = alle verfügbaren Updates.
	Items []string `json:"items"`
	// Missing: Das Neuinstallieren hat das Programm entfernt und konnte es nicht wieder installieren.
	Missing bool `json:"missing"`
}

// FlatpakState ist FlatpakDto.
type FlatpakState struct {
	Remotes []string `json:"remotes"`
	Users   []string `json:"users"`
}

// State ist UpdateStateDto.
type State struct {
	ScannedUtc    *time.Time    `json:"scannedUtc"`
	Source        *string       `json:"source"`
	Available     []Update      `json:"available"`
	History       []Update      `json:"history"`
	Job           *string       `json:"job"`
	Progress      int           `json:"progress"`
	JobMessage    *string       `json:"jobMessage"`
	LastError     *string       `json:"lastError"`
	RebootPending bool          `json:"rebootPending"`
	Supported     bool          `json:"supported"`
	Apps          []App         `json:"apps"`
	Managers      []string      `json:"managers"`
	Installable   []string      `json:"installable"`
	Installs      []Job         `json:"installs"`
	Output        *string       `json:"output"`
	Extras        []Extra       `json:"extras"`
	ExtraNotes    []string      `json:"extraNotes"`
	Office        any           `json:"office"`
	Compared      []string      `json:"compared"`
	Failures      []Failure     `json:"failures"`
	Matches       any           `json:"matches"`
	Runs          []RunState    `json:"runs"`
	Flatpak       *FlatpakState `json:"flatpak"`
	Queue         bool          `json:"queue"` // Der Agent reiht alles ein, auch während er sucht oder installiert.
}

// Command ist ein fertiger Paketbefehl. Tool steht in den Meldungen.
type Command struct {
	File string
	Args []string
	Tool string
	Env  map[string]string
	// Extra sind die weiteren Parameter aus dem Auftrag. Sie stehen auch in Args, Display nennt sie nicht.
	Extra []string
	// do läuft statt des Programms, wenn das nur anstößt und jemand anderes die Arbeit macht.
	do func(ctx context.Context, write func(string)) (int, string)
}

// Display ist die Kurzform für die erste Zeile der Ausgabe.
func (c Command) Display() string {
	parts := []string{c.Tool}
	hidden := slices.Clone(c.Extra)
	for _, a := range c.Args {
		if i := slices.Index(hidden, a); i >= 0 {
			hidden = slices.Delete(hidden, i, i+1)
			continue
		}
		if strings.Contains(a, " ") {
			a = `"` + a + `"`
		}
		parts = append(parts, a)
	}
	if len(c.Extra) > 0 {
		parts = append(parts, "…")
	}
	return strings.Join(parts, " ")
}

// stream führt den Befehl aus und gibt die Ausgabe schon unterwegs weiter.
func (c Command) stream(ctx context.Context, timeout time.Duration, write func(string)) (int, string) {
	if c.do != nil {
		return c.do(ctx, write)
	}
	return sys.Command{File: c.File, Args: c.Args, Env: c.Env, Timeout: timeout}.Stream(ctx, write)
}
