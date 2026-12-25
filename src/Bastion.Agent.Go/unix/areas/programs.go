//go:build unix

package areas

import (
	"cmp"
	"context"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"

	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
	"bastion-agent/unix/virt"
)

// ---- Browser-Erweiterungen ----

type browser struct{ name, folder string }

func chromium(home string) []browser {
	if sys.Mac {
		base := home + "/Library/Application Support/"
		return []browser{{"Chrome", base + "Google/Chrome"}, {"Edge", base + "Microsoft Edge"}, {"Brave", base + "BraveSoftware/Brave-Browser"}}
	}
	base := home + "/.config/"
	return []browser{{"Chrome", base + "google-chrome"}, {"Chromium", base + "chromium"}, {"Edge", base + "microsoft-edge"}, {"Brave", base + "BraveSoftware/Brave-Browser"}}
}

func firefox(home string) string {
	if sys.Mac {
		return home + "/Library/Application Support/Firefox/Profiles"
	}
	return home + "/.mozilla/firefox"
}

func extensions(ctx context.Context) []Row {
	list := []Row{}
	for _, p := range people() {
		for _, b := range chromium(p.home) {
			for _, profile := range folders(b.folder) {
				if sys.Exists(profile + "/Preferences") {
					list = append(list, chromiumExtensions(profile, b.name, p.name)...)
				}
			}
		}
		for _, profile := range folders(firefox(p.home)) {
			list = append(list, firefoxExtensions(profile, p.name)...)
		}
	}
	slices.SortStableFunc(list, byText("title", "account"))
	return list
}

func number(n sys.Node) int64 { return sys.Val(n.Int()) }

func texts(n sys.Node) []string {
	var list []string
	for _, x := range n.Items() {
		if s := x.Str(); s != "" {
			list = append(list, s)
		}
	}
	return list
}

// chromiumExtensions: Welche Erweiterungen es gibt und ob sie an sind, steht in „Secure Preferences“ (Windows, Mac) oder „Preferences“.
func chromiumExtensions(profile, browser, account string) []Row {
	known, name := map[string]sys.Node{}, ""
	for _, file := range []string{"Preferences", "Secure Preferences"} {
		all := jsonFile(filepath.Join(profile, file))
		if file == "Preferences" {
			name = all.Get("profile", "name").Str()
		}
		settings := all.Get("extensions", "settings")
		for _, id := range settings.Keys() {
			known[id] = settings.Get(id)
		}
	}
	var list []Row
	for id, e := range known {
		// 5 = gehört fest zum Browser, 10 = ebenso.
		location := number(e.Get("location"))
		if location == 5 || location == 10 {
			continue
		}
		folder := e.Get("path").Str()
		if folder != "" && !filepath.IsAbs(folder) {
			folder = filepath.Join(profile, "Extensions", folder)
		}
		manifest := e.Get("manifest")
		if folder != "" {
			if own := jsonFile(folder + "/manifest.json"); own.IsObject() {
				manifest = own
			}
		}
		// Designs sind keine Programme.
		if !manifest.IsObject() || manifest.Has("theme") {
			continue
		}
		off := false
		switch reasons := e.Get("disable_reasons"); {
		case reasons.Int() != nil:
			off = number(reasons) != 0
		case reasons.IsList():
			off = len(reasons.Items()) > 0
		default:
			state := e.Get("state").Int()
			off = state != nil && *state == 0
		}
		rights := append(texts(manifest.Get("permissions")), texts(manifest.Get("host_permissions"))...)
		origin := "Store"
		switch location {
		case 4:
			origin = "Entwicklermodus, von Hand geladen"
		case 7, 9, 12:
			origin = "Richtlinie"
		case 2, 3, 6, 11:
			origin = "Von einem Programm mitgebracht"
		default:
			if e.Has("from_webstore") && !e.Get("from_webstore").Bool() {
				origin = "Nicht aus dem Store"
			}
		}
		state, tone := "An", "ok"
		if off {
			state, tone = "Aus", ""
		} else if location == 4 || origin == "Nicht aus dem Store" {
			state, tone = "An, nicht aus dem Store", "warn"
		}
		list = append(list, row("title", cmp.Or(localized(manifest.Get("name").Str(), folder, manifest), id), "browser", browser, "version", manifest.Get("version").Str(), "account", account,
			"state", state, "tone", tone, "origin", origin, "profile", cmp.Or(name, filepath.Base(profile)), "ident", id, "rights", rights[:min(len(rights), 60)], "about", localized(manifest.Get("description").Str(), folder, manifest)))
	}
	return list
}

// localized: „__MSG_appName__“ steht in _locales, bevorzugt auf Deutsch.
func localized(text, folder string, manifest sys.Node) string {
	key, ok := strings.CutPrefix(text, "__MSG_")
	if !ok || folder == "" {
		return text
	}
	key = strings.TrimRight(key, "_")
	for _, lang := range []string{"de", cmp.Or(manifest.Get("default_locale").Str(), "en"), "en", "en_US"} {
		if filepath.Base(lang) != lang {
			continue
		}
		all := jsonFile(filepath.Join(folder, "_locales", lang, "messages.json"))
		for _, name := range all.Keys() {
			if found := all.Get(name, "message").Str(); strings.EqualFold(name, key) && found != "" {
				return found
			}
		}
	}
	return ""
}

func firefoxExtensions(profile, account string) []Row {
	var list []Row
	for _, a := range jsonFile(profile + "/extensions.json").Get("addons").Items() {
		// Was Firefox selbst mitbringt, liegt in app-builtin oder app-system-defaults.
		where := a.Get("location").Str()
		if a.Get("type").Str() != "extension" || strings.HasPrefix(where, "app-builtin") || strings.HasPrefix(where, "app-system") {
			continue
		}
		signed := number(a.Get("signedState")) > 0
		state, tone := "Aus", ""
		if a.Get("active").Bool() {
			if state, tone = "An", "ok"; !signed {
				state, tone = "An, ohne Signatur", "warn"
			}
		}
		origin := "Nicht aus dem Store"
		switch source := a.Get("installTelemetryInfo", "source").Str(); {
		case source == "enterprise-policy":
			origin = "Richtlinie"
		case source == "about:debugging":
			origin = "Entwicklermodus, von Hand geladen"
		case strings.Contains(a.Get("sourceURI").Str(), "addons.mozilla.org"):
			origin = "Store"
		case signed:
			origin = "Datei"
		}
		rights := append(texts(a.Get("userPermissions", "permissions")), texts(a.Get("userPermissions", "origins"))...)
		id := a.Get("id").Str()
		list = append(list, row("title", cmp.Or(a.Get("defaultLocale", "name").Str(), id), "browser", "Firefox", "version", a.Get("version").Str(), "account", account, "state", state, "tone", tone, "origin", origin,
			"profile", filepath.Base(profile), "ident", id, "rights", rights[:min(len(rights), 60)], "about", a.Get("defaultLocale", "description").Str()))
	}
	return list
}

// ---- Andere Fernwartung ----

// remoteTool ist ein Programm zur Fernwartung: so heißt es in der Programmliste, so heißen seine Prozesse.
type remoteTool struct {
	name             string
	names, processes []string
}

func remote(name, names, processes string) remoteTool {
	split := func(s string) []string { return strings.FieldsFunc(s, func(r rune) bool { return r == '|' }) }
	return remoteTool{name, split(names), split(processes)}
}

var remoteKnown = []remoteTool{
	remote("TeamViewer", "TeamViewer", "TeamViewer|TeamViewer_Service|teamviewerd|TeamViewer_Host"), remote("AnyDesk", "AnyDesk", "AnyDesk|anydesk"), remote("RustDesk", "RustDesk", "rustdesk"),
	remote("ScreenConnect", "ScreenConnect|ConnectWise Control", "ScreenConnect.ClientService|ScreenConnect.WindowsClient"), remote("Splashtop", "Splashtop", "SRManager|SRService|SRServer|SplashtopStreamer"),
	remote("LogMeIn", "LogMeIn", "LogMeIn|LMIGuardianSvc"), remote("GoTo", "GoToAssist|GoToMyPC|GoTo Resolve|GoTo Opener", "g2comm|g2svc|GoToAssist|GoToResolveUnattendedUpdater|GoToResolveService"),
	remote("Chrome Remote Desktop", "Chrome Remote Desktop", "remoting_host|remote_assistance_host"), remote("VNC", "UltraVNC|TightVNC|RealVNC|TigerVNC|VNC Server|VNC Connect", "winvnc|tvnserver|vncserver|x11vnc|Xvnc|vncserver-x11-core"),
	remote("Supremo", "Supremo", "Supremo|SupremoService"), remote("Radmin", "Radmin", "rserver3|Radmin"), remote("DWService", "DWAgent|DWService", "dwagsvc|dwagent"), remote("MeshCentral", "Mesh Agent|MeshAgent|MeshCentral", "MeshAgent|meshagent"),
	remote("NoMachine", "NoMachine", "nxserver|nxd|nxservice64"), remote("Parsec", "Parsec", "parsecd|pservice"), remote("Zoho Assist", "Zoho Assist|ZohoMeeting", "ZohoURS|ZohoURSService|ZA_Connect"), remote("ISL Online", "ISL Light|ISL AlwaysOn", "ISLLight|ISLAlwaysOn"),
	remote("BeyondTrust", "BeyondTrust Remote Support|Bomgar|BeyondTrust Jump", "bomgar-scc|bomgar-pac"), remote("Remote Utilities", "Remote Utilities", "rutserv|rfusclient"), remote("Ammyy Admin", "Ammyy", "AA_v3|AMMYY_Admin"), remote("pcvisit", "pcvisit", "pcvisit_service_client|pcvisit"),
	remote("FastViewer", "FastViewer|FastMaster", "FastViewer|FastClient|FastMaster"), remote("SimpleHelp", "SimpleHelp|Remote Access Service (JWrapper)", "SimpleService|Remote Access"), remote("HopToDesk", "HopToDesk", "hoptodesk"), remote("Getscreen.me", "Getscreen", "getscreen"),
	remote("Dameware", "DameWare|SolarWinds Take Control", "DWRCS|BASupSrvc|BASupSrvcCnfg"), remote("NetSupport", "NetSupport", "client32"), remote("NinjaOne", "NinjaRMMAgent|NinjaOne", "NinjaRMMAgent|ncstreamer"), remote("Atera", "AteraAgent", "AteraAgent"),
	remote("Action1", "Action1", "action1_agent"), remote("Kaseya", "Kaseya", "AgentMon|KaseyaRemoteControlHost"), remote("N-able", "N-able|N-central|Windows Agent (N-able)", "winagent|BASEClient"), remote("Datto RMM", "Datto RMM|CentraStage", "CagService|AEMAgent|gui"),
	remote("Syncro", "Syncro", "Syncro.Service.Runner|SyncroLive.Agent.Runner"), remote("Pulseway", "Pulseway", "PCMonitorSrv|pulsewayd"), remote("Tactical RMM", "Tactical RMM", "tacticalrmm"), remote("NetLock RMM", "NetLock RMM", "NetLock_RMM_Agent_Comm|NetLock_RMM_Agent_Remote"),
	remote("Remotix", "Remotix|Acronis Cyber Protect Connect", "RemotixAgent|Acronis Cyber Protect Connect Agent"), remote("Quick Assist", "", "quickassist"),
}

func remoteTools(ctx context.Context) []Row {
	list := findTools(pkgs.Installed(ctx), processes(ctx))
	for _, r := range list {
		if r.text("title") == "AnyDesk" {
			// Die Nummer, unter der das Gerät dort steht. Kein Kennwort.
			r.put("ident", sys.Find(anydeskId, sys.File("/etc/anydesk/system.conf")))
		}
	}
	return list
}

var anydeskId = regexp.MustCompile(`(?m)^ad\.anynet\.id=(\d+)`)

func findTools(installed []pkgs.Software, running []string) []Row {
	list := []Row{}
	runs := func(name string) bool {
		return slices.ContainsFunc(running, func(r string) bool { return strings.EqualFold(r, name) })
	}
	for _, t := range remoteKnown {
		var found []string
		version, entries := "", 0
		for _, s := range installed {
			lower := strings.ToLower(s.Name)
			if slices.ContainsFunc(t.names, func(n string) bool { return strings.HasPrefix(lower, strings.ToLower(n)) }) && (!strings.Contains(lower, "viewer") || t.name == "TeamViewer" || t.name == "FastViewer") {
				if entries++; entries == 1 {
					version = sys.Val(s.Version)
				}
				found = append(found, "Programm: "+s.Name)
			}
		}
		// „gui“ allein kann vieles sein, deshalb zählt es nur zusammen mit dem Eintrag.
		active := false
		for _, p := range t.processes {
			if runs(p) && (entries > 0 || len(p) > 3) {
				active = true
				found = append(found, "Prozess: "+p)
			}
		}
		if len(found) == 0 {
			continue
		}
		state, tone := "Installiert", "info"
		if active {
			if state, tone = "Läuft", "warn"; entries == 0 {
				state = "Läuft ohne Installation"
			}
		}
		list = append(list, row("title", t.name, "state", state, "tone", tone, "version", version, "found", found))
	}
	return list
}

// processes sind die Namen aller laufenden Programme. Linux kürzt sie auf 15 Zeichen, dann hilft die Befehlszeile.
func processes(ctx context.Context) []string {
	var list []string
	if sys.Mac {
		for _, line := range sys.Lines(tool(ctx, "/bin/ps", "-axo", "comm=")) {
			list = append(list, filepath.Base(line))
		}
		return list
	}
	for _, dir := range inside("/proc", "[0-9]*", true) {
		name := value(dir, "comm")
		if len(name) == 15 {
			data, _ := os.ReadFile(dir + "/cmdline")
			program, _, _ := strings.Cut(string(data), "\x00")
			if full := filepath.Base(program); strings.HasPrefix(full, name) {
				name = full
			}
		}
		if name != "" {
			list = append(list, name)
		}
	}
	return list
}

// ---- Container ----

func containers(ctx context.Context) (any, error) {
	if !virt.HasDocker() {
		return nil, nil
	}
	all, err := virt.Raw(ctx, "containers/json?all=1")
	if err != nil {
		return nil, err
	}
	images, list := map[string]sys.Node{}, []Row{}
	for _, c := range all.Items() {
		more, _ := virt.Raw(ctx, "containers/"+c.Get("Id").Str()+"/json")
		image := c.Get("ImageID").Str()
		if _, ok := images[image]; !ok {
			images[image], _ = virt.Raw(ctx, "images/"+image+"/json")
		}
		list = append(list, containerRow(c, more, images[image]))
	}
	slices.SortStableFunc(list, byText("title"))
	return list[:min(len(list), maxRows)], nil
}

func containerRow(c, more, image sys.Node) Row {
	base := virt.Describe(c)
	state, tone := base.State, ""
	switch base.State {
	case "running":
		if state, tone = "Läuft", "ok"; more.Get("State", "Health", "Status").Str() == "unhealthy" {
			state, tone = "Läuft, meldet Fehler", "bad"
		}
	case "exited":
		state = "Beendet"
	case "paused":
		state, tone = "Angehalten", "warn"
	case "restarting":
		state, tone = "Startet immer neu", "bad"
	case "created":
		state = "Noch nie gestartet"
	case "dead":
		state, tone = "Defekt", "bad"
	}
	start := ""
	switch policy := more.Get("HostConfig", "RestartPolicy", "Name").Str(); {
	case policy == "always":
		start = "Ja, immer"
	case policy == "unless-stopped":
		start = "Ja, außer er war gestoppt"
	case policy == "on-failure":
		start = "Nur nach einem Fehler"
	case more.Get("HostConfig", "RestartPolicy").Has("Name"):
		start = "Nein"
	}
	return row("title", base.Name, "state", state, "tone", tone, "image", base.Image, "created", base.Created, "imageDate", virt.Moment(image.Get("Created")), "ports", base.Ports, "autostart", start, "ident", base.Id)
}

// ---- Laufzeitumgebungen ----

// runtimeRow: product und cycle sind das, wonach der Server das Support-Ende sucht. system = kommt vom Betriebssystem und bekommt seine Updates von dort.
func runtimeRow(title, kind, version, arch, product, cycle, path, maker string, system bool) Row {
	r := row("title", title, "kind", kind, "version", version, "arch", arch, "maker", maker, "path", path, "product", product, "cycle", cycle)
	if system {
		r.put("system", "1")
	}
	return r
}

func runtimes(ctx context.Context) []Row {
	list := []Row{}
	for _, root := range []string{"/usr/share/dotnet", "/usr/lib/dotnet", "/usr/lib64/dotnet", "/opt/dotnet", "/usr/local/share/dotnet"} {
		// /usr/share/dotnet ist manchmal nur eine Verknüpfung auf /usr/lib/dotnet.
		if !isLink(root) {
			list = append(list, dotnet(root, "", strings.HasPrefix(root, "/usr/lib"))...)
		}
	}
	list = append(list, java()...)
	for _, dir := range append(append(folders("/opt/microsoft/powershell"), folders("/usr/local/microsoft/powershell")...), "/snap/powershell/current/opt/powershell") {
		if version := sys.Find(pwshVersion, tool(ctx, dir+"/pwsh", "-NoLogo", "-Version")); version != "" {
			list = append(list, pwsh(version, dir))
		}
	}
	list = append(list, pythons(ctx)...)
	list = distinct(list, func(r Row) [4]string {
		return [4]string{r.text("title"), r.text("version"), r.text("arch"), r.text("path")}
	})
	slices.SortStableFunc(list, func(a, b Row) int {
		return cmp.Or(cmp.Compare(strings.ToLower(a.text("kind")), strings.ToLower(b.text("kind"))), slices.Compare(numbers(b.text("version")), numbers(a.text("version"))), cmp.Compare(a.text("title"), b.text("title")))
	})
	return list
}

var (
	pwshVersion   = regexp.MustCompile(`PowerShell (\S+)`)
	pwshNumber    = regexp.MustCompile(`^\d+(?:\.\d+)*(?:-[A-Za-z0-9.]+)?`)
	pythonVersion = regexp.MustCompile(`Python (\d+\.\d+\.\d+\S*)`)
	pythonFile    = regexp.MustCompile(`^python\d\.\d+$`)
	twoNumbers    = regexp.MustCompile(`^\d+\.\d+$`)
	dotnetFolder  = regexp.MustCompile(`^\d+\.\d+\.\d+`)
)

func numbers(version string) []int {
	version, _, _ = strings.Cut(version, "-")
	var list []int
	for _, p := range strings.Split(version, ".") {
		n, err := strconv.Atoi(p)
		if err != nil {
			return nil
		}
		list = append(list, n)
	}
	return list
}

// firstTwo: „3.12.3“ → „3.12“.
func firstTwo(version string) string {
	p := strings.SplitN(version, ".", 3)
	return strings.Join(p[:min(len(p), 2)], ".")
}

// dotnet: Alle Versionen liegen nebeneinander in Ordnern, die so heißen wie sie.
func dotnet(root, arch string, system bool) []Row {
	var list []Row
	for _, f := range [][2]string{{"shared/Microsoft.NETCore.App", ".NET-Laufzeit"}, {"shared/Microsoft.AspNetCore.App", "ASP.NET Core"}, {"shared/Microsoft.WindowsDesktop.App", ".NET Desktop"}, {"sdk", ".NET SDK"}} {
		for _, dir := range folders(filepath.Join(root, f[0])) {
			version := filepath.Base(dir)
			if !dotnetFolder.MatchString(version) {
				continue
			}
			cycle, _, _ := strings.Cut(version, ".")
			if cycle == "1" || cycle == "2" || cycle == "3" {
				cycle = firstTwo(version)
			}
			list = append(list, runtimeRow(f[1]+" "+cycle, ".NET", version, arch, "dotnet", cycle, dir, "Microsoft", system))
		}
	}
	return list
}

func java() []Row {
	var homes []string
	if sys.Mac {
		for _, d := range folders("/Library/Java/JavaVirtualMachines") {
			homes = append(homes, d+"/Contents/Home")
		}
	} else {
		homes = append(append(folders("/usr/lib/jvm"), inside("/opt", "*jdk*", true)...), inside("/opt", "*java*", true)...)
		homes = slices.DeleteFunc(homes, isLink)
	}
	var list []Row
	for _, home := range homes {
		if r := javaRow(sys.File(home+"/release"), home, strings.HasPrefix(home, "/usr/lib/jvm")); r != nil {
			list = append(list, r)
		}
	}
	return list
}

var (
	javaFacts = regexp.MustCompile(`(?m)^(\w+)="?([^"\r\n]*)"?`)
	javaMajor = regexp.MustCompile(`^(?:1\.)?(\d+)`)
)

// javaRow: Jede Java-Ausgabe legt eine Datei „release“ mit Version und Hersteller an.
func javaRow(release, home string, system bool) Row {
	facts := map[string]string{}
	for _, m := range javaFacts.FindAllStringSubmatch(release, -1) {
		if facts[m[1]] == "" {
			facts[m[1]] = strings.TrimSpace(m[2])
		}
	}
	version := facts["JAVA_VERSION"]
	if version == "" {
		return nil
	}
	// Bis Java 8 hieß es „1.8.0_391“.
	major, maker := sys.Find(javaMajor, version), facts["IMPLEMENTOR"]
	product := "java"
	for _, m := range [][2]string{{"Oracle", "oracle"}, {"Adoptium", "temurin"}, {"Temurin", "temurin"}, {"AdoptOpenJDK", "temurin"}, {"Microsoft", "msjdk"}, {"Amazon", "corretto"}, {"Azul", "zulu"}} {
		if strings.Contains(strings.ToLower(maker), strings.ToLower(m[0])) {
			product = m[1]
			break
		}
	}
	arch := map[string]string{"amd64": "64", "x86_64": "64", "aarch64": "64", "x86": "32", "i386": "32", "i586": "32"}[facts["OS_ARCH"]]
	// Aus den Paketen der Distribution kommt Java ohne eigenen Namen des Herstellers.
	return runtimeRow("Java "+major, "Java", version, arch, product, major, home, maker, system && product == "java")
}

func pwsh(version, dir string) Row {
	version = pwshNumber.FindString(version)
	plain, _, _ := strings.Cut(version, "-")
	cycle := firstTwo(plain)
	return runtimeRow("PowerShell "+cycle, "PowerShell", version, "", "pwsh", cycle, dir, "Microsoft", false)
}

func pythons(ctx context.Context) []Row {
	var list []Row
	add := func(file, path string, system bool) {
		if version := sys.Find(pythonVersion, tool(ctx, file, "--version")); version != "" {
			list = append(list, pythonRow(version, path, system))
		}
	}
	if sys.Mac {
		for _, dir := range append(append(folders("/Library/Frameworks/Python.framework/Versions"), inside("/opt/homebrew/opt", "python@*", true)...), inside("/usr/local/opt", "python@*", true)...) {
			if cycle := strings.TrimPrefix(filepath.Base(dir), "python@"); twoNumbers.MatchString(cycle) {
				add(dir+"/bin/python"+cycle, dir, false)
			}
		}
		return list
	}
	for _, folder := range []string{"/usr/bin", "/usr/local/bin"} {
		for _, file := range inside(folder, "python*", false) {
			if pythonFile.MatchString(filepath.Base(file)) {
				add(file, file, folder == "/usr/bin")
			}
		}
	}
	return list
}

func pythonRow(version, path string, system bool) Row {
	cycle := firstTwo(version)
	return runtimeRow("Python "+cycle, "Python", version, "", "python", cycle, path, "", system)
}
