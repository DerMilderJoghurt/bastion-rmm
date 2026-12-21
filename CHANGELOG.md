# Changelog

Alle nennenswerten Änderungen an Bastion RMM. Format nach [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), Versionen nach [SemVer](https://semver.org/lang/de/).
English version: [CHANGELOG.en.md](CHANGELOG.en.md)

## [0.2.0] - 2026-12-21

### Neu
- Neues Design der Weboberfläche: Seitenleiste mit Navigation, Kopfzeile, Kennzahlen (Geräte gesamt, online, offline) und Geräteliste als Karte. Die Gestaltung orientiert sich an OpenRMM, nutzt aber eigene Farben, ein eigenes Logo und eigenen Code.
- Unten links in der Seitenleiste und auf der Anmeldeseite steht die installierte Server-Version.
- Umschalter für helles und dunkles Farbschema (Dunkel ist Standard, die Wahl bleibt im Browser gespeichert).
- Auf schmalen Bildschirmen klappt die Seitenleiste über ein Menü auf.

## [0.1.1] - 2026-12-21

### Behoben
- Windows: Die Dienstbeschreibung zeigt Umlaute wieder richtig an („Agent für Bastion RMM“ statt „Agent fÃ¼r Bastion RMM“). Ein erneuter Installationslauf korrigiert auch bereits installierte Geräte.

## [0.1.0] - 2026-12-21

### Neu
- Erste Version: Server (ASP.NET Core, PostgreSQL) als Docker-Image und Agent für Windows, Linux und macOS (x64 und ARM64).
- Agenten melden sich per Enrollment-Token an und zeigen sich in der Geräteliste mit Betriebssystem, CPU, Arbeitsspeicher und Online-Status.
- Seite „Agent installieren“ mit Download der Agent-Pakete und fertigem Installationsbefehl für jede Plattform.
- Betrieb hinter einem Reverse-Proxy wie Caddy ohne eigenes Zertifikat, wahlweise mit eigenem oder selbstsigniertem Zertifikat.
- Agenten können das Server-Zertifikat per Fingerabdruck festhalten (Pinning).
- Versionierte Releases mit Agent-Paketen und Prüfsummen, Server-Image mit Versions-Tag.
