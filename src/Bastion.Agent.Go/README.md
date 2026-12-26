# Bastion-Agent in Go

Der kleine Agent für Systeme, auf denen kein .NET läuft: OPNsense, pfSense, OpenWrt, NAS, Alpine, Home Assistant OS (als App, siehe `homeassistant/`), Linux ohne systemd, 32 Bit, ARM und MIPS. Er spricht dasselbe Protokoll wie der .NET-Agent und hat dieselbe Versionsnummer. Unterschieden wird er an der Kennung mit `go-` davor, z. B. `go-freebsd-x64`.

## Aufbau

| Ort | Inhalt |
| --- | --- |
| Hauptpaket | Anmeldung, Verbindung, Verteilung der Aufträge, Inventar, Auslastung, Dienste, Shell, Dateien, eigene Updates, Installation, Firewall. Eine OPNsense ändert `manage.go` zusammen mit `opnsense.php`, das mit dem PHP der Firewall läuft |
| `feature/` | Anmeldung von Funktionen und die Schnittstelle zum Kern |
| `tool/` | Programme aufrufen, Dateien und Texte lesen (Nullzeichen raus, Längen begrenzt) |
| `logs/` | Log des Agents |
| weitere Ordner | Funktionen für einzelne Systeme, die sich selbst anmelden |

## Funktionen anmelden

Ein eigenes Paket meldet sich in seiner `init` an und wird in einer Datei `features_<system>.go` des Hauptpakets eingebunden (`import _ "bastion-agent/linux"`).

```go
func init() {
	feature.RegisterAction("docker.list", listAction)          // Auftrag des Servers (AgentActions)
	feature.RegisterChannel("tunnel", tunnel)                  // Kanal zum Browser (RemoteChannelKinds)
	feature.RegisterMessage("ConfigureChecks", configure)      // Methode aus IAgentHubClient
	feature.RegisterArea("sys.shares", shares)                 // Bereich des Inventars (SystemAreas)
	feature.RegisterSection(feature.Section{Field: "roles", Sum: "roles.list", Collect: roles}) // Feld von InventoryDto
	feature.RegisterHealth("firewall", firewall)               // Feld von AgentHealthDto
	feature.OnConnected(resend)                                // nach jedem Verbinden
	feature.OnStart(worker)                                    // einmal beim Start
}
```

Eine Anmeldung ersetzt eine gleichnamige Funktion des Kerns. `feature.Host` bietet Aufrufe am Server, den Datenordner und geprüfte Downloads. Welche Aufträge und Kanäle ein Agent kennt, meldet er im Inventar unter `small`.

## Bauen und ausprobieren

```sh
CGO_ENABLED=0 GOOS=freebsd GOARCH=amd64 go build -trimpath -ldflags "-s -w -X main.version=0.0.0 -X main.rid=go-freebsd-x64" -o bastion-agent .
BASTION_DATA_DIR=/tmp/agent ./bastion-agent inventory
```
