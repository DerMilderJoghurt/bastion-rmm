//go:build unix

package areas

import (
	"testing"
	"time"
)

func TestErneuerungVonCertbot(t *testing.T) {
	const log = `  Domain: shop.example
  Type:   connection
  Detail: 192.0.2.1: Fetching http://shop.example/.well-known/x: Timeout during connect (likely firewall problem)
Failed to renew certificate shop.example with error: Some challenges have failed.
`
	eq(t, certbotReason(log, "shop.example"), "Certbot ist gescheitert: Port 80 ist von außen nicht erreichbar.")
	eq(t, certbotReason(log, "anders.example"), "Certbot hat es nicht rechtzeitig erneuert. Vermutlich läuft sein Zeitplan nicht.")
	eq(t, certbotReason("Failed to renew certificate a with error: HTTPSConnectionPool", "a"), "Certbot ist gescheitert. Den Grund nennt /var/log/letsencrypt/letsencrypt.log.")
	now := time.Now()
	for days, want := range map[int]bool{60: false, 25: false, 20: true, -3: true} {
		eq(t, late(certificate{From: now.AddDate(0, 0, days-90), To: now.AddDate(0, 0, days)}), want)
	}
}

func TestWerDasZertifikatBenutzt(t *testing.T) {
	text := testPem(t)
	list := addUse(nil, text, "/etc/ssl/a.pem", "nginx: shop")
	list = addUse(list, text, "/etc/nginx/kopie.pem", "nginx: www")
	list = addUse(list, text, "/etc/nginx/kopie.pem", "nginx: www")
	list = addUse(list, "kaputt", "/x", "nichts")
	eq(t, len(list), 1)
	eq(t, list[0].Uses, []string{"nginx: shop", "nginx: www"})
	eq(t, list[0].Store, "/etc/ssl/a.pem")
}
