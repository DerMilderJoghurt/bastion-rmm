# Bastion RMM

Eigenes Remote Monitoring & Management: ein Agent für Windows (.NET), Linux und macOS (Go), ein kleiner Agent für OPNsense, NAS, Router und Home Assistant und ein Server mit Weboberfläche, der als genau **zwei Docker-Container** läuft (PostgreSQL + Bastion-Server).

*Self-hosted remote monitoring and management: an agent for Windows (.NET), Linux and macOS (Go), a small agent for OPNsense, NAS, routers and Home Assistant and a server that runs as two Docker containers. The user interface is available in German and English. Release notes are available in [English](CHANGELOG.en.md).*

- Geräte, Kunden, Standorte und Inventar (Hardware, Software, Dienste, Netzwerk, Benutzerprofile, Serverrollen, Datensicherung und mehr) mit Suche über alles, Filtern in jeder Tabelle, Zuweisungen und eigenen Feldern
- Weltkarte und Topologie aus den Angaben der Agents, Aufträge für Offline-Geräte vormerken
- Fernwartung im Browser (Windows, Linux mit Desktop, Mac), auf Wunsch mit Abfrage beim Benutzer, Shell, Dateibrowser, Ereignisanzeige, Registrierung, SSH, RDP und VPN zu Geräten und ihrem Netz, Netzwerkscan
- Netzwerkgeräte ohne Agent wie Switches, NAS und Drucker über Ping, SNMP (auch mit eigenen MIBs), SSH und TR-064, überwacht von einem Gerät mit Agent
- MikroTik-Router und OPNsense-Firewalls ansehen, einstellen, sichern und aktualisieren, auch viele zugleich
- Überwachung mit Checks, Check-Paketen, Vorlagen und Alarmen, mit 26 Sensoren von Ping bis Serverhardware
- RustDesk als zweite Fernwartung, mit eigenem Server, wahlweise mit Abfrage beim Benutzer oder unbeaufsichtigt
- System- und Software-Updates, Dienste, Freigaben, Drucker, Energie, BitLocker, Hyper-V, Terminalserver
- Serverrollen mit Hinweisen in einfachen Worten: DHCP, DNS, Dateiserver mit DFS, Druckserver, WSUS, Zertifizierungsstelle, Failover-Cluster, Datenbanken, Exchange, Webserver und mehr
- VMware ESXi und vCenter samt Alarmen, ohne Agent auf dem Host
- Patchmanagement für Windows-Updates mit Richtlinien, Zeitplänen, Sperr-Regeln und Verlauf
- Programmpakete über WinGet, Homebrew, APT und DNF verteilen und aktuell halten, mit Kiosk zum Selbstinstallieren
- Eigene Pakete (MSI und EXE) hochladen, testen, freigeben und verteilen, gespeichert lokal, in S3 oder auf SMB, NFS, SFTP, FTPS und WebDAV
- Jobs nach Zeitplan oder von Hand: neu starten, Dienste steuern, Befehle ausführen, deinstallieren, wecken, Nachrichten schicken und mehr
- Schwachstellen (CVEs) erkennen und beheben, mit Prüfung am Gerät
- Benutzer, Rollen, Rechte je Kunde, Zwei-Faktor-Anmeldung und ein Protokoll über alles
- API mit Swagger für fast alles, was die Oberfläche kann
- MCP-Server für KI-Assistenten wie Claude, Änderungen erst als Plan (einzelne auf Wunsch auch ohne)
- Skriptbibliothek mit Eingaben, Rückgaben, Fassungen und Quellen auf GitHub, für Jobs, Checks und direkt am Gerät
- Workflows: Wenn etwas passiert, erledigt Bastion die nächsten Schritte
- Community: Skripte, Workflows, Vorlagen und mehr mit anderen teilen und übernehmen
- KI-Befehle: freigegebene Skripte, die ein KI-Assistent auf dem Gerät ausführt, wenn er sonst nicht weiterkommt

> **Stand:** Bastion ist jung und ändert sich schnell. Eigene Pakete gibt es bisher nur für Windows. Die Programme sind nicht mit einem Zertifikat von Microsoft oder Apple signiert, Windows und macOS warnen deshalb beim Installieren von Hand. Der Agent läuft mit vollen Rechten: Probiere ihn erst an Testgeräten aus.

## Schnellstart

Du brauchst einen Linux-Server mit Docker und Compose, etwa 10 GB freien Platz für den Bau und einen DNS-Namen.

```bash
git clone https://github.com/DerMilderJoghurt/bastion-rmm.git
cd bastion-rmm
cp .env.example .env             # Passwörter und Enrollment-Token ändern
mkdir -p certs                   # optional: eigenes Zertifikat, siehe HTTPS
docker compose up -d --build     # baut Server, Agents und Bastion Connect aus dem Quellcode
```

Danach `https://<dein-server>/` öffnen und mit dem Administrator aus der `.env` anmelden. Kunden und Standort anlegen, dann unter **Agent installieren** den Befehl für das erste Gerät kopieren. Mehr unter [Server betreiben](#server-betreiben-docker).

**Aktualisieren:** unter Einstellungen → „Wartung“ zuerst eine Sicherung erstellen und herunterladen, dann `git pull && docker compose up -d --build`. Mit dem fertigen Image von GitHub geht es auf Wunsch auch per Knopf, siehe [Wartung und Sicherung](#wartung-und-sicherung).

**Neue Agents** kommen ohne neues Image, siehe [Agent-Versionen](#agent-versionen).

## Aufbau

```
src/
  Bastion.Shared/   Gemeinsame Verträge (DTOs, Hub-Schnittstellen, Pfade, Protokollversion)
  Bastion.Server/   ASP.NET Core: REST-API, SignalR-Hub für Agents, Weboberfläche (Razor Pages), EF Core + PostgreSQL
  Bastion.Agent/    Agent für Windows in .NET, dazu der Bildschirmteil für Linux und macOS
  Bastion.Agent.Go/ Agent in Go: vollständig für Linux mit systemd und macOS (unix/), klein für OPNsense, pfSense, NAS, Router und Linux ohne systemd
  Bastion.Sensors.*/ Je Sensor ein eigenes Projekt, daraus entsteht ein signiertes Paket
tests/
  Bastion.Tests/    Unit-Tests
packaging/          Installationsskripte (unix/ für Linux und Mac gemeinsam) und Deinstallation je Betriebssystem
homeassistant/      App „Bastion Agent“ für Home Assistant OS, repository.yaml macht dieses Repository zur App-Quelle
```

### Wie der Agent mit dem Server spricht

1. **Registrierung** (einmalig): `POST /api/agent/register` mit dem Enrollment-Token. Der Server legt das Gerät an und gibt eine Agent-ID und ein zufälliges Agent-Geheimnis (256 Bit) zurück. Der Server speichert nur den SHA-256-Hash des Geheimnisses.
2. **Verbindung**: Der Agent baut eine **ausgehende** WebSocket-Verbindung (SignalR) zu `/hubs/agent` auf und meldet sich mit ID und Geheimnis in HTTP-Headern an. Es muss also nur der Server von außen erreichbar sein (Port 443), beim Kunden ist keine Portfreigabe nötig.
3. **Betrieb**: Heartbeat alle 30 Sekunden, Inventar beim Verbinden und einmal pro Stunde (ab Agent 0.72.0 einstellbar von 15 Minuten bis einmal am Tag, Einstellungen → „Inventar & Aufträge“). Über dieselbe Verbindung kann der Server den Agent später direkt ansprechen (Skripte, Fernwartung).
4. Bricht die Verbindung ab, verbindet sich der Agent mit wachsendem Abstand und etwas Zufall neu. Kennt der Server den Agent nicht mehr (Gerät gelöscht), verwirft der Agent seine Zugangsdaten und registriert sich mit dem Enrollment-Token neu.

### Bildschirm-Fernwartung

Auf der Geräteseite startet **Fernwartung** eine Sitzung im Browser (Bild, Maus, Tastatur, Strg+Alt+Entf). Alles läuft über denselben HTTPS-Port, ohne MeshCentral, WebRTC oder TURN:

1. Der Server legt eine Sitzung an und schickt dem Agent über den Hub den Auftrag.
2. Browser (`/relay/{id}/viewer`, Benutzer mit Recht „Bildschirm ansehen“, ohne „Gerät steuern“ filtert der Server alle Eingaben heraus) und Agent (`/relay/{id}/agent`, Agent-Zugangsdaten) bauen je einen WebSocket auf. Der Server reicht die Nachrichten nur durch.
3. Der Agent-Dienst startet einen **Sitzungs-Helfer** (dieselbe Programmdatei mit `remote-helper`). Unter Windows läuft er als SYSTEM in der aktiven Konsolensitzung, sieht damit auch Anmelde-, Sperr- und UAC-Bildschirm. Dienst und Helfer sprechen über eine lokale Named Pipe, die nur SYSTEM öffnen darf; der Dienst prüft zusätzlich die Prozess-ID.
4. Der Helfer nimmt den Bildschirm auf (GDI, alle Monitore, mit Mauszeiger), sendet nur geänderte 64×64-Kacheln als JPEG oder ein Videobild (H.264 über Media Foundation, VP9/AV1 über ffmpeg, Auswahl im Zahnrad-Menü) und wartet auf Bestätigungen des Browsers, damit sich bei langsamer Leitung nichts staut.
5. PowerShell 7 und ffmpeg (LGPL-Build) für Windows-Agents: Ab 0.80.0 laden die Agents beide direkt beim Herausgeber (Veröffentlichungen von `PowerShell/PowerShell` und `BtbN/FFmpeg-Builds` auf GitHub) und prüfen Prüfsumme und Signatur. Kommen sie dort nicht hin, springt der Server ein. Neue Versionen sucht, prüft und verteilt Bastion selbst (Einstellungen → „Agent-Version“ → „Zusatzprogramme“, Code: `Updates/ToolFetcher.cs`, `ToolReleases.cs`, `ToolUpdates.cs`). Die Fassung im Image unter `tools/` kommt aus der Dockerfile-Stufe `tools`; Version, Adresse und Prüfsumme stehen dort fest (`PWSH_VERSION`, `FFMPEG_RELEASE`, `FFMPEG_BUILD`).

Über das **Zahnrad** in der Kopfleiste: Übertragungsgröße (Original, bis 1080p/720p/540p), Qualität, Bildrate, Monitor, Ziel-Sitzung (Konsole oder angemeldete Remotedesktop-Sitzung), Originalgröße 1:1, Bildschirmauflösung am Gerät (wird beim Trennen zurückgestellt), Desktop entschlacken und Zwischenablage synchronisieren. Die Einstellungen merkt sich der Browser. Weitere Knöpfe: Tastenkombinationen (Strg+Alt+Entf, Win+R, Alt+Tab …), Text senden (in die Zwischenablage des Geräts oder layoutunabhängig eintippen), Gerät sperren und Vollbild. Strg+V fügt bei aktiver Synchronisierung die lokale Zwischenablage ein, Kopiertes auf dem Gerät landet in der lokalen Zwischenablage.

**Tastenkombinationen direkt drücken**: Mit dem Knopf „Tastenkombinationen an das Gerät schicken“ in der Leiste gehen Windows-Taste, Alt+Tab, Strg+W und Ähnliches an das Gerät, solange das Bild die Tastatur hat. Im Vollbild (Knopf in der Leiste, nicht F11) machen das Chrome und Edge selbst, dafür muss Bastion über HTTPS laufen. Im Fenster hilft Bastion Connect ab 1.4.0 auf dem eigenen Windows-PC: Es benennt nur diese Tasten um, während ein unsichtbares Kennzeichen im Fenstertitel steht, und zeichnet nichts auf (`src/Bastion.Connect/keys.go`). Es ist nicht signiert, ein Virenscanner kann bei Programmen mit Tastaturzugriff nachfragen. Strg+Alt+Entf und Windows+L gibt Windows nicht her, dafür gibt es das Menü.

**Linux** (ab Agent 0.61.0): Nur Geräte mit grafischer Oberfläche zeigen den Knopf „Fernwartung“.

- Unter **X11** geht alles, auch der Anmeldebildschirm.
- Unter **Wayland** kommt das Bild über PipeWire, bei GNOME direkt vom Desktop, sonst über die Bildschirmfreigabe des Systems (zum Beispiel KDE Plasma). Dort fragt der Desktop beim ersten Mal selbst nach. Anmelde- und Sperrbildschirm gibt Wayland nicht heraus. Beim Eintippen von Text fehlen Zeichen, die es auf der Tastatur des Geräts nicht gibt, über die Zwischenablage kommen sie an.
- Code: `src/Bastion.Agent/Remote/Linux`. Ab Agent 0.86.0 startet ihn der Agent in Go als eigenes Programm (`src/Bastion.Agent.Go/unix/screen`), nur Geräte mit Desktop laden es.

**Mac** (ab Agent 0.61.0): macOS verlangt einmalig zwei Freigaben, die nur jemand mit Administrator-Kennwort am Mac selbst geben kann. Unter Systemeinstellungen → „Datenschutz & Sicherheit“ braucht **„Bastion Fernwartung“** „Bildschirmaufnahme“ für das Bild und für Maus und Tastatur „Bedienungshilfen“. Ab macOS 27.3 heißt die zweite Freigabe „System- und App-Schutz außer Kraft setzen“: auf + klicken, „Bastion Fernwartung“ wählen (notfalls über ⌘⇧G im Ordner `/usr/local/bastion-agent`) und den ganzen Schutz außer Kraft setzen, nicht einzelne Apps auswählen. Fehlt eine Freigabe, steht die Anleitung in der Fernwartung, und das Bild erscheint danach von allein. Damit die Freigaben Updates überstehen, gehören sie einem kleinen Startprogramm (`src/Bastion.Connect/macos/remote`), das sich mit neuen Agents nicht ändert. Das Anmeldefenster des Macs lässt sich nicht übertragen, es muss jemand angemeldet sein. In der Leiste lässt sich einstellen, dass Strg wie ⌘ wirkt. Code: `src/Bastion.Agent/Remote/Mac`.

**Verschlüsselung, Eingabesperre, Aufnahme** (ab 0.113.0, Agent ab 0.107.0):

- Browser und Agent verschlüsseln Ende zu Ende, der Server reicht nur weiter. Ablauf und Grenzen stehen in [docs/FERNWARTUNG-VERSCHLUESSELUNG.md](docs/FERNWARTUNG-VERSCHLUESSELUNG.md).
- Die Eingabesperre gibt es für Windows und Linux, nicht für den Mac. Schweigt der Browser 20 Sekunden, endet sie von selbst.
- Bildschirmfoto und Aufnahme entstehen im Browser und werden nie auf dem Server gespeichert. Firefox kann nur WebM.

Zum Entwickeln zeigt `BASTION_REMOTE_TESTPATTERN=1` ein bewegtes Testbild.

### Hintergrundmodus

Ab Agent 0.74.0, nur Windows, Recht `remote.background`. Der Agent legt in der Konsolensitzung einen verborgenen Desktop an und startet dort Programme als SYSTEM (`Remote/Background/HiddenDesktop*.cs`). Weil Windows so einen Desktop nicht selbst zeichnet, holt der Agent jedes Fenster einzeln und setzt das Bild zusammen. Jedes Fenster hat dafür einen eigenen Thread (`WindowPainter.cs`), ein langsames Programm hält die anderen nicht auf. Wie oft ein Fenster neu gezeichnet wird, entscheidet `PaintPace.cs`: vorn so oft es das Gerät schafft, dahinter seltener. Eingaben schickt er als Fensternachrichten. Ohne Windows zeigt `TestDesktop.cs` ein Testbild, `BASTION_BACKGROUND_FAIL=<Grund>` die Fehleranzeige.

Die Werkzeuge stehen in `src/Bastion.Server/Background/tools.json`: Name, Adresse und Prüfsumme. Die Programme selbst liegen weder im Repository noch im Image, denn weitergeben darf Bastion sie nicht. Das Gerät lädt sie vom Hersteller, dafür braucht es ausgehend HTTPS zu `download.sysinternals.com` und `www.nirsoft.net`. Programme, die Kennwörter oder andere Zugangsdaten auslesen, gehören nicht in die Liste.

### Abfrage und Meldung beim Benutzer

Unter Einstellungen → „Fernwartung“ steht, was der Benutzer von einer Verbindung mitbekommt (ab Agent 0.61.0):

- **Zugriff**: „Unbeaufsichtigt“ (Standard) verbindet sofort. Bei „Mit Abfrage“ nimmt der Benutzer am Gerät an oder lehnt ab. Antwortet er nicht, wird nach der Wartezeit (Standard 30 Sekunden) abgelehnt oder verbunden. Ist niemand angemeldet, verbindet Bastion ohne Abfrage, das lässt sich abschalten.
- **Meldung**: Unten rechts, auf dem Mac oben rechts, steht, wer seit wann und wie lange verbunden ist, mit einem Knopf zum Beenden. Der Benutzer kann sie einklappen, abschalten lässt sie sich nur in Bastion.
- Regeln gibt es global, je Kunde, je Standort, je Gerät (Menü „…“) und über Zuweisungen. Die genauere gewinnt: Gerät, Zuweisung, Standort, Kunde, global.
- Das alles ist unabhängig von RustDesk. Mit „Zugriff wie bei der Fernwartung“ (Einstellungen → „RustDesk“) übernimmt RustDesk die Angaben von hier.

Der Server gibt nur die Regel vor, durchgesetzt wird sie vom Agent-Dienst: Vor der Zustimmung startet er keine Übertragung (`src/Bastion.Agent/Interface/RemoteVisitors.cs`). Ältere Agents können nicht fragen, mit „Mit Abfrage“ lehnt der Server die Verbindung zu ihnen deshalb ab. Jede Antwort steht im Activity Feed.

### Checks und Alarme

Ein Check gehört zu einem Gerät, einem Netzwerkgerät oder einem Check-Paket (`Checks/CheckService.cs`, im Agent `Sensors/CheckRunner.cs`). Pakete kommen über Zuweisungen auf die Geräte, „Wenn“, „Sonst wenn“ und „Sonst“ benutzen dieselben Bedingungen. Der Server schickt jedem Gerät die ganze Liste seiner Checks, der Agent merkt sie sich und misst selbstständig. Ohne Verbindung hebt er die Ergebnisse auf und reicht sie nach. Verspätete Ergebnisse stehen im Verlauf, öffnen aber keinen Alarm.

- **Takt**: von einer Minute bis zu 7 Tagen, zu bis zu 24 festen Uhrzeiten am Tag oder „Live“. Uhrzeiten gelten in der Zeitzone des Geräts, die Umstellung auf Sommerzeit rechnet der Server vor (`Bastion.Shared/Sensors/DailyClock.cs`). Live misst ständig, beim Ping etwa alle 5 Sekunden. Im Verlauf steht davon ein Ergebnis je Minute, einen Alarm gibt es erst nach drei schlechten Messungen in Folge.
- **Alarme**: Warnung und Kritisch öffnen einen Alarm, OK schließt ihn. Lässt sich nichts messen, zählt erst das zweite Mal. In Wartung öffnet sich keiner. Meldet sich ein überwachtes Gerät nicht mehr, öffnet „Letzter Kontakt“ einen Alarm (`Checks/ContactAlarms.cs`), bei Netzwerkgeräten nur ohne Ping-Check. Der Schalter dafür steht am Gerät auf der Karte „Überwachung“: bei Servern und Netzwerkgeräten an, bei Clients aus.
- **Bestätigt und zurückgestellt**: Solche Alarme zählen nirgends mehr, weder in Kacheln noch in Zahlen oder Punkten. Ist die Frist beim Zurückstellen vorbei und das Problem noch da, zählen sie wieder.
- **Was war kurz vorher?** (ab 0.114.0, `Checks/AlarmStory.cs`): Updates, Programme, Neustarts, Verbindung, Jobs, andere Alarme und Änderungen aus den 6 Stunden bis 7 Tagen vor dem Alarm. Jeder sieht nur Bereiche, für die er das Recht hat.
- **Lösungen** (ab 0.114.0, `Checks/AlarmSolutions.cs`): Beim Erledigen lässt sich notieren, was geholfen hat. Die Notiz steht beim nächsten gleichen Alarm: derselbe Check oder Job, oder ein Check mit gleichem Sensor und Namen auf einem anderen Gerät. Beim Alarm „Letzter Kontakt“ zählen nur die des Geräts selbst.
- **Papierkorb** (ab 0.79.0): Gelöschte Checks liegen ohne zeitliche Grenze im Papierkorb ihres Geräts, alle zusammen unter Einstellungen → „Sensoren & Checks“ (`Checks/CheckTrash.cs`). Sie messen nichts, bis jemand sie wiederherstellt. Ein Check aus einem Paket koppelt sich erst ab, wenn die Bearbeitung gespeichert ist.
- **Inbetriebnahme** (ab 0.80.0, `Customers/Commissioning.cs`): Ist ein Kunde oder Standort „In Einrichtung“, bekommen seine Geräte keine Checks, und offene Alarme schließen. Nach dem Scharfschalten beginnt jeder Check von vorn. Dafür gibt es ein eigenes Recht.
- **Ausnahmen**: Kunden, Standorte, Geräte, Zuweisungen und Tags nimmt man je Check-Paket aus oder für alle Pakete und Zuweisungen unter Zuweisungen → „Globale Ausnahmen“.
- **Sensoren** (ab 0.83.0): Ping, Leitungsqualität, Dienst und Port, Zertifikat, DNS und DHCP misst der Agent (`src/Bastion.Sensors.*`, bei Linux, Mac und kleinen Geräten `src/Bastion.Agent.Go/unix/checks`). Die übrigen wertet der Server aus dem aus, was er über das Gerät schon gelesen hat (`Checks/Server`), etwa Schnittstellen, Speicher, USV oder Firmware. „NTP-Synchronisation“ (`src/Bastion.Sensors.Ntp`) vergleicht die Uhr des Geräts mit einem Zeitserver und kommt einzeln über das Release `sensors`, ohne Update des Servers. Kann ein Gerät etwas nicht, zeigt der Check „Nicht verfügbar“ und öffnet keinen Alarm.
- **WatchGuard** (ab 0.109.0, `src/Bastion.Sensors.WatchGuard`): Auslastung, Durchsatz, Lizenz, Signaturen, Richtlinien, VPN-Tunnel, DHCP, PPPoE und FireCluster einer Firebox über SNMP. Ohne Netzwerkgerät stehen Adresse und Zugang im Check, dann liest das Gerät mit Agent die Firebox mit demselben Auftrag aus wie „Alle SNMP-Werte lesen“ (`Snmp/SnmpRemotes.cs`). Die Zugangsdaten sind verschlüsselt und an die Adresse gebunden.
- **Meldungen eines Geräts, SNMP-Traps** (ab 0.110.0, `Snmp/SnmpTraps.cs`): Empfängt das Gerät, das auch misst, an UDP-Port 162 (`FlowCollector.cs`, `unix/discovery/flow.go`), und nur von Adressen aus Checks, in denen es eingeschaltet ist. Der Server holt sie jede Minute ab und liest v1 und v2c. An Docker und Reverse Proxy ändert sich nichts.
- **Nach dem Gerätestart** (ab 0.97.2) warten die Checks eines Geräts, ab Werk 10 Minuten, denn viele Dienste brauchen länger zum Starten. Einzustellen unter Einstellungen → „Sensoren & Checks“ → „Ausführung“, „Sofort“ schaltet es ab. Solange hält der Server die Checks zurück (`Checks/StartDelay.cs`), der Agent muss davon nichts wissen. Von Hand laufen sie jederzeit, einen Alarm gibt es dabei nicht. Für Netzwerkgeräte ohne Agent gilt die Wartezeit nicht.
- **Abhängigkeiten** (`Topology/Dependencies.cs`): Fällt ein Router oder Switch aus, öffnet nur er einen Alarm. Woran ein Gerät hängt, erkennt Bastion am Gateway und an den Anschlüssen der Switches, von Hand lässt es sich am Gerät ändern. Antwortet hinter dem Gerät noch jemand, gilt es nicht als ausgefallen.
- **Wartungen** (`Customers/MaintenanceService.cs`, Seite „Wartungen“): einmalig, täglich, wöchentlich, monatlich oder Hot Standby, für einen Kunden, einen Standort oder bestimmte Geräte. Das Ende steht am Wartungsmodus selbst, er endet also auch, wenn Bastion gerade nicht läuft. Auf Wunsch pausieren dabei auch die Checks. Wiederkehrende Fenster nach Regeln gibt es als Aktion „Wartung“ in Zuweisungen.
- **Vorlagen** für Check-Pakete, Zuweisungen und KI-Befehle stehen unter „Vorlagen“ (`Templates/`). Auch die mitgelieferten lassen sich ändern, löschen und zurücksetzen. Sie stehen im Programm, in der Datenbank liegt nur, was geändert oder gelöscht ist. Was daraus entstanden ist, hängt nicht mehr an der Vorlage.
- **Aufbewahrung**: Messwerte 90 Tage (Einstellungen → „Daten & Aufbewahrung“).

**Sensoren** sind Pakete aus `sensor.json` (Felder, Messwerte, Grenzwerte, Übersetzungen) und einer DLL (`src/Bastion.Sensors.*`). Ein Gerät lädt nur, wofür es einen Check gibt, und prüft die Signatur. Neue Fassungen legt `.github/workflows/sensor-release.yml` in das Release `sensors`, mit demselben Schlüssel wie beim Agent. Selbst bauen geht mit `scripts/build-sensor-package.sh` und `scripts/sign-sensor-package.sh`. Ab 0.78.0 verteilen sie sich ab Werk von selbst. Suchabstand, Freigabe an Testgeräte und Reihenfolge je Zuweisung stehen unter Einstellungen → „Sensoren & Checks“ und gehen wie bei den Agents, aber getrennt davon (`Sensors/SensorUpdates.cs`, `Sensors/SensorSchedule.cs`). Dort legst du auch eigene Standardwerte fest, mit denen neue Checks beginnen.

Einen Sensor mit `"server": true` und eigener DLL führt der Server selbst aus (ab 0.110.0, `Sensors/ServerSensors.cs`, Vertrag `ISnmpSensor` in `Bastion.Shared/Sensors`). Bastion liest das Gerät über SNMP und merkt sich den Stand, das Paket wertet nur aus. Neue Werte und Grenzwerte kommen so als Update des Sensors, ohne neuen Server und ohne Neustart. Angenommen wird nur, was mit dem Schlüssel des Herausgebers signiert ist, und gemessen wird damit erst, wenn die Fassung freigegeben ist, je nach Einstellung von Hand oder von selbst. Lässt sich eine Fassung nicht laden, gilt die davor weiter. Seine Datei im Release heißt `bastion-server-sensor-…`, ältere Server übersehen sie.

Agents ohne .NET (Linux, macOS, FreeBSD, NAS) bringen alle Sensoren schon mit. Ab Agent 0.91.0 laden sie neue Sensoren und neuere Fassungen einzeln nach, ohne Agent-Update: ein kleines Programm von etwa 8 MB, das neben dem Agent läuft und nach zwei Minuten ohne Messung endet (`src/Bastion.Agent.Go/sensor`, `unix/checks/programs.go`). Die Prüfsummen stehen im signierten Sensor, die Programme selbst liegen daneben im Release `sensors`. Bastion holt eines erst, wenn ein Gerät es braucht, und hebt es im Datenverzeichnis unter `sensor-programs` auf (`Sensors/SensorPrograms.cs`). Einzustellen ist nichts. Fehlen Platz oder Arbeitsspeicher oder verbietet das Gerät eigene Programme, misst der Agent mit seiner eingebauten Fassung weiter. Gibt es die nicht, zeigt der Check „Nicht verfügbar“. Den Grund nennt Einstellungen → „Sensoren & Checks“ → „Geräte“. Selbst bauen geht mit `scripts/build-sensor-programs.sh`, dessen Ordner bekommt `build-sensor-package.sh` als dritte Angabe. Ändert sich ein Sensor, gehört die neue Fassung auch in `builtInVersion` in `unix/checks/sensors.go`.

Was unter „Neuer Check“ → „Vorschau“ steht, kommt aus `Sensors/plans.json`. Dieselbe Action legt die Liste signiert ins Release `sensors`, sobald ihre `version` steigt, von Hand geht es mit `scripts/sign-sensor-plans.sh`. Bastion holt sie sich mit den Sensoren. Bekommt ein Sensor sein Paket, gehört er dort heraus.

#### Serverhardware über die Fernwartungskarte (ab 0.86.0)

Der Sensor „Serverhardware“ fragt iLO, iDRAC, iRMC, XClarity, IMM und andere Karten nach Netzteilen, Lüftern, Temperaturen, Laufwerken, RAID, Arbeitsspeicher, Prozessoren und dem Hardwareprotokoll (`src/Bastion.Sensors.Hardware`, in Go `src/Bastion.Agent.Go/unix/bmc`). Er liest nur. Messen muss ein Gerät, das die Karte im Netz erreicht, der Server selbst braucht dafür keinen Agent. Agents unter Linux, macOS, FreeBSD und auf dem NAS brauchen dafür die Version 0.90.0.

| Weg | Wofür | Auf der Karte nötig |
| --- | --- | --- |
| Redfish (HTTPS) | iLO 4 ab 2.30, iLO 5 bis 7, iDRAC 7 bis 10, iRMC S4 bis S6, XClarity, Supermicro ab X10, OpenBMC | ein Benutzer mit Leserecht |
| RIBCL (HTTPS) | iLO 2 bis 4 | ein Benutzer |
| IPMI 2.0 (UDP 623) | fast alle Karten seit 2004 | „IPMI über LAN“ einschalten, Benutzer mit dem Recht „User“, Cipher Suite 3 oder 17 |
| SNMP v1, v2c und v3 (UDP 161) | HPE, Dell, Fujitsu, Lenovo, IBM und Supermicro | SNMP einschalten, Community oder Benutzer |

„Automatisch“ probiert sie in dieser Reihenfolge und nimmt den ersten Weg, auf dem die Karte antwortet. Die Kennwörter speichert Bastion verschlüsselt und zeigt sie nicht wieder an. Sie gelten nur für die eingetragene Adresse (`Checks/CheckSecrets.cs`). Im Klartext bekommt sie nur das Gerät, das misst. Es legt sie mit seinen Checks ab, nimm deshalb einen eigenen Benutzer, der nur lesen darf.

Das Check-Ergebnis führt jedes Bauteil und jeden Messwert einzeln auf (ab 0.92.0). Ein Sensor schreibt dafür eine Liste in seine Einzelheiten, der Aufbau steht in `Checks/CheckParts.cs`. Mit `usesLimits` im Manifest bekommt er die Grenzwerte des Checks mit und kann sie in der Meldung nennen, bewertet wird weiter im Agent.

Bei Redfish und RIBCL merkt sich Bastion beim ersten Mal das Zertifikat der Karte (ab 0.92.0, `Checks/CardCertificate.cs`). Zeigt sie später ein anderes, meldet sich der Agent nicht mehr an, es gibt sofort einen Alarm, und in der Einzelansicht des Checks lässt sich das neue bestätigen. Steht im Check ein Fingerabdruck, gilt nur der.

Ist die Karte selbst als Netzwerkgerät angelegt, kann die Adresse im Check leer bleiben, dann ist dieses Gerät gemeint. So reicht ein Check-Paket für viele Karten mit demselben Benutzer. Das Kennwort geht dann an jedes Netzwerkgerät, für das das Paket gilt.

Was die Hersteller über SNMP melden, steht in `snmp.json`. Geprüft ist alles an nachgestellten Karten (`tests/hardware`), noch nicht an echten.

### Benachrichtigungen

Einstellungen → Benachrichtigungen (`/settings/notifications`, `Notifications/`, Regeln ab 0.112.0). Alle zehn Sekunden vergleicht `NotifyWatch` offene Alarme und Ereignisse mit den Regeln und schreibt daraus Nachrichten, die Tabelle `notify_deliveries` ist zugleich Warteschlange und Verlauf (90 Tage).

- **Kanäle:** SMTP, Microsoft 365, Telegram, Apprise und Webhook. Jeder lässt sich testen, Kennwörter und Tokens liegen verschlüsselt in der Datenbank.
  - Microsoft 365 verbindest du per Anmeldung eines Globalen Administrators (`Microsoft365/MicrosoftSetup.cs`, Anmeldung mit Code über „Microsoft Graph Command Line Tools“). Bastion legt die App selbst an und meldet sich mit einem eigenen Zertifikat an. Sperrt der bedingte Zugriff die Anmeldung mit Code, bleibt der Weg von Hand.
  - Von Hand braucht Microsoft 365 eine App-Registrierung in Entra mit der Anwendungsberechtigung `Mail.Send`, der Zustimmung des Administrators und einem geheimen Clientschlüssel. Schränke die App in Exchange Online auf das Postfach ein, sonst darf sie im Namen aller Postfächer senden.
  - Apprise braucht einen eigenen Apprise-API-Server, Bastion bringt keinen mit.
- **Regeln** gelten von oben nach unten. „Senden“ hält nichts auf, „Nichts senden“ nimmt die Meldung allen Regeln darunter weg. Eine neue Regel meldet nichts, was schon vorher offen war.
- **System:** Linux mit grafischer Oberfläche ist ein Linux-Client, ohne ein Linux-Server. Ein von Hand gesetzter Gerätetyp geht vor.
- **Folgen:** Liegt ein Ausfall an einem übergeordneten Gerät oder am Standort, kommt dafür eine Meldung statt vieler.
- **Fehler:** Klappt der Versand nicht, versucht Bastion es mit wachsendem Abstand noch einmal, ab dem zweiten Mal über den Ersatzkanal.

### Microsoft 365 je Kunde

`Microsoft365/`, beim Kunden im Reiter „Microsoft 365“ und für alle zusammen in der Seitenleiste. Ein Kunde kann mehrere haben.

- **Verbinden:** Ein Globaler Administrator des Kunden meldet sich einmal mit einem Code an. Bastion legt in dessen Entra die App „Bastion RMM“ mit eigenem Zertifikat an und vergisst die Anmeldung des Administrators. Sperrt eine Richtlinie die Anmeldung mit Code, geht es von Hand mit eigener App-Registrierung.
- **Lesen:** Die Liste der Rechte steht in `M365Reader.Permissions`. Inhalte von E-Mails und Dateien gehören nicht dazu. Für Weiterleitungen am Postfach bekommt die App auf Wunsch die Rolle „Globaler Leser“, denn Microsoft Graph nennt sie nicht. Neue Rechte kommen bei Microsoft erst nach und nach an. Bastion wartet darauf kurz, liest in der ersten Stunde alle fünf Minuten nach und nennt solange, welches Recht noch fehlt.
- **Verwalten:** Ab Werk aus, je Microsoft 365 beim Verbinden einschaltbar. Die App bekommt dann mehr Rechte und die Rollen „Benutzeradministrator“ und „Exchange-Administrator“. Wer in Bastion was ändern darf, legen die Rechte `m365.*` fest, jede Änderung steht im Verlauf und im Activity Feed. Konten mit Admin-Rolle, dynamische Gruppen und Gruppen, denen man Rollen zuweisen kann, ändert Bastion nie.
- **Konten aus dem Active Directory:** Kennwort, Sperre und „Mitarbeiter geht“ laufen zusätzlich über den Domänencontroller, wenn dort ein Agent online ist. Sonst hebt der nächste Abgleich die Sperre in der Cloud wieder auf.
- **Postfächer:** Weiterleitung, Zugriff und Umwandeln gehen nur über die Schnittstelle, die auch die PowerShell von Exchange benutzt. Microsoft beschreibt sie nicht, sie kann sich also ändern.
- **Nachverfolgung:** Nach dem Verbinden dauert es einige Stunden, bis Microsoft sie freigibt. Bastion speichert die Ergebnisse nicht und lässt den Betreff weg.
- **BitLocker-Schlüssel aus Entra:** Eigener Haken beim Verbinden. Zu sehen nur am Gerät, nie über API oder MCP, jeder Abruf wird mitgeschrieben.
- **Zusatzlizenzen:** Mehrfaktor je Benutzer, letzte Anmeldung, verdächtige Anmeldungen, der Alarm zum Notfall-Admin und Regeln für den Zugriff brauchen Entra ID P1 oder P2, Richtlinien und Befehle für Geräte brauchen Intune. Fehlt etwas, steht das im Bereich, der Rest wird trotzdem gelesen.
- **Checks:** Die Sensoren (`Checks/Server/sensors/m365-*.json`) werten den zuletzt gelesenen Stand aus. Beim Verbinden entstehen die üblichen von selbst, „Sollzustand eingehalten“, „Postfächer ohne Backup“ und „Störung bei Microsoft“ fügst du bei Bedarf hinzu. Alarme können Workflows starten.
- **Trennen:** Bastion löscht seine Daten. Die App im Entra des Kunden löscht man dort von Hand.

### RustDesk

Zusätzlich zur eigenen Fernwartung installiert Bastion auf Wunsch [RustDesk](https://rustdesk.com), zum Beispiel für Macs und Linux-Desktops oder als Ersatzweg. Nach der Installation ist es aus. Ein Klick auf „RustDesk“ neben „Fernwartung“ öffnet RustDesk auf dem eigenen PC mit ausgefüllter ID, Server und, falls nötig, Passwort. Auf dem eigenen PC muss RustDesk installiert sein, Einstellungen braucht es dort keine.

**Eigener Server** (empfohlen):

1. DNS-Name anlegen, zum Beispiel `rustdesk.example.com`, der auf deine öffentliche Adresse zeigt.
2. In der Firewall TCP 21115 bis 21117 und UDP 21116 an den Docker-Host weiterleiten. Über einen Reverse Proxy wie Caddy geht das nicht, RustDesk spricht kein HTTP. Aus dem eigenen Netz muss der Name ebenfalls erreichbar sein (NAT-Reflection oder ein interner DNS-Eintrag).
3. `cd rustdesk && RUSTDESK_HOST=rustdesk.example.com docker compose up -d`
4. Schlüssel anzeigen: `docker compose logs hbbs | grep "Key:"`
5. In Bastion unter Einstellungen → „RustDesk“ Adresse und Schlüssel eintragen und einschalten. Das installiert noch nichts.
6. RustDesk am Gerät über „…“ → „RustDesk installieren“ einrichten, für mehrere Geräte in der Geräteliste markieren und „Ausführen“ wählen. Offline-Geräte folgen beim nächsten Verbinden.

Klappt keine direkte Verbindung, läuft das Bild über den eigenen Server und belegt dort Up- und Download. Der **offizielle Server** ist nur zum Ausprobieren gedacht: Man muss sich im RustDesk auf dem eigenen PC anmelden, und der Hersteller rät für die Arbeit davon ab.

- **Zugriff**: „Mit Abfrage“ (Standard) verlangt, dass jemand am Gerät zustimmt. „Unbeaufsichtigt“ benutzt ein zufälliges Passwort je Gerät. Beides gibt es global, je Kunde (getrennt für Workstations und Server) und je Gerät im Menü „…“.
- **Schon vorhandenes RustDesk** ändert Bastion nicht. Am Gerät oder für mehrere auf einmal wählt man „Übernehmen“, „Vorhandenes nutzen“ oder „So lassen“.
- **Installieren, konfigurieren und deinstallieren** sind am Gerät drei unabhängige Einträge im Menü „…“. Den Zugriff kann man also schon vor der Installation festlegen. „Aus“ am Gerät sperrt nur die Verbindung über Bastion, RustDesk bleibt installiert.
- **Deinstallieren** geht an derselben Stelle wie das Installieren, nach einer Rückfrage auch bei einem RustDesk, das nicht von Bastion ist.
- **Updates**: Der Server sucht alle 6 Stunden auf `api.github.com` nach neuen stabilen Versionen und verteilt sie 3 Tage nach Erscheinen. Wartezeit, Abschalten, „Jetzt suchen“ und „Jetzt verteilen“ stehen unter Einstellungen → „RustDesk“. Ein Update wartet, solange jemand verbunden ist, und braucht am Gerät Agent 0.60.0. Betroffen ist nur, was Bastion installiert hat.
- **Offline**: Der Knopf „RustDesk“ bleibt aktiv, auch wenn der Agent nicht verbunden ist. So kommst du auf ein Gerät, dessen Agent nicht läuft.
- **Alle IDs und Passwörter** stehen unter Inventar → „RustDesk“. Jedes Anzeigen und Kopieren eines Passworts kommt in den Activity Feed. Von einem vorhandenen RustDesk kennt Bastion nur das Passwort, das jemand eingetragen hat.
- **Abschalten** global oder beim Kunden oder das Entfernen des Agents deinstalliert RustDesk nur, wenn Bastion es installiert hat. Nach dem Wiedereinschalten kommt es nicht von allein zurück. Bei einem übernommenen kommen die alten Einstellungen zurück und das Passwort von Bastion wird ungültig. Das alte Passwort lässt sich nicht wiederherstellen.
- **Rechte**: `rustdesk.connect` zum Verbinden, `rustdesk.manage.install`, `rustdesk.manage.access` und `rustdesk.manage.adopt` für die Einstellung am Gerät, `rustdesk.passwords` für die Übersicht der Passwörter. Jede geöffnete Verbindung steht im Activity Feed. Wer sich unbeaufsichtigt verbinden darf, bekommt dabei das Passwort des Geräts und könnte es sich merken. Nach einem Personalwechsel deshalb „Neues Passwort erzeugen“.
- **Mac**: Bildschirmaufnahme und Bedienungshilfen muss jemand am Mac einmal selbst für RustDesk erlauben, das gibt macOS so vor.
- **Linux**: nur mit grafischer Oberfläche und apt, dnf, yum oder zypper. Unter Wayland kann das System zusätzlich nach der Bildschirmfreigabe fragen.

Die Agents laden RustDesk direkt aus den Releases des Herstellers und vergleichen die Prüfsumme mit der Vorgabe des Servers. Der bekommt sie für neue Versionen von GitHub, für die mitgelieferte steht sie in `RustDesk/RustDeskPackages.cs`. Der Ablauf am Gerät steht in `src/Bastion.Agent/RustDesk`, die Passwörter verschlüsselt der Server wie bei [BitLocker](#bitlocker).

### Remote-Shell, Dateibrowser, Ereignisanzeige und Registrierung

Alles öffnet sich von der Geräteseite (Menü „Werkzeuge“ bzw. „Dateien“) in einem eigenen Fenster. Für Fernwartung, Shells, Dateien, Ereignisanzeige, Registrierungs-Editor, Autostart, Netzwerkscan und „URL im Agentennetz“ stellt jeder Benutzer unter „Mein Konto“ ein, ob sie in einem Fenster, einem Tab oder als Overlay auf der Seite aufgehen (`wwwroot/js/overlay.js`). Shell und Dateibrowser laufen über dasselbe Relay wie die Fernwartung, der Agent-Dienst bedient sie selbst. Die Shell ist ein echtes Terminal: unter Windows eine Pseudo-Konsole (ConPTY, ab Windows 10 1809 / Server 2019), unter Linux/macOS über das Werkzeug `script`, im Browser xterm.js (MIT-Lizenz, liegt unter `wwwroot/lib/xterm`). Unter Windows läuft sie als SYSTEM oder, über das Zahnrad, als angemeldeter Benutzer einer Sitzung. Der Server prüft beim Dateibrowser jede Anfrage: ohne „Dateien bearbeiten“ gehen nur Auflisten und Herunterladen durch, schreibende Aktionen und Downloads landen im Protokoll. Ereignisanzeige und Registrierungs-Editor (nur Windows) holen ihre Daten über `RunAction`; Änderungen an der Registrierung brauchen ein eigenes Recht und werden protokolliert. `HKEY_CURRENT_USER` zeigt den ausgewählten Benutzer (ab Agent 0.68.0); ist er nicht angemeldet, hängt der Agent dessen `NTUSER.DAT` nur für den einzelnen Zugriff ein (`Actions/UserHives.cs`). Der Dateibrowser kopiert, verschiebt und packt direkt auf dem Gerät (Rechtsklick-Menü, Mehrfachauswahl, Eigenschaften).

Er beginnt mit einer Übersicht der Laufwerke. Ab Agent 0.66.0 gibt es dazu:

- **Speicheranalyse** (`Channels/SpaceAnalysis.cs`): Der Agent geht den Ordner einmal durch und merkt sich die Größen, solange der Dateibrowser offen ist. Verknüpfungen und andere eingehängte Dateisysteme zählt er nicht mit.
- **Dateisuche** (`Channels/FileSearcher.cs`): auf NTFS liest der Agent das Verzeichnis des Laufwerks direkt (`Platform/NtfsNames.cs`), sonst geht er die Ordner durch. Einen dauerhaften Index gibt es nicht. Beide Aktionen lesen nur, die Suche steht im Protokoll.
- **Aufräumen** (`Channels/DiskCleanup.cs`): löscht an festen Orten temporäre Dateien, Papierkörbe und Reste von Updates. Der Server nennt nur die Art, nie einen Pfad, und braucht dafür das Recht „Dateien bearbeiten“.
- **Übertragungen** (ab Agent 0.84.0, `Channels/FolderUpload.cs`, `wwwroot/js/file-transfer.js`): Dateien und ganze Ordner laufen nacheinander und lassen sich abbrechen. Der Agent schreibt erst neben die vorhandene Datei und tauscht am Ende. Durch Verknüpfungen auf andere Orte lädt er nichts hoch.

### Firewall

Der Reiter „Firewall“ zeigt Zustand und Regeln (ab Agent 0.66.0): unter Windows je Profil, unter Linux mit ufw oder firewalld, auf dem Mac die Programm-Firewall. Der Stand kommt mit jeder Inventarisierung und bleibt sichtbar, wenn das Gerät offline ist. Ansehen und Ändern sind eigene Rechte, jede Änderung steht im Protokoll. Nach einer Änderung baut der Agent eine neue Verbindung zum Server auf. Gelingt das nicht, nimmt er die Änderung zurück (`Actions/FirewallActions.cs`). Was eine Gruppenrichtlinie oder MDM vorgibt, lässt sich nur ansehen.

### Autostart, Änderungen und Speedtest

- **Autostart und geplante Aufgaben** (Menü „Werkzeuge“, ab Agent 0.71.0): Programme, die mit dem System oder bei der Anmeldung starten, und geplante Aufgaben. Unter Windows Registrierung, Autostart-Ordner und Aufgabenplanung, unter Linux systemd-Timer, cron und der Autostart der Oberfläche, auf dem Mac LaunchAgents und LaunchDaemons (`Actions/Autostart`). Der Stand kommt mit jeder Inventarisierung. Ausschalten lässt sich immer rückgängig machen: Windows merkt sich den Zustand wie im Task-Manager, eine Cron-Zeile wird mit der Markierung `#bastion-aus#` auskommentiert.
  - Ab Agent 0.72.0 lassen sich Einträge löschen und Aufgaben anlegen und bearbeiten: in der Aufgabenplanung, als Timer von systemd (ohne systemd in cron) oder als LaunchDaemon (`Contracts/TaskPlan.cs`).
  - Ansehen, Schalten, Starten, Bearbeiten und Löschen sind eigene Rechte. Eine Aufgabe kann jeden Befehl als SYSTEM oder root ausführen, das Recht zum Bearbeiten gehört also nur in vertraute Hände.
- **Änderungen**: Bastion vergleicht jedes neue Inventar mit dem vorigen und hält fest, was sich an Software, Hardware, Benutzern, IP-Adressen und Betriebssystem geändert hat (`Agents/DeviceChanges.cs`). Die Zeit ist die des Inventars, nicht die der Änderung. Einträge bleiben ein Jahr. Software und Benutzer sieht nur, wer auch die Reiter dazu sehen darf.
- **Lücken im Inventar**: Kurz nach dem Start und beim Herunterfahren antwortet manches am Gerät nicht. Ab Agent 0.80.1 meldet der Agent solche Bereiche als unvollständig (`Platform/Gaps.cs`) und fragt nach zehn Minuten noch einmal. Der Server behält so lange, was er schon weiß (`Agents/InventoryGaps.cs`).
- **Speedtest** (Menü „Werkzeuge“, ab Agent 0.72.0): startet nur per Klick und läuft etwa 10 Sekunden je Richtung. „Mehrfach“ misst mit vier Verbindungen, was die Leitung insgesamt schafft, „Einzeln“ mit einer.
  - Voreingestellt ist [Measurement Lab](https://www.measurementlab.net/) (M-Lab): Das Gerät misst direkt bis zum nächsten öffentlichen Messserver, höchstens 10-mal in 24 Stunden. Der Bastion-Server ist daran nicht beteiligt.
  - **Datenschutz bei M-Lab**: Das Gerät schickt beim Test nur Zufallsdaten und den Programmnamen mit der Agent-Version. M-Lab speichert und veröffentlicht jede Messung samt öffentlicher IP-Adresse und Uhrzeit ([Datenschutz](https://www.measurementlab.net/privacy/), [Nutzungsbedingungen](https://www.measurementlab.net/aup/)). Bastion speichert das Ergebnis ein Jahr lang. Hol dir bei Geräten von Kunden vorher deren Einverständnis. Für den gewerblichen Einsatz verlangt M-Lab eine Absprache.
  - Mit dem **eigenen Bastion-Server** bleibt alles bei dir, gemessen wird aber nur die Strecke bis dorthin. Es misst immer nur ein Gerät zugleich. Ein Reverse Proxy darf große Anfragen an `/api/agent/speedtest` nicht begrenzen oder zwischenspeichern, Caddy braucht dafür keine Einstellung.

### Update-Quellen

Neben Windows Update, apt, dnf, zypper, pacman, winget und Homebrew kennt der Reiter „Updates“ (ab Agent 0.67.0) Snap, Flatpak, Microsoft AutoUpdate und Office. Updates des Betriebssystems („Windows“, „macOS“ oder „System“) und Updates für „Programme“ stehen ab 0.87.0 getrennt, jeweils mit eigener Auswahl und eigenem „Alle installieren“. Treiber und Defender-Signaturen gehören zu Windows. Unter „Weitere Quellen“ steht, was nur angezeigt oder einzeln per Klick ausgelöst wird (`Actions/ExtraUpdates.cs`). „Fehlgeschlagen“ zeigt 90 Tage lang, was seither nicht geklappt hat (`FailedUpdates.cs`).

Mehrere Einträge laufen nacheinander, die Ausgabe erscheint sofort (`UpdateRuns.cs`). Ist das Programm geöffnet, kann der Agent es ab 0.75.0 beenden, aktualisieren und beim selben Benutzer wieder starten (`AppRestart.cs`). Beendet wird nur, was im Ordner dieses Programms liegt, und erzwungen nur auf Wunsch. Das BIOS lässt sich nur einzeln aktualisieren.

- **Größe von Windows-Updates**: Windows Update nennt nur eine Obergrenze (`MaxDownloadSize`), geladen wird, was dem Gerät fehlt. Bastion zeigt sie mit „max.“ und lässt unbrauchbare Angaben weg, zum Beispiel über 90 GB bei kumulativen Updates (`Updates/UpdateSizes.cs`).
- **Office**: Der Server ruft zweimal am Tag die neuesten Versionen je Kanal von `clients.config.office.net` ab und schickt dabei nichts über die Geräte mit (`Updates/OfficeVersions.cs`). Ohne diese Verbindung gilt kein Office als veraltet.
- **Ende der Unterstützung**: Die Daten stehen fest in `Updates/OsSupport.cs` und werden mit neuen Versionen gepflegt.
- **BIOS und Treiber**: Bastion liefert kein Herstellerwerkzeug mit. Dell Command | Update und HP Image Assistant lädt winget nach einem Klick auf „Einrichten“ direkt vom Hersteller, dessen Nutzungsbedingungen gelten. Für Lenovo lädt der Agent das freie Modul [LSUClient](https://github.com/jantari/LSUClient) (MIT) in einer festen, per Prüfsumme geprüften Fassung.
- **Docker**: Der Agent vergleicht nur die Prüfsumme des Tags an der Registry und lädt kein Image. Private Registrys mit Anmeldung prüft er nicht.
- **Mac**: Apps ohne Homebrew vergleicht der Agent mit dem Katalog auf `formulae.brew.sh`, Apps mit eigenem Updater (Sparkle) über deren Update-Liste, nur per https und nie ins interne Netz.

### Patchmanagement

Für Windows-Updates ab 0.98.0 mit Agent ab 0.94.0, für Programmpakete siehe unten. `Patching/PatchRules.cs` rechnet (Schweregrad, Freigabe, Termin, Neustart), `Patching/PatchService.cs` setzt es alle 20 Sekunden um.

- **Automatische Updates**: Gilt für ein Gerät eine aktive Richtlinie, setzt der Agent `NoAutoUpdate = 1` unter `HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU` und merkt sich den alten Wert (`Actions/WindowsAutomatic.cs`). Alle fünf Minuten sieht er nach und setzt ihn wieder, wenn ihn etwas geändert hat, auch ohne Verbindung (`Actions/AutomaticKeeper.cs`, ab Agent 0.94.1). Pausiert die Richtlinie („Windows-Updates pausieren“, auf Wunsch mit Ende), bleibt der Wert gesetzt, dann installiert niemand von selbst. Ohne aktive Richtlinie, mit „Windows macht es selbst“, wenn eine Richtlinie alles ignoriert, und beim Deinstallieren stellt er den alten Wert wieder her. Einen WSUS fasst er nie an. Setzt eine Gruppenrichtlinie den Wert anders, ändern ihn beide abwechselnd, das gehört dann in der Gruppenrichtlinie bereinigt. Wer am Gerät selbst in den Einstellungen nach Updates sucht, sieht dort weiter alle, auch in Bastion gesperrte, und kann sie auch installieren. Windows 11 tut das nach der Suche nicht von selbst, sondern erst nach einem Klick auf „Alle herunterladen und installieren“.
- **Andere Microsoft-Produkte** (SQL Server, ältere Office-Versionen und Ähnliches): Mit aktiver Richtlinie meldet der Agent das Gerät bei Microsoft Update an, das entspricht „Updates für andere Microsoft-Produkte erhalten“ in den Einstellungen von Windows. Er prüft das stündlich und vor jeder Suche. Fällt die Richtlinie weg, bleibt es an, auch nach dem Deinstallieren. Geräte ohne Richtlinie und mit WSUS fasst er nicht an.
- **Termine** gelten in der Ortszeit des Geräts. Eine Installation beginnt höchstens 30 Minuten nach der Uhrzeit, mit „Verpassten Zeitpunkt nachholen“ bis zum Ende des Tages oder bis zum nächsten Termin. Nachgeholt wird nur, wenn das Gerät zur Uhrzeit nicht verbunden war. War Bastion selbst aus, holt es den Termin bis zu einer Stunde lang nach.
- **Beim Neustart installieren** läuft zusätzlich etwa fünf Minuten nach einem Neustart des Geräts. Damit nichts im Kreis läuft, versucht Bastion dasselbe Update so nur einmal in 24 Stunden und installiert höchstens dreimal am Tag nach einem Neustart. Der Schnellstart von Windows zählt nicht als Neustart. Dabei und beim Nachholen fährt Bastion ein Gerät nie herunter und startet es nur neu, wenn Windows es braucht (`PatchRules.Gentle`).
- **Schweregrad**: Ab Werk gilt der von Microsoft (`MsrcSeverity`) für das einzelne Update. Viele Updates haben keinen, dann zählt der Standard der Kategorie (`PatchRules.DefaultSeverity`). Eine eigene Bewertung der Kategorie geht beidem vor.
- **Neustart**: Defender-Signaturen lösen nie einen aus, und später als sechs Stunden nach dem Durchgang startet Bastion nichts mehr neu. Die Rückfrage beim Benutzer führt der Agent allein, auch ohne Verbindung (`Actions/UpdateRestarts.cs`). Ohne „Programme zwangsweise schließen“ startet er sich in jeder Sitzung selbst mit `sign-out` und meldet sie mit ExitWindowsEx ohne Zwang ab (`Interface/SignOut.cs`, ab Agent 0.103.2), weil Windows Programme nur auf diesem Weg ablehnen lässt. Das Fenster zeigt Bastion Connect ab 1.18.0, seit 1.18.1 mit der Uhrzeit am Knopf zum Verschieben (`restart.go`, im Agent `Interface/RestartQuestions.cs`). Fehlt es oder geht es nicht auf, fragt Windows selbst. Die Verzögerung zählt ab dem Erscheinen der Rückfrage, deshalb steht die Uhrzeit des erzwungenen Neustarts von Anfang an fest, auch wenn niemand antwortet. Davor kommen die Vorwarnungen der Richtlinie (`Warnings`, ab Werk 30, 15, 5 und 1 Minute). War das Gerät zum Termin im Ruhezustand, beginnt der Ablauf mit neuer Uhrzeit.
- **Steht wieder aus** (`again`): Meldet Windows ein Update als installiert und bietet es in der ersten Suche nach dem Neustart trotzdem wieder an, trägt Bastion das in der History nach (`PatchService.OfferedAgain`). Es zählen nur Durchgänge der letzten acht Tage und Suchen vom ersten Tag nach dem Start. Fehlt das Update in einer späteren dieser Suchen, ohne dass es noch einmal installiert wurde, gilt es wieder als installiert.
- **Optionale Updates** (Vorschau) nennt die normale Suche von Windows Update nicht, der Agent fragt sie ab 0.94.4 eigens ab (`DeploymentAction='OptionalInstallation'`). Dazu kommt, was Windows mit `BrowseOnly` als optional kennzeichnet. Sie stehen getrennt in `OptionalUpdates`, zählen deshalb nirgends als ausstehend und kommen nicht über „Alle installieren“ mit.
- **Treiber, Firmware, Funktionsupdates und optionale Updates** haben je eine Kategorie, die Bastion selbst anlegt (`PatchRules.Standing`), ab Werk mit dem Schweregrad „Andere“. Für sie zählt nur diese Kategorie, auch wenn Microsoft einen anderen Schweregrad nennt (`PatchRules.KindOf`). Treiber, Firmware und Funktionsupdates gehören auch dann dazu, wenn Windows sie nicht als optional anbietet, und gehen „Optionale Updates“ vor. Treiber erkennt Bastion an der Klasse oder am Typ, Firmware an der Treiberklasse „Firmware“ (`DriverClass`, ab Agent 0.94.4, ersatzweise am Titel). Firmware, die ein Hersteller in einen gewöhnlichen Treiber packt, kennzeichnet Windows nicht, sie bleibt bei „Treiber“. Funktionsupdates erkennt Bastion an der Klasse „Upgrades“ oder am Titel.
- **Sperr-Regeln** gelten für jeden Weg über Bastion: Richtlinie, von Hand, API und MCP. Was jemand am Gerät selbst installiert, verhindern sie nicht.

**Softwarepakete** (ab 0.113.0) fassen mehrere Programme unter einem Namen zusammen, auch aus verschiedenen Quellen. Sie gelten in Konfigurationen, Zuweisungen, Jobs und Workflows. Ein einzeln eingetragenes Programm geht vor, und was du aus dem Paket nimmst, bleibt installiert.

#### Programmpakete

Ab 0.99.0 mit Agent ab 0.96.0 für WinGet, Homebrew, APT und DNF. `Packages/PackageRules.cs` rechnet, `Packages/PackageService.cs` legt alle 20 Sekunden fällige Durchgänge an und schickt sie über die Warteschlange für Installationen an die Geräte. Den Zeitplan teilen sich Windows-Updates und Pakete (`Patching/Timetable.cs`).

- **Katalog** (`Packages/PackageCatalog.cs`): Den Index von WinGet und die Listen von Homebrew holt der Server beim Hersteller und schickt dabei nichts über die Geräte mit. Gespeichert wird alles in PostgreSQL. Der Index von WinGet ist eine SQLite-Datei in einem MSIX-Paket (`Packages/PackageLists.cs`). Bei APT und DNF melden die Geräte ihre Repositorys samt Inhalt, deshalb stehen auch private darin. Wie oft das geschieht, steht je Quelle unter Einstellungen → „Paketkataloge“ (`Packages/CatalogPlan.cs`, ab Werk einmal am Tag, 0 = nur von Hand), „Jetzt laden“ geht jederzeit. Ab Agent 0.103.1 frischt das Gerät seine Listen dafür vorher auf. Solange der Katalog leer ist, geht die Suche direkt über ein Gerät.
- **Konfigurationen** gelten alle zusammen, es gibt keine Priorität. Ein fester Abstand zählt ab Mitternacht Ortszeit des Geräts oder mit „Ab Systemstart“ ab dem Hochfahren.
- **Ausnahmen** gelten für jeden Weg über Bastion: Zeitplan, von Hand, Kiosk, API und MCP.
- **Von Hand Installiertes** erkennt Bastion am Software-Inventar, über die Paket-ID oder den Namen. Konfigurationen mit Zeitplan lassen es in Ruhe, von Hand und im Kiosk lässt es sich unter Windows aktualisieren und deinstallieren.
- **Zusätzliche Parameter** brauchen das Recht „Remote-Shell“ und müssen auf der Liste der Quelle stehen, das prüfen Server und Agent. Sie kommen nie ins Log.
- **Kiosk** (`Packages/PackageKiosk.cs`, in Bastion Connect `kiosk.go`): Der Server prüft bei jedem Klick noch einmal, ob das Paket für dieses Gerät freigegeben ist. Unter Linux gibt es ihn nur auf Geräten mit grafischer Oberfläche.
- **Flathub und Snap** (ab 0.113.0, Agent ab 0.107.0) haben keinen Katalog. Gesucht wird über ein Gerät, das online ist (`Packages/PackageMemory.cs` merkt sich Treffer sechs Stunden). Eine feste Version lässt sich nicht wählen. `flatpak` und `snapd` müssen am Gerät installiert sein.

#### Eigene Pakete

Ab 0.101.0 mit Agent ab 0.98.0, zuerst MSI und EXE unter Windows. Der Code liegt in `OwnPackages/`. Für Konfigurationen, Ausnahmen, Kiosk und History sind sie eine Quelle wie WinGet (Kennung `own:<name>`).

- **Hochladen:** Der Browser schickt die Datei in Stücken und setzt nach einem Abbruch fort. `InstallerReader.cs` liest Typ, Name, Version und Aussteller aus, ohne die Datei zu starten.
- **Test und Freigabe:** Verteilt wird nur, was ein Mensch in der Oberfläche freigegeben hat. Der Test auf einem Gerät ist freiwillig. Freigeben geht nicht über API oder MCP, hochladen nicht über MCP.
- **Platzhalter:** `{{Paketordner}}` und eigene Felder wie `{{lizenz}}`, das Gerät geht vor Standort und Kunde. Fehlt ein Wert, startet nichts („Nicht gestartet“). Werte dürfen keine weiteren Parameter einschleusen. Kennwort-Felder zeigt Bastion nie an und schreibt sie in kein Log.
- **Auftrag:** Der Server unterschreibt jeden Auftrag mit Ed25519, er gilt für genau ein Gerät und nur kurz. Der Agent prüft Unterschrift und SHA-256 jeder Datei, bevor er etwas startet (`Actions/OwnPackageOrders.cs`, `Actions/InstallJobs.Own.cs`).
- **Erkennen:** Ob ein Paket installiert ist, sagt die Software-Liste des Geräts: Produktkennung, „Installiert als“ oder Name. Wer es installiert hat, ist egal.

**Paketspeicher** (Einstellungen → System → Paketspeicher): „Lokal“ ist der Ordner `/pakete` im Container, in der `docker-compose.yml` mit `./pakete:/pakete` eingebunden. Er muss dem Benutzer des Containers gehören, sonst weicht Bastion in das Volume `server-data` aus und sagt das auf der Seite:

```bash
mkdir -p pakete && sudo chown 1654 pakete
```

NFS bindet Docker ein, Bastion bekommt den Ordner. Alle anderen Orte spricht Bastion selbst an und hält oft gebrauchte Dateien in einem Zwischenspeicher. Zugangsdaten liegen verschlüsselt in der Datenbank. Unbekannte Zertifikate und SSH-Schlüssel musst du einmal bestätigen. **Paketdateien sind nicht Teil der Sicherung von Bastion**, sichere den Speicherort selbst.

### Jobs

Ab 0.100.0, für Rückfragen beim Benutzer mit Agent ab 0.97.0. `Jobs/JobPlan.cs` rechnet Termine, `Jobs/JobRules.cs` prüft die Angaben je Art, `Jobs/JobBook.cs` sagt, welcher Job welche Geräte trifft, und `Jobs/JobService.cs` legt Läufe an, führt sie aus und verfolgt sie bis zum Ergebnis (`JobService.Kinds.cs` je Art).

- **Ein Termin, ein Lauf:** Je Job und Gerät läuft nur einer zugleich. Fällt der nächste Termin in einen laufenden, entfällt er und steht so im Log. Verpasste Termine holt Bastion höchstens einmal nach.
- **Systemstart:** Gezählt wird ab dem Start, den der Agent meldet. Höchstens zehnmal in 24 Stunden, falls ein Gerät immer wieder abstürzt. Für Neustart und Herunterfahren gibt es das nicht.
- **Neustart:** Fertig ist der Lauf erst, wenn das Gerät mit neuer Startzeit wieder da ist. Verpasste Neustarts holt Bastion ab Werk nicht nach.
- **Rechte:** Jede Art braucht zusätzlich ihr eigenes Recht (`JobKinds.All`). Jobs mit Zuweisungen brauchen beide für alle Kunden, weil auch später dazukommende Geräte mitmachen.
- **Alarme** (`job_alarms`) gibt es je Job und Gerät einen. Geräte in Wartung lösen keinen aus.
- **Exit-Code:** 0 = OK, 1 und alles andere = Fehler, 2 = Warnung. Bei Skripten geht deren eigene Einstellung vor. Wellen und Workflows zählen eine Warnung als Erfolg.
- **Wellen** (`Jobs/JobWaves.cs`): Die nächste Welle startet erst, wenn die vorige fertig ist und nicht zu viele Fehler hatte.
- **Feiertage** (`Jobs/JobHolidays.cs`) rechnet Bastion je Bundesland oder Land aus. Tage einzelner Gemeinden trägst du selbst ein.

### Fertige Aktionen und Vorgaben

Ab 0.113.0. Eine fertige Aktion ist ein mitgeliefertes Skript (`Blocks/Scripts/`, beschrieben in `Blocks/BlockCatalog.cs`). Es läuft als Job, als Schritt in einem Workflow oder als Vorgabe.

- **Vorgaben** (`Baselines/`) sind Aktionen über Zuweisungen: prüfen, durchsetzen, zurückstellen. Je Vorgabe gilt „Aus“, „Nur melden“ oder „Durchsetzen“, je Einstellung gewinnt die genaueste Zuweisung. Den alten Wert merkt sich das Gerät.
- **Isolieren** lässt nur Bastion durch und endet nach der gewählten Zeit von selbst. Für den Mac gibt es das nicht. Firewallregeln aus Gruppenrichtlinien gelten weiter.
- **Grenzen:** Defender, Firewall, BitLocker, Netzlaufwerke, Windows-Einstellungen und Windows reparieren gehen nur unter Windows. Browser am Mac lassen sich nur über eine Geräteverwaltung vorgeben. Wiederherstellungspunkte kennt Windows Server nicht.
- **Dateien weiterreichen:** Auf Wunsch lädt ein Windows-Gerät am Standort die Datei und gibt sie eine Stunde lang im lokalen Netz weiter (Port 47130). Jedes Gerät prüft die Prüfsumme.

### Skriptbibliothek

Seite „Bibliothek“ (`Library/`, ab 0.111.0). Ein Skript hat Fassungen, nur die freigegebene läuft. Freigeben geht nur in der Oberfläche, nicht über API oder MCP.

- **Sprachen:** Windows PowerShell 5.1 und PowerShell 7 (32 und 64 Bit), Eingabeaufforderung und Bash. Fehlt die gewählte am Gerät, startet nichts anderes.
- **Eingaben** bekommt das Skript als Parameter und Umgebungsvariablen, nie als Text im Skript. Kennwörter liegen verschlüsselt in der Datenbank und erscheinen in der Ausgabe als `***`.
- **Ausgabe:** Am Ende darf ein JSON-Objekt stehen: `{"status":"ok","summary":"…","output":{…}}`. Widersprechen sich `status` und Rückgabewert, gilt der schlechtere.
- **Selbst eingeben** (ab 0.117.0): „Skript ausführen“ nimmt am Gerät auch ein eingetipptes Skript. Es kommt nicht in die Bibliothek, braucht aber zusätzlich das Recht für die Shell. Bastion hebt den Text beim Lauf auf, Kennwörter gehören also nicht hinein.
- **Mehrere Geräte** (`Library/ScriptBatches.cs`, ab 0.117.0): Geräte in der Liste markieren, höchstens 1000. Jedes hat seinen eigenen Lauf, wo es nicht geht, steht der Grund.
- **Rückgaben:** Ab Agent 0.108.0 genügt eine Variable mit dem Namen der Rückgabe, das JSON-Objekt geht vor. In der Eingabeaufforderung braucht es `exit /b` statt `exit` und kein `setlocal`, in Bash kein eigenes `trap … EXIT` zusammen mit `exit`.
- **Quellen:** Repositories, einzelne Dateien und Gists von GitHub. Bastion lädt sie selbst und speichert die Fassung, Geräte holen nichts von GitHub.
- **SNMP-Vorlagen** (`Library/SnmpTemplates.cs`) beschreiben Werte über ihre OID, der Check „SNMP-Vorlage“ prüft sie.

### Workflows

Seite „Workflows“ (`Workflows/`, ab 0.111.0). Ein Workflow läuft im Server und kann Jobs und Skripte auf Geräten starten.

- **Auslöser** erkennt `WorkflowWatch.cs` alle zehn Sekunden im Vergleich mit dem letzten Stand. Alle Auslöser und Schritte stehen in `WorkflowCatalog.cs`.
- **Rechte:** Schritte laufen über dieselben Funktionen wie die API, mit den Rechten dessen, der den Workflow zuletzt geändert hat. Verliert er ein Recht, hält der Schritt an.
- **Schutz:** Störende Schritte brauchen eine Bestätigung, Ketten enden nach fünf Workflows, dazu Obergrenze und Pause je Gerät und der Not-Aus. „Gerät entfernen“ fragt bei jedem Lauf.
- **Entwürfe** aus API, MCP und Dateien sind ausgeschaltet und ungeprüft.
- **E-Mail als Auslöser** (`WorkflowMail.cs`): Bastion liest ein Postfach über IMAP oder Microsoft 365 (`Mail.Read`). Der Inhalt der Nachricht ist nur Text und nie ein Befehl.
- **Freigabe über Telegram** (`WorkflowTelegram.cs`) geht nur für verknüpfte Benutzer mit deren Rechten. Derselbe Bot kann nicht zugleich einen Webhook haben, zum Beispiel in n8n.
- **KI-Schritt** (`WorkflowAi.cs`) braucht einen Anbieter aus dem [KI-Chat](#ki-chat), liefert Text und führt nichts aus.

### Community

Seite „Community“ (`Community/`, `Sharing/`, ab 0.111.0). Einträge liegen im öffentlichen Repository [bastion-community](https://github.com/DerMilderJoghurt/bastion-community).

- **Lesen** geht ohne Konto. Bastion holt die Liste einmal am Tag von `raw.githubusercontent.com`, der Abstand ist einstellbar (ab fünf Minuten).
- **Teilen:** Unter Einstellungen → Community verbindest du ein GitHub-Konto (Device Flow). Bastion legt je Eintrag ein Issue an, ein Workflow im Repository prüft es und schreibt die Datei in den Ordner des Kontos. Fremde Einträge kann niemand ändern.
- **Prüfung:** `Community/patterns.json` liegt auch im Repository. Kennwörter und Schlüssel blockieren, gefährliche Befehle warnen nur.
- **Übernommenes** ist ausgeschaltet und ohne Ziel, Skripte sind bis zur Freigabe gesperrt. Neue Fassungen übernimmt Bastion nie von selbst.
- **Kategorien und Systeme** kommen aus `categories.json` und `systems.json` im Repository. Beim Teilen legt jeder neue an, nach dem nächsten Abruf sehen sie alle.

### Virenscanner und Windows Defender

Ab 0.100.0 mit Agent ab 0.97.0. Der Agent erkennt Virenscanner über das Sicherheitscenter von Windows, auf Servern über Dienste und installierte Programme (`Platform/AntivirusCollector.cs`), unter Linux und auf dem Mac über `unix/areas/antivirus.go`. Alle Einstellungen von Defender stehen in `Contracts/DefenderSettings.cs`, für Server, Agent und Oberfläche gleich.

- **Vorgaben** gelten global, je Kunde, Standort oder Gerät, das Genauere gewinnt (`Defender/DefenderRules.cs`). `Defender/DefenderEnforcer.cs` schickt nur, was abweicht. Was Gruppenrichtlinie, Intune oder Manipulationsschutz festhalten, fasst Bastion nicht an, ebenso wenig Geräte, auf denen ein anderer Virenscanner schützt. Nimmt ein Gerät etwas nicht an, folgt der nächste Versuch nach sechs Stunden.
- **Echtzeitschutz auf Zeit aus:** Der Agent schaltet ihn selbst wieder ein, auch ohne Verbindung und nach einem Neustart (`Actions/DefenderKeeper.cs`).
- **Abschwächen** braucht ein eigenes Recht und einen Grund.

### Fehlgeschlagene Installationen

Scheitert etwas, das Bastion installiert, aktualisiert oder deinstalliert, schickt der Agent (ab 0.82.0) Fehlercode, Ausgabe und das Protokoll des Installationsprogramms (`Actions/InstallReports.cs`). `Bastion.Shared/Contracts/InstallCauses.cs` macht daraus eine Ursache mit Rat. Kennwörter und Lizenzschlüssel, die Bastion erkennt, blendet schon der Agent aus. Unter Automation → „Installationsfehler“ stehen alle gesammelt, eine spätere erfolgreiche Installation erledigt den Eintrag. Das gilt auch, wenn jemand das Programm am Gerät selbst installiert, aktualisiert oder entfernt: Bastion gleicht offene Fälle mit jedem Inventar ab (`Updates/InstallMatches.cs`).

### Warteschlange für Installationen

Ab Agent 0.84.0 laufen alle Installationen, Updates und Deinstallationen eines Geräts durch eine Warteschlange im Agent (`Actions/InstallJobs.cs`), egal wo sie angestoßen wurden. Sie steht in einer Datei und übersteht einen Neustart; was dabei gerade lief, beginnt nicht von vorn. Vor jedem Start prüft der Agent auf fremde Installationen (`Actions/ForeignInstalls.cs`: Windows Installer, Setups, Winget, Homebrew und die Paketverwaltungen von Linux) und wartet höchstens zwei Stunden. Der Server hält den Stand nur im Speicher (`Updates/InstallQueues.cs`), die Oberfläche zeigt ihn mit `install-queue.js`.

**Neu installieren** (`Contracts/Reinstall.cs`, im Agent `Actions/InstallJobs.Reinstall.cs`) läuft durch dieselbe Warteschlange. „Erst deinstallieren“ braucht auch das Recht zum Deinstallieren. Der Agent lädt das neue Paket vorher und prüft es, danach erst entfernt er das alte. Wo die Paketverwaltung nichts vorab laden kann, prüft er nur, ob es das Paket noch gibt.

### Chocolatey mit eigener Paketquelle

Unter **Einstellungen → Paketquellen** trägst du eigene Quellen für Chocolatey auf Windows-Geräten ein (ab Agent 0.70.0): einen NuGet-Feed (v2 oder v3, zum Beispiel Nexus oder ProGet) oder einen Ordner im Netz. Ohne Quelle ist Chocolatey aus.

- **Öffentliches Verzeichnis**: Nach den [Bedingungen von Chocolatey](https://chocolatey.org/terms) darf es nicht direkt genutzt werden, um Geräte zu verwalten. Server und Agent lehnen seine Adressen ab, auch als Ziel einer Weiterleitung (`Contracts/PackageRepositories.cs`). Übernimm die Pakete, die du brauchst, in deine eigene Quelle.
- **Reihenfolge**: Hat eine Quelle das Paket, zählen die folgenden dafür nicht. Jeder Aufruf von `choco` nennt die Quellen ausdrücklich, was am Gerät von Hand eingetragen ist, bleibt unberührt und ungenutzt.
- **Anmeldung**: Das Kennwort liegt verschlüsselt in der Datenbank und geht nur an Geräte, für die die Quelle gilt. Dort verschlüsselt es Chocolatey in der eigenen Konfiguration, der Agent speichert es nicht.
- **Einrichten und aktuell halten** (ab Agent 0.96.1, `Actions/SourceCare.cs`): Fehlt Chocolatey, holt der Agent es vor der ersten Installation aus deiner Quelle, das Paket `chocolatey` muss also darin liegen. Vor jedem Auftrag prüft er, ob es dort eine neuere Version gibt, und aktualisiert zuerst. Bei mehreren Paketen hintereinander gilt die Antwort zehn Minuten. Scheitert die Aktualisierung, läuft der Auftrag mit der vorhandenen Version, der nächste Versuch folgt nach einem Tag.
- **Ordner im Netz**: Der Agent greift mit dem Computerkonto zu, die Freigabe muss es also zulassen.
- **Programme übernehmen** (Automation → „Übernahme“): Bastion vergleicht die installierten Programme mit deinen Quellen und übernimmt sie nach einer Rückfrage in Chocolatey, höchstens auf fünf Geräten zugleich. Offline-Geräte holen es nach (`Updates/PackageTakeovers.cs`).

### Erweiterungen

Eine Erweiterung fügt Bastion eine weitere Paketquelle für Windows hinzu (ab Agent 0.69.0). Sie besteht aus einer Datei `….bastion-addon` mit Manifest und kompilierter Bibliothek, die `IPackageSource` umsetzt (`src/Bastion.Shared/Extensions/`), oder nur aus einem Manifest mit der Adresse einer weiteren Paketquelle (ab 0.68.6). Server und Agent prüfen beide die Ed25519-Signatur des Herausgebers und nehmen nichts anderes an.

- **Hinzufügen** unter **Einstellungen → Erweiterungen**, als Datei oder aus den Releases von GitHub-Repositorys, auch privaten mit je einem eigenen Lese-Token. Bastion sucht dort regelmäßig, spielt aber nur auf Klick etwas ein. Ein Token liegt verschlüsselt in der Datenbank und geht nur an GitHub.
- **Verteilen**: Eingeschaltete Erweiterungen holen sich die Agents vom eigenen Server. Beim Ausschalten entladen und löschen sie die Datei wieder.
- **Speicherort**: `extensions` im Datenverzeichnis, bleibt also bei einem neuen Image erhalten. Passt eine Erweiterung nicht zur Version von Bastion, läuft sie nicht und die Seite nennt den Grund.

### URL im Agentennetz öffnen

Öffnet die Weboberfläche eines Geräts im Netz des Agents (Router, Drucker, NAS) im Browser. Der Server nimmt die Anfragen unter `/tunnel/<token>/…` an und schickt sie über das Relay an den Agent, der sie im lokalen Netz stellt. HTML und CSS werden auf den Tunnel umgeschrieben, die Seiten laufen per `Content-Security-Policy: sandbox` in einem eigenen Ursprung, damit ihr JavaScript nicht an die Bastion-Anmeldung kommt. In Skripten ersetzt der Server `window.top` (`Remote/TunnelFrame.cs`), damit Oberflächen den Rahmen nicht bemerken und vollständig erscheinen. Dateien und Daten sonst bleiben unverändert.

### SSH, RDP und VPN

**Gespeicherte Zugänge** (ab 0.113.0, `Credentials/`) hinterlegst du am Kunden, Standort oder Gerät, sie vererben sich nach unten. Kennwörter und Schlüssel liegen verschlüsselt in der Datenbank, keine Seite und keine Schnittstelle gibt sie wieder heraus. SSH läuft damit auch im Browser. RDP braucht Bastion Connect ab 1.24.0, unter Linux und auf dem Mac dazu FreeRDP. Ein Test meldet sich genau einmal an, damit kein Konto gesperrt wird.

Das Menü „VPN“ verbindet den PC des Technikers mit einem Gerät (SSH, RDP, VPN zum Gerät) oder mit dem Netz dahinter (VPN ins Agent-Netzwerk). Alles läuft über den HTTPS-Port des Servers, der Agent öffnet am Ziel gewöhnliche Verbindungen. Beim Kunden sind weder offene Ports noch Treiber nötig.

- Auf dem PC arbeitet **Bastion Connect** (`src/Bastion.Connect`, Go, für Windows x64, Linux und macOS, eigene Version in `VERSION`). Ist dort ein Agent installiert, holt er sich das Programm als Zusatzprogramm und startet es selbst. Vorher muss der PC mit dem Bastion-Benutzer verknüpft und das am Bildschirm bestätigt werden. Ohne Agent installiert man das Setup (`/api/connect/setup`), der Server trägt beim Herunterladen seine Adresse ein. Für Linux baut er daraus ein .deb. Für alle drei Systeme zeigt der Dialog außerdem einen Befehl, der über einen signierten, kurz gültigen Link installiert (`Remote/ConnectPackages.cs`). Das Programm verbindet sich nur mit Servern, deren Setup ausgeführt wurde.
- Jede Verbindung braucht ein Ticket: einmal gültig, zwei Minuten lang, 256 Bit. Der Server prüft das Recht beim Aufbau und danach alle 30 Sekunden. Der Agent lässt nur zu, was der Auftrag nennt (ein Port, das Gerät oder seine Netze). Nach 12 Stunden endet jede Verbindung.
- Das VPN nutzt den Treiber [Wintun](https://www.wintun.net/) von WireGuard LLC und beendet TCP und UDP auf dem PC mit gVisor. Adressen auf dem PC liegen in `198.18.0.0/15`. Netze, die sich mit denen des PCs überschneiden, werden 1:1 dorthin abgebildet. Netze größer als /16 und IPv6 sind nicht dabei.
- **Weitere Netze** (ab Agent 0.84.0, `Remote/ExtraNets.cs`): Netze, die ein Gerät über einen Router erreicht, trägt man am Kunden, Standort oder Gerät ein. Je Gerät gelten bis zu 32, private Netze bis zur Größe /16. Der Server gibt dem Agent im Auftrag nur mit, was für dieses Gerät eingetragen und beim Verbinden ausgewählt ist, der Agent prüft jedes Ziel dagegen.
- **Namen** (ab Agent 0.61.2 und Bastion Connect 1.6.1): Beim VPN ins Agent-Netzwerk richtet das Programm auf dem PC eine Namensauflösung nur für die Domänen des Kunden und für `<kunde>.bastion.internal` ein, alle anderen Namen fragt der PC wie gewohnt ab. Fragen zu den Domänen des Kunden gehen durch das VPN an den DNS-Server, der am Gerät eingetragen ist. `bastion.internal` beantwortet das Programm selbst mit den Geräten des Kunden (`Remote/ConnectNames.cs`). Abschalten lässt es sich im Menü „VPN“, auch während der Verbindung.
- Das Protokoll steht in `src/Bastion.Shared/Contracts/RemoteNetProtocol.cs`. Beim Bau des Images lädt die Dockerfile-Stufe `connect` Wintun und prüft die Prüfsummen. Tests ohne Windows: `go test .` und `bastion-connect open <Link>` unter Linux (als root, braucht `ip`).

### Kleiner Agent für OPNsense, NAS und Router

Der vollständige Agent läuft unter Windows, Linux mit systemd und macOS. Für alles andere gibt es ab 0.81.0 den kleinen Agent (`src/Bastion.Agent.Go`), eine einzelne, statisch gebaute Datei ohne weitere Voraussetzungen. Er trägt dieselbe Versionsnummer, seine Pakete stehen neben den anderen unter „Agent-Version“ und heißen `go-linux-…` und `go-freebsd-…`.

| System | Programm | Stand |
|---|---|---|
| OPNsense, FreeBSD | `/usr/local/bastion-agent` | OPNsense 26.7 (auch Updates und Plugins) und FreeBSD 14.5 in virtuellen Maschinen geprüft (x64) |
| pfSense | `/usr/local/bastion-agent` | noch nicht auf einem echten System geprüft |
| Synology | `/usr/local/bastion-agent` | noch nicht auf einem echten Gerät geprüft |
| QNAP | `.qpkg/BastionAgent` auf dem Standardvolume, ohne Eintrag im App Center | läuft unter QTS 5.2 (ARM), der Wächter ab 0.88.0 ist dort noch nicht geprüft |
| Unraid | `/usr/local/bastion-agent`, Kopie und Daten auf dem USB-Stick | noch nicht auf einem echten Gerät geprüft |
| TrueNAS | `.bastion-agent` im ersten Pool | noch nicht auf einem echten Gerät geprüft |
| OpenWrt | `/opt/bastion-agent` | 24.10 und 25.12 im Container geprüft, nicht auf einem Router |
| Home Assistant OS | `/data/program` in der App „Bastion Agent“ | mit nachgebautem Supervisor geprüft (x64), nicht auf einem echten Gerät |
| Alpine, Gentoo, CentOS 6, anderes Linux ohne systemd | `/opt/bastion-agent` | die drei genannten im Container geprüft. CentOS 6 selbst hat mit 2.6.32 einen zu alten Kernel |

Die Daten (`config.json`, `state.json`) liegen im Unterordner `data` neben dem Programm.

Pakete gibt es für x64, x86, ARM64, ARM, RISC-V und MIPS (Linux) und für x64, x86, ARM64 und ARM (FreeBSD). Nötig ist Linux ab 3.2. Ausgenommen sind ESXi, Drucker und Switches, die fragt Bastion per SNMP ab.

- **QNAP**: Der Agent trägt sich nicht im App Center ein. QTS beendet und deaktiviert dort Apps ohne Signatur von QNAP von selbst (ab QTS 5.0 beobachtet). Er startet über `/etc/config/crontab`, das übersteht auch einen Neustart des NAS.
- **Was er kann**, meldet er mit jedem Inventar (`SmallAgentDto`). Der Server blendet danach alles andere aus und schickt es auch nicht hin (`Agents/SmallAgents.cs`). Der Bildschirm fehlt.
- **Programme und Updates** (ab Agent 0.86.0, `unix/pkgs/small.go` und `opnsense.go`): apk, opkg und pkg suchen, installieren, aktualisieren und entfernen. Eine OPNsense aktualisiert sich über `configctl firmware` immer im Ganzen und nur auf Knopfdruck, entfernen lassen sich dort nur Plugins. TrueNAS aktualisiert Apps, Unraid Plugins. pfSense, Synology, QNAP und TrueNAS CORE zeigen Updates nur an.
- **Schwachstellen**: Der Server vergleicht die Paketliste mit den Daten von Alpine und FreeBSD (`Vulnerabilities/DistroFeeds.cs`). Eine Suche nach Dateien am Gerät gibt es nicht.
- **OPNsense und pfSense**: Der Agent liest `/conf/config.xml` und fragt über `configctl` und `pkg`, er schreibt dort nur, wenn jemand ein Update oder ein Plugin einspielt oder in Bastion etwas ändert (siehe [OPNsense](#opnsense), pfSense wird nur gelesen). Nach Updates sucht er in einer Kopie der Paketdatenbank (`pkgcheck.go`), denn die eigene Suche der OPNsense erneuert dabei ihre Paketverwaltung.
- **Sicherung der Einstellungen** (`Agents/ConfigBackups.cs`): Mit dem Inventar kommt die Prüfsumme der `config.xml`. Ist sie neu, holt der Server die Datei und legt sie verschlüsselt ab, je Gerät bis zu 50 Stände. Herunterladen braucht das Recht `configbackup`, jeder Abruf steht im Activity Feed. Am Gerät lässt sich die Automatik abschalten.
- **VPN über Firewalls und Router** (OPNsense, pfSense und OpenWrt): Hinter ihnen liegen mehrere Netze. Das VPN verbindet nur, was beim Verbinden einzeln ausgewählt ist, der Agent weist alles andere ab. Netze mit eigenem Gateway oder einer Adresse vom Anbieter bietet er nicht an.
- **Installieren**: „Agent installieren“ → „OPNsense, NAS und andere“, als root. Auf der OPNsense geht das in der Shell (Punkt 8 im Menü).

### Wächter

Der Wächter hält den Agent am Laufen (ab Agent 0.88.0), auch wenn ihn jemand auf dem Gerät beendet. Der Agent legt ihn selbst an und prüft regelmäßig, ob es ihn noch gibt.

| System | Umsetzung |
|---|---|
| Windows | Dienst `BastionAgentGuard` aus einer eigenen Kopie des Programms (`src/Bastion.Agent/Guard`). Die geplante Aufgabe gleichen Namens startet ihn alle fünf Minuten, falls er nicht läuft |
| Linux mit systemd | `/etc/cron.d/bastion-agent`, ohne laufendes Cron `bastion-agent-guard.timer` |
| macOS | `de.bastion-rmm.agent.guard.plist` |
| Alpine, OpenWrt | Dienst `bastion-guard` |
| NAS, Firewalls, anderes Linux, FreeBSD | Eintrag im Zeitplan des Systems |
| Home Assistant OS | keiner, dort startet der Supervisor die App neu |

- Startet der Agent nicht, versucht es der Wächter in wachsenden Abständen weiter, höchstens eine Stunde auseinander. Während eines Updates, beim Deinstallieren und solange er in Bastion pausiert ist, greift er nicht ein. Unter Windows bleibt auch ein deaktivierter Dienst aus. Eine deaktivierte Aufgabe schaltet der Agent dagegen wieder ein (ab Agent 0.103.2).
- Kommt der Agent nicht mehr voran, obwohl er läuft, wird er ebenfalls neu gestartet. Hilft das nicht, verdoppelt sich jedes Mal die Wartezeit.
- Alles dafür liegt im Ordner `guard` neben den Daten des Agents, die Eingriffe meldet er beim nächsten Verbinden (`Agents/AgentGuardState.cs`).

### Home Assistant OS

Unter Home Assistant OS läuft der kleine Agent als App, früher Add-on genannt (ab Agent 0.87.0). Dieses Repository ist zugleich die App-Quelle: `repository.yaml` und der Ordner `homeassistant/bastion_agent`.

- **Installieren**: „Agent installieren“ → „Home Assistant“ zeigt Quelle, Server-Adresse und Token zum Kopieren. Ports muss man keine öffnen. Bei Home Assistant in einem eigenen Docker-Container gibt es keine Apps, dort gehört der Agent für Linux auf das Gerät darunter.
- **Die App** enthält nur das Startskript (`run.sh`). Den Agent holt sie beim ersten Start vom eigenen Server, danach aktualisiert er sich wie überall über Bastion. `version` in `config.yaml` steigt nur, wenn sich an der App selbst etwas ändert. Die App aktualisiert man in Home Assistant, über den Supervisor kann sie das nicht selbst.
- **Alles läuft über den Supervisor** (`unix/ha`, `unix/homeassistant`): Versionen, Updates, Apps, Sicherungen, Protokolle, Neustart. Dafür hat die App die Rolle `manager`, der geschützte Modus bleibt an.
- **Updates**: Vor dem Update von Home Assistant Core oder einer App legt der Agent eine Teilsicherung an, je Programm bleibt die letzte. Scheitert sie, bleibt es bei der alten Version.
- **Shell und Dateien** reichen so weit, wie Home Assistant es einer App erlaubt: Die Shell läuft im Container der App, Dateien gibt es in den eingebundenen Ordnern.
- **Rechte in Bastion**: Protokolle brauchen „Ereignisse und Protokolle lesen“, Sicherungen „Sicherung starten“, Apps starten und stoppen die Rechte unter „Dienste“.

### VMs und Container

Ab Agent 0.84.0 erkennt der Agent auf Linux selbst, ob er in einem Container (LXC, Docker, Podman, OpenVZ, systemd-nspawn) oder in einer VM läuft (`Platform/LinuxVirtualization.cs`). Unter Windows und bei älteren Agents zählen Hersteller und Modell (`Contracts/VirtualKinds.cs`). Ein Container meldet die Hardware seines Hosts nicht mehr als eigene. „Proxmox VE“ steht nur da, wenn der Host das Gegenstück meldet.

### VMs auf dem Host

Proxmox- und Hyper-V-Hosts melden ihre Gäste mit dem Inventar. `Virtual/VmGuests.cs` ordnet sie den Geräten desselben Kunden zu: zuerst nach MAC-Adresse, bei keinem oder mehreren Treffern nach der UUID der Maschine (ab Agent 0.82.0). Nur eindeutige Treffer zählen, eine Auswahl von Hand geht vor. Ab Agent 0.84.0 schaut der Host jede Minute nach, ob VMs oder Container neu, weg, umgezogen, gestartet oder beendet sind, und meldet nur die Änderungen (`Services/GuestWatch.cs`). Snapshots stehen als Baum da (`wwwroot/js/snap-tree.js`). In der Konsole einer VM tippt Strg+V die Zwischenablage ein.

### Netzwerkscan

„Netzwerkscan“ im Menü „Werkzeuge“ sucht vom Gerät aus nach anderen Geräten in dessen Netz (`src/Bastion.Agent/Discovery`). Der Agent pingt die Adressen an, liest die ARP-Tabelle, fragt Namen per DNS und NetBIOS ab und prüft die TCP-Ports aus Einstellungen → „Kategorien & Ports“. Durchsucht werden Netze bis /22 oder eigene IP-Bereiche mit zusammen höchstens 2048 Adressen. Den Hersteller bestimmt der Server aus der MAC-Adresse (`src/Bastion.Server/Discovery`). Gespeichert wird je Gerät der letzte Scan. Er startet nie von allein und braucht das Recht „VPN ins Agent-Netzwerk und Netzwerkscan“.

### Netzwerkgeräte

Geräte ohne Agent stehen in einer eigenen Tabelle (`Data/NetworkDeviceEntity.cs`) und erscheinen in der Geräteliste mit der Klasse „Netzwerkgerät“. Ein Gerät mit Agent beim selben Kunden prüft sie jede Minute per Ping, SNMP (v1, v2c, v3) oder TR-064 und liest Systeminformationen und Schnittstellen alle 5 bis 1440 Minuten (`NetworkDevices/NetworkDeviceMonitor.cs`, im Agent `Discovery/SnmpClient.cs` und `Discovery/Tr064Client.cs`). Diese Abfragen lesen nur. Community und Passwörter liegen verschlüsselt in der Datenbank, gehen nur an den überwachenden Agent und werden im Browser nie wieder angezeigt. Ändert sich Adresse oder Kunde, müssen sie neu eingegeben werden. Den Netzwerkverkehr hält Bastion 30 Tage.

Im selben Abstand und gleich nach dem Anlegen liest Bastion alle SNMP-Werte (`Snmp/SnmpWalks.cs`), höchstens 100.000 je Gerät und nie länger als 10 Minuten. Namen dazu kommen aus hochgeladenen MIBs. Bastion liefert keine mit, verlinkt aber die Seiten der Hersteller (`Snmp/MibVendors.cs`). Die Liste der MIBs ist nach Hersteller gruppiert, eine andere oder eigene Kategorie lässt sich je Datei wählen.

Per SSH liest Bastion Switches, Firewalls, Router und NAS mit Befehlen, die nur anzeigen (`NetworkDevices/Ssh`, ab Agent 0.87.0). Den SSH-Schlüssel merkt es sich beim ersten Mal und meldet sich bei einem anderen nicht mehr an. Befehle, Ausgaben und Zugangsdaten stehen nie im Log.

Router mit TR-064 lassen sich auch steuern (`NetworkDevices/RouterControl.cs`, im Agent `Discovery/Tr064Client.Control.cs`, ab Agent 0.63.0). Welche Aktionen es gibt, liest der Agent aus der Beschreibung des Routers. Neustart, Neuverbinden, WLAN und Portfreigaben gehören zum Standard, alles andere sind Erweiterungen der FRITZ!Box. Der Server lässt nur zu, was der Router angeboten hat, und nur mit Geräten, die er kennt. Dafür gibt es das eigene Recht „Router steuern“. Bietet der Router TLS an, laufen die Aufträge verschlüsselt, die Sicherung der Einstellungen geht nur so. Sein selbst ausgestelltes Zertifikat prüft der Agent nicht. Portfreigaben nimmt die FRITZ!Box nur von dem Gerät an, für das sie gelten. Läuft auf dem Ziel ein Agent desselben Kunden, führt deshalb er den Auftrag aus und bekommt dafür die Zugangsdaten des Routers, ohne sie zu speichern. Einen Portbereich trägt der Agent Port für Port ein (ab 0.64.0, höchstens 64). Scheitert einer, entfernt er die anderen wieder. Verlangt eine FRITZ!Box eine Bestätigung vor Ort, wartet der Server bis zu fünf Minuten darauf.

### MikroTik

RouterOS 6 und 7 liest und ändert Bastion über REST (ab 7.1) und SSH, SNMP darf zugleich an sein (`NetworkDevices/MikroTik`, ab Agent 0.87.0). REST geht vor, SSH springt ein und überträgt die vollständigen Sicherungen. Welche Bereiche es gibt, steht in `RosCatalog.cs`. Kennwörter und Schlüssel fragt Bastion am Router nie ab.

- **Ändern**: Vor jeder Änderung sichert Bastion und legt am Router einen Zeitplan an, der sie nach 5 Minuten zurücknimmt. Danach meldet es sich neu an und löscht den Zeitplan. Klappt das nicht mehr, kommt der Router von selbst zum alten Stand zurück (`RosPlan.cs`, `RosChanges.cs`).
- **Aufträge** (`RosRuns.cs`): Updates und Vorlagen laufen in Wellen und halten nach einem Fehler an. Werte für Platzhalter liegen verschlüsselt in der Datenbank, bis der Auftrag fertig ist.
- **Verkehr je Gerät** (`RosFlows.cs`, `FlowParser.cs`): Der Router schickt NetFlow an UDP-Port 2055 des überwachenden Geräts. Gespeichert werden Adressen, Ports und Mengen für 14 Tage, keine Inhalte.
- **Rechte**: die einzelnen Rechte unter „MikroTik“ für die üblichen Einstellungen, die unter „MikroTik: volle Kontrolle“ für alles, womit man den Router ganz übernehmen kann.

### OPNsense

Eine OPNsense ab Version 24.7 liest und ändert Bastion über den Agent darauf (`Firewalls`, ab Agent 0.89.0). Welche Bereiche es gibt, steht in `OpnCatalog.cs`. Felder und Auswahllisten nennt die Firewall selbst, darum passt das Formular zu ihrer Version. Der Agent ruft über das PHP der Firewall dieselben Klassen auf wie deren Weboberfläche (`opnsense.php`). Die Firewall prüft also jede Eingabe selbst und führt die Änderung in ihrem eigenen Verlauf. Kennwörter und private Schlüssel lässt schon der Agent beim Lesen weg.

- **Ändern** (`OpnChanges.cs`, im Agent `manage.go`): Der Agent sichert die `config.xml`, speichert, übernimmt und baut dann eine neue Verbindung zu Bastion auf. Gelingt ihm das 90 Sekunden lang nicht, spielt er die Sicherung wieder ein. Mit „Änderungen erst nach meiner Bestätigung behalten“ tut er das auch, wenn fünf Minuten lang niemand zustimmt. Das läuft in einem eigenen Prozess und geht auch zu Ende, wenn der Agent dabei endet. Nach einem Neustart der Firewall holt der Agent das Zurücknehmen nach.
- **Alte Regeln**: Regeln und NAT aus der alten Ansicht der OPNsense stehen in einem eigenen Bereich. Bastion schaltet und löscht sie, ändern geht nur an der Firewall.
- **Aufträge** (`OpnRuns.cs`): Updates und Vorlagen laufen in Wellen und halten nach einem Fehler an. Kennwörter in einer Vorlage werden zu Platzhaltern. Ihre Werte liegen verschlüsselt in der Datenbank, bis der Auftrag fertig ist.
- **Verkehr je Gerät** (`OpnFlows.cs`): Die Firewall schickt NetFlow an den Agent, der auf ihr läuft, durchs Netz geht nichts zusätzlich. Andere NetFlow-Ziele bleiben eingetragen. Gespeichert werden Adressen, Ports und Mengen für 14 Tage, keine Inhalte.
- **Gutscheine**: Bastion liest und erzeugt sie direkt an der Firewall und speichert sie nicht. Dafür braucht sie einen Server vom Typ „Voucher“ („System“, „Zugang“, „Server“).
- **Rechte**: die einzelnen Rechte unter „OPNsense“ für alles, was Bastion dort einstellt, die unter „Konfiguration von Firewalls und Routern“ für Sicherungen. Zurückspielen ist ein eigenes, gefährliches Recht.
- **Geprüft** an OPNsense 25.7, 26.1 und 26.7 in virtuellen Maschinen.

### Branding

Unter Einstellungen → „Branding“ stehen Name, Farben und Logo der eigenen Firma (`Branding/BrandSettings.cs`). Aus der Akzentfarbe rechnet `BrandColors` die Werte für das helle und das dunkle Design aus, Schrift hat immer mindestens 4,5:1 Kontrast. Ab 0.96.0 lässt sich auch der Hintergrund je Design einstellen, Karten, Linien und Schrift richten sich danach. Zu helle Farben im dunklen Design dunkelt Bastion ab, zu dunkle im hellen hellt es auf. Bilder prüft `BrandImages` am Inhalt, SVG nur ohne Skripte und Verweise nach außen. Logo und Bild der Anmeldeseite sind ohne Anmeldung abrufbar. Das Agent-Fenster zeigt ab Agent 0.77.0 Titel, Untertitel und Symbol, Logo und Farbe eines Kunden gehen vor. Version und Verweis auf den Quellcode bleiben immer sichtbar.

### Sprache

Bastion gibt es auf Deutsch und Englisch. Die Vorgabe steht unter Einstellungen → „Sprache & Zeit“ (nach der Installation Deutsch, „Wie im Browser“ geht auch), jeder Benutzer kann unter „Mein Konto“ eine andere Sprache und ein anderes Datumsformat wählen. Agent-Fenster, Chat und Bastion Connect richten sich nach der Sprache des Geräts. Die Ausgaben der Installationsskripte sind deutsch.

Je Sprache gibt es eine JSON-Datei: links der deutsche Text, rechts die Übersetzung. Sie lässt sich herunterladen, ändern und wieder hochladen, mit der leeren Vorlage auch für eine neue Sprache. Eigene Texte bleiben bei Updates erhalten. Was fehlt, bleibt deutsch und wird auf der Seite aufgelistet.

Im Code und in der Datenbank steht alles auf Deutsch, der deutsche Text ist der Schlüssel. Übersetzt wird erst beim Ausgeben (`src/Bastion.Server/Languages`). Neue Texte brauchen einen Eintrag in `Languages/en.json`. Namen von Kunden, Geräten und Benutzern gehören in `@Data(…)`, sonst könnte Bastion sie mitübersetzen.

### Agent-Fenster

Unter Einstellungen → „Agent-Oberfläche“ schaltet man ein Fenster für die Benutzer am Gerät ein, für Windows x64, Mac und Linux mit grafischer Oberfläche (Standard: aus). Es gibt Regeln global, je Kunde, je Standort, je Gerät (Menü „…“) und über Zuweisungen. Die genauere gewinnt: Gerät, Zuweisung, Standort, Kunde, global. Server und Terminalserver haben je einen eigenen Schalter, die Reihenfolge der Bereiche lässt sich in jeder Regel ziehen. Der Agent-Dienst startet dafür `bastion-connect panel` in jeder angemeldeten Sitzung. Das Fenster fragt den Dienst über die Pipe `bastion-agent-ui` und läuft nur mit den Rechten des Benutzers. Was sichtbar und erlaubt ist, prüft der Dienst bei jeder Anfrage (`src/Bastion.Agent/Interface`). Ist auf dem PC auch Bastion Connect installiert, hält es sich zurück. Auf dem Mac ist es dasselbe Programm mit Symbol in der Menüleiste, unter Linux mit Symbol im Infobereich. Beide fragen den Dienst über einen Unix-Socket (`ui.sock`). Zeigt ein Linux-Desktop keine Symbole, zum Beispiel GNOME ohne Erweiterung, öffnet „Bastion Agent“ im Startmenü das Fenster. Die Dateisuche (ab Agent 0.66.0, `panel_search.go`) läuft im Fenster selbst, nicht im Dienst, und findet deshalb nur, was der Benutzer auch sonst öffnen darf.

Der Bereich „Übersicht“ (ab 0.113.0, Agent ab 0.108.0, Bastion Connect ab 1.24.0) zeigt Ampel, Hinweise und Links, dazu „Problem melden“, „Neustart planen“ und „Bitte nicht stören“. Jeder Teil hat einen Schalter. Bei Regeln aus älteren Versionen ist er aus. „Problem melden“ braucht den Chat. Das Bildschirmfoto entsteht nur auf Klick, unter Linux mit Wayland braucht es gnome-screenshot, spectacle oder grim.

### Aktionen auf der Geräteseite

Das „…“-Menü bündelt Aktionen für ein Gerät: Inventar anfordern, neu starten oder herunterfahren (sofort, verzögert oder geplant), Wake-on-LAN über ein anderes Gerät am Standort, Nachricht an Benutzer, Agent aktualisieren oder neu starten, Agent-Log abrufen, Gerätetyp und Zeitzone setzen, Standort wechseln, Wartungsmodus und Entfernen. Jede Aktion hat ein eigenes Recht und landet im Protokoll. Der Server schickt sie über den Hub (`RunAction`) und wartet bis 45 Sekunden auf die Antwort des Agents; der Agent führt nur fest eingebaute Befehle mit geprüften Parametern aus. Skripte gibt es nur bei [KI-Befehlen](#ki-befehle) und eigenen Feldern. Neu starten und herunterfahren geht nur bei verbundenen Geräten, vorgemerkt wird beides nicht. Ein geplanter Neustart mit fester Uhrzeit bleibt davon unberührt.

**Computername ändern** (ab Agent 0.83.0, `Contracts/ComputerNames.cs`, im Agent `Actions/ComputerNameActions.cs`) ändert den Namen im Betriebssystem, der Name in Bastion ist davon getrennt. Windows verwendet ihn erst nach einem Neustart. Bei Domänenmitgliedern benennt Windows das Computerkonto mit um. Das Domänenkonto dafür geht nur an das Gerät und wird nicht gespeichert. Domänencontroller, Zertifizierungsstellen, Exchange, Failovercluster und Proxmox VE sind gesperrt.

**Zwei Geräte vergleichen** (`/devices/compare`, `Infrastructure/DeviceCompare.cs`) stellt Software, Dienste und Einstellungen aus dem gespeicherten Inventar nebeneinander. Was je Gerät immer verschieden ist, etwa Seriennummer und freier Speicher, zählt nicht als Unterschied.

### Nachricht an Benutzer

Ab Agent 0.75.0 zeigt Bastion Connect (`message.go`) die Nachricht in der Sitzung jedes gewählten Benutzers, auch auf Terminalservern. Der Agent hebt sie auf der Festplatte auf, bis jeder Empfänger fertig ist und der Server es weiß (`Interface/NoticeBoard.cs`). Die Zeit bis zum Schließen läuft erst ab dem Anzeigen. Eine Antwort wird eine Unterhaltung im Chat. Fehlt Bastion Connect am Gerät, zeigt das Betriebssystem die Nachricht, eine Bestätigung gibt es dann nicht.

### Inventar

Die Seite „Inventar“ zeigt das gespeicherte Inventar über alle Kunden. Programme, Dienste und Rollen gruppiert und blättert die Datenbank (`Infrastructure/InfraGroups.cs`), Hardware, BitLocker und Netzwerk haben eine Zeile je Gerät (`Infrastructure/InfraDevices.cs`). Ein neuer Bereich ist ein Eintrag in `SystemAreas` (`Bastion.Shared/Contracts/SystemAreas.cs`), der Agent meldet dazu die Zeilen. Reiter „System“, Inventar, Einzelheiten, Suche und Export bauen sich daraus. Bereiche mit eigener Form stehen in `Infrastructure/InfraSection.cs`.

Einzelne Karten am Gerät fragt der Knopf im Kopf der Karte live ab (ab Agent 0.84.0, `LiveSections` in `Contracts/SystemInventory.cs`). Der Agent meldet diesen Teil als Inventar, der Server ergänzt den Rest aus dem gespeicherten Stand. „Agent-Status“ und „Neustart-Status“ gehen ab Agent 0.103.0. Nach einer Aktion an Diensten, Benutzern, Sitzungen, VMs oder Containern liest `Agents/SnapshotRefresh.cs` den betroffenen Teil neu, egal ob sie aus dem Browser, der API oder über MCP kam. Live abgefragte Einzelheiten zu einer VM oder einem Container ersetzt `SnapshotStore.SaveEntryAsync` im gespeicherten Stand.

**Laufzeitumgebungen, Programmnutzung, Akku, Secure-Boot-Zertifikate, Härtung, Überwachungsrichtlinien und App-Zugriffe** (ab Agent 0.83.0, im Agent `Platform/Inventory/Areas/Areas.Runtimes.cs` und `Areas.Hardening.cs`): Das Ende der Unterstützung steht im Server in `Updates/RuntimeSupport.cs` und muss mit neuen Versionen gepflegt werden. Von der Programmnutzung kommen nur Programm und letztes Datum an, kein Benutzer und kein Verlauf. Das Gerätealter schätzt der Server aus Prozessor und BIOS-Datum (`Infrastructure/DeviceAge.cs`).

**Datensicherung** (ab Agent 0.79.0, `Contracts/Backup.cs`, im Agent `Actions/BackupActions.cs`): Veeam Backup & Replication liest der Agent über das PowerShell-Modul von Veeam, ab Version 13 braucht das PowerShell 7 auf dem Server. Der Agent läuft als SYSTEM. Dieses Konto braucht in Veeam unter „Users and Roles“ die Rolle „Veeam Backup Administrator“. Zugangsdaten speichert Bastion dafür keine. Reicht der Zugriff nicht, steht der Grund am Gerät.

**Weitere Backup-Programme** (ab 0.102.0 mit Agent ab 0.99.0): Proxmox Backup Server, Proxmox VE und Synology liest der Go-Agent (`unix/backups`), Cove, NAKIVO und Acronis der Windows-Agent (`Platform/Inventory/OtherBackups.cs`). Welche PowerShell Veeam braucht, steht im Manifest seines Moduls (`VeeamServer.cs`), nicht in der Hauptversion. Am Proxmox VE startet Bastion `vzdump` mit den Einstellungen des Auftrags, denn einen Start per Auftrag kennt die Kommandozeile nicht. Cove bricht immer alles ab, was gerade läuft. Bei Synology gibt es keine offiziell beschriebene Schnittstelle, nach großen Updates von DSM also prüfen. NAKIVO verlangt eine Anmeldung, sie liegt nur auf dem Gerät und ist mit DPAPI verschlüsselt.

**Seite „Backups“** (ab 0.102.0, `Backups/`): `BackupBook.cs` sammelt den Stand aller Geräte, `BackupReading.cs` bewertet ihn, `BackupAdvice.cs` übersetzt Fehlermeldungen in Ursache und Rat. „Zu alt“ heißt: Die letzte gute Sicherung ist älter als das Zweieinhalbfache des üblichen Abstands, mindestens zwei Tage.

**VMs ohne Backup** (ab 0.114.0, `Backups/VmBackups.cs`): Der Reiter „VMs“ vergleicht die VMs von Proxmox VE, Hyper-V und VMware mit den Backups. Bei Proxmox VE sind Jobs und ihre Gäste bekannt, die Aussage ist sicher. Bei Hyper-V und VMware zählt nur, was ein Backup-Programm in seinen Läufen nennt, oder ein Backup in der VM selbst. Nennt kein Programm einzelne VMs, steht dort „unbekannt“.

**Reiter „Serverrollen“** (ab 0.102.0, `ServerRoles/ServerRoleBook.cs`): Dort steht, welcher Dienst wann erscheint, in welcher Gruppe und mit welchem Zustand. Neue Dienste kommen nur dort dazu. Auf Geräten, die kein Server sind, wird aus jedem Eintrag ein eigener Reiter (`Tabs`).

**Active Directory und Gruppenrichtlinien** (ab 0.103.0 mit Agent ab 0.100.0): Der Agent liest das Verzeichnis per LDAP auf dem Domänencontroller (`src/Bastion.Agent/ActiveDirectory/`), höchstens 30.000 Objekte. Der Server hält den Baum fertig aufgebaut bereit (`ActiveDirectory/AdTree.cs`, `AdDesk.cs`), `AdViews.cs` bewertet Konten und Replikation, `GpoLogic.cs` rechnet aus, wo eine Richtlinie gilt. Welche an einem Gerät wirklich ankommt, sagt dort `gpresult /x`. Jede Änderung prüft der Server (`AdChanges.cs`, `Contracts/AdChangeCheck.cs`) und danach der Agent noch einmal, samt der Frage, ob ein Admin-Konto betroffen ist. LAPS-Kennwörter, BitLocker-Schlüssel und andere Geheimnisse liest der Agent nie aus (`AdDetails.cs`).

**Entra Connect** (ab 0.103.0 mit Agent ab 0.100.0): Zustand, Läufe und Fehler kommen aus dem PowerShell-Modul `ADSync`, das Microsoft mitinstalliert (`EntraConnect.cs`), `EntraViews.cs` übersetzt die Fehler in Ursache und Lösung. Die Löschbremse (`Export Deletion Threshold`) ändert Bastion nicht.

**Dienste unter „Serverrollen“** (ab 0.104.0 mit Agent ab 0.101.0): `Contracts/Services/ServerServices.*.cs` beschreibt je Dienst Tabellen, Aktionen und Felder. Daraus entstehen Oberfläche, Rechte, Prüfung, API und MCP. Der Windows-Agent liest mit `Roles/Scripts/*.ps1` (PowerShell 5.1), der Go-Agent mit `unix/srv`. Hinweise in einfachen Worten stehen in `ServerRoles/Services/Insights.*.cs`.

- **SQL Server:** SYSTEM darf dort seit Version 2012 nichts lesen. „Zugriff einrichten“ gibt dem Agent-Konto mit einer einmaligen Anmeldung die nötigen Rechte. Die Anmeldung wird weder gespeichert noch geloggt. Sicherungen laufen mit `COPY_ONLY`.
- **PostgreSQL und MySQL/MariaDB** kennen ihre letzte Sicherung nicht. Bastion zeigt nur Sicherungen, die es selbst angelegt hat. Unter Windows gibt es nur Version, Datenordner und Neustart.
- **Bewusst nicht dabei:** Datenbanken löschen oder wiederherstellen, freie SQL-Abfragen, Inhalte von Postfächern.
- **Agents ohne diese Dienste:** SQL-Server, IIS-Webseiten und Exchange bleiben unter „System“ (`SystemMenu.Services`).

**Windows-Dienste und VMware** (ab 0.105.0 mit Agent ab 0.102.0):

- **Zwei Geräte zugleich:** Rückstau der DFS-Replikation und geplantes Umschalten einer Hyper-V-Kopie brauchen beide Server. `ServiceRelay` und `ServiceChains` führen die Schritte nacheinander aus und brechen ab, sobald einer scheitert. Jeder Schritt prüft das Recht am jeweiligen Gerät.
- **Testfailover** startet die Kopie immer ohne Netzwerk, sonst stünde etwa ein Domänencontroller doppelt im Netz.
- **Zertifizierungsstelle:** Bastion liest nur öffentliche Angaben, nie den privaten Schlüssel.
- **VMware** (`NetworkDevices/Vmware/`): Der Server spricht die SOAP-Schnittstelle (`VimClient`, `VimReader`), ein Agent im selben Netz reicht nur weiter. Nötig ist ESXi oder vCenter ab 6.0. Am besten bekommt Bastion einen eigenen Benutzer, zum Ansehen reicht „Nur lesen“. Das Kennwort liegt verschlüsselt auf dem Server. Der Fingerabdruck des Zertifikats wird beim ersten Mal gemerkt, weist sich das Gerät später anders aus, meldet sich Bastion nicht mehr an. Mit der kostenlosen ESXi-Lizenz geht voraussichtlich nur das Ansehen.
- **Bewusst nicht dabei:** VMs anlegen oder löschen, Verschieben zwischen Hosts, Inhalte von Dateien und Druckaufträgen.

**Seite „Zertifikate“** (ab 0.104.0, `Certificates/`): `CertificateBoard.cs` sammelt die Zertifikate aller Geräte aus dem Inventar, `CertificateRules.cs` legt die Grenzen fest. Wer ein Zertifikat benutzt, ermittelt der Agent (`Platform/Inventory/CertificateUses.cs`). Kann er das nicht sicher sagen, gilt es als benutzt und lässt sich nicht löschen. Private Schlüssel liest Bastion nie aus.

**Einzelheiten je Lauf** (ab Agent 0.80.0): Für die letzten drei Läufe je Auftrag liest der Agent auch die gesicherten Systeme und Meldungen. Der Server behält sie für bis zu 1.000 Läufe je Gerät, danach nur die Zeile im Verlauf.

**Defender-Ausnahmen** (ab Agent 0.80.0, `Contracts/DefenderExclusions.cs`, im Agent `Actions/DefenderActions.cs`): Angelegt und entfernt werden sie mit `Add-MpPreference` und `Remove-MpPreference`, danach liest der Agent nach, ob Defender sie übernommen hat. Richtlinien und den Manipulationsschutz ändert er nicht, beides steht als Grund in der Antwort.

**Platzwarnungen des Veeam Agent** (ab Agent 0.80.0): Der Agent setzt unter `HKLM\SOFTWARE\Veeam\Veeam Endpoint Backup` die Werte `BackupRepositoryFreeSpaceThresholdPercent` (Grenze am Sicherungsziel, Vorgabe von Veeam 10 %) und `DisableVolumeFreeSpaceCheckWarning` (gesicherte Laufwerke, [KB3123](https://www.veeam.com/kb3123)) und startet danach den Dienst `VeeamEndpointBackupSvc` neu. Läuft gerade eine Sicherung, wartet er bis zu 24 Stunden auf ihr Ende. Für das Ziel hat Veeam keinen Ausschalter, „Praktisch aus“ setzt die Grenze auf 1 %.

Die Rechte zum Ändern und Löschen am Gerät (Freigaben, Drucker, Profile, Energie, Standardprogramme, Datensicherung starten, Veeam-Platzwarnungen, Defender-Ausnahmen) enthält nach dem Update nur der Vollzugriff.

Spalten, ihre Reihenfolge und Breite speichert Bastion je Benutzer (`Recent/ColumnLayout.cs`, `wwwroot/js/colwidth.js`). In allen übrigen Tabellen erledigt das `wwwroot/js/columns.js`: Eine Tabelle bekommt dafür nur einen Namen (`data-cols="name"`), gespeichert wird in `Recent/TableLayouts.cs`. Sortieren und Filtern im Spaltenkopf kommen ebenso von selbst (`wwwroot/js/sort.js`, `filter.js`). Ein Test prüft, dass jede Tabelle einen Namen hat oder mit `data-cols="off"` ausdrücklich ausgenommen ist.

### Lokale Gruppen

Regeln legen fest, wer auf Windows-Geräten in „Administratoren“ und „Benutzer“ stehen darf (`LocalGroups/`, ab Agent 0.75.0, Recht `localgroups.manage`, Standard: aus). Bastion meldet Abweichungen oder gleicht sie an. Was bleibt und was geht, entscheidet `GroupPolicy.Plan` in `Bastion.Shared`, für die Vorschau am Server und unmittelbar vor jeder Änderung am Gerät gleich. Eingebauter Administrator, verwaltetes Admin-Konto, Domänen-Admins und die Rollen von Entra bleiben immer, ebenso der letzte nutzbare Administrator. Domänencontroller sind ausgenommen, Konten löscht Bastion nie.

### Mac

Dienste liest der Agent aus den Dateien in `LaunchDaemons` und gleicht sie mit `launchctl` ab (`Actions/MacServices.cs`), Programme aus den Programmordnern und den Ordnern von Homebrew (`Actions/MacSoftware.cs`). Das Dateiformat `.plist` liest `Platform/PropertyList.cs` selbst. Ob der Mac herunterfährt oder nur der Dienst endet, entscheidet `Platform/MacShutdown.cs` anhand der Meldungen des Anmeldefensters und des Anmeldeprotokolls (`last`).

### Schwachstellen

Der Server hält eine eigene CVE-Datenbank (`Vulnerabilities/VulnFeeds.cs`) und vergleicht sie mit der Software-Liste der Geräte (`VulnMatcher.cs`). Linux-Pakete prüft er nur gegen die Liste ihrer Distribution, alles andere gegen Microsoft, NVD, CVE.org und EUVD, in dieser Reihenfolge. Welches Programm zu welchem Eintrag gehört, steht in `KnownPrograms.cs`; ein neues Programm ist dort eine Zeile.

- **EUVD**, die Datenbank der EU-Behörde ENISA (ab 0.79.0), springt ein, wo die anderen eine CVE noch nicht kennen oder ausfallen. Liefert eine davon nach, gelten deren Angaben, jede CVE steht also nur einmal da. Eine Datei mit allem gibt es dort nicht, deshalb holt Bastion die Änderungen je Tag, mit einer Pause zwischen den Abfragen. Dazu kommen die Kennungen („EUVD-…“) und die Liste der ausgenutzten Lücken, die sich mit der von CISA ergänzt.
- **EPSS** von FIRST.org (ab 0.79.0) sagt, wie wahrscheinlich eine Lücke in den nächsten 30 Tagen angegriffen wird. Bastion lädt einmal am Tag die Datei mit allen CVEs.

Alle Listen vergleicht der Server bei sich. Nach einzelnen Programmen, CVEs oder Geräten fragt er keine Quelle.

Beim Scan (Auftrag `vuln.scan`, ab Agent 0.73.0) liest der Agent die Software neu ein, durchsucht alle festen Laufwerke nach Programmen ohne Installation (`Actions/ProgramFinder.cs`) und prüft danach jeden Treffer am Gerät nach (`Actions/ProgramCheck.cs`). Er liest dabei nur und führt nichts aus. Einen Scan löst `VulnScans.RequestAsync` aus.

Wie oft und in welchem Zeitfenster Bastion von selbst scannt und welche Ordner es ignoriert, steht unter „Häufigkeit und Ordner“, je Ebene bis zum einzelnen Gerät (`ScanRules.cs`, `FolderPattern.cs`). Die Listen der Ebenen ergänzen sich. Funde aus ignorierten Ordnern stehen mit Grund unter „Ausgeblendet“, außer der Ordner soll gar nicht erst durchsucht werden.

„Schwachstellen anzeigen“ schaltet die Anzeige je Kunde und Standort aus (ab 0.80.0, `VulnDisplay.cs`). Gescannt und verglichen wird weiter, nur Listen und Zahlen lassen diese Geräte weg.

Der Server braucht ausgehend HTTPS zu `nvd.nist.gov`, `github.com`, `raw.githubusercontent.com`, `api.msrc.microsoft.com`, `euvdservices.enisa.europa.eu`, `epss.empiricalsecurity.com`, für den Paketkatalog `cdn.winget.microsoft.com` und `formulae.brew.sh` und je nach Geräten `security-tracker.debian.org`, `security-metadata.canonical.com` und `storage.googleapis.com`. Downloads von GitHub kommen von `release-assets.githubusercontent.com`.

Dieses Produkt nutzt Daten der NVD, wird aber nicht von der NVD unterstützt oder zertifiziert. Weitere Quellen: EUVD (ENISA) und EPSS ([FIRST.org](https://www.first.org/epss)).

### Admin-Kennwörter

Bastion verwaltet je Gerät ein lokales Admin-Konto (`AdminPasswords/`, im Agent `Actions/AdminAccountActions.cs`). Ein neues Kennwort speichert der Server zuerst als offen, der Agent setzt es und bestätigt. Bleibt die Bestätigung aus, zeigt Bastion beide und schickt später dasselbe noch einmal. Domänencontroller und Geräte mit Windows LAPS lehnt der Agent selbst ab.

Ab Agent 0.75.0 lässt sich das eigene Konto umbenennen, bei der Windows-Anmeldung ausblenden und nur bei Bedarf einschalten. Darum kümmert sich der Agent allein (`Actions/AdminAccountKeeper.cs`): Nach der gewählten Zeit schließt er das Konto auch ohne Server wieder. Erreicht er den Server länger nicht als eingestellt (Standard: 15 Minuten), schaltet er es selbst frei. So kommst du mit dem gespeicherten Kennwort auch ohne Internet auf das Gerät.

Der Schlüssel liegt außerhalb der Datenbank in `/data/keys/admin-passwords.key` (Volume `server-data`). **Sichere diese Datei getrennt von der Datenbank.** Fehlt sie, sind alle gespeicherten Kennwörter verloren.

### Chat mit Benutzern

Unterhaltungen gehören zu Gerät und Benutzer (`Chat/`, im Agent `Interface/ChatRooms.cs`). Die Nachrichten liegen auf dem Server, am Gerät nur im Arbeitsspeicher. Wer am Gerät fragt, sagt dem Agent das Betriebssystem, nicht das Fenster. Fenster und Meldung zeigt Bastion Connect ab 1.11.0 (`chat.go`).

In der Fernwartung klappt **Chat** die Unterhaltung rechts neben dem Bild auf, auch im Vollbild (ab 0.75.0). Bei mehreren Benutzern gilt der, dessen Sitzung zu sehen ist. Was man dort tippt, geht nicht ans Gerät.

Dateien und „schreibt gerade“ gibt es ab Agent 0.75.0 und Bastion Connect 1.12.0. Dateien liegen im Datenordner des Servers (`Chat/ChatStore.cs`) und werden mit den Nachrichten gelöscht. Offene Seiten erfahren über einen Ereignis-Strom (`/api/chat/events`), dass es etwas Neues gibt. Ein Reverse Proxy darf ihn nicht puffern, Caddy macht das von sich aus richtig. Ohne den Strom fragt die Seite in kurzen Abständen nach.

### Suche

Strg+K fragt `/api/search` (`Search/SearchEndpoint.cs`) und liefert nur, was der Benutzer sehen darf. Einzelne Einstellungen stehen in `Search/SettingsIndex.cs`. Eine neue Einstellung ist dort eine Zeile, ein Test prüft, dass es das Ziel auf der Seite gibt. Welche Seite in welcher Gruppe steht, legt `Search/SettingsMenu.cs` fest. Menü, Übersicht, Pfad und Suche lesen diese eine Liste.

Alle Einstellungsseiten folgen einem Schema (ab 0.97.2): Kopf (`set-head`) mit Satz, Knöpfen und Reitern, darunter Abschnitte (`set-sec`) mit dem Namen links und dem Feld rechts, Seltenes unter „Erweitert“ (`set-adv`). Gespeichert wird über eine Leiste je Seite. Wie Reiter, Standardwerte und abhängige Felder angegeben werden, steht oben in `wwwroot/js/set-page.js`.

Die Bereiche nach „/“ stehen in `Search/SearchAreas.cs`, je Bereich ein Eintrag mit Recht, Symbol und Stufe. Gesucht wird in drei Stufen gleichzeitig: Kunden und Geräte stehen sofort da, langsamere Bereiche kommen dazu. Software, Dienste, Inventar und Activity Feed brauchen drei Zeichen, im Activity Feed zählen die letzten 20.000 Einträge. Ob ein Bereich zur normalen Suche und ins Menü gehört, stellt jeder Benutzer unter „Mein Konto“ ein. Geheimnisse wie Kennwörter, BitLocker-Schlüssel und Tokens durchsucht Bastion nicht.

„In diesem Gerät suchen“ (ab 0.79.0, Taste F) durchsucht am Gerät alles, was gespeichert ist, also auch offline (`Search/DeviceSearch.cs`). Ein Klick springt zum Eintrag und markiert ihn (`wwwroot/js/device-search.js`). Was der Benutzer am Gerät nicht sehen darf, fehlt auch hier.

### Favoriten

Der Stern neben dem Namen merkt sich Kunden, Geräte, Netzwerkgeräte, Zuweisungen, Check-Pakete, Jobs und Workflows je Benutzer (`Favorites/FavoriteStars.cs`). Eine neue Art ist dort ein Eintrag in `FavoriteKinds`.

### Filtervorlagen

Jeder Benutzer speichert Filter der Geräteliste, der Alarme, der Check-Pakete, der Benutzerliste, des Inventars und des Activity Feeds als Vorlagen (`wwwroot/js/views.js`, `Recent/DeviceViews.cs`). Der Knopf zeigt die gewählte Vorlage und ob der Filter davon abweicht. Vorlagen lassen sich überschreiben, umbenennen, einfärben und löschen. Der Stern macht eine zum Standard, dann lädt die Seite sie immer (ab 0.111.0).

### Daten und Aufbewahrung

Fristen der Verläufe stehen in `Agents/LogRetention.cs`, ein neuer Bereich ist dort ein Eintrag. Die Größen kommen aus PostgreSQL und dem Datenordner des Servers (`Data/StorageReport.cs`), Bastion braucht dafür keinen Zugriff auf Docker.

### Wartung und Sicherung

Einstellungen → „Wartung“, mit dem Recht „Wartung und Sicherung“ (`Upkeep/`). Es ist nur im Vollzugriff enthalten, denn eine Sicherung enthält alles.

- **Sicherung**: eine Datei mit der ganzen Datenbank und allem, was im Volume `server-data` liegt. Dazu gehören Einstellungen, Benutzer, Schlüssel, Verläufe, Agent-Pakete, Erweiterungen, Sprachen und Chat-Dateien. Die Datei ist mit einem Kennwort verschlüsselt (AES-256-GCM, PBKDF2). Ohne das Kennwort lässt sie sich nicht öffnen. Bastion liest jede Sicherung nach dem Erstellen einmal ganz zurück. Sie liegt zuerst auf dem Server, deshalb danach herunterladen oder einen Speicherort einrichten.
- **Automatische Sicherung** (ab 0.108.0, ab Werk aus): zu festen Uhrzeiten oder in festem Abstand, in der Zeitzone des Servers (`Upkeep/AutoBackup.cs`). Das Kennwort liegt verschlüsselt in der Datenbank. **Es gehört auch außerhalb von Bastion aufgehoben,** sonst öffnet nach einem Ausfall niemand die Sicherung. Auf Wunsch löscht Bastion ältere automatische Sicherungen und meldet, wenn eine scheitert oder die letzte gute zu alt ist.
- **Speicherorte** (`Upkeep/BackupCopies.cs`): bis zu zwei, mit denselben Arten wie beim Paketspeicher. Jede Sicherung wird dorthin übertragen und danach einmal ganz zurückgelesen. „Lokal“ ist der Ordner `/sicherungen` im Container, die Zeile dafür steht auskommentiert in der `docker-compose.yml`. Der Ordner muss Benutzer 1654 gehören.
- **Nicht enthalten** sind die Dateien neben dem Container: `docker-compose.yml`, `.env` und der Ordner `certs`.
- **Einspielen** geht dort oder auf einem frischen Server gleich in der Ersteinrichtung, aus einer Datei oder direkt vom Speicherort. Bastion prüft die Datei zuerst, startet dann neu und ersetzt Datenbank und Dateien. Geht dabei etwas schief, bleibt alles, wie es war. Eine Sicherung passt in dieselbe oder eine neuere Version von Bastion. Danach melden sich alle neu an, vorgemerkte Aufträge an Geräte sind zurückgenommen. Agents finden den Server von selbst wieder, solange er unter derselben Adresse erreichbar ist. Geräte, die erst nach der Sicherung dazukamen, zeigt Bastion vorher an. Sie brauchen den Agent neu.
- **Notfallblatt**: eine PDF mit den Schritten nach einem Totalausfall und den Angaben zu diesem Server, die man für eine verlorene `.env` braucht. Kennwörter, Schlüssel und Tokens stehen nicht darin (`Upkeep/EmergencySheet.cs`).
- **Vor dem Einspielen auf einem neuen Server** muss `BASTION_ADMIN_PASSWORD` in der `.env` leer sein. Sonst legt Bastion beim ersten Start einen neuen Administrator an, die Ersteinrichtung entfällt, und Agents, die sich schon melden, verwerfen ihre Zugangsdaten. In der Ersteinrichtung wartet Bastion dagegen auf die Sicherung, und die Agents warten mit.
- **Protokolle**: Bastion schreibt sein eigenes in `logs` im Datenverzeichnis (`Upkeep/LogFiles.cs`) und holt das von PostgreSQL über die Datenbankverbindung ab, ohne Docker-Socket. Dafür schreibt PostgreSQL in Dateien, siehe `command` beim Dienst `db` in der `docker-compose.yml`. `docker compose logs` zeigt weiter beides, bei `db` fehlen nur die ersten Meldungen beim Start. Kennwörter und Tokens blendet Bastion vor dem Schreiben aus.
- **Neustart**: Der Server beendet sich, Docker startet ihn wieder.
- **Updates suchen**: Bastion fragt bei Klick nach neuen Versionen von Bastion, Agent, PostgreSQL, RustDesk, Erweiterungen, Schwachstellen- und Standortdaten.
- **Update installieren**: braucht den Docker-Socket. In der `docker-compose.yml` beim Dienst `server` stehen dafür zwei auskommentierte Stellen, der Socket unter `volumes` und die Gruppe unter `group_add`. Ihre Nummer zeigt `stat -c %g /var/run/docker.sock`. **Wer den Socket benutzen darf, hat praktisch root-Rechte auf dem ganzen Server.** Ohne ihn zeigt Bastion die Befehle zum Aktualisieren an.

So läuft ein Update: Bastion sichert sich, lädt das Image von GitHub und startet daraus kurz einen Container, der den alten gegen einen gleichen mit dem neuen Image tauscht und danach verschwindet. Netze, feste Adressen, Volumes und Labels bleiben. Startet die neue Version nicht, kommt die alte zurück, wenn nötig mit ihrer Datenbank aus der Sicherung. Ein selbst gebautes Image ersetzt Bastion nur nach einer Bestätigung. PostgreSQL aktualisiert Bastion nicht selbst.

### BitLocker

Der Agent liest die Wiederherstellungsschlüssel per WMI und schickt sie mit dem Inventar. Der Server verschlüsselt sie mit denselben Schlüsseln wie Passwortfelder (ASP.NET Data Protection) und gibt sie nur einzeln heraus, mit dem Recht `bitlocker.view` und einem Eintrag im Activity Feed. Die Data-Protection-Schlüssel liegen in derselben Datenbank: Die Verschlüsselung schützt vor zufälligem Mitlesen, nicht vor jemandem, der eine vollständige Sicherung der Datenbank hat. Sicherungen deshalb wie Passwörter behandeln.

Zum Steuern (Recht `bitlocker.manage`) schickt der Server die Aufträge `bl.status` und `bl.action`. Beim Verschlüsseln legt der Agent zuerst nur den Wiederherstellungsschlüssel an. Der Server speichert ihn, liest ihn über eine eigene Verbindung zurück und startet erst dann mit dessen Kennung die Verschlüsselung; ohne passende Kennung lehnt der Agent ab. Die Regeln stehen im Agent in `Actions/BitLockerControl.cs` und kennen Windows nur über `IBitLockerVolume`, die WMI-Aufrufe liegen in `Platform/BitLockerVolume.cs`. So lassen sie sich ohne Windows testen.

Ändert sich ein Schlüssel, bleibt der alte unter „Frühere Schlüssel“ stehen. Entfernst du ein Gerät, wandern seine Schlüssel ins Archiv (Inventar → „BitLocker“ → „Archiv entfernter Geräte“, `Data/BitLockerArchiveEntity.cs`) und bleiben dort, bis sie jemand mit dem Recht `bitlocker.manage` löscht. Das Archivieren erledigt ein Trigger in der Datenbank, damit es auf keinem Weg vergessen wird. Im Menü „…“ steht BitLocker nur, wo es möglich ist oder Schlüssel gespeichert sind.

### Agent-Versionen

Server und Agent haben eigene Versionen. Neue Agents gibt es auf drei Wegen, alle stehen unter **Einstellungen → Agent-Version**:

- **Von GitHub:** Bastion sucht regelmäßig (einstellbar, sonst alle 6 Stunden) in den Releases `agent-vX.Y.Z` dieses Repositorys und holt neue Versionen ab. Angenommen wird nur, was mit dem Schlüssel des Herausgebers signiert ist (Ed25519). Quelle und Schlüssel lassen sich ändern oder abschalten.
- **Aus dem Image:** Im Server-Image steckt immer ein Agent.
- **Hochgeladen:** `scripts/build-agent-package.sh` baut ein Paket aus dem Quellcode und nennt die Prüfsumme, die man beim Hochladen einträgt.

Du gibst eine neue Version zuerst an Testgeräte und danach für alle frei, bei mehreren gilt die höchste. Mit **Agent-Updates automatisch installieren** verteilen sich Versionen von GitHub und aus dem Image ohne Freigabe (ab 0.78.0 ab Werk an). Neue Installationen bekommen die freigegebene Version. Geholte und hochgeladene Pakete liegen im Volume `server-data`.

**Reihenfolge**: Ohne Einstellung bekommen alle Geräte eine freigegebene Version sofort. Unter „Reihenfolge“ legst du je Zuweisung fest, ob sofort, nach einigen Tagen oder nur von Hand, auf Wunsch nur zu bestimmten Uhrzeiten (Zeitzone des Containers, `TZ`). Es gilt die Zuweisung mit der höheren Priorität, bei gleicher die mit der längeren Wartezeit. Scheitert eine Version auf einem Gerät, warten alle Gruppen mit Wartezeit, bis du „Jetzt an alle“ wählst, das Gerät die Version doch noch bekommt oder eine neuere freigegeben ist. Bis ein Gerät dran ist, bekommt es die vorige freigegebene Version, solange deren Paket noch da ist. Der Agent aus einem Image verschwindet mit dem nächsten Image. Der Ablauf steht in `Updates/AgentSchedule.cs`.

Ältere Agents arbeiten mit einem neueren Server weiter. Braucht eine Funktion einen neueren Agent, steht das am Gerät (`Agents/AgentFeatures.cs`).

**Linux und macOS ab Agent 0.86.0:** Dort ersetzt ein Agent in Go den bisherigen in .NET. Die Pakete behalten ihre Namen (`linux-x64`, `osx-arm64` …), der Wechsel ist ein normales Agent-Update. Er wartet aber auf eine eigene Freigabe je Gerät, über Testgeräte oder für alle. Die alte Programmdatei bleibt als `bastion-agent-dotnet` liegen, „Agent zurückstellen“ auf der Geräteseite startet sie wieder und hält das Gerät dort. Code: `Updates/AgentSwitch.cs` am Server, auch für den Bildschirmteil, `takeover_unix.go` im Agent. Den Bildschirmteil in .NET bekommen nur Geräte mit grafischer Oberfläche, aus demselben Agent-Paket (`screen-linux-x64` …).

**So läuft ein Update** (ab Agent 0.57.0, `src/Bastion.Agent/Updates` und `src/Bastion.Agent.Go/update.go`):

1. Angebot prüfen, Paket laden, Prüfsumme prüfen. Jeder Agent nimmt nur an, was sein eigener Server signiert hat. Dessen Schlüssel merkt er sich beim ersten Verbinden.
2. Die neue Version startet neben der alten und muss sich mit den Zugangsdaten des Geräts am Server anmelden können. Klappt das nicht, bleibt die alte.
3. Die alte Programmdatei wird aufgehoben, die neue eingesetzt, der Dienst startet neu.
4. Ein Wächter wartet 10 Minuten auf die Verbindung der neuen Version. Bleibt sie aus und der Server ist erreichbar, setzt er die alte wieder ein. Danach steht am Gerät „Zurückgesetzt“ mit dem Grund.

**Hängt ein Update**: Bis Agent 0.71.0 konnte ein abgerissener Download jedes weitere Update blockieren. Der Server erkennt das und startet den Agent-Dienst über die Shell neu (`Updates/AgentRestarts.cs`). Klappt das nicht, steht der Hinweis in der Karte „Agent-Status“. Von Hand geht es über „…“ → „Agent neu starten“.

Nach einem Fehler versucht der Agent dieselbe Version nach 1, 6 und dann alle 24 Stunden wieder. Abschalten: am Server `BASTION_AGENT_AUTO_UPDATE=false`, an einem Gerät `"AutoUpdate": false` in dessen `config.json`.

### Agent-Log

„…“ → „Agent-Log abrufen“ zeigt das Log mit Suche und Filter nach Stufe. Ab Agent 0.72.0 liegt es im Datenordner unter `log`, übersteht Neustarts und bleibt 30 Tage, höchstens 50 MB (`Actions/LogFile.cs`).

Ab Agent 0.80.0 schickt der Agent es außerdem gepackt an den Server (`Services/LogUpload.cs`, dort `Agents/AgentLogs.cs`): neue Zeilen alle fünf Minuten, Warnungen und Fehler nach spätestens einer Minute, die letzten beim Herunterfahren. So ist es auch lesbar, wenn das Gerät aus ist. Aufbewahrung (Vorgabe 30 Tage), Größe je Gerät (Vorgabe 10 MB) und der Schalter dafür stehen unter Einstellungen → „Daten & Aufbewahrung“.

### Geräte entfernen

Auf der Geräteseite unter **Gerät entfernen**. Mit Deinstallation startet der Agent ein kleines Skript, das Dienst, Programm und Daten entfernt. Das Gerät steht so lange als „Wird deinstalliert“ da und verschwindet erst, wenn es bestätigt, dass der Agent weg ist (ab Agent 0.95.0). Offline-Geräte bleiben als „Wird entfernt“ stehen, bis sie sich melden, höchstens 7 Tage (`Bastion__RemovalGracePeriod`). Danach wird nur der Eintrag gelöscht.

- **Bestätigung:** Der Agent bekommt zu Beginn einen einmaligen Beleg, der Server speichert davon nur den SHA-256-Wert. Mit ihm meldet das Gerät am Ende das Ergebnis an `/api/agent/uninstalled`, Zugangsdaten braucht es dafür nicht mehr. Unter Windows macht das eine Kopie des Agents in einem eigenen Temp-Ordner, in den nur SYSTEM und Administratoren schreiben dürfen und der danach verschwindet (`Uninstall/UninstallReporter.cs`), sonst der Go-Agent selbst (`removal.go`). Ohne Verbindung versucht es das Gerät 30 Minuten lang.
- **Klappt es nicht**, zeigt die Geräteseite „Deinstallation fehlgeschlagen“ mit der Ursache, dem Fehlercode, dem Log vom Gerät und einem Befehl für die Deinstallation von Hand. Kommt 20 Minuten lang keine Antwort, steht dort „Deinstallation nicht bestätigt“. Meldet sich der Agent wieder, versucht Bastion es bis zu dreimal von selbst (`Agents/Uninstalls.cs`).
- **Abbrechen** geht, solange der Agent noch nicht angefangen hat, und wieder nach einem Fehler.
- **Nur ein Rest geblieben**: Gibt es keinen Dienst des Agents mehr, nur noch Dateien, gilt er als weg. „Erneut versuchen“ entfällt dann, der Eintrag lässt sich löschen. Unter Windows löscht die einmalige Aufgabe `BastionAgentCleanup` die Ordner beim nächsten Neustart, außer der Agent ist bis dahin neu installiert (`Uninstall/RestartCleanup.cs`, ab Agent 0.95.1).
- **Agents vor 0.95.0** melden nur, dass sie anfangen. Bei ihnen verschwindet das Gerät wie früher sofort.

### Alte Geräte, Archiv und Gerät ersetzen

**Alte Geräte** (ab 0.114.0, Knopf in der Geräteliste) zeigt, was sich seit einer wählbaren Zeit nicht gemeldet hat. Von dort geht es ins **Archiv** oder endgültig weg. Archivierte Geräte bleiben samt Verlauf, Notizen und Schlüsseln in der Datenbank, kommen aber nirgends mehr vor: Ein Filter an der Datenbank lässt sie überall weg (`Agents/DeviceArchive.cs`). Offene Alarme enden dabei still. Meldet sich der Agent wieder, kommt das Gerät von selbst zurück.

**Altes Gerät ersetzen** steht im Menü des neuen Geräts unter „Gerät ändern“. Es übernimmt Tags, eigene Felder, Notizen, Ansprechpartner, Links, Zuweisungen und Ausnahmen, in denen das alte Gerät namentlich steht, Jobs, eigene Checks, die Überwachung von Netzwerkgeräten und Programme aus den Paketquellen (`Agents/DeviceReplace.cs`). Was es am neuen Gerät schon gibt, bleibt. Verlauf, gespeicherte Zugänge, Admin-Kennwörter und BitLocker-Schlüssel gehören zum alten Gerät und bleiben dort. Nach einer Neuinstallation desselben Geräts brauchst du das nicht, dafür gibt es „Gab es dieses Gerät schon?“.

### Kunden und Standorte löschen

Auch wenn noch Geräte darin sind (`Customers/PlaceDeletion.cs`). Die Rückfrage nennt alle Geräte und verlangt dann das Wort „entfernen“. Auf jedem Gerät deinstalliert sich der Agent, Netzwerkgeräte verschwinden nur aus Bastion. Dafür braucht es neben „Kunden löschen“ auch „Geräte entfernen“ und „Agent deinstallieren“.

- **Warten**: Der Kunde oder Standort steht als „Wird gelöscht“ da, bis jedes Gerät bestätigt hat, dass der Agent weg ist. Neue Geräte kommen nicht mehr hinein. Abbrechen geht jederzeit, Geräte mit schon begonnener Deinstallation verschwinden trotzdem.
- **Sofort**: Alles ist gleich gelöscht. Von jedem Gerät merkt sich Bastion Id und SHA-256-Wert des Geheimnisses (`removed_agents`). Meldet sich der Agent damit, darf er nur noch eins: sich deinstallieren (`Agents/RemovedAgents.cs`). Klappt das dreimal nicht, versucht es Bastion einmal am Tag. Das Ergebnis steht im Activity Feed. Genauso geht es weiter, wenn sich beim Warten ein Gerät 7 Tage lang nicht meldet.
- **Unbekannte Agents** bekommen den Auftrag nie, der Server lehnt sie nur mit 401 ab. Sonst verlöre man nach dem Einspielen einer älteren Datensicherung alle Agents, die sie noch nicht kennt.
- **Neuinstallation**: Findet der Installer alte Zugangsdaten, fragt er unter `/api/agent/reinstall` nach. Ist das Gerät gelöscht, vergisst Bastion den Eintrag und der Agent meldet sich neu an. Bei einem Server mit selbst signiertem Zertifikat können das nur die Go-Agents. Mit den Skripten für Windows und den großen Unix-Agent entfernst du dort zuerst den alten Agent.

Ein Gerät gilt als **online**, wenn es eine offene Verbindung hat und der letzte Heartbeat höchstens 90 Sekunden alt ist. Fährt es kontrolliert herunter, meldet der Agent das vorher und es steht als **heruntergefahren** da. In der Verfügbarkeit hat diese Zeit eine eigene Farbe und zählt nicht als Ausfall. Ein Server, der ohne diese Meldung fehlt oder nach einem Neustart nicht zurückkommt, zeigt nach 5 Minuten eine **Warnung** und nach 10 Minuten eine **Störung**. Beide Zeiten stehen unter Einstellungen → „Ausfälle & Status“, ebenso die Gründe, bei denen „Neustart ausstehend“ erscheint (`Agents/RebootRules.cs`). Im Wartungsmodus und bei ausgeschalteter Überwachung am Server gibt es beides nicht.

### Benutzer, Rechte und Zwei-Faktor-Anmeldung

- **Benutzer** (Einstellungen → Sicherheit & Zugang → „Benutzer“, `/settings/users`) haben ein Passwort (PBKDF2-Hash) und lassen sich deaktivieren. Vorgegeben sind mindestens 10 Zeichen und 15 Minuten Kontosperre nach 5 Fehlversuchen. Beides, auch Groß- und Kleinbuchstaben, Zahlen und Sonderzeichen, stellst du unter Einstellungen → „Anmeldung“ ein.
- **Rollen** (`/settings/roles`) bündeln Rechte. Jeder Benutzer hat genau eine Rolle; Rechte direkt am Benutzer kommen dazu. Rechte addieren sich, Verbote gibt es nicht. Die Rolle „Administrator“ hat immer alle Rechte und lässt sich nicht ändern.
- **Rechte** gibt es je Funktion (Geräte ansehen, bearbeiten, entfernen, Agent deinstallieren, Bildschirm ansehen, Gerät steuern, Kunden ansehen, bearbeiten, anlegen, löschen, Agent installieren, Tokens erneuern, Benutzer ansehen und verwalten, Protokoll). „Vollzugriff“ umfasst alles, auch künftige Funktionen.
- Fast alle Rechte lassen sich **auf einzelne Kunden beschränken**. Geräte ohne Standort sieht nur, wer das Recht für alle Kunden hat.
- **Zwei-Faktor-Anmeldung**: Authenticator-App (TOTP) und/oder Passkeys (WebAuthn, z. B. Windows Hello, Face ID, YubiKey), dazu 10 Wiederherstellungscodes. Admins können 2FA pro Benutzer zur Pflicht machen. Passkeys brauchen HTTPS mit Domainnamen. „Mit Passkey anmelden“ auf der Anmeldeseite ersetzt Benutzername, Passwort und zweiten Faktor, der Schlüssel muss dafür PIN, Finger oder Gesicht prüfen.
- **Automatisch abmelden** (`/settings/signin`): beim Schließen des Browsers, beim Sperren des PCs (Chrome und Edge, nach einmaliger Erlaubnis) und nach einer Zeit ohne Eingabe. Eine offene Sitzung zu einem Gerät hält die Anmeldung.
- **Neustart**: Startet der Server-Container neu, auch durch ein Update, müssen sich alle Benutzer neu anmelden. Agents verbinden sich von allein.
- Bastion verhindert, dass der letzte aktive Benutzer mit Vollzugriff verschwindet. Für den Notfall gibt es `BASTION_ADMIN_RECOVER`, auch wenn der Admin inzwischen anders heißt.
- Benutzernamen ändern und Passwörter zurücksetzen kann, wer „Benutzer verwalten“ darf. Unter Einstellungen → „Anmeldung“ wird 2FA für neue oder für alle Benutzer zur Pflicht, Ausnahmen gibt es je Benutzer.
- **Zugriff** (`/settings/access`): erlaubte oder gesperrte Länder, Erlaubt-Liste (Adressen, Netze, Hostnamen mit DynDNS), Sperrliste und automatische Sperre einer Adresse nach zu vielen Fehlversuchen (Vorgabe: 10 in einer Stunde, dann eine Stunde gesperrt, das lokale Netz ausgenommen). Die Regeln gelten für die Weboberfläche und Bastion Connect, **Agents sind immer ausgenommen**. Das Land schlägt Bastion auf dem eigenen Server in DB-IP City Lite nach. Bastion speichert nichts, womit du dich selbst aussperrst. Der Notausgang ist `BASTION_ACCESS_RULES=off`.
- **Anmeldungen** (`/settings/users/logins`, Reiter bei „Benutzer“): jede Anmeldung und jeder Fehlversuch mit Adresse, Land und Browser. Fehlversuche bestätigst du dort, oder du sperrst die Adresse. Die eigenen letzten Anmeldungen stehen unter „Mein Konto“.
- **Benachrichtigungen** (`/settings/notifications`): Fehlversuche und Sperren meldet Bastion über die eingeschalteten Kanäle, siehe [Benachrichtigungen](#benachrichtigungen).
- **Einbetten**: Andere Seiten dürfen Bastion nur dann in einem Rahmen zeigen, wenn sie unter „Anmeldung“ eingetragen sind.
- Das **Protokoll** (`/audit`) zeigt Anmeldungen, Fehlversuche und Änderungen an Benutzern, Rechten, Geräten und Kunden (12 Monate). Ab 0.113.0 hängt jeder Eintrag über eine Prüfsumme am vorigen (`Users/AuditChain.cs`). Der Schlüssel liegt als Datei im Datenverzeichnis: Wer nur die Datenbank ändern kann, fällt auf.

### Single Sign-on und Kennwort vergessen

Ab 0.113.0 (`SignIn/`), beides ab Werk aus. Einstellungen → Sicherheit & Zugang → „Single Sign-on“.

- **Anbieter:** OpenID Connect (mit Vorlagen), GitHub, SAML 2.0 und LDAP oder Active Directory (nur LDAPS oder StartTLS). Die Rückadresse zeigt Bastion auf der Seite des Anbieters.
- **Konten:** Ein vorhandenes Konto verknüpft der Benutzer selbst, nie Bastion wegen gleicher E-Mail. Neue Konten entstehen nur, wenn du es je Anbieter erlaubst. Google schickt keine Gruppen mit.
- **Anmeldung mit Kennwort sperren** geht erst, wenn sich jemand mit Vollzugriff über einen Anbieter angemeldet hat. Notausgang: `BASTION_PASSWORD_LOGIN=on`. API-Keys gelten weiter, bis das Konto deaktiviert wird.
- **Kennwort vergessen** braucht einen Kanal für E-Mail. Die Seite verrät nicht, ob es ein Konto gibt, und die Zwei-Faktor-Anmeldung bleibt nötig.

### KI-Chat

Ab 0.113.0 (`Ai/`), ab Werk aus. Unter Einstellungen → „KI-Chat“ hinterlegst du Anbieter: Claude oder alles mit der Schnittstelle von OpenAI, auch Ollama und LM Studio im eigenen Netz. Fragen und die dafür gelesenen Daten gehen an den gewählten Anbieter. Die KI hat die Funktionen des [MCP-Servers](#mcp-server) mit den Rechten des Benutzers. Ändern kann sie nur über einen Plan, den ein Mensch freigibt. Der Schalter „Änderungen ohne Rückfrage“ hebt das für alle auf, er ist ab Werk aus und geht nur in der Oberfläche.

- **Antworten** laufen auf dem Server weiter, auch wenn der Benutzer die Seite wechselt. Ein Neustart von Bastion bricht sie ab.
- **Öffentliche Chats** liest jeder mit dem Recht für den KI-Chat, weiterführen kann er nur eine Kopie.
- **Fragen nach Zeitplan** dürfen nur lesen, unabhängig vom Schalter.
- **Kundendaten verbergen** ersetzt je Anbieter Namen, IP- und E-Mail-Adressen durch Platzhalter. Ein vollständiger Schutz ist das nicht.
- **Kosten** rechnet Bastion mit den Preisen, die beim Anbieter eingetragen sind.

### Adresse des Servers

Ab 0.113.0, Agent ab 0.107.0. Unter Einstellungen → System → „Adresse des Servers“ stehen Hauptadresse und zweite Adresse (`Agents/ServerAddresses.cs`). Agents nehmen eine neue Adresse nur an, wenn dort nachweislich derselbe Server antwortet.

- **Umziehen:** neue Adresse als zweite eintragen, prüfen, tauschen. Die alte erst abschalten, wenn die Liste keine fehlenden Geräte mehr zeigt.
- **Selbst nachziehen:** Passkeys gelten je Domain und müssen neu angelegt werden. Beim Anbieter für Single Sign-on gehören beide Rückadressen eingetragen.

### API

Ab 0.93.0 lässt sich Bastion über `/api/v1` steuern. Einen API-Key legst du unter Einstellungen → „API & MCP“ an, dafür braucht es das Recht „API-Keys verwalten“. Der Key hat eine Rolle und darf genau, was sie darf, auch bei auf einzelne Kunden beschränkten Rechten. Am besten bekommt jeder Zweck einen eigenen Key mit einer eigenen, kleinen Rolle.

```bash
curl -H "Authorization: Bearer bst_…" https://<dein-server>/api/v1/me
curl -H "Authorization: Bearer bst_…" "https://<dein-server>/api/v1/devices?state=offline"
curl -X PUT -H "Authorization: Bearer bst_…" -H "Content-Type: application/json" \
     -d '{"notes":"Steht im Serverraum"}' https://<dein-server>/api/v1/devices/<id>/notes
```

- **Swagger** steht unter `/api/docs`, nur für angemeldete Benutzer. „Try it out“ ruft Bastion wirklich auf. Die Beschreibung liegt unter `/api/v1/openapi.json`, mit `?lang=en` auf Englisch.
- **Antworten** sind JSON. Beim Ändern steht `ok` und eine Meldung darin, bei Fehlern `error` mit einem Statuscode ab 400. Eine unbekannte Angabe ist ein Fehler, sie geht nicht still unter.
- **Ändern** lässt stehen, was der Aufruf nicht nennt. Ausnahmen stehen bei der Funktion.
- **Kennwörter und Schlüssel** nimmt die API an, gibt sie aber nie heraus. Was sonst fehlt, steht mit Grund auf der Einstellungsseite und in `Api/ApiLeftOut.cs`.
- **Zugriff**: Die Regeln unter Einstellungen → „Zugriff“ gelten auch für die API. Falsche Keys zählen als Fehlversuch. Je Key sind 300 Anfragen in der Minute möglich, danach kommt 429.

Die API hat keine eigene Logik: `Api/ApiRunner.cs` ruft im selben Prozess denselben Handler auf wie die Seite. Eine Funktion ist eine Zeile in `Api/Operations/`, ihre Angaben liest Bastion aus dem Handler. Kommt in der Oberfläche ein Handler dazu, verlangt ein Test die passende Zeile oder einen Eintrag in `Api/ApiLeftOut.cs`.

### MCP-Server

Ab 0.94.0 arbeiten KI-Assistenten wie Claude über `/mcp` mit Bastion. Ab 0.95.0 genügt dafür die Adresse: Das Programm öffnet Bastion, du meldest dich an, wählst eine Rolle und klickst auf „Erlauben“. Zustimmen kann, wer das Recht „API-Keys verwalten“ hat, und Bastion muss über HTTPS laufen. Verbundene Programme stehen unter Einstellungen → „API & MCP“ und lassen sich dort umbenennen und trennen. Ab 0.95.2 gibst du der Verbindung beim Erlauben einen eigenen Namen, so steht sie dann auch im Activity Feed.

Mit einem API-Key geht es weiterhin, etwa für n8n und Skripte. Soll ein Assistent nur nachsehen, gib ihm eine Rolle ohne Rechte zum Ändern.

```bash
claude mcp add --transport http bastion https://<dein-server>/mcp --header "Authorization: Bearer bst_…"
```

Für andere Programme steht die passende Konfiguration unter Einstellungen → „API & MCP“. In den Einstellungen steht auch, was über den MCP-Server nicht geht.

- **Werkzeuge**: Für das Häufigste gibt es eigene, etwa `list_devices` und `list_alarms`. Den Rest der API findet der Assistent mit `find_functions` und `describe_function` und liest ihn mit `read`. Ein Werkzeug je Funktion wären über 660, damit kommt kein Assistent zurecht.
- **Ändern** geht in zwei Schritten: `plan_change` prüft und zeigt, was sich ändert, `execute_change` führt es aus. Kann das Programm dem Benutzer selbst eine Frage stellen, verlangt Bastion vor dem Ausführen sein Ja. Sonst fragt das Programm vor dem Aufruf des Werkzeugs. Erlaube `execute_change` dort deshalb nicht dauerhaft.
- **Änderungen ohne Plan** kannst du je API-Key und je verbundenem Programm erlauben, ab Werk ist das aus und nur in der Oberfläche änderbar. Bastion fragt dann bei nichts mehr nach: Das Werkzeug `change` führt jede Änderung sofort aus, auch Löschen, Eingriffe auf Geräten, Änderungen an vielen Geräten und Skripte, und `execute_change` und `run_command` verlangen kein Ja mehr. Grenzen setzt nur noch die Rolle, gib dem Zugang deshalb eine passende. Ob der Assistent selbst vor einem Aufruf fragt, stellst du dort ein. Nach dem Umschalten braucht er ein neues Gespräch.
- **Kennwörter und Schlüssel** bekommt der Assistent nie, und API-Keys kann er weder anlegen noch ändern. Alles andere, was er liest, geht an seinen Anbieter.
- **Pläne** liegen im Arbeitsspeicher (`Api/McpPlans.cs`), ein Neustart verwirft sie.
- **Protokoll**: Fassung 2026-07-28, dazu die älteren ab 2024-11-05 (`Api/McpServer.cs`). Antworten kommen als JSON, ohne Sitzung und ohne eigenen Kanal vom Server.
- **Anmeldung für Programme**: OAuth 2.1 mit PKCE (`Api/McpSignIn.cs`, `Pages/McpConsent.cshtml`). Programme weisen sich über eine eigene Adresse aus (Client ID Metadata Documents) oder melden sich selbst an (RFC 7591). Zurück geht es nur an erlaubte Adressen (`Api/McpRules.cs`): Claude, ChatGPT, Gemini, der eigene PC und was unter „Wer sich verbinden darf“ steht. Ein Zugang gilt eine Stunde und nur für `/mcp`, erneuern lässt er sich 30 Tage lang ab der letzten Erneuerung.

### KI-Befehle

Ab 0.96.0 stehen unter „Automation“ → „KI-Befehle“ Skripte für Windows (PowerShell oder cmd), Linux und macOS (Bash). Damit kommt ein KI-Assistent weiter, wenn API und MCP-Server eine Angabe nicht haben. Du startest sie auch selbst, im „…“-Menü des Geräts oder in der Shell. Der Agent braucht dafür Version 0.93.0, auf OPNsense, NAS und Routern gibt es sie nicht.

- **KI-Freigabe**: Ein Assistent sieht nur freigegebene Befehle. Ab Werk ist keiner freigegeben, setzen lässt sich die Freigabe nur in der Oberfläche.
- **Nur lesen** läuft sofort, **Ändert etwas** nur mit Plan und deinem Ja, außer du hast dem Zugang „Änderungen ohne Plan“ erlaubt. Ob ein Skript nur liest, legst du beim Anlegen fest, Bastion prüft das nicht.
- **Eigene Skripte** schlägt der Assistent mit `run_script` vor. Der Plan zeigt das ganze Skript. Mit „Änderungen ohne Plan“ laufen sie sofort. Ändert sich ein Befehl nach dem Plan, gilt der Plan nicht mehr.
- **Ausführung** (`Commands/AiCommandService.cs`, im Agent `Actions/ScriptRunner.cs` und `unix/basics/command.go`): als SYSTEM bzw. root, höchstens eine Stunde, mit bis zu 100.000 Zeichen Ausgabe. Ein Aufruf wartet bis zu 45 Sekunden, danach holt der Assistent die Ausgabe mit `get_command_run`.
- **Verlauf**: Skript und Ausgabe stehen 90 Tage im Activity Feed, änderbar unter „Daten & Aufbewahrung“. Ein Skript sollte deshalb keine Kennwörter enthalten oder ausgeben. Was ein Assistent liest, geht an seinen Anbieter.
- **Rechte**: „KI-Befehle ausführen“, „Eigene Skripte der KI“ und „KI-Befehle verwalten“, nach dem Update nur im Vollzugriff. Ist an einem Gerät das Terminal gesperrt, laufen dort auch keine KI-Befehle.

## Server betreiben (Docker)

Voraussetzungen: Docker mit Compose und ein DNS-Name für den Server. Für HTTPS gibt es drei Wege, siehe [HTTPS](#https).

Einrichten und Starten steht im [Schnellstart](#schnellstart).

Danach ist die Weboberfläche unter `https://<dein-server>/` erreichbar. Beim ersten Start legt Bastion aus `BASTION_ADMIN_USER` / `BASTION_ADMIN_PASSWORD` den ersten Administrator an. Weitere Benutzer, Rollen und Rechte verwaltest du danach in der Weboberfläche.

Die Datenbank-Migrationen laufen beim Start des Servers automatisch. Die Datenbank ist nicht nach außen freigegeben.

**Fertiges Image statt selbst bauen:** GitHub Actions baut für jede Version ein Image für amd64 und arm64 unter `ghcr.io/dermilderjoghurt/bastion-rmm`. Ist es öffentlich, reichen `docker compose pull && docker compose up -d`. Verlangt die Registry eine Anmeldung, baust du es wie im Schnellstart selbst.

### HTTPS

Agents sprechen nur per `https://` mit dem Server. Es gibt vier Möglichkeiten:

1. **Reverse Proxy (empfohlen, z. B. Caddy auf der OPNsense).** Der Proxy holt das Let's-Encrypt-Zertifikat und leitet an den Server per HTTP weiter. In der `.env`:
   ```
   BASTION_TLS_MODE=Off
   BASTION_TRUSTED_PROXIES=192.168.1.1   # IP, mit der der Proxy beim Server ankommt
   ```
   Der Proxy zeigt auf `http://<docker-host>:80` (bzw. `BASTION_HTTP_PORT`). WebSockets müssen durchgereicht werden, Caddy macht das automatisch. Nur der vertrauten Proxy-IP werden `X-Forwarded-For/-Proto/-Host` geglaubt; der HTTP-Port des Servers sollte nur für den Proxy erreichbar sein. Statt in der `.env` geht das auch unter Einstellungen → „Zugriff“, dort meldet sich Bastion, wenn ein Proxy davorsteht, dem es noch nicht vertraut.
2. **Zertifikat in Bastion** (ab 0.113.0, `Tls/`). Einstellungen → System → „Zertifikat des Servers“: hochladen (PFX oder PEM) oder von Let's Encrypt holen, über Port 80 oder über DNS. Ein neues Zertifikat ist erst vorgemerkt, du stellst dann ohne Neustart um und kannst zurück. Agents ab 0.108.0 nehmen es an, wenn der Server nachweist, dass er der eigene ist. Ältere mit festem Fingerabdruck zeigt die Seite vorher an.
3. **Dateien.** `fullchain.pem` und `privkey.pem` (PEM) nach `./certs` legen. Der Server lädt sie bei Änderung automatisch neu (z. B. nach `certbot renew`).
4. **Selbstsigniert.** Liegt kein Zertifikat in `./certs`, erzeugt der Server beim ersten Start ein selbstsigniertes Zertifikat (gespeichert im Volume `server-data`, bleibt also gleich). Die Weboberfläche und das Server-Log zeigen den SHA-256-Fingerabdruck. Den gibt man den Agents bei der Installation mit, dann vertrauen sie genau diesem Zertifikat. Mit `BASTION_HOSTNAME` kommen zusätzliche Namen/IPs ins Zertifikat.

#### Caddy auf der OPNsense

Plugin `os-caddy`, Anleitung: [docs.opnsense.org: Caddy](https://docs.opnsense.org/manual/how-tos/caddy.html).

1. **Services → Caddy Web Server → General Settings:** Enabled, ACME-E-Mail eintragen, Auto HTTPS an.
2. **Reverse Proxy → Domains:** `https://rmm.example.de`, Zertifikat Auto HTTPS. Der DNS-Name muss auf die WAN-IP zeigen.
3. **Reverse Proxy → Handlers:** Domain `https://rmm.example.de`, Upstream Protocol `http://`, Upstream Domain = IP des Docker-Hosts, Upstream Port = `BASTION_HTTP_PORT` (Standard 80).
4. Die OPNsense-Weboberfläche darf nicht auf 80/443 liegen, und auf WAN müssen 80 und 443 zur Firewall erlaubt sein (siehe Anleitung oben).

**Nur zum lokalen Testen ohne TLS:** `cp docker-compose.override.example.yml docker-compose.override.yml`, dann läuft der Server nur per HTTP auf Port 8080. Agents brauchen dafür `AllowInsecureHttp=true`.

### Konfiguration

| Variable | Bedeutung |
|---|---|
| `POSTGRES_PASSWORD` | Passwort der Datenbank |
| `BASTION_ADMIN_USER`, `BASTION_ADMIN_PASSWORD` | Erster Administrator, wird beim ersten Start übernommen. Ohne Passwort: Ersteinrichtung unter `/setup` mit Code aus dem Log |
| `BASTION_ADMIN_RECOVER` | `true` = Notfall: setzt diesen Benutzer beim Start zurück (Passwort aus `.env`, 2FA entfernt, Vollzugriff). Danach wieder `false` |
| `BASTION_ENROLLMENT_TOKEN` | Optional: globales Token für neue Agents ohne Standort. Jeder Standort hat zusätzlich ein eigenes Token (Weboberfläche, Kunden & Standorte) |
| `BASTION_HTTPS_PORT`, `BASTION_HTTP_PORT` | Ports auf dem Host (Standard 443 und 80) |
| `BASTION_TLS_MODE` | `Auto` (eigenes oder selbstsigniertes Zertifikat) oder `Off` (nur HTTP, hinter Reverse Proxy) |
| `BASTION_TRUSTED_PROXIES` | IPs/Netze des Reverse Proxys, z. B. `192.168.1.1` oder `192.168.1.0/24` |
| `BASTION_ACCESS_RULES` | `off` = Notausgang: Länderregel, Erlaubt- und Sperrliste gelten nicht, falls du dich ausgesperrt hast. Danach wieder herausnehmen |
| `BASTION_PASSWORD_LOGIN` | `on` = Notausgang: Die Anmeldung mit Kennwort geht auch, wenn unter „Single Sign-on“ alles andere gesperrt ist. Danach wieder herausnehmen |
| `BASTION_PUBLIC_URL` | Öffentliche Adresse für die Installationsbefehle, z. B. `https://rmm.example.de` (leer: aus der Anfrage). Was unter Einstellungen → „Adresse des Servers“ steht, geht vor, dort gibt es auch eine zweite Adresse |
| `BASTION_HOSTNAME` | Zusätzliche Namen/IPs für das selbstsignierte Zertifikat |
| `BASTION_AGENT_AUTO_UPDATE` | Agents aktualisieren sich auf die freigegebene Version (Standard `true`) |
| `BASTION_SOURCE_URL` | Ziel des Links „Quellcode“ in der Weboberfläche. Wer Bastion ändert und anderen bereitstellt, trägt sein Repository ein |
| `DEMO_MODE` | `true` = öffentliche Demo mit erfundenen Daten, siehe [Demo](#demo) (Standard `false`) |
| `TZ` | Zeitzone für Anzeige und Logs, solange unter Einstellungen → „Sprache & Zeit“ keine gewählt ist |

### Demo

Mit `DEMO_MODE=true` in der `.env` zeigt Bastion sich selbst: sieben erfundene Firmen, 48 Geräte mit Inventar, Schwachstellen, Netzwerkgeräte und Verlauf. Das ist für einen öffentlichen Server gedacht, auf dem jeder Bastion ausprobieren darf.

1. Einen eigenen Server mit leerer Datenbank nehmen. 2 GB Arbeitsspeicher reichen, wenn das Image nicht dort gebaut wird (`docker compose pull` statt `--build`).
2. In der `.env` setzen: `DEMO_MODE=true`, `POSTGRES_PASSWORD` und HTTPS wie unter [HTTPS](#https). Steht ein Reverse Proxy davor, muss er in `BASTION_TRUSTED_PROXIES` stehen, sonst teilen sich alle Besucher dieselbe Begrenzung der Zugriffe.
3. `docker compose up -d`. Nach etwa einer Minute geht die Anmeldung mit **admin / Admin**. Beide Felder und der Code für den zweiten Faktor sind schon ausgefüllt.

Was anders ist als im normalen Betrieb:

- Aufträge an Geräte spielt der Server nach: Dienste, Updates, Software, VMs, Chat, Scans und mehr. Fernwartung, Shell und Dateibrowser gibt es nicht, weil kein echtes Gerät dahintersteht.
- Echte Agents können sich nicht verbinden, der Server ruft nichts aus dem Internet ab und nimmt keine Dateien an. Benutzer, Kennwörter, Branding und Paketquellen lassen sich nur ansehen.
- Jede Nacht um 4 Uhr und über **Demo zurücksetzen** entsteht alles neu. Der Server beendet sich dafür und Docker startet ihn wieder, `restart: unless-stopped` aus der Compose-Datei muss also bleiben.
- Adressen der Besucher stehen nicht im Activity Feed.

Auf einer Datenbank mit echten Daten startet der Demo-Modus nicht, und eine Demo-Datenbank startet nicht im normalen Betrieb.

## Agent installieren

**Am einfachsten über die Weboberfläche:** Menüpunkt **Agent installieren**. Dort gibt es für jede Plattform das Paket zum Herunterladen und einen fertigen Einzeiler mit Server-Adresse und Enrollment-Token, der auf dem Gerät Paket laden, entpacken und installieren erledigt:

- Windows: in einer PowerShell als Administrator einfügen.
- Linux und macOS: im Terminal einfügen, fragt nach dem sudo-Passwort.

Der Download-Link im Befehl ist 24 Stunden gültig und gilt nur für die jeweilige Plattform; danach die Seite neu laden. Ohne gültigen Link oder Anmeldung liefert der Server keine Pakete aus. Die Pakete stecken im Server-Image (Ordner `/app/agents`), der Server arbeitet also immer mit ihnen zusammen. Bei selbstsigniertem Zertifikat funktioniert der Einzeiler nicht (die Zertifikatsprüfung beim Download schlägt fehl); dann das Paket im Browser laden und wie unten installieren.

Jedes Paket enthält eine einzelne, eigenständige Programmdatei (keine .NET-Installation nötig) und die Installationsskripte. GitHub Actions legt dieselben Pakete zusätzlich als Artefakte `bastion-agent-<plattform>` ab. Manuelle Installation nach dem Entpacken:

| Plattform | Installation |
|---|---|
| Windows (x64, ARM64) | PowerShell als Administrator: `.\install.ps1 -ServerUrl https://rmm.example.de -EnrollmentToken <TOKEN>` |
| Linux (x64, ARM64) | `sudo ./install.sh https://rmm.example.de <TOKEN>` (systemd) |
| macOS (Intel, Apple Silicon) | `sudo ./install.sh https://rmm.example.de <TOKEN>` (launchd) |
| OPNsense, NAS, Router, Linux ohne systemd | als root `./bastion-agent install https://rmm.example.de <TOKEN>` |
| Home Assistant OS | als App, siehe [Home Assistant OS](#home-assistant-os) |

Bei selbstsigniertem Server-Zertifikat den Fingerabdruck anhängen: unter Windows `-ServerCertificateThumbprint <FINGERABDRUCK>`, unter Linux/macOS als drittes Argument.

Ein Token ohne Skript legst du unter „Installations-Tokens“ an, auch für alle Systeme und mit begrenzter Zahl an Verwendungen. Es wird danach nicht mehr angezeigt.

Das Skript prüft vorher Rechte, System, Server und Token. Es ersetzt einen vorhandenen Agent erst, wenn das neue Paket vollständig da ist, und stellt bei einem Fehler den alten wieder her. Am Ende wartet es, bis der Agent verbunden ist. Ist der Agent schon für diesen Server eingerichtet, ändert es nichts, außer mit `-Force` bzw. `--force`. Deshalb darf es auch bei jedem Start laufen, zum Beispiel als Startskript einer Gruppenrichtlinie. Dafür unter „Installations-Tokens“ ein unbegrenztes Token anlegen.

| Code | Bedeutung |
|---|---|
| 0 | Agent läuft |
| 1 | Falscher Aufruf oder unerwarteter Fehler |
| 2 | Keine Administratorrechte |
| 3 | Gerät nicht unterstützt |
| 4 | Server nicht erreichbar |
| 5 | Token ungültig, abgelaufen oder aufgebraucht |
| 6 | Paket nicht geladen oder beschädigt |
| 7 | Installation gescheitert, ein vorhandener Agent läuft weiter |
| 8 | Installiert, aber noch nicht mit dem Server verbunden |

Pfade:

| | Programm | Daten (config.json, state.json) |
|---|---|---|
| Windows | `C:\Program Files\BastionRMM` | `C:\ProgramData\BastionRMM` (nur SYSTEM/Administratoren) |
| Linux | `/opt/bastion-agent` | `/var/lib/bastion-agent` (nur root) |
| macOS | `/usr/local/bastion-agent` | `/Library/Application Support/BastionRMM` (nur root) |
| OPNsense, NAS und andere | je nach System, siehe [Kleiner Agent](#kleiner-agent-für-opnsense-nas-und-router) | |

### Agent deinstallieren

Der Agent verschwindet auf jedem Weg restlos, mit Dienst, Programm, Daten, Log, Zugangsdaten und Verknüpfungen (ab Agent 0.72.0):

- **In Bastion**: „Gerät entfernen“, siehe [Geräte entfernen](#geräte-entfernen).
- **Unter Windows** über „Installierte Apps“.
- **Mit dem Skript**, auch wenn der Agent nicht mehr startet oder der Server ihn nicht mehr kennt. Den Befehl zeigt **Agent installieren** → „Deinstallieren“. Der Server liefert die Skripte ohne Anmeldung unter `/uninstall/windows.ps1`, `/uninstall/linux.sh`, `/uninstall/macos.sh` und `/uninstall/small.sh`, außerdem liegen sie in `packaging/`, in jedem Agent-Paket und an den Agent-Releases auf GitHub.

Das Skript fragt einmal nach, mit `-Quiet` (Windows) oder `--yes` (Linux, Mac) nicht. Ist der Agent erreichbar, meldet er sich ab, und am Gerät steht „Agent deinstalliert“. Aus der Liste nimmst du es mit „Gerät entfernen“.

- RustDesk wird nur entfernt, wenn Bastion es installiert hat.
- Aufgaben, die du mit Bastion angelegt hast, gehören zum Gerät und bleiben. Das Skript nennt sie am Ende.
- Nach einer Neuinstallation bekommt das Gerät seinen alten Eintrag von selbst zurück (ab 0.91.0, `Agents/AutomaticReturn.cs`), wenn die MAC-Adresse und dazu die Seriennummer oder die Geräte-Kennung übereinstimmen, beide zum selben Kunden gehören und genau ein alter Eintrag passt, der offline ist. Das prüft Bastion nach jedem vollständigen Inventar in den ersten 24 Stunden. In jedem anderen Fall schlägt die Geräteseite den alten Eintrag zum Übernehmen vor, zum Beispiel bei geklonten VMs. Die Geräte-Kennung (ab 0.92.0) ist die UUID aus dem BIOS, unter Hyper-V die Kennung der VM. Linux-Geräte ohne eine, etwa LXC-Container und Raspberry Pis, melden ab Agent 0.92.0 eine aus `/etc/machine-id` abgeleitete, Docker-Container keine.
- Seriennummer, Kennung und MAC-Adresse meldet der Agent selbst. Wer ein gültiges Installations-Token hat und diese Angaben eines Geräts kennt, das gerade aus ist, kann dessen Eintrag übernehmen. Wer das nicht möchte, schaltet es unter Einstellungen → „Inventar & Aufträge“ aus. Jede Übernahme steht im Activity Feed.

Vor dem Klonen einer VM den Datenordner löschen, sonst melden sich alle Klone mit denselben Zugangsdaten.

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

`scripts/test-agent-update.sh` prüft unter Linux, ob sich veröffentlichte ältere Agents am Server aus diesem Stand noch selbst aktualisieren. GitHub führt das bei jedem Build aus, bevor das Image entsteht.

Neue Datenbank-Migration:

```bash
dotnet tool restore
dotnet ef migrations add <Name> -p src/Bastion.Server -o Data/Migrations
```

## CI/CD

`.github/workflows/build.yml`:

- **Build und Test** bei jedem Push und Pull Request.
- **Server-Image** für `linux/amd64` und `linux/arm64` (enthält alle Agent-Pakete für den Download in der Weboberfläche), Push nach `ghcr.io/dermilderjoghurt/bastion-rmm` (nicht bei Pull Requests). Tags: `latest` und `main` für den Hauptzweig, `1.2.3` und `1.2` für Git-Tags `v1.2.3`, außerdem der kurze Commit-Hash.
- **Agent-Pakete** für `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64` als Build-Artefakte.

### Releases

Ein **GitHub-Release** enthält alle sechs Agent-Pakete (Windows als ZIP, Linux/macOS als tar.gz) plus `SHA256SUMS`, Versionshinweise aus den gemergten Pull Requests, und das Server-Image bekommt die Tags `X.Y.Z` und `X.Y`. Versionen mit Suffix (z. B. `1.0.0-rc.1`) werden als Vorabversion markiert und bekommen kein `X.Y`-Image-Tag.

Es gibt zwei Versionsnummern: die des Servers (`<Version>` in `src/Bastion.Server/Bastion.Server.csproj`), nach der auch das Release heißt, und die des Agents (`<AgentVersion>` in `AgentVersion.props`). Die Agent-Version nur anheben, wenn sich am Agent etwas ändert, und dann auch `packaging/agent-notes.txt` anpassen. `.github/scripts/agent-version.sh` meldet einen Fehler, wenn das vergessen wurde. Server-Builds ohne Release heißen `<Version>-ci.<Laufnummer>`.

#### Release erstellen

Normalerweise über die Versionsnummer: `<Version>` in `src/Bastion.Server/Bastion.Server.csproj` auf die neue Version setzen (z. B. `0.2.0`), oben in `CHANGELOG.md` (Deutsch) und `CHANGELOG.en.md` (Englisch) einen Abschnitt `## [0.2.0] - JJJJ-MM-TT` ergänzen und nach `main` bringen. Der Release-Text kommt aus diesen Abschnitten; fehlt der deutsche, erzeugt GitHub ihn aus den gemergten PRs. Gibt es den Tag `v0.2.0` noch nicht, legt der Workflow ihn auf diesem Commit an und baut das Release im selben Lauf. Weitere Pushes auf `main` mit derselben Version erzeugen kein Release mehr.

Alternativ von Hand einen Tag `vX.Y.Z` pushen oder auf GitHub unter **Releases → Draft a new release** anlegen. Der Workflow hängt die Pakete dann an dieses Release an.

#### Agent veröffentlichen

`.github/workflows/agent-release.yml` läuft, sobald auf `main` eine neue `<AgentVersion>` steht, oder von Hand über **Actions → Agent veröffentlichen → Run workflow**. Der erste Teil baut das Paket ohne Zugriff auf den Schlüssel. Der zweite wartet auf die Freigabe des Herausgebers, signiert dann das Paket und legt das Release `agent-vX.Y.Z` an. Ohne Schlüssel endet er mit einem Hinweis und veröffentlicht nichts.

#### Eigener Schlüssel

Nur nötig, wenn du eigene Agents herausgibst. Einmalig auf einem Linux-Rechner:

```bash
openssl genpkey -algorithm ed25519 -out agent-release.pem                            # privater Schlüssel
openssl pkey -in agent-release.pem -pubout -outform DER | tail -c 32 | base64        # öffentlicher Schlüssel
```

1. Im Repository unter **Settings → Environments** die Umgebung `agent-release` anlegen, **Required reviewers** mit dem eigenen Konto einschalten und unter **Deployment branches** nur `main` erlauben.
2. In dieser Umgebung das Secret `AGENT_RELEASE_KEY` mit dem ganzen Inhalt von `agent-release.pem` anlegen.
3. Den öffentlichen Schlüssel als `PublisherKey.Base64` in `src/Bastion.Shared/Extensions/ExtensionPackage.cs` eintragen oder unter **Einstellungen → Agent-Version → Einstellen** hinterlegen.
4. `agent-release.pem` offline aufheben und vom Rechner löschen. Wer die Datei hat, kann Agents für alle Server anbieten, die dem Schlüssel vertrauen. Geht sie verloren, muss jeder Betreiber einen neuen öffentlichen Schlüssel eintragen.

## Lizenz

Bastion RMM ist freie Software unter der [GNU Affero General Public License 3.0](LICENSE). Du darfst es nutzen, ändern und weitergeben, auch geschäftlich. Gibst du eine geänderte Fassung weiter oder lässt andere sie über das Netz benutzen, musst du ihnen deren Quellcode unter derselben Lizenz anbieten. Der Link „Quellcode“ unten in der Seitenleiste ist dafür gedacht (`BASTION_SOURCE_URL`).

Es gibt keine Gewährleistung. Teile von anderen und ihre Lizenzen stehen in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Geplant

- Fernwartung: schnellere Aufnahme unter Windows (DXGI), Hardware-Videoencoder, virtuelles Display
- Weitere Sensoren
- Signierte Skripte (Ed25519)
