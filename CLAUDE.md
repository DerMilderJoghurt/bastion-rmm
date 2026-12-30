# Bastion RMM

Selbst gehostetes RMM. Server: ASP.NET Core (.NET 10), Razor Pages, SignalR, EF Core, PostgreSQL. Agents: Windows in C#, Linux/macOS/OPNsense/NAS in Go. Frontend: reines JS und CSS, kein Framework, kein Build. Oberfläche, Kommentare und Commits auf Deutsch.

## Token sparen

Nie ganz lesen, nur mit `grep -n` suchen und dann den Ausschnitt lesen:
- `src/Bastion.Server/Languages/en.json` (2,3 MB), `wwwroot/css/site.css` (570 KB)
- `CHANGELOG.md`, `CHANGELOG.en.md` (je 300 KB): für neue Einträge reichen die ersten 40 Zeilen
- `README.md` (137 KB): `grep -n '^##' README.md`, dann nur den passenden Abschnitt
- Dateien über 40 KB, z. B. `Pages/Devices/Details.cshtml`, `Data/BastionDbContext.cs`, `Users/PermissionCatalog.cs`, `Contracts/Dtos.cs`

Gar nicht lesen oder durchsuchen: `Data/Migrations/` (28 MB, erzeugt), `wwwroot/lib/`, `Discovery/vendors.txt.gz`, `bin/`, `obj/`.

- Suche auf einen Ordner eingrenzen, erst `grep -l`, Ausgaben mit `| cut -c1-200 | head -40` kürzen (lange Zeilen).
- `git diff --stat` vor `git diff`; Migrationen und `en.json` aus Diffs ausschließen.
- Build und Tests nur mit gekürzter Ausgabe, erst der betroffene Test, am Ende einmal alle.
- Keine Dateien zur Kontrolle neu lesen, keinen ganzen Code in der Antwort wiederholen. Antwort: was geändert, was offen, kurz.

## Wo liegt was

| Pfad | Inhalt |
|---|---|
| `src/Bastion.Server/Pages/` | Seiten; Gerät: `Devices/Details.*.cs` und `_*Tab.cshtml`; Einstellungen: `Settings/` |
| `src/Bastion.Server/wwwroot/js/` | je Seite oder Bereich eine Datei |
| `src/Bastion.Server/<Bereich>/` | Logik je Thema, z. B. `Patching`, `Checks`, `Jobs`, `Upkeep` (Wartung, Sicherung), `Remote` |
| `src/Bastion.Server/Agents/` | `AgentHub.cs` (Verbindung), `AgentFeatures.cs` (Mindestversionen) |
| `src/Bastion.Server/Data/` | Entities und `BastionDbContext.cs` |
| `src/Bastion.Server/Api/` | REST in `Operations/`, MCP in `Mcp*.cs` |
| `src/Bastion.Server/Library/` | Skriptbibliothek und SNMP-Vorlagen, Seiten in `Pages/Scripts/` |
| `src/Bastion.Server/Workflows/` | Workflows: Auslöser und Schritte in `WorkflowCatalog.cs`, Ablauf in `WorkflowEngine.cs` |
| `src/Bastion.Server/Blocks/` | Fertige Aktionen: mitgelieferte Skripte in `Scripts/`, Felder und Systeme in `BlockCatalog.cs`; laufen in Jobs, Workflows und Vorgaben |
| `src/Bastion.Server/Baselines/` | Vorgaben: Aktionen über Zuweisungen prüfen, durchsetzen, zurückstellen |
| `src/Bastion.Server/Notifications/` | Benachrichtigungen: Regeln `NotifyRule.cs`, was wann rausgeht `NotifyPlan.cs`, Ablauf `NotifyWatch.cs`, Versand `Notifier.cs` |
| `src/Bastion.Server/SignIn/` | Single Sign-on (OpenID, GitHub, SAML, LDAP), Kennwort vergessen, welche Wege der Anmeldung offen sind |
| `src/Bastion.Server/Community/`, `Sharing/` | Teilen über das Repo bastion-community, Export und Import mit Namen statt Kennungen |
| `src/Bastion.Server/Ai/` | KI-Chat: Anbieter, Gespräch, Freigabe. Ändern darf die KI nur über einen Plan (`AiChats.Offered`), außer der Schalter „Änderungen ohne Rückfrage“ ist an |
| `src/Bastion.Server/Credentials/` | Zugänge für SSH und RDP: Vererbung, Test, Anmeldung |
| `src/Bastion.Server/Tls/` | Zertifikat des Servers und Let's Encrypt (`Certificates/` sind die der Geräte) |
| `src/Bastion.Server/Backups/` | Sicherungen der Geräte und VMs ohne Backup |
| `src/Bastion.Server/Microsoft365/` | Microsoft 365 je Kunde: Einrichten `MicrosoftSetup.cs` (auch für E-Mail), Lesen `M365Reader.cs`, Ändern `M365Changes*.cs` (nur wenn „Verwalten“ an ist), Checks `M365Sensors.cs`. Rechte auf Inhalte von E-Mails und Dateien nie dazunehmen |
| `src/Bastion.Server/Demo/` | Beispieldaten und Sperren der Demo |
| `src/Bastion.Shared/Contracts/` | DTOs und Protokoll zwischen Server und Agent |
| `src/Bastion.Agent/` | Windows-Agent: `Actions/`, `Platform/` (Inventar), `Channels/` (Shell, Dateien, Tunnel), `Remote/` (Bildschirm, auch Linux/macOS) |
| `src/Bastion.Agent.Go/` | `unix/` = voller Agent für Linux/macOS, Hauptordner = kleiner Agent |
| `src/Bastion.Connect/` | Programm am PC des Benutzers (Go), Version in `VERSION` |
| `src/Bastion.Sensors.*/` | Sensoren für Checks. Mit `"server": true` in der `sensor.json` lädt sie der Server aus dem Paket (`ISnmpSensor`, `Sensors/ServerSensors.cs`), sonst der Agent |
| `tests/Bastion.Tests/` | Tests, meist `<Thema>Tests.cs` |

## Regeln (Tests prüfen vieles davon)

- **Texte:** Deutsch im Code ist der Schlüssel, jeder neue Text braucht einen Eintrag in `en.json`. Namen von Kunden, Geräten und Benutzern in `@Data(…)`.
- **Neuer Seiten-Handler:** Zeile in `Api/Operations/` oder begründeter Eintrag in `Api/ApiLeftOut.cs`.
- **Neue Einstellungsseite:** ins Einstellungsmenü, mit eigenem Recht.
- **Oberfläche:** Formular mit festem `action` braucht `@Html.AntiForgeryToken()`. Tag-Felder über `bastionTags.suggest`, Auswahllisten in Fenstern über `bastionFloat`, `data-stay` hält die Seite nach dem Speichern an ihrer Stelle.
- **Adresse des Servers** nie aus der Konfiguration lesen, sondern über `PublicServerUrl`. Es kann zwei geben.
- **Neuer Inventarbereich:** Beispieldaten in `Demo/`.
- **Workflows, Skripte, Community:** Ein Workflow darf nur, was sein Verfasser darf. Skripte freigeben geht nur in der Oberfläche. Übernommenes ist aus und ohne Ziel. `Community/patterns.json` muss mit der Kopie in bastion-community übereinstimmen. Die Kategorien der Community kommen aus deren Repo (`categories.json`), nicht aus dem Code.
- **Neuer Sensor:** zuerst `docs/SENSOREN.md` lesen. Er kommt als eigenes Paket, ohne Änderung und ohne Update am Server.
- **Neue Agent-Funktion:** Mindestversion in `AgentFeatures.cs`. Ältere Agents müssen weiter funktionieren.
- **Windows und Unix:** Agent-Funktionen gibt es oft doppelt (C# und Go). Prüfen, ob beide betroffen sind.
- **Archivierte Geräte:** `db.Agents` blendet sie aus. Wer Verwaistes löscht oder Einträge mit Gerätekennung prüft, fragt mit `DeviceArchive.All(db)`, sonst gehen ihre Daten verloren.
- **Datenbank:** Migration mit `dotnet ef` erzeugen, von Hand höchstens Datenübernahme per `migrationBuilder.Sql` ergänzen.
- Warnungen sind Fehler. `.ps1` in UTF-8 mit BOM.
- **Anmeldung:** Ein vorhandenes Konto nie wegen gleichem Namen oder gleicher E-Mail mit einem Anbieter verbinden. Neue Wege zur Anmeldung fragen `SignInWays.Local`.
- **Rückgabe eines Laufs:** Exit-Code 0 = OK, 1 = Fehler, 2 = Warnung, überall gleich.
- Kennwörter und Schlüssel nie in API, MCP, Log oder Protokoll ausgeben. Steht ein Geheimnis in der Adresse, den HttpClient mit `RemoveAllLoggers()` anmelden.

## Befehle

```bash
dotnet build BastionRmm.slnx -v q 2>&1 | tail -15
dotnet test tests/Bastion.Tests --filter "FullyQualifiedName~PatchingTests" 2>&1 | tail -20
dotnet test tests/Bastion.Tests --filter "FullyQualifiedName~LanguageTests|FullyQualifiedName~ApiTests" 2>&1 | tail -20   # nach Änderungen an der Oberfläche
(cd src/Bastion.Agent.Go && go vet ./... && go test ./... 2>&1 | grep -v '^ok\|no test files')
dotnet tool restore && dotnet ef migrations add <Name> -p src/Bastion.Server -o Data/Migrations
```

## Version und Release

- Server: `<Version>` in `src/Bastion.Server/Bastion.Server.csproj`. **Eine neue Nummer auf `main` löst sofort ein Release aus**, also nur auf Ansage.
- Agent: Bei Änderungen an `Bastion.Agent`, `Bastion.Agent.Go`, `packaging` oder davon genutztem Code in `Bastion.Shared` `<AgentVersion>` in `AgentVersion.props` anheben und `packaging/agent-notes.txt` anpassen.
- Je Version ein Abschnitt oben in `CHANGELOG.md` und `CHANGELOG.en.md`, aus Sicht des Benutzers.
- Commit: `0.108.0: Kurze Beschreibung`.
