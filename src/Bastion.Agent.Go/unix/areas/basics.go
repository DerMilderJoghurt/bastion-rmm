//go:build unix

package areas

import (
	"cmp"
	"context"
	"crypto/sha1"
	"crypto/x509"
	"encoding/hex"
	"encoding/pem"
	"io/fs"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"
	"unicode/utf8"

	"bastion-agent/unix/sys"
)

// ---- Sicherheit ----

// fact ist SystemFactDto. Level ist ok, warn, bad oder leer = nur eine Angabe.
type fact struct {
	Name  string  `json:"name"`
	Value string  `json:"value"`
	Level *string `json:"level"`
}

func newFact(name, value, level string) fact { return fact{name, value, sys.Str(level)} }

func security(ctx context.Context) []fact {
	if sys.Mac {
		return macFacts(ctx)
	}
	uefi := sys.IsDir("/sys/firmware/efi")
	list := []fact{newFact("Startart", map[bool]string{true: "UEFI", false: "BIOS"}[uefi], "")}
	if !uefi {
		list = append(list, newFact("Secure Boot", "Nicht möglich ohne UEFI", ""))
	} else if files := inside("/sys/firmware/efi/efivars", "SecureBoot-*", false); len(files) > 0 {
		// Die ersten vier Bytes sind Attribute, danach steht der Wert.
		if data, err := os.ReadFile(files[0]); err == nil && len(data) >= 5 {
			if data[4] == 1 {
				list = append(list, newFact("Secure Boot", "An", "ok"))
			} else {
				list = append(list, newFact("Secure Boot", "Aus", "warn"))
			}
		}
	}
	if !sys.IsDir("/sys/class/tpm/tpm0") {
		list = append(list, newFact("TPM", "Nicht vorhanden", ""))
	} else if v := value("/sys/class/tpm/tpm0/tpm_version_major"); v != "" {
		list = append(list, newFact("TPM", "Vorhanden, Version "+v, "ok"))
	} else {
		list = append(list, newFact("TPM", "Vorhanden", "ok"))
	}
	switch selinux := value("/sys/fs/selinux/enforce"); {
	case selinux == "1":
		list = append(list, newFact("SELinux", "Erzwingend", "ok"))
	case selinux != "":
		list = append(list, newFact("SELinux", "Nur Protokoll", "warn"))
	case value("/sys/module/apparmor/parameters/enabled") == "Y":
		list = append(list, newFact("AppArmor", "An", "ok"))
	default:
		list = append(list, newFact("AppArmor", "Aus", ""))
	}
	if conf := sys.File("/etc/ufw/ufw.conf"); conf != "" || sys.IsFile("/usr/bin/firewall-cmd") {
		on := strings.Contains(strings.ToLower(conf), "\nenabled=yes") || strings.HasPrefix(strings.ToLower(conf), "enabled=yes")
		if !on && sys.IsFile("/usr/bin/firewall-cmd") {
			code, _ := sys.Run(ctx, 10*time.Second, "/usr/bin/firewall-cmd", "--state")
			on = code == 0
		}
		if on {
			list = append(list, newFact("Firewall", "An", "ok"))
		} else {
			list = append(list, newFact("Firewall", "Aus", ""))
		}
	}
	if lang := language(sys.File("/etc/default/locale") + "\n" + sys.File("/etc/locale.conf")); lang != "" {
		list = append(list, newFact("Sprache", lang, ""))
	}
	if ssh := sys.File("/etc/ssh/sshd_config"); ssh != "" {
		// Zusatzdateien stehen oben in der Datei und gehen deshalb vor, die erste Angabe zählt.
		text := ""
		for _, f := range inside("/etc/ssh/sshd_config.d", "*.conf", false) {
			text += sys.File(f) + "\n"
		}
		list = append(list, sshFacts(text+ssh)...)
	}
	if sys.First("/usr/bin/unattended-upgrade", "/usr/bin/unattended-upgrades") != "" {
		if slices.ContainsFunc(sys.Lines(sys.File("/etc/apt/apt.conf.d/20auto-upgrades")), func(l string) bool { return strings.Contains(l, "Unattended-Upgrade") && strings.Contains(l, `"1"`) }) {
			list = append(list, newFact("Automatische Sicherheitsupdates", "An", "ok"))
		} else {
			list = append(list, newFact("Automatische Sicherheitsupdates", "Aus", ""))
		}
	}
	return list
}

// language macht aus „LANG=de_DE.UTF-8“ „de-DE“ wie unter Windows.
func language(config string) string {
	for _, line := range sys.Lines(config) {
		if value, ok := strings.CutPrefix(strings.TrimSpace(line), "LANG="); ok {
			value, _, _ = strings.Cut(strings.Trim(value, `"'`), ".")
			if len(value) >= 2 && value != "POSIX" {
				return strings.ReplaceAll(value, "_", "-")
			}
		}
	}
	return ""
}

func sshFacts(config string) []fact {
	first := map[string]string{}
	for _, line := range sys.Lines(config) {
		line, _, _ = strings.Cut(strings.TrimSpace(line), "#")
		if strings.HasPrefix(strings.ToLower(line), "match ") {
			break
		}
		f := strings.FieldsFunc(line, func(r rune) bool { return r == ' ' || r == '\t' || r == '=' })
		if len(f) < 2 {
			continue
		}
		if key := strings.ToLower(f[0]); first[key] == "" {
			first[key] = strings.ToLower(strings.Join(f[1:], " "))
		}
	}
	password := cmp.Or(first["passwordauthentication"], "yes") == "yes"
	root := newFact("SSH, Anmeldung als root", "Nur mit Schlüssel", "ok")
	switch {
	case first["permitrootlogin"] == "yes" && password:
		root = newFact(root.Name, "Mit Kennwort erlaubt", "warn")
	case first["permitrootlogin"] == "yes":
		root = newFact(root.Name, "Erlaubt", "")
	case first["permitrootlogin"] == "no":
		root = newFact(root.Name, "Gesperrt", "ok")
	}
	if password {
		return []fact{root, newFact("SSH, Anmeldung mit Kennwort", "Erlaubt", "")}
	}
	return []fact{root, newFact("SSH, Anmeldung mit Kennwort", "Gesperrt", "ok")}
}

// ---- Zertifikate ----

type certificate struct {
	Subject    string    `json:"subject"`
	Issuer     string    `json:"issuer"`
	From       time.Time `json:"from"`
	To         time.Time `json:"to"`
	Thumbprint string    `json:"thumbprint"`
	Store      string    `json:"store"`
	HasKey     *bool     `json:"hasKey"`
	Names      *string   `json:"names"`
	// Ab 0.104.0. Uses sagt, wer das Zertifikat gerade benutzt. Renew ist „auto“, wenn es sich selbst erneuert, und „failed“, wenn das
	// scheitert, der Grund steht dann in RenewNote.
	Uses      []string `json:"uses,omitempty"`
	Renew     string   `json:"renew,omitempty"`
	RenewNote string   `json:"renewNote,omitempty"`
	Ca        bool     `json:"ca,omitempty"`
	Key       string   `json:"key,omitempty"`
}

var certFolders = []string{"/etc/letsencrypt/live", "/etc/pve/local", "/etc/nginx", "/etc/apache2", "/etc/httpd", "/etc/pki/tls/certs", "/etc/haproxy", "/etc/caddy", "/var/lib/caddy/.local/share/caddy/certificates", "/etc/ssl/private", "/etc/ssl/local", "/etc/postfix", "/etc/dovecot", "/etc/cockpit/ws-certs.d", "/opt/certs"}

func certificates(ctx context.Context) []certificate {
	list := []certificate{}
	if sys.Mac {
		list = parsePem(tool(ctx, "/usr/bin/security", "find-certificate", "-a", "-p", "/Library/Keychains/System.keychain"), "System-Schlüsselbund", 200)
	} else {
		for _, folder := range certFolders {
			for _, file := range certFiles(folder) {
				if info, err := os.Stat(file); err == nil && info.Mode().IsRegular() && info.Size() <= 200_000 && len(list) < 300 {
					// Das erste ist das eigene, danach folgen die der Aussteller.
					list = append(list, parsePem(sys.File(file), file, 1)...)
				}
			}
		}
		list = certUses(ctx, list)
	}
	list = distinct(list, func(c certificate) [2]string { return [2]string{c.Thumbprint, c.Store} })
	slices.SortStableFunc(list, func(a, b certificate) int { return cmp.Or(a.To.Compare(b.To), cmp.Compare(a.Thumbprint, b.Thumbprint)) })
	return list
}

func certFiles(folder string) []string {
	const deep, most = 6, 2000
	var list []string
	seen := 0
	_ = filepath.WalkDir(folder, func(path string, d fs.DirEntry, err error) error {
		if seen++; seen > most {
			return filepath.SkipAll
		}
		if err != nil {
			return nil
		}
		if d.IsDir() {
			if strings.Count(strings.TrimPrefix(path, folder), "/") >= deep {
				return filepath.SkipDir
			}
			return nil
		}
		if ext := strings.ToLower(filepath.Ext(path)); !slices.Contains([]string{".pem", ".crt", ".cer", ".cert"}, ext) ||
			slices.Contains([]string{"chain.pem", "fullchain.pem", "ca-bundle.crt", "ca-bundle.trust.crt", "pve-root-ca.pem"}, d.Name()) {
			return nil
		}
		list = append(list, path)
		return nil
	})
	return list
}

// parsePem liest Zertifikate aus einem Text. Private Schlüssel darin bleiben unbeachtet.
func parsePem(text, store string, most int) []certificate {
	list := []certificate{}
	for rest := []byte(text); len(list) < most; {
		var block *pem.Block
		if block, rest = pem.Decode(rest); block == nil {
			break
		}
		if block.Type != "CERTIFICATE" {
			continue
		}
		c, err := x509.ParseCertificate(block.Bytes)
		if err != nil {
			continue
		}
		names := slices.Clone(c.DNSNames)
		for _, ip := range c.IPAddresses {
			names = append(names, ip.String())
		}
		simple := func(name, unit, org []string, full string) string {
			return cmp.Or(strings.Join(name, ""), strings.Join(unit[:min(len(unit), 1)], ""), strings.Join(org[:min(len(org), 1)], ""), full, "Ohne Namen")
		}
		sum := sha1.Sum(c.Raw)
		list = append(list, certificate{Subject: sys.Clean(simple([]string{c.Subject.CommonName}, c.Subject.OrganizationalUnit, c.Subject.Organization, c.Subject.String())),
			Issuer: sys.Clean(simple([]string{c.Issuer.CommonName}, c.Issuer.OrganizationalUnit, c.Issuer.Organization, c.Issuer.String())), From: c.NotBefore.UTC(), To: c.NotAfter.UTC(),
			Thumbprint: strings.ToUpper(hex.EncodeToString(sum[:])), Store: store, Names: sys.Str(sys.Clean(strings.Join(names[:min(len(names), 30)], ", "))),
			Ca: c.IsCA, Key: keyKind(c)})
	}
	return list
}

// ---- Ereignisse ----

type event struct {
	Last    time.Time `json:"last"`
	Level   string    `json:"level"`
	Log     string    `json:"log"`
	Source  string    `json:"source"`
	Id      *string   `json:"id"`
	Message string    `json:"message"`
	Count   int       `json:"count"`
}

// So weit zurück und so viele Einträge liest der Agent.
const eventDays, eventLimit, eventGroups, maxMessage = 7, 1000, 100, 500

func events(ctx context.Context) []event {
	if sys.Mac {
		return groupEvents(macCrashes())
	}
	const journal = "/usr/bin/journalctl"
	if !sys.Exists(journal) {
		return nil
	}
	return groupEvents(parseJournal(tool(ctx, journal, "-p", "warning", "--since", "-"+strconv.Itoa(eventDays)+"d", "-n", strconv.Itoa(eventLimit), "-o", "json", "--no-pager", "-q",
		"--output-fields=MESSAGE,PRIORITY,SYSLOG_IDENTIFIER,_SYSTEMD_UNIT")))
}

func parseJournal(text string) []event {
	var list []event
	for _, line := range sys.Lines(text) {
		n, err := sys.Parse(line)
		message := n.Get("MESSAGE").Str()
		micro, ok := sys.Int(n.Get("__REALTIME_TIMESTAMP").Str())
		if err != nil || message == "" || !ok {
			continue
		}
		e := event{Last: time.Unix(micro/1_000_000, 0).UTC(), Level: "warning", Log: "Journal", Source: cmp.Or(n.Get("SYSLOG_IDENTIFIER").Str(), n.Get("_SYSTEMD_UNIT").Str(), "System"), Message: message, Count: 1}
		switch n.Get("PRIORITY").Str() {
		case "0", "1", "2":
			e.Level = "critical"
		case "3":
			e.Level = "error"
		}
		if e.Source == "kernel" {
			e.Log = "Kernel"
		}
		list = append(list, e)
	}
	return list
}

// groupEvents macht aus derselben Meldung oft hintereinander eine Zeile. Zuerst das Neueste.
func groupEvents(all []event) []event {
	at, list := map[[4]string]int{}, []event{}
	for _, e := range all {
		key := [4]string{e.Log, e.Source, e.Level, shape(e.Message)}
		i, ok := at[key]
		if !ok {
			at[key] = len(list)
			list = append(list, e)
			continue
		}
		count := list[i].Count + e.Count
		if e.Last.After(list[i].Last) {
			list[i] = e
		}
		list[i].Count = count
	}
	slices.SortStableFunc(list, func(a, b event) int { return b.Last.Compare(a.Last) })
	list = list[:min(len(list), eventGroups)]
	for i := range list {
		if utf8.RuneCountInString(list[i].Message) > maxMessage {
			list[i].Message = string([]rune(list[i].Message)[:maxMessage]) + "…"
		}
	}
	return list
}

var hexDigits = regexp.MustCompile(`[0-9a-fA-F]`)

// shape lässt Zahlen weg, damit wechselnde Prozessnummern und Zeiten nicht als eigene Meldung zählen.
func shape(message string) string {
	r := []rune(message)
	return hexDigits.ReplaceAllString(string(r[:min(len(r), 80)]), "")
}
