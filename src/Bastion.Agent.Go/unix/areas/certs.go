//go:build unix

package areas

import (
	"context"
	"crypto/ecdsa"
	"crypto/ed25519"
	"crypto/rsa"
	"crypto/x509"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/srv"
	"bastion-agent/unix/sys"
)

func keyKind(c *x509.Certificate) string {
	switch k := c.PublicKey.(type) {
	case *rsa.PublicKey:
		return "RSA " + strconv.Itoa(k.N.BitLen())
	case *ecdsa.PublicKey:
		return "ECDSA " + strconv.Itoa(k.Curve.Params().BitSize)
	case ed25519.PublicKey:
		return "Ed25519"
	}
	return ""
}

const caddyStore = "/caddy/certificates/"

// certUses ergänzt, wer welches Zertifikat benutzt und ob es sich selbst erneuert. Verglichen wird der Fingerabdruck, weil dasselbe
// Zertifikat oft in mehreren Dateien liegt.
func certUses(ctx context.Context, list []certificate) []certificate {
	for _, u := range srv.Certificates(ctx) {
		where := u.Path
		if u.Container != "" {
			where = "Container " + u.Container + ": " + u.Path
		}
		list = addUse(list, u.Pem, where, u.Use)
	}
	for _, m := range [][3]string{{"/usr/sbin/postconf", "smtpd_tls_cert_file", "Postfix: Mailempfang"}, {"/usr/bin/doveconf", "ssl_cert", "Dovecot: Postfächer"}, {"/usr/bin/doveconf", "ssl_server_cert_file", "Dovecot: Postfächer"}} {
		if path := strings.TrimLeft(strings.TrimSpace(tool(ctx, m[0], "-h", m[1])), "<"); strings.HasPrefix(path, "/") && !strings.Contains(path, "\n") {
			list = addUse(list, sys.File(path), path, m[2])
		}
	}
	if path := sys.First("/etc/pve/local/pveproxy-ssl.pem", "/etc/pve/local/pve-ssl.pem"); path != "" {
		list = addUse(list, sys.File(path), path, "Proxmox VE: Weboberfläche")
	}
	for i := range list {
		c := &list[i]
		if strings.Contains(c.Store, caddyStore) {
			c.Renew = "auto"
			if late(*c) {
				c.Renew, c.RenewNote = "failed", "Caddy hat es nicht rechtzeitig erneuert. Den Grund nennt sein Protokoll."
			}
			continue
		}
		name, ok := strings.CutPrefix(c.Store, "/etc/letsencrypt/live/")
		if name = strings.SplitN(name, "/", 2)[0]; !ok || !sys.IsFile("/etc/letsencrypt/renewal/"+name+".conf") {
			continue
		}
		c.Renew = "auto"
		if late(*c) {
			c.Renew, c.RenewNote = "failed", certbotReason(certbotLog(), name)
		}
	}
	// Dasselbe Zertifikat kann als Kopie beim Webserver liegen und bei certbot.
	for i := range list {
		if j := slices.IndexFunc(list, func(o certificate) bool { return o.Thumbprint == list[i].Thumbprint && o.Renew != "" }); list[i].Renew == "" && j >= 0 {
			list[i].Renew, list[i].RenewNote = list[j].Renew, list[j].RenewNote
		}
	}
	return list
}

func addUse(list []certificate, text, where, use string) []certificate {
	own := parsePem(text, where, 1)
	if len(own) == 0 {
		return list
	}
	found := false
	for i := range list {
		if list[i].Thumbprint == own[0].Thumbprint {
			found = true
			if !slices.Contains(list[i].Uses, use) {
				list[i].Uses = append(list[i].Uses, use)
			}
		}
	}
	if !found {
		own[0].Uses = []string{use}
		list = append(list, own[0])
	}
	return list
}

// late: certbot und Caddy erneuern nach zwei Dritteln der Laufzeit. Ist nur noch ein Viertel übrig, hat es mehrfach nicht geklappt.
func late(c certificate) bool { return time.Until(c.To) < c.To.Sub(c.From)/4 }

func certbotLog() string {
	files, _ := filepath.Glob("/var/log/letsencrypt/letsencrypt.log*")
	slices.SortFunc(files, func(a, b string) int { return modified(b).Compare(modified(a)) })
	for _, f := range files[:min(len(files), 10)] {
		if text := sys.File(f); strings.Contains(text, "Failed to renew certificate") {
			return text
		}
	}
	return ""
}

func modified(path string) time.Time {
	info, err := os.Stat(path)
	if err != nil {
		return time.Time{}
	}
	return info.ModTime()
}

var certbotDetail = regexp.MustCompile(`(?m)^\s*(?:"detail": "|Detail: )(.+?)"?,?$`)

func certbotReason(log, name string) string {
	if !strings.Contains(log, "Failed to renew certificate "+name+" ") {
		return "Certbot hat es nicht rechtzeitig erneuert. Vermutlich läuft sein Zeitplan nicht."
	}
	detail := ""
	if all := certbotDetail.FindAllStringSubmatch(log, -1); len(all) > 0 {
		detail = all[len(all)-1][1]
	}
	switch low := strings.ToLower(detail + log[strings.LastIndex(log, "Failed to renew certificate "+name+" "):]); {
	case strings.Contains(low, "timeout during connect"), strings.Contains(low, "connection refused"):
		return "Certbot ist gescheitert: Port 80 ist von außen nicht erreichbar."
	case strings.Contains(low, "nxdomain"), strings.Contains(low, "no valid a records"):
		return "Certbot ist gescheitert: Der Name ist im DNS nicht zu finden."
	case strings.Contains(low, "too many"), strings.Contains(low, "ratelimited"):
		return "Certbot ist gescheitert: Zu viele Versuche in kurzer Zeit, die Ausgabestelle lehnt gerade ab."
	case strings.Contains(low, "invalid response"), strings.Contains(low, "unauthorized"):
		return "Certbot ist gescheitert: Unter dem Namen antwortet ein anderer Server oder der falsche Ordner."
	case strings.Contains(low, "could not bind"), strings.Contains(low, "address already in use"):
		return "Certbot ist gescheitert: Port 80 ist auf dem Gerät schon belegt."
	}
	if detail == "" {
		return "Certbot ist gescheitert. Den Grund nennt /var/log/letsencrypt/letsencrypt.log."
	}
	return "Certbot ist gescheitert: " + sys.Short(detail, 200)
}
