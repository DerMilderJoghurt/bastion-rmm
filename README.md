# Bastion RMM

Eigenes Remote Monitoring & Management: ein .NET-Agent für Windows, Linux und macOS und ein Server mit Weboberfläche, der als genau **zwei Docker-Container** läuft (PostgreSQL + Bastion-Server).

> Stand: Grundgerüst. Agents registrieren sich, halten eine dauerhafte Verbindung, senden Heartbeat und Basis-Inventar, und die Weboberfläche zeigt die Geräteliste mit Online-Status. Fernwartung, Skripte, Signatur und Updates folgen.

## Aufbau

```
src/
  Bastion.Shared/   Gemeinsame Verträge (DTOs, Hub-Schnittstellen, Pfade, Protokollversion)
  Bastion.Server/   ASP.NET Core: REST-API, SignalR-Hub für Agents, Weboberfläche (Razor Pages), EF Core + PostgreSQL
  Bastion.Agent/    Worker Service: läuft als Windows-Dienst, systemd-Dienst oder launchd-Daemon
tests/
  Bastion.Tests/    Unit-Tests
packaging/          Installationsskripte je Betriebssystem
```

### Wie der Agent mit dem Server spricht

1. **Registrierung** (einmalig): `POST /api/agent/register` mit dem Enrollment-Token. Der Server legt das Gerät an und gibt eine Agent-ID und ein zufälliges Agent-Geheimnis (256 Bit) zurück. Der Server speichert nur den SHA-256-Hash des Geheimnisses.
2. **Verbindung**: Der Agent baut eine **ausgehende** WebSocket-Verbindung (SignalR) zu `/hubs/agent` auf und meldet sich mit ID und Geheimnis in HTTP-Headern an. Es muss also nur der Server von außen erreichbar sein (Port 443), beim Kunden ist keine Portfreigabe nötig.
3. **Betrieb**: Heartbeat alle 30 Sekunden, Inventar beim Verbinden und alle 15 Minuten. Über dieselbe Verbindung kann der Server den Agent später direkt ansprechen (Skripte, Fernwartung).
4. Bricht die Verbindung ab, verbindet sich der Agent mit wachsendem Abstand und etwas Zufall neu. Kennt der Server den Agent nicht mehr (Gerät gelöscht), verwirft der Agent seine Zugangsdaten und registriert sich mit dem Enrollment-Token neu.

Ein Gerät gilt als **online**, wenn es eine offene Verbindung hat und der letzte Heartbeat höchstens 90 Sekunden alt ist.

## Server betreiben (Docker)

Voraussetzungen: Docker mit Compose, ein DNS-Name für den Server und ein TLS-Zertifikat (z. B. Let's Encrypt über certbot).

```bash
git clone https://github.com/DerMilderJoghurt/bastion-rmm.git
cd bastion-rmm
cp .env.example .env        # Passwörter und Enrollment-Token setzen
mkdir certs                 # fullchain.pem und privkey.pem hier ablegen
docker compose up -d
```

Danach ist die Weboberfläche unter `https://<dein-server>/` erreichbar. Anmeldung mit `BASTION_ADMIN_USER` / `BASTION_ADMIN_PASSWORD` aus der `.env`.

Die Datenbank-Migrationen laufen beim Start des Servers automatisch. Die Datenbank ist nicht nach außen freigegeben.

**Image aus der privaten Registry:** Das Image liegt privat unter `ghcr.io/dermilderjoghurt/bastion-rmm`. Auf dem Server einmalig anmelden, mit einem Personal Access Token (classic) mit dem Recht `read:packages`:

```bash
echo <TOKEN> | docker login ghcr.io -u DerMilderJoghurt --password-stdin
docker compose pull && docker compose up -d
```

**Ohne Zertifikat testen:** `cp docker-compose.override.example.yml docker-compose.override.yml`, dann läuft der Server nur per HTTP auf Port 8080. Agents müssen dafür mit `AllowInsecureHttp=true` gestartet werden. Nur für Tests.

### Konfiguration

| Variable | Bedeutung |
|---|---|
| `POSTGRES_PASSWORD` | Passwort der Datenbank |
| `BASTION_ADMIN_USER`, `BASTION_ADMIN_PASSWORD` | Anmeldung an der Weboberfläche (vorläufig ein Konto) |
| `BASTION_ENROLLMENT_TOKEN` | Token, mit dem sich neue Agents registrieren |
| `BASTION_HTTPS_PORT`, `BASTION_HTTP_PORT` | Ports auf dem Host (Standard 443 und 80) |
| `TZ` | Zeitzone für Anzeige und Logs |

## Agent installieren

Die Agent-Pakete baut GitHub Actions bei jedem Push (Reiter **Actions**, Artefakte `bastion-agent-<plattform>`). Jedes Paket enthält eine einzelne, eigenständige Programmdatei (keine .NET-Installation nötig) und die Installationsskripte.

| Plattform | Installation |
|---|---|
| Windows (x64, ARM64) | PowerShell als Administrator: `.\install.ps1 -ServerUrl https://rmm.example.de -EnrollmentToken <TOKEN>` |
| Linux (x64, ARM64) | `sudo ./install.sh https://rmm.example.de <TOKEN>` (systemd) |
| macOS (Intel, Apple Silicon) | `sudo ./install.sh https://rmm.example.de <TOKEN>` (launchd) |

Pfade:

| | Programm | Daten (config.json, state.json) |
|---|---|---|
| Windows | `C:\Program Files\BastionRMM` | `C:\ProgramData\BastionRMM` (nur SYSTEM/Administratoren) |
| Linux | `/opt/bastion-agent` | `/var/lib/bastion-agent` (nur root) |
| macOS | `/usr/local/bastion-agent` | `/Library/Application Support/BastionRMM` (nur root) |

Deinstallation jeweils mit `uninstall.ps1` / `uninstall.sh`.

## Entwicklung

Benötigt das .NET 10 SDK und eine PostgreSQL-Instanz.

```bash
# Datenbank für die Entwicklung
docker compose up -d db   # oder lokale PostgreSQL mit Benutzer/DB "bastion"

# Server
export Bastion__EnrollmentToken=dev-token Bastion__Admin__Password=dev
dotnet run --project src/Bastion.Server --urls http://localhost:5080

# Agent (zweites Terminal)
BASTION_DATA_DIR=/tmp/bastion-agent dotnet run --project src/Bastion.Agent -- \
  --Bastion:ServerUrl=http://localhost:5080 --Bastion:EnrollmentToken=dev-token --Bastion:AllowInsecureHttp=true

# Tests
dotnet test
```

Neue Datenbank-Migration:

```bash
dotnet tool restore
dotnet ef migrations add <Name> -p src/Bastion.Server -o Data/Migrations
```

## CI/CD

`.github/workflows/build.yml`:

- **Build und Test** bei jedem Push und Pull Request.
- **Server-Image** für `linux/amd64` und `linux/arm64`, Push nach `ghcr.io/dermilderjoghurt/bastion-rmm` (nicht bei Pull Requests). Tags: `latest` und `main` für den Hauptzweig, `1.2.3` und `1.2` für Git-Tags `v1.2.3`, außerdem der kurze Commit-Hash.
- **Agent-Pakete** für `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64` als Build-Artefakte.

Das Paket in ghcr.io ist privat, weil das Repository privat ist.

## Geplant

- Fernwartung (Desktop, Terminal, Dateien) über den Server als Relay, alles über Port 443, ohne MeshCentral
- Skripte ausführen, Aufgaben planen, Überwachung und Alarme
- Signierte Agent-Binaries (Windows: Azure Trusted Signing, macOS: Notarisierung) und signierte Updates/Skripte (Ed25519)
- Benutzerverwaltung mit gehashten Passwörtern und 2FA, Kunden/Standorte mit eigenen Enrollment-Tokens
- Automatische Agent-Updates
