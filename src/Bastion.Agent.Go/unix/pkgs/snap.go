//go:build unix

package pkgs

import (
	"context"
	"encoding/json"
	"errors"
	"net"
	"net/http"
	"net/url"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// Snap: Liste und Suche über die örtliche Schnittstelle von snapd, die mehr verrät als die Tabellen von „snap“. Snaps
// gelten immer für alle Benutzer.

const snapExe = "/usr/bin/snap"

var snapSocket = "/run/snapd.socket"

func SnapInstalled() bool { return sys.Linux && sys.IsFile(snapExe) && sys.Exists(snapSocket) }

type snap struct {
	Name            string `json:"name"`
	Title           string `json:"title"`
	Summary         string `json:"summary"`
	Version         string `json:"version"`
	Status          string `json:"status"`
	Type            string `json:"type"`
	Confinement     string `json:"confinement"`
	InstallDate     string `json:"install-date"`
	InstalledSize   int64  `json:"installed-size"`
	TrackingChannel string `json:"tracking-channel"`
	Publisher       struct {
		DisplayName string `json:"display-name"`
	} `json:"publisher"`
}

func snapd(ctx context.Context, timeout time.Duration, path string) ([]snap, error) {
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	client := http.Client{Transport: &http.Transport{DisableKeepAlives: true, DialContext: func(ctx context.Context, _, _ string) (net.Conn, error) {
		return (&net.Dialer{}).DialContext(ctx, "unix", snapSocket)
	}}}
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, "http://localhost"+path, nil)
	if err != nil {
		return nil, err
	}
	answer, err := client.Do(request)
	if err != nil {
		return nil, err
	}
	defer answer.Body.Close()
	var data struct{ Result json.RawMessage }
	if err := json.NewDecoder(answer.Body).Decode(&data); err != nil {
		return nil, err
	}
	// Auch bei Fehlern kommt JSON, „result“ ist dann ein Objekt statt einer Liste.
	var list []snap
	_ = sys.Unmarshal(data.Result, &list)
	return list, nil
}

func snapSoftware(list []snap) []Software {
	var found []Software
	seen := map[string]bool{}
	for _, s := range list {
		if !ValidName(s.Name) || s.Status != "" && s.Status != "active" || seen[s.Name] {
			continue
		}
		seen[s.Name] = true
		one := Software{Id: "snap|" + s.Name, Name: s.Name, Version: sys.Str(s.Version), Publisher: sys.Ptr("Snap Store"), Source: "snap", Scope: "machine",
			// Grundsysteme und snapd selbst gehören zu anderen Snaps, snapd räumt sie von sich aus auf.
			CanUninstall: s.Type == "" || s.Type == "app", Detail: sys.Str(s.Summary)}
		if s.Title != "" && !strings.EqualFold(s.Title, s.Name) {
			one.Detail = sys.Str(s.Title)
		}
		if t, err := time.Parse(time.RFC3339Nano, s.InstallDate); err == nil {
			one.Installed = sys.Ptr(t.Local().Format(time.DateOnly))
		}
		if s.InstalledSize > 0 {
			one.SizeBytes = &s.InstalledSize
		}
		found = append(found, one)
	}
	return found
}

func snapList(ctx context.Context) []Software {
	if !SnapInstalled() {
		return nil
	}
	list, err := snapd(ctx, 20*time.Second, "/v2/snaps")
	if err != nil {
		sys.Note(ctx)
	}
	return snapSoftware(list)
}

func snapHits(list []snap) []App {
	var hits []App
	seen := map[string]bool{}
	for _, s := range list {
		if !ValidName(s.Name) || s.Type != "" && s.Type != "app" || seen[s.Name] {
			continue
		}
		seen[s.Name] = true
		a := App{Name: or(s.Title, s.Name), Id: s.Name, Version: s.Version, Source: "snap", Installed: sys.Ptr(false), Description: sys.Str(s.Summary), Origin: sys.Ptr("Snap Store")}
		if s.Publisher.DisplayName != "" {
			a.Origin = sys.Ptr("Snap Store, " + s.Publisher.DisplayName)
		}
		if s.Confinement == "classic" {
			a.Classic = sys.Ptr(true)
		}
		hits = append(hits, a)
	}
	return hits
}

func snapSearch(ctx context.Context, q string) ([]App, error) {
	list, err := snapd(ctx, 38*time.Second, "/v2/find?q="+url.QueryEscape(q))
	if err != nil {
		return nil, err
	}
	hits := snapHits(list)
	installed := map[string]string{}
	for _, s := range snapList(ctx) {
		installed[s.Name] = sys.Val(s.Version)
	}
	markInstalled(hits, installed)
	return hits, nil
}

func snapUpdates(ctx context.Context) []App {
	_, out := sys.Stdout(ctx, 2*time.Minute, snapExe, "refresh", "--list")
	pending := parseSnaps(out)
	if len(pending) == 0 {
		return nil
	}
	_, out = sys.Stdout(ctx, 30*time.Second, snapExe, "list")
	installed := parseSnaps(out)
	var list []App
	for name, version := range pending {
		list = append(list, upgrade(name, installed[name], version, "snap"))
	}
	return rank(list, "")
}

// „--classic“ nur, wenn es im Dialog bestätigt wurde. Solche Snaps haben vollen Zugriff auf das System.
func snapCommand(name, verb string, extra []string) (Command, error) {
	if len(extra) > 1 || len(extra) == 1 && extra[0] != "--classic" {
		return Command{}, errors.New("Diese Parameter gibt es bei Snap nicht.")
	}
	op := map[string]string{"uninstall": "remove", "upgrade": "refresh"}[verb]
	return Command{File: snapExe, Args: append(append([]string{or(op, "install")}, extra...), name), Tool: "snap"}, nil
}
