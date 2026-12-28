# Neuer Sensor ohne Server-Update

Ziel: Der Sensor kommt als signiertes Paket über das GitHub-Release `sensors`. Bastion-Server holen ihn selbst (ab Werk alle 6 Stunden oder über „Jetzt suchen“) und bauen Dialog, Grenzwerte, Diagramm und Kacheln aus seiner JSON-Datei. **Der Webdienst wird dafür nicht geändert und bekommt keine neue Version.**

## Zuerst prüfen: Geht es ohne Server-Update?

| Der Sensor … | Ohne Server-Update? |
|---|---|
| misst selbst auf dem Gerät oder von dort im Netz | ja, so bauen |
| wertet ein Gerät über SNMP aus und muss sich etwas merken | ja, ab Bastion 0.110.0, siehe „Sensor, den der Server ausführt“ |
| wertet andere Daten aus, die der Server schon hat (`"server": true` ohne eigene DLL, `Checks/Server/`) | nein, der Code steckt im Server |
| braucht neue Feldtypen, eine eigene Ansicht, eine Seite, ein Recht oder eine Tabelle | nein |
| braucht eine geänderte Schnittstelle `ISensor` | nein |

Bei „nein“ nicht einfach anfangen: Grund nennen, eine Lösung vorschlagen, die auf dem Gerät misst, und fragen.

## Was entsteht

1. **`src/Bastion.Sensors.<Name>/`** nach dem Muster von `Bastion.Sensors.Ping`:
   - `.csproj` genauso, mit `Private="false"` bei `Bastion.Shared`
   - `sensor.json` mit allen Angaben
   - Klasse mit `ISensor.MeasureAsync`, dieselbe wie in `entry`
2. **Go-Gegenstück** in `src/Bastion.Agent.Go/unix/checks/`, eingetragen in `builtIn` und `builtInVersion` (`sensors.go`) mit derselben Version. Pflicht für jeden Sensor, ein Test verlangt es.
3. **Projekt** in `BastionRmm.slnx`, Tests in `tests/Bastion.Tests/` und in Go. Der Verweis im Testprojekt ist erlaubt.
4. **`<AgentVersion>`** in `AgentVersion.props` anheben und `packaging/agent-notes.txt` anpassen, weil sich Go-Code ändert und die CI das prüft. Vorhandene Agents ab 0.91.0 brauchen das Update nicht, sie laden den Sensor einzeln nach.

## Was unverändert bleibt

- Alles in `src/Bastion.Server/`, auch `<Version>`, `Bastion.Server.csproj`, `Languages/en.json` und Migrationen. Zwei Ausnahmen, beide ohne neue Server-Version: `AgentVersion` in `Demo/DemoInventory.cs` muss zu `AgentVersion.props` passen (ein Test verlangt es), und `Sensors/plans.json`, falls sich der Text einer Vorschau ändern soll. Vorhandene Sensoren blendet Bastion dort selbst aus.
- `Dockerfile`: Der neue Sensor kommt nicht ins Image.
- `src/Bastion.Shared/`: Der Sensor läuft in schon installierten Agents mit deren `Bastion.Shared`. Nur benutzen, was es dort in der Version aus `minAgent` schon gab.
- Der Server kennt den Sensor nicht beim Namen: keine Sonderfälle nach `id`, keine Vorlage, keine Demo-Daten. Das kann später mit einem normalen Server-Release kommen.

## Regeln für `sensor.json`

- `format` 1, `api` 1, `version` beginnt bei `1.0.0`. `id`: klein, 2 bis 32 Zeichen, nur Buchstaben, Ziffern und Bindestrich, danach nie ändern. Steht der Sensor in `plans.json`, dieselbe `id` nehmen.
- **`minServer` so niedrig wie möglich**, nie die aktuelle Version aus Gewohnheit, sonst brauchen ältere Server doch ein Update:

  | Benutzt | mindestens |
  |---|---|
  | nur Grundfunktionen | 0.76.0 |
  | `network`, `Detail`, Status `NotAvailable` | 0.83.0 |
  | Felder mit `secret` oder `when` | 0.86.0 |
  | `usesLimits`, Liste der Einzelteile | 0.92.0 |

- **`minAgent`: 0.91.0**, ab da laden auch Linux, macOS, FreeBSD und NAS Sensoren nach. Höher nur, wenn der Sensor etwas aus einem neueren Agent braucht.
- Feldtypen: `text`, `host`, `number`, `switch`, `choice`. Kennwörter als `text` mit `"secret": true`, ohne Vorgabewert.
- Läuft er nur auf manchen Systemen: `platforms` (`windows`, `linux`, `macos`). Das Go-Gegenstück meldet dort, wo es nichts messen kann, „Nicht verfügbar“.
- Alle deutschen Texte, auch die Meldungen des Sensors, stehen übersetzt unter `texts.en` im Sensor selbst, nicht in `en.json`.

## Regeln für den Code

- Paket enthält nur `sensor.json` und die eine DLL (je höchstens 4 MB): **keine zusätzlichen NuGet-Pakete**.
- Nur lesen, am Gerät nichts ändern. `CancellationToken` beachten, Zeitlimit aus `timeoutSeconds` einhalten.
- Grenzwerte bewertet der Agent. Der Sensor liefert Werte unter den Schlüsseln aus `values`.
- Nicht messbar: Ausnahme oder `Unknown`. Gibt es das am Gerät nicht: `NotAvailable`, das löst keinen Alarm aus.
- C# und Go liefern dieselben Schlüssel, Einheiten und Meldungen.
- Keine Kennwörter in Meldung, `Detail` oder Log.

## Sensor, den der Server ausführt

Vorbild: `src/Bastion.Sensors.WatchGuard`. Bastion liest das Gerät über SNMP und merkt sich den Stand, das Paket wertet nur aus.

- `"server": true` in der `sensor.json`, `minServer` mindestens 0.110.0. `entry` nennt eine Klasse mit `ISnmpSensor` statt `ISensor`.
- Kein Go-Gegenstück und keine neue Agent-Version, denn auf dem Gerät läuft nichts davon.
- Der Sensor greift nicht auf Netz, Dateien oder Datenbank zu. Er bekommt alles in `SnmpSensorInput` und gibt Ergebnis, Gemerktes und Zeilen fürs Log zurück.
- Gemerktes ist JSON unter eigener Verantwortung: Eine neue Fassung muss lesen, was die alte geschrieben hat, und umgekehrt, weil sich eine Fassung zurückziehen lässt.
- Meldungen des Geräts (SNMP-Traps): `traps` nennt das Auswahlfeld, das sie einschaltet, ab Werk `off`.
- `ISnmpSensor` und seine Typen nur erweitern, nie ändern. Sonst laufen vorhandene Pakete nicht mehr.

## Prüfen

```bash
dotnet build src/Bastion.Sensors.<Name> -v q 2>&1 | tail -15
dotnet test tests/Bastion.Tests --filter "FullyQualifiedName~Sensor" 2>&1 | tail -20
(cd src/Bastion.Agent.Go && go vet ./... && go test ./unix/checks/... 2>&1 | tail -20)
./.github/scripts/agent-version.sh
git status --short src/Bastion.Server src/Bastion.Shared Dockerfile   # nur DemoInventory.cs, höchstens noch plans.json
```

## Veröffentlichen

1. Nach `main` bringen. `sensor-release.yml` startet, weil eine `sensor.json` neu ist, und baut Paket und Programme.
2. Der Benutzer gibt auf GitHub unter Actions die Umgebung `agent-release` frei. Erst danach wird signiert und veröffentlicht. Die neue Agent-Version wartet getrennt davon auf ihre eigene Freigabe.
3. In Bastion: Einstellungen → „Sensoren & Checks“ → „Jetzt suchen“, dann zuerst an einem Testgerät ausprobieren.

Spätere Änderung am Sensor: `version` in `sensor.json` und in `builtInVersion` anheben, sonst wird nichts veröffentlicht.

## Antwort am Ende

Kurz: was der Sensor misst, `minServer` und `minAgent` mit Grund, ob der Server unverändert blieb, was nicht getestet ist.
