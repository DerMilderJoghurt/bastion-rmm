//go:build unix

package pkgs

import (
	"context"
	"errors"
	"regexp"
	"slices"
	"strings"
	"sync/atomic"
	"time"

	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

// Microsoft AutoUpdate (msupdate) für Word, Excel, Outlook, Teams und die übrigen Microsoft-Programme auf dem Mac.
// Offene Programme schließt es nicht, das täte nur --terminate.

const (
	mauApp  = "/Library/Application Support/Microsoft/MAU2.0/Microsoft AutoUpdate.app/Contents"
	mauTool = mauApp + "/MacOS/msupdate"
	mauSelf = "MSau04"
)

// Kennungen aus der Dokumentation von Microsoft mit Name und Datei der App.
var mauKnown = []struct{ id, name, file string }{
	{mauSelf, "Microsoft AutoUpdate", ""}, {"MSWD2019", "Microsoft Word", "Microsoft Word"}, {"XCEL2019", "Microsoft Excel", "Microsoft Excel"},
	{"PPT32019", "Microsoft PowerPoint", "Microsoft PowerPoint"}, {"OPIM2019", "Microsoft Outlook", "Microsoft Outlook"}, {"ONMC2019", "Microsoft OneNote", "Microsoft OneNote"},
	{"ONDR18", "OneDrive", "OneDrive"}, {"TEAMS10", "Microsoft Teams (klassisch)", "Microsoft Teams classic"}, {"TEAMS21", "Microsoft Teams", "Microsoft Teams"},
	{"IMCP01", "Unternehmensportal", "Company Portal"}, {"MSRD10", "Windows App", "Windows App"}, {"MSFB16", "Skype for Business", "Skype for Business"},
	{"WDAV00", "Microsoft Defender", "Microsoft Defender"}, {"WDAVCONSUMER", "Microsoft Defender", "Microsoft Defender"}, {"MSCP10", "Microsoft Copilot", "Copilot"},
	{"MSRH01", "Remote Help", "Microsoft Remote Help"}, {"MSQA01", "Quick Assist", ""}, {"OLIC02", "Microsoft-Lizenzhilfe", ""}, {"WDAVSHIM", "Microsoft Defender Shim", ""},
}

var (
	mauWord    = regexp.MustCompile(`[A-Za-z0-9]+`)
	mauVersion = regexp.MustCompile(`\b\d+\.\d+(?:\.\d+)*\b`)
	// Hat die letzte Abfrage geklappt? Sonst ist über diese Programme nichts bekannt.
	mauAnswered atomic.Bool
)

func mauInstalled() bool { return sys.Mac && sys.IsFile(mauTool) }

func mauIndex(id string) int {
	for i, k := range mauKnown {
		if strings.EqualFold(k.id, id) {
			return i
		}
	}
	return -1
}

// mauBundle ist, wo die App zu einer Kennung liegt; leer, wenn es nichts zu schließen gibt.
func mauBundle(id string) string {
	if i := mauIndex(id); i >= 0 && mauKnown[i].file != "" {
		return "/Applications/" + mauKnown[i].file + ".app"
	}
	return ""
}

// mauCovers: Meldet Microsoft AutoUpdate die Updates dieser App?
func mauCovers(app string) bool {
	if !mauAnswered.Load() || !mauInstalled() {
		return false
	}
	for _, k := range mauKnown {
		if k.file == app && app != "" {
			return true
		}
	}
	return false
}

type mauUpdate struct {
	index   int
	version string
}

// parseMau liest „msupdate --list“. Microsoft beschreibt ihr Format nicht, deshalb zählen nur die dokumentierten Kennungen
// und eine Versionsnummer in derselben Zeile.
func parseMau(output string) []mauUpdate {
	var list []mauUpdate
	for _, line := range sys.Lines(output) {
		var here []int
		for _, word := range mauWord.FindAllString(line, -1) {
			if i := mauIndex(word); i >= 0 {
				here = append(here, i)
			}
		}
		slices.Sort(here)
		for _, i := range here {
			if !slices.ContainsFunc(list, func(u mauUpdate) bool { return u.index == i }) {
				list = append(list, mauUpdate{i, mauVersion.FindString(line)})
			}
		}
	}
	slices.SortStableFunc(list, func(a, b mauUpdate) int {
		first := func(u mauUpdate) int {
			if mauKnown[u.index].id == mauSelf {
				return 0
			}
			return 1
		}
		return first(a) - first(b)
	})
	return list
}

func mauScan(ctx context.Context) []App {
	mauAnswered.Store(false)
	if !mauInstalled() {
		return nil
	}
	file, args := mauCall(ctx, "--list")
	code, out := sys.Run(ctx, 3*time.Minute, file, args...)
	if code != 0 {
		return nil
	}
	mauAnswered.Store(true)
	var list []App
	for _, u := range parseMau(out) {
		k := mauKnown[u.index]
		info := mauApp + "/Info.plist"
		if k.id != mauSelf {
			info = mauBundle(k.id) + "/Contents/Info.plist"
		}
		// Der Dateiname ist auch der Name in der Software-Liste, darüber findet sie das Update.
		a := App{Name: or(k.file, k.name), Id: k.id, Source: "mau", Available: sys.Ptr(or(u.version, "neuere Version"))}
		if k.id == mauSelf || k.file != "" {
			a.Version = plist.ReadFile(info).Text("CFBundleShortVersionString")
		}
		list = append(list, a)
	}
	return list
}

func mauUpgrade(ctx context.Context, id string) (Command, error) {
	if !mauInstalled() {
		return Command{}, errors.New("Microsoft AutoUpdate ist nicht installiert.")
	}
	i := mauIndex(id)
	if i < 0 {
		return Command{}, errors.New("Unbekanntes Microsoft-Programm.")
	}
	file, args := mauCall(ctx, "--install", "--apps", mauKnown[i].id, "--wait", "1200")
	return Command{File: file, Args: args, Tool: "msupdate"}, nil
}

// msupdate gehört in die Sitzung des angemeldeten Benutzers; ist niemand da, läuft es als root.
func mauCall(ctx context.Context, args ...string) (string, []string) {
	user := ConsoleUser(ctx)
	if user == "" {
		return mauTool, args
	}
	code, uid := sys.Run(ctx, 5*time.Second, "/usr/bin/id", "-u", user)
	if code != 0 {
		return mauTool, args
	}
	return "/bin/launchctl", append([]string{"asuser", strings.TrimSpace(uid), "/usr/bin/sudo", "-u", user, "-H", mauTool}, args...)
}
