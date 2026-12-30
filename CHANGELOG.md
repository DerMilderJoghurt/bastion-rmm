# Changelog

Alle nennenswerten Änderungen an Bastion RMM. Format nach [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), Versionen nach [SemVer](https://semver.org/lang/de/).
English version: [CHANGELOG.en.md](CHANGELOG.en.md)

## [0.117.0] - 2026-12-30

Agent-Version: 0.108.0 (unverändert).

### Neu
- **Skript selbst eingeben:** Im Fenster „Skript ausführen“ gibt es neben „Aus der Bibliothek“ jetzt „Selbst eingeben“. Du tippst ein Skript ein, fügst es ein oder ziehst eine Datei hinein und führst es sofort aus. Zur Wahl stehen PowerShell 5.1 und 7 (32 und 64 Bit), CMD und Bash, passend zum Betriebssystem. Die Sprache erkennt Bastion beim Einfügen.
- **Skript auf mehreren Geräten:** Markiere Geräte in der Geräteliste und wähle „Ausführen“, „Skript ausführen“. Das geht mit Skripten aus der Bibliothek und mit selbst eingegebenen. Vor dem Start siehst du, wo es läuft. Geräte, die offline sind oder nicht passen, werden mit dem Grund übersprungen. Danach stehen Status und Ausgabe je Gerät im Fenster.
- **Läufe auf mehreren Geräten** findest du später in der Bibliothek und im Fenster unter „Frühere Läufe“ wieder.
- **In der Bibliothek speichern:** Ein selbst eingegebenes Skript lässt sich vor oder nach dem Lauf in die Bibliothek übernehmen.

### Rechte und Schnittstellen
- Selbst eingeben darf nur, wer am Gerät Skripte ausführen und zusätzlich die Shell benutzen darf. Jeder Lauf steht im Activity Feed, den Text sieht nur, wer selbst eines eingeben dürfte.
- API und MCP: neu sind `run_library_script_on_devices`, `list_script_batches` und `get_script_batch`. Eigene Skripte laufen dort weiter nur über `run_script` im MCP-Server.

## [0.116.1] - 2026-12-30

Agent-Version: 0.108.0 (unverändert).

### Behoben
- **KI-Chat, Zahl in der Seitenleiste:** Bist du auf einer anderen Seite, während die KI antwortet, erscheinen Zahl und Meldung jetzt wenige Sekunden nach der Antwort. Bisher dauerte es bis zu einer halben Minute, und jeder Seitenwechsel fing von vorn an.
- **KI-Chat, offener Chat:** Siehst du die Antwort schon, verschwindet die Zahl von selbst, ohne Klick in der Liste. Die Meldung „Die Antwort der KI ist fertig“ kommt dann auch nicht mehr.
- **KI-Chat an der Seite:** Ist er zugeklappt, gilt eine neue Antwort als ungelesen und wird gemeldet.
- **KI-Chat auf zwei Geräten:** Kommst du zu einem offenen Chat zurück, in dem du woanders weitergeschrieben hast, lädt er die neuen Nachrichten.

## [0.116.0] - 2026-12-30

Agent-Version: 0.108.0 (unverändert).

Damit alles geht, verbinde jedes Microsoft 365 einmal neu (Menü „…“ → „Neu verbinden“). Ändern ist ab Werk aus, du schaltest es dabei mit „Verwalten“ je Microsoft 365 ein. Neue Rechte hat zuerst nur „Vollzugriff“.

### Neu
- **Microsoft 365 in der Seitenleiste:** Eine Seite zeigt alle Kunden im Vergleich. Ein Klick auf eine Zahl öffnet, was dahintersteht. „Kunden hinzufügen“ verbindet einen vorhandenen oder einen neuen Kunden.
- **Microsoft 365 verwalten:** Benutzer sperren, überall abmelden, Kennwort und Mehrfaktor zurücksetzen, Lizenzen und Gruppen ändern, auch für mehrere auf einmal. Am Postfach Abwesenheit, Weiterleitung und Zugriff, dazu das Umwandeln in ein freigegebenes. Geräte über Intune abgleichen, sperren und zurücksetzen. Konten mit Admin-Rolle ändert Bastion nicht.
- **Mitarbeiter geht:** Konto sperren, Postfach umwandeln und übergeben, Weiterleitung, Abwesenheit, Lizenzen und Gruppen in einem Durchgang. Kommt das Konto aus dem Active Directory, erledigt Bastion beide Seiten zusammen.
- **Neuer Mitarbeiter:** Konto mit Lizenzen und Gruppen anlegen, auf Wunsch aus einer Vorlage.
- **Konto gehackt:** Ein Knopf sperrt das Konto, setzt Kennwort und Mehrfaktor zurück, meldet überall ab und schaltet verdächtige Regeln und Weiterleitungen aus. Dazu siehst du die letzten Anmeldungen* und Apps mit Zugriff.
- **Verdächtige Regeln im Posteingang** lösen einen Alarm aus, zum Beispiel wenn eine Regel Rechnungen nach außen leitet und versteckt.
- **Sollzustand:** 12 Einstellungen, die bei jedem Microsoft 365 stimmen sollten, mit Erklärung und dem Ort bei Microsoft. Was bei einem Kunden nicht zählen soll, schaltest du aus.
- **Notfall-Admin:** Markiere das Konto, das normalerweise niemand benutzt. Meldet sich jemand damit an*, kommt ein Alarm.
- **Defender:** Meldungen von Microsoft Defender mit Alarm. **Änderungsprotokoll:** Wer bei Microsoft was geändert hat.
- **E-Mail nicht angekommen?** Die Nachverfolgung zeigt, was aus einer E-Mail wurde, und erklärt den Grund.
- **Aufräumen:** Lange unbenutzte Konten*, nie angenommene Einladungen und Gruppen ohne Mitglieder oder Besitzer.
- **Backup der Postfächer:** Welche Postfächer „Microsoft 365 Backup“ sichert und ob ein anderes Backup-Programm verbunden ist.
- **Benutzer und Gerät gehören zusammen:** Am Gerät steht das Konto in Microsoft 365, beim Benutzer stehen seine Geräte und sein Konto im Active Directory. In der Liste siehst du, ob ein Konto aus dem Active Directory kommt oder nur in der Cloud ist.
- **BitLocker-Schlüssel aus Entra** stehen auf Wunsch am Gerät. Bastion speichert sie nicht und schreibt jeden Abruf mit.
- **Workflows** starten jetzt auch bei Alarmen von Microsoft 365.
- **KI-Anbieter bearbeiten:** Ein Stift in der Liste öffnet Modelle, Schlüssel und Preise.
- **API und MCP** können dasselbe. Kennwörter und BitLocker-Schlüssel geben sie nicht heraus.
- \* Dafür braucht der Kunde bei Microsoft Entra ID P1.

### Geändert
- Postfächer, OneDrive und SharePoint zeigen Namen statt Platzhalter. Bastion stellt das beim Verbinden auf Wunsch um, bei Microsoft dauert es bis zu zwei Tage.
- Störungen bei Microsoft lösen keinen Alarm mehr aus. Zu sehen sind zuerst nur offene, „Auch behobene“ zeigt den Rest.

## [0.115.0] - 2026-12-30

Agent-Version: 0.108.0 (unverändert).

Neue Rechte hat zuerst nur „Vollzugriff“: Microsoft 365 ansehen, neu lesen, verbinden und trennen.

### Neu
- **Microsoft 365 je Kunde:** Beim Kunden gibt es den Reiter „Microsoft 365“. „Verbinden“ klicken, ein Globaler Administrator des Kunden meldet sich einmal an, den Rest richtet Bastion ein. Ein Kunde kann mehrere Microsoft 365 haben, jedes mit eigenem Namen und eigenen Checks. Bastion liest nur, und nie die Inhalte von E-Mails und Dateien.
  - Benutzer: aktiv, gesperrt, Gäste, Gruppen, Admin-Rollen und letzte Anmeldung*.
  - Sicherheit: Sicherheitsbewertung mit Empfehlungen, Benutzer ohne Mehrfaktor*, verdächtige Anmeldungen* und Regeln für den Zugriff*.
  - Lizenzen: gekauft, vergeben, frei, Laufzeit der Abos und was für gesperrte Konten bezahlt wird. Ein altes Abo, das ein neues abgelöst hat, steht als „Ersetzt“ da und löst keinen Alarm aus.
  - Postfächer: Größe, wie voll, freigegebene Postfächer und Weiterleitungen nach außen.
  - Speicher und Teams: SharePoint, OneDrive, Teams ohne Besitzer und die Vorgabe für Freigaben nach außen.
  - Geräte aus Entra und Intune*, verknüpft mit den Geräten in Bastion. So siehst du, auf welchem PC der Agent fehlt.
  - Apps: wer worauf Zugriff hat und wann Schlüssel ablaufen.
  - Störungen bei Microsoft und geplante Änderungen.
  - Domains mit SPF, DKIM und DMARC, jeweils mit Erklärung.
  - \* Dafür braucht der Kunde bei Microsoft eine Zusatzlizenz (Entra ID P1 oder P2, Intune). Fehlt sie, steht das an der Stelle, alles andere geht trotzdem.
- **17 neue Checks für Microsoft 365** mit Alarm und Benachrichtigung, zum Beispiel neuer globaler Admin, Administrator ohne Mehrfaktor, Weiterleitung nach außen, Postfach fast voll, ablaufende App-Schlüssel und Störung bei Microsoft. Elf davon legt Bastion beim Verbinden an.
- **API und MCP** lesen und verwalten die Verbindungen ebenso. Die Demo zeigt drei Beispiele.

## [0.114.0] - 2026-12-30

Agent-Version: 0.108.0 (unverändert). Dazu gehört Bastion Connect 1.24.1, das Update kommt von selbst.

Neue Rechte hat zuerst nur „Vollzugriff“: Geräte archivieren, Gerät durch ein neues ersetzen, Lösungen zu Alarmen notieren.

### Neu
- **Problem gemeldet, sofort aufs Handy:** Meldet ein Benutzer im Agent-Fenster ein Problem, geht es auf Wunsch auch per Telegram, E-Mail oder über jeden anderen Kanal raus, mit Name, Gerät und Text. Dafür gibt es in den Benachrichtigungen die Meldung „Benutzer meldet ein Problem“. Sie kommt einzeln und auch während einer Wartung.
- **VMs ohne Backup:** Die Seite „Backups“ hat einen Reiter „VMs“. Er zeigt, welche VM in keinem Backup-Job steckt, welche plötzlich nicht mehr gesichert wird und wer die anderen sichert. Auf Wunsch kommt dazu eine Benachrichtigung, auch wenn es wieder klappt.
  - Proxmox VE: Bastion liest die Jobs samt ihren VMs und Containern, die Aussage ist sicher.
  - Hyper-V und VMware: Bastion erkennt es daran, dass ein Backup-Programm die VM in seinen Läufen nennt oder dass sie sich selbst sichert. Reicht das nicht, steht dort „unbekannt“ statt einer Warnung.
  - Braucht eine VM kein Backup, trägst du den Grund ein. Danach ist Ruhe.
- **„Was war kurz vorher?“ am Alarm:** Updates, neue und entfernte Programme, Neustarts, Verbindungsabbrüche, Jobs, andere Alarme und Änderungen aus den Stunden davor stehen direkt daneben. Der Zeitraum geht von 6 Stunden bis 7 Tage.
- **Lösung merken:** Beim Erledigen eines Alarms schreibst du auf, was geholfen hat. Beim nächsten gleichen Alarm steht es dabei, auch wenn derselbe Check auf einem anderen Gerät anschlägt. Das gilt für Checks, Jobs und Geräte ohne Kontakt.
- **Gerät ersetzen:** Ein neuer PC übernimmt vom alten Tags, eigene Felder, Notizen, Ansprechpartner, Links, Zuweisungen, Ausnahmen, Jobs, eigene Checks und Programme. Vorher siehst du, was mitkommt, und wählst ab, was nicht passt. Es steht im Menü des neuen Geräts unter „Gerät ändern“.
- **Alte Geräte aufräumen:** Die Seite „Alte Geräte“ (Geräteliste) zeigt, was sich lange nicht gemeldet hat. Archivierte Geräte verschwinden aus Listen, Alarmen und Jobs, bleiben aber samt Verlauf und Schlüsseln gespeichert und lassen sich zurückholen. Meldet sich eins wieder, kommt es von selbst zurück. Löschen geht dort auch, mit Rückfrage.

### Behoben
- **Agent-Symbol:** Im Menü fehlten die Bereiche „Übersicht“, „Aktionen“ und „Kiosk“.

## [0.113.0] - 2026-12-30

Agent-Version: 0.108.0 (neu). Sie ist nötig für die Ende-zu-Ende-Verschlüsselung, Aufnahme und Eingabesperre der Fernwartung, die zweite Adresse und ein neues Zertifikat des Servers, die „Übersicht“ im Agent-Fenster, die Rückgaben aus Variablen und die Umlaute in Ausgaben. Alles andere läuft weiter mit allen Agents ab 0.78.0. Dazu gehört Bastion Connect 1.24.0.

Neue Rechte hat zuerst nur „Vollzugriff“. Eingriffe wie Isolieren, Aufräumen oder Umbenennen brauchen je ein eigenes. KI-Chat, „Kennwort vergessen“ und Single Sign-on sind ab Werk aus.

### Neu
- **Fernwartung, Ende-zu-Ende verschlüsselt:** Bild, Zwischenablage und Eingaben kann der Server nicht mitlesen. Browser und Gerät zeigen denselben Sicherheitscode.
- **Fernwartung, Eingabe sperren:** Maus und Tastatur am Gerät reagieren nicht, solange du arbeitest (Windows und Linux). Strg+Alt+Entf hebt die Sperre auf, nach einem Abbruch endet sie von selbst.
- **Fernwartung, Bildschirmfoto und Aufnahme:** Beides landet nur auf deinem Computer. Während der Aufnahme steht das am Gerät.
- **Single Sign-on:** Anmelden über Microsoft Entra ID, Google, Authentik, Keycloak, Authelia, Okta, jeden anderen Anbieter mit OpenID, GitHub, SAML 2.0, LDAP oder Active Directory. Auf Wunsch entsteht das Konto beim ersten Anmelden von selbst, die Rolle kommt aus der Gruppe.
- **Nur noch Single Sign-on:** Hat das einmal geklappt, sperrst du die Anmeldung mit Kennwort. Ein Notfall-Konto bleibt, dazu der Notausgang `BASTION_PASSWORD_LOGIN=on`.
- **Kennwort vergessen:** Link per E-Mail, kurz gültig und nur einmal. Ein Schalter für alle.
- **KI-Chat** mit dem Anbieter und Modell deiner Wahl: Claude, OpenAI, viele andere Anbieter und eigene Modelle über Ollama oder LM Studio. Die KI darf nur, was du darfst. Jede Änderung zeigt sie dir als Plan, erst deine Freigabe führt sie aus. Wer das nicht will, schaltet „Änderungen ohne Rückfrage“ ein (ab Werk aus).
  - Die Antwort läuft weiter, wenn du die Seite wechselst. Eine Meldung und die Zahl am Menü zeigen, dass sie fertig ist. Auf Wunsch steht der Chat an der Seite.
  - Meine Chats und öffentliche Chats, Suche in beiden und über Strg+K, Anpinnen, Papierkorb mit Frist.
  - Bilder, PDFs und Textdateien anhängen. „KI fragen“ gibt es an Gerät, Alarm, Check und Job.
  - Vorlagen, feste Anweisungen, Hinweise je Kunde und Fragen nach Zeitplan, die nur lesen dürfen.
  - Frage ändern, neu antworten lassen, Änderung rückgängig machen lassen, Tabellen als CSV oder Diagramm, Antwort als Notiz, Skript oder KI-Befehl übernehmen.
  - Verbrauch und Kosten je Benutzer mit Grenze im Monat, Suche im Internet (ab Werk aus) und Kundendaten nur als Platzhalter schicken.
- **Zugänge für SSH und RDP** je Kunde, Standort oder Gerät. Sie vererben sich nach unten, die IP-Adresse kommt aus dem Inventar, und „Gilt für“ trennt Geräte in der Domäne von denen ohne. Beim Verbinden wählst du einen aus und bist angemeldet, SSH geht auch direkt im Browser.
  - Testen, Kennwort zentral tauschen, Ablaufdatum mit Erinnerung, Bestätigung vor dem Verbinden und eine Übersicht aller Zugänge.
  - Bastion speichert Kennwörter und Schlüssel verschlüsselt und zeigt sie nie wieder an.
- **Zertifikat des Servers** (Einstellungen → System): eigenes hochladen oder von Let's Encrypt holen, über den Webserver oder über DNS. Bastion prüft es, stellt ohne Neustart um, verlängert von selbst und kann zurück. Die Seite zeigt vorher, welche Geräte die Verbindung verlieren würden.
- **Agent-Fenster, Übersicht:** Ampel für Sicherung, Virenschutz, Updates und Speicher, Hinweise und Links der IT, „Problem melden“ mit Bildschirmfoto, Neustart selbst planen und „Bitte nicht stören“. Jeder Teil lässt sich ausschalten. Wer schon eigene Regeln hat, schaltet den Bereich in „Agent-Oberfläche“ ein.
  - Nachrichten mit dem Haken „Dringend“ erscheinen trotz „Bitte nicht stören“.
- **Softwarepakete:** mehrere Programme unter einem Namen, zum Beispiel „Standardsoftware“, auch aus verschiedenen Quellen. Du wählst sie in Konfigurationen, Zuweisungen, Jobs und Workflows wie ein einzelnes Programm.
- **E-Mail über Microsoft 365** ohne eigene App-Registrierung: „Verbinden“ klicken und als Administrator anmelden, den Rest richtet Bastion ein. Dazu Absendername, eigene Texte mit Bausteinen, eine Testmail mit genauer Fehlersuche und die Befehle, mit denen du die App auf ein Postfach beschränkst.
- **Skripte, Rückgaben aus Variablen:** Es genügt `$knr = "12345"`. „Auf Gerät testen“ zeigt danach alle Variablen, und mit einem Klick landet eine in einem eigenen Feld.
- **Skripte:** eigener Einsatz „Workflow“, Selbstheilung auch mit Monitoring-Skripten, Kennung für den Austausch neu erzeugen und ein Skript als KI-Befehl speichern.
- **Shell:** Screenshot und Aufzeichnung wie in der Fernwartung, der Verlauf auf Wunsch auch als Textdatei.
- **Vorgaben:** Der Sollzustand deiner Geräte über Zuweisungen, je Vorgabe aus, nur melden oder durchsetzen. Die Seite „Vorgaben“ zeigt Abweichungen je Kunde. Fällt eine Vorgabe weg, stellt Bastion den alten Wert zurück.
  - Windows-Einstellungen, Browser, Dienste, Drucker, Netzlaufwerke, WLAN, Zertifikate, unerwünschte Programme, Microsoft Defender, Windows-Firewall, BitLocker und verteilte Dateien.
  - Zuweisungen bekommen auf Wunsch ein Enddatum („Gilt bis“).
- **Jobs:** Ein Assistent fragt, was passieren soll, und zeigt vorher, welche Geräte es trifft.
  - Neu sind Software installieren aus allen Paketquellen, Dateien verteilen (auf Wunsch reicht ein Gerät am Standort sie weiter), Aufräumen, Windows reparieren, Wiederherstellungspunkt, Umbenennen mit Domänenbeitritt und Isolieren.
  - Wellen: erst die Testgeräte, dann ein Teil, dann der Rest. Bei zu vielen Fehlern hält der Job an.
  - Feiertage auslassen, vorher absichern (Wiederherstellungspunkt oder Snapshot) und Ergebnisse aller Geräte in einer Tabelle vergleichen.
  - Exit-Code 2 gilt als Warnung, mit eigenem Alarm. Die Spalte „Ausgabe“ zeigt die erste Zeile, ein Klick alles.
- **Workflows:** Die neuen Aktionen gibt es auch als Schritte, zum Beispiel ein Gerät isolieren. Es bleibt für Bastion erreichbar, und die Isolierung endet von selbst.
  - Neue Auslöser: eine E-Mail und mehrere Ereignisse zusammen. Der Inhalt der E-Mail ist nie ein Befehl.
  - KI-Schritt: fasst einen Fehler zusammen und schlägt eine Lösung vor, ausführen darf er nichts.
  - Freigabe über Telegram für verknüpfte Benutzer, einmal gültig und mit Ablauf.
  - Vorlagen, mit denen sich Geräte selbst reparieren.
- **Flathub und Snap im Patchmanagement**, mit Konfigurationen, Ausnahmen, Kiosk und History, dazu in Jobs und Workflows. Gesucht wird über ein Gerät. Fehlt Flathub am Gerät, richtet der Agent es ein.
- **Paketsuche mit Reitern** je Quelle in Workflows, Jobs und Zuweisungen. Treffer merkt sich Bastion sechs Stunden.
- **Zweite Adresse des Servers** (Einstellungen → System → „Adresse des Servers“): Ist die Hauptadresse nicht erreichbar, nehmen die Agents die andere. Zum Umziehen tauschst du beide, die Geräte wechseln ohne Neuinstallation. Eine Liste zeigt, wer noch fehlt.
- **Fälschungssicheres Protokoll:** Jeder Eintrag im Activity Feed hängt am vorigen. Ändert oder löscht jemand etwas in der Datenbank, zeigt Bastion die Stelle und warnt.
- **Community:** Empfohlenes, Geprüftes, Risiken, Pakete und Ankündigungen.
  - Kategorien und Systeme legt jeder beim Teilen selbst an, bei allen Arten von Einträgen. Danach sehen sie alle. Eine Kategorie ist keine Pflicht mehr.
  - Tags stehen als Schildchen da, vorhandene werden vorgeschlagen.
  - Die Liste holt Bastion auf Wunsch alle paar Minuten, frühestens alle fünf.
  - Antworten auf deine Wünsche und Fehler liest und schreibst du direkt in Bastion. Jede Änderung des Stands steht dabei, die Zahl am Menü zeigt Neues.
  - Zurückgezogene und abgelehnte Einträge lassen sich aus „Von hier geteilt“ löschen.
- **Vorgaben, Jobs am Gerät:** Die Seite „Vorgaben“ erklärt sich selbst. Im Reiter „Jobs“ eines Geräts fehlen leere Bereiche, und du kannst den Verlauf löschen (eigenes Recht).
- **Tags vorschlagen:** Wo du einen Tag einträgst, wählst du aus den vorhandenen, auch aus denen, die du in den Einstellungen angelegt hast.

### Geändert
- „Einstellungen“ steht im Menü wieder unter „Verwaltung“.
- CMD-Jobs, die mit Exit-Code 2 enden, sind jetzt eine Warnung und kein Fehler mehr.
- Einstellungen → „Adresse des Servers“ zeigt die Adresse aus `BASTION_PUBLIC_URL`. Was du dort änderst, geht vor und bleibt gespeichert.
- „Teilen“ und „Wunsch oder Fehler melden“ sagen, was noch fehlt, statt nur einen grauen Knopf zu zeigen.
- Trägst du an einem Gerät einen Tag ein, bleibt die Seite an ihrer Stelle. Das gilt auch für andere Formulare.

### Behoben
- Umlaute in der Ausgabe von Skripten und Befehlen kamen unter Windows falsch an.
- Proxmox Backup Server: Haben Gäste aus zwei Datenspeichern denselben Namen, vermischte Bastion ihre Läufe und zeigte ein gutes Backup als fehlgeschlagen.
- Das Suchfeld im Fenster „Skript ausführen“ war zu hoch.
- Einstellungen → Benachrichtigungen → Kanäle: Die Seite meldete „Gespeichert.“, speicherte aber nichts.
- Auswahllisten in Fenstern waren unten abgeschnitten, zum Beispiel bei „Neues Tag“.
- Ein gespeichertes Kennwort in den Eingaben eines Skripts ging beim Bearbeiten verloren.
- Rund 250 Texte standen auch in der englischen Oberfläche auf Deutsch.

## [0.112.0] - 2026-12-29

Agent-Version: 0.106.0 (unverändert).

Ohne Regel verschickt Bastion keine Alarme. Die erste legst du unter Einstellungen → Benachrichtigungen an. Neue Rechte (Regeln, Verlauf, offene Nachrichten) hat zuerst nur „Vollzugriff“.

### Neu
- **Benachrichtigungen für Alarme:** Regeln bestimmen, wer was über welchen Kanal erfährt.
  - Je Regel wählst du Meldungen, Checks, Kunden, Art, System (Windows, Mac, Linux-Server, Linux-Client) und Tags der Geräte und ab welcher Stufe sie gilt. Ohne Auswahl gilt sie für alles. Beim Check „Skript“ wählst du auf Wunsch einzelne Skripte.
  - Neben den Checks meldet Bastion: Gerät offline, Standort nicht erreichbar, Sicherung fehlgeschlagen, Job oder Update fehlgeschlagen, Zertifikat läuft ab, neue kritische Schwachstelle und neues Gerät.
  - Mit „Nichts senden“ nimmst du etwas aus: Regeln darunter bekommen es nicht mehr. Die Reihenfolge änderst du mit den Pfeilen.
  - Empfänger ist der aus dem Kanal, ein eigener je Regel oder der Hauptkontakt des Kunden. Ist wieder alles in Ordnung, kommt eine Entwarnung.
- **Neue Kanäle:** Microsoft 365 (Graph mit OAuth, ohne SMTP) und Apprise mit deinem eigenen Server. E-Mail (SMTP), Telegram und Webhook gibt es weiter.
- **Ersatzkanal:** Klappt ein Kanal zweimal hintereinander nicht, nimmt Bastion einen anderen.
- **Ruhezeiten:** nachts und an ganzen Tagen nur Kritisches, der Rest kommt danach gesammelt. Ab Werk aus.
- **Weniger Nachrichten:** Ab drei Meldungen kurz nacheinander kommt eine gemeinsame Nachricht. Fällt ein ganzer Standort aus, meldet Bastion den Standort statt jedes Geräts. In Wartung bleibt es still.
- **Erinnerung**, solange ein kritischer Alarm offen ist und ihn niemand übernommen hat, ab Werk alle vier Stunden.
- **Verlauf und Offen:** was verschickt wurde, was wartet und was gescheitert ist, mit Wortlaut. Offenes sendest du noch einmal oder verwirfst es.
- **Community, Kategorien:** Skripte haben eine Kategorie, nach der du filtern kannst. Beim Teilen wählst du sie aus einer festen Liste, Bastion schlägt eine passende vor und fragt nach, wenn die Wahl nicht passt. Die Kategorien deiner Bibliothek bleiben, wie sie sind.

### Geändert
- **Workflows:** Der Stern für Favoriten steht vorne in der Zeile.
- **Community:** Die Liste holt Bastion auf Wunsch jede Stunde, alle zwei Stunden oder in einem eigenen Abstand. „Zurückziehen“ löscht auch das Issue bei GitHub, wenn das Konto es darf.

### Sicherheit
- Das Token des Telegram-Bots und die Adressen von Webhooks standen im Log des Servers. Das ist behoben. Hast du Logs des Servers weitergegeben, erzeuge beim BotFather ein neues Token.

## [0.111.0] - 2026-12-29

Agent-Version: 0.106.0 (neu). Sie ist für Skripte aus der Bibliothek, für Checks aus SNMP-Vorlagen und für Bedingungen auf Dateien, Ordner und Registrierung nötig, alles andere läuft weiter mit allen Agents ab 0.78.0. Bastion Connect 1.22.0 bringt die Knöpfe für Workflows ins Agent-Fenster.

Neue Rechte hat zuerst nur „Vollzugriff“. Anderen Rollen gibst du sie unter Einstellungen → Rollen.

### Neu
- **Bibliothek für Skripte:** eigene Seite links im Menü, mit Kategorien, Fassungen und Vergleich.
  - Dateien ziehst du einfach hinein. Bastion erkennt PowerShell, Eingabeaufforderung und Bash und liest die Eingaben aus.
  - PowerShell 5.1 oder 7, jeweils in 32 oder 64 Bit. Fehlt die gewählte Fassung am Gerät, startet nichts anderes, und Bastion sagt, was zu tun ist.
  - Eingaben mit eigener Maske, Rückgaben mit eigener Anzeige (Tabelle, Balken, Heatmap und mehr). Rückgaben füllen auf Wunsch eigene Felder. Kennwörter erscheinen nirgends im Klartext.
  - Ein Skript läuft direkt am Gerät, als Job, als Check oder als Selbstheilung, wenn ein Check einen Fehler meldet.
  - Skripte aus GitHub-Repositories und von einzelnen Adressen. Importiertes ist gesperrt, bis du es freigibst, und neue Fassungen übernimmt Bastion nie von selbst.
- **Workflows:** Wenn etwas passiert, erledigt Bastion die nächsten Schritte, zum Beispiel „Neues Gerät ist Domänencontroller, dann Tag DC“.
  - Auslöser wie Zeitplan, neues Gerät, offline, Alarm, Job, Tag, Anmeldung, Fund im Netzwerk oder eine Webadresse. Dazu Bedingungen, Verzweigungen, Warten, Wiederholen und Rückfragen.
  - Testlauf ohne Folgen, Rückschau auf 30 Tage, Verlauf je Schritt, Auswertung mit gesparter Zeit, Vorlagen, Bausteine und Variablen je Kunde.
  - Ein Workflow darf nur, was du selbst darfst. Schritte, die ein Gerät stören oder etwas löschen, bestätigst du beim Anlegen, auf Wunsch laufen sie nur im Wartungsfenster. Der Not-Aus hält alle an.
  - Einzelne Workflows kannst du Benutzern als Knopf im Agent-Fenster geben. Ab Werk ist das aus.
- **Community:** eigene Seite links im Menü mit einer Suche über alles, was andere geteilt haben: Skripte, Workflows, Zuweisungen, Jobs, Check-Pakete, SNMP-Vorlagen, KI-Befehle, Vorlagen für OPNsense und MikroTik, Patch-Richtlinien, eigene Felder, Filtervorlagen, Nachrichtentexte, Übersetzungen und mehr.
  - Suchen und Übernehmen geht ohne Konto. Zum Teilen verbindest du unter Einstellungen → Community einmal ein GitHub-Konto, auf Wunsch dürfen Benutzer ihr eigenes nehmen.
  - Vor dem Teilen siehst du alles, was hinausgeht. Kunden, Geräte, Webadressen und Kennwörter entfernt Bastion, und findet es trotzdem noch ein Kennwort oder einen Schlüssel, geht nichts hinaus.
  - Übernommenes ist ausgeschaltet und ohne Ziel. Bastion zeigt neue Fassungen mit Vergleich, übernimmt sie nie von selbst, und zurück zur vorigen geht es auch.
  - Bewerten, „Wunsch oder Fehler melden“, Export und Import als Datei und eine private Sammlung aus einem eigenen GitHub-Repository.
- **SNMP-Vorlagen** in der Bibliothek: eigene Werte und Tabellen über ihre OID, mit Grenzen, Formeln und Klartext. Der Check „SNMP-Vorlage“ prüft sie.
- **25 neue Bedingungen** für Zuweisungen und Workflows, zum Beispiel Windows-Version, freier Speicher, IP-Bereich, offener Port, Betriebszeit, Alter der Sicherung, Datei oder Registrierungswert vorhanden und ein eigenes Skript. Der Editor zeigt sie in Gruppen mit Suche. Kennt Bastion einen Wert nicht, trifft die Bedingung nicht zu.
- **Chats löschen**, einzeln oder mehrere, samt Bildern und Dateien, auch im Agent-Fenster. Dafür gibt es ein eigenes Recht.
- **Vorlagen für Nachrichten** an Benutzer.
- **Filtervorlage als Standard:** Der Stern an einer Vorlage lädt sie auf dieser Seite immer.
- **Jobs als Favoriten**.

### Geändert
- **Tabellen** zeigen ab Werk die volle Länge. Wer „Bis zum Bildschirmrand“ selbst gewählt hat, behält es. Umstellen kannst du es im Profil.
- **Agent installieren:** Der Hauptsitz des Kunden ist schon ausgewählt.
- **Bastion Connect im Profil:** „Gerät auswählen“ lässt sich nach Kunde filtern.

### Behoben
- Linux-Server standen im Profil unter „Gerät auswählen“, obwohl Server ausgenommen sind.

## [0.110.0] - 2026-12-28

Agent-Version: 0.105.0 (neu, nur für die Meldungen einer Firebox nötig). Alles andere läuft weiter mit allen Agents ab 0.78.0.

### Neu
- **Check „WatchGuard“** zeigt mehr:
  - **Durchsatz:** gesendet und empfangen, mit Verlauf und eigenen Grenzwerten.
  - **Richtlinien:** Datenmenge, offene Verbindungen und verworfene Pakete, die mit dem meisten Verkehr oben.
  - **VPN-Tunnel:** Durchsatz und Fehler je Gegenstelle, dazu der Verlauf aller Tunnel zusammen.
  - **DHCP:** vergebene Adressen und wie voll der Bereich ist. Warnt, bevor keine mehr frei ist.
  - **PPPoE:** Zustand, Adresse und Dauer. Meldet eine getrennte Verbindung.
- **Meldungen der Firebox (SNMP-Traps):** Bastion nimmt an, was die Firebox von sich aus meldet, zum Beispiel einen abgewehrten Angriff. Du wählst, ab welcher Stufe der Check warnt und wie lange die Meldung stehen bleibt. Ab Werk ist das aus.
  - Empfänger ist das Gerät mit Agent, das auch misst, an UDP-Port 162. An Docker und am Reverse Proxy änderst du nichts.
  - An der Firebox trägst du es unter System, SNMP als SNMP Management Station ein und schaltest an den Richtlinien „Send SNMP Trap“ ein.
- **WatchGuard-Sensor getrennt vom Server:** Neue Werte und Grenzwerte kommen ab jetzt als Update des Sensors unter Einstellungen → „Sensoren & Checks“, ohne neue Version von Bastion und ohne Neustart. Ob es von selbst gilt oder erst nach deiner Freigabe, legst du dort wie bei den anderen Sensoren fest, und zurückziehen kannst du es auch.

### Behoben
- Am Handy überdecken sich im Fenster eines Checks Name und Knöpfe nicht mehr.

## [0.109.0] - 2026-12-28

Agent-Version: 0.104.0 (unverändert). Der neue Check läuft mit allen Agents ab 0.78.0.

### Neu
- **Check „WatchGuard“** zeigt das Wichtigste einer Firebox über SNMP:
  - **System:** Version von Fireware, Laufzeit, CPU, Arbeitsspeicher und Verbindungen, mit Grenzwerten und Verlauf. Meldet auf Wunsch jeden Neustart.
  - **Lizenz und Signaturen:** warnt, bevor eine Lizenz abläuft und wenn Gateway AntiVirus oder Intrusion Prevention zu lange nicht aktualisiert wurden.
  - **VPN-Tunnel:** Gegenstelle, Beginn und Datenmenge. Bastion merkt sich Gegenstellen, die einen Tag am Stück verbunden waren, und meldet, wenn eine fehlt. Du kannst sie auch selbst nennen.
  - **FireCluster:** Rolle und Zustand beider Mitglieder. Meldet einen Wechsel, ein fehlendes Mitglied und getrennte Anschlüsse.
- **Auch ohne Netzwerkgerät:** Der Check geht auf jedem Gerät mit Agent, das die Firebox erreicht. Adresse und Zugang für SNMP (v1, v2c oder v3) stehen dann im Check, Community und Kennwörter verschlüsselt. Bei einem Netzwerkgerät bleibt die Adresse leer.
- **Vorlage „WatchGuard Firebox“** für ein Check-Paket mit Anschlüssen, Internet und Firmware.
- **Check „VPN-Tunnel“** liest auch die Tunnel einer Firebox.
- **Check „Firmware“** erkennt Fireware und nennt bekannte Schwachstellen, auch für ältere Modelle mit eigenen Updates.

### Behoben
- **Laufzeit und Neustart** zählen bei Geräten, die beides melden, ab dem Start des Geräts. Bisher galt jeder Neustart des SNMP-Dienstes als Neustart des Geräts.
- Am Handy bleiben die Knöpfe unten in Fenstern ganz im Bild, sie brechen jetzt in eine zweite Zeile um.

## [0.108.0] - 2026-12-28

Agent-Version: 0.104.0 (neu, für die Rückfrage am Gerät, „Das ist mein Computer“ und Domänencontroller nötig), Bastion Connect: 1.21.0 (neu, für „Diesen Computer hinzufügen“). Geräte mit älteren Agents bleiben wie bisher verwaltet.

### Neu
- **Eigene Computer im Profil:** Profil → „Bastion Connect“ zeigt deine Computer. Bisher trug sich ein Computer erst beim ersten VPN ein.
  - „Diesen Computer hinzufügen“ trägt den Computer ein, an dem du gerade sitzt, mit Agent oder nur mit Bastion Connect.
  - „Gerät auswählen“ fragt ein anderes Gerät mit Agent. Dort erscheint ein Fenster, erst nach „Erlauben“ gehört es zu dir. Dafür gibt es ein eigenes Recht, nach dem Update hat es nur der Vollzugriff.
  - Bastion Connect aus dem eigenen Profil trägt den Computer nach der Installation von selbst ein. Der Download gilt dafür eine Stunde und für einen Computer.
  - Unter „Agent installieren“ gibt es den Schalter „Das ist mein Computer“, ab Werk aus. Das Token gilt dann fest eine Stunde und für einen Computer. Zugeordnet wird das Konto, das danach am Bildschirm angemeldet ist.
- **Automatische Sicherung von Bastion** (Einstellungen, Wartung, Sicherungen), ab Werk aus:
  - Zeitplan mit festen Uhrzeiten, alle x Stunden oder benutzerdefiniert.
  - Bis zu zwei Speicherorte: lokaler Ordner, S3, SMB, NFS, SFTP, FTPS oder WebDAV. Bastion liest jede Sicherung dort einmal ganz zurück und meldet erst dann „Erfolgreich“.
  - „Jetzt sichern“ legt die Sicherung auf Wunsch auch an den Speicherorten ab.
  - „Alte Sicherungen löschen“ behält die letzten x automatischen Sicherungen. Sicherungen von Hand und vor Updates bleiben. Ab Werk aus.
  - Alarm, wenn eine Sicherung scheitert oder die letzte gute zu alt ist. Ab Werk aus.
  - Einspielen geht direkt vom Speicherort, auch bei einer frischen Installation.
  - Das Notfallblatt nennt die Speicherorte. Ein eigenes Recht, API und MCP sind dabei. Kennwörter und Schlüssel gibt Bastion nirgends heraus.
- **Kunden anlegen:** Das Fenster fragt Kunden-Nr., Matchcode, Kontakt, Anschrift und Notizen gleich mit ab. Danach lassen sich die Standorte nacheinander anlegen, die Anschrift des Kunden ist beim ersten schon eingetragen.
- **Konsole** steht bei Hyper-V jetzt auch im Fenster einer VM, wie bei Proxmox.

### Geändert
- **Windows-Updates am Gerät:** Fährst du mit der Maus über den Stand (zum Beispiel „Windows-Automatik gesperrt“), erklärt Bastion, was er bedeutet und was zu tun ist.
- Speicherorte für eigene Pakete und für Sicherungen richtest du mit demselben Fenster ein. Bei vollem Speicherort nennt die Meldung jetzt einen Rat, der für beide passt.

### Behoben
- **Fernwartung, „Jeden Monitor in eigenem Fenster“** öffnete oft nur einen Monitor, weil der Browser je Klick nur ein neues Fenster erlaubt. Bastion merkt das jetzt, zeigt welche Monitore fehlen, öffnet sie einzeln und erklärt, wie man Pop-ups für Bastion erlaubt. Danach öffnet ein Klick alle, in Chrome und Edge jeden auf einem eigenen Bildschirm.
- **Drucker bearbeiten:** Das Fenster öffnet sofort mit den Angaben aus dem Inventar, bisher dauerte das mehrere Sekunden. Treiber und Anschluss liest Bastion danach vom Gerät und zeigt das unten im Fenster an, ein Agent ab 0.104.0 antwortet deutlich schneller. Was du inzwischen eintippst, bleibt stehen. Genauso öffnen jetzt Cronjobs, Standardprogramme und die Sicherungen von Freigaben.
- **Domänencontroller:** Die Abfrage von Active Directory scheiterte mit Windows PowerShell 5.1, wenn eine Liste leer war (ab Agent 0.104.0).
- Unter Windows prüft der Agent alle fünf Minuten statt stündlich, ob er die Links von Bastion annehmen muss, etwa nachdem Bastion Connect deinstalliert wurde. Am Mac stört eine übrig gebliebene Einstellungsdatei von Bastion Connect nicht mehr (ab Agent 0.104.0).
- Am Handy stehen Felder in Fenstern untereinander, statt in schmalen Spalten abgeschnitten zu werden. Bei der Ersteinrichtung verdeckt die Versionszeile keine Knöpfe mehr.

## [0.107.1] - 2026-12-28

Agent-Version: 0.103.4 (neu, für die volle Zeit zum Speichern vor einem Neustart und die Hinweise zur Prüfung beim Neustart nötig), Bastion Connect: 1.20.1 (neu, für die Sprache der Knöpfe). Geräte mit älteren Agents bleiben wie bisher verwaltet.

### Behoben
- **Neustart ohne „Programme zwangsweise schließen“ bei entsperrtem Bildschirm:** Zum Speichern bleiben jetzt die vollen fünf Minuten. Windows gibt schon nach einer auf und sperrt dabei den Bildschirm, danach fragt der Agent selbst alle 30 Sekunden nach (ab Agent 0.103.4). Ein zweites Fenster „Speichern?“ öffnet sich dabei nicht, solange das erste offen ist.
- **Prüfung beim Neustart mit Windows Defender:**
  - Microsoft bietet sie für Windows Server und Geräte mit ARM-Prozessor nicht an. Dort ist der Menüpunkt jetzt gesperrt und nennt den Grund, auch API und MCP lehnen ab.
  - Ist die Wiederherstellungsumgebung von Windows ausgeschaltet, sagt der Agent das vorher und nennt den Befehl zum Einschalten (ab Agent 0.103.4). Bisher scheiterte die Prüfung ohne Erklärung.
  - Kurz nach dem Hochfahren versucht es der Agent auch bei anderen Fehlern noch einmal. Fehlt der Fehlercode in der Meldung, holt er ihn aus dem Protokoll von Defender.
- **Text und Knöpfe in derselben Sprache:** Unter einer deutschen Chat-Meldung oder Nachricht am Gerät standen „Reply“ und „Later“, wenn das Agent-Fenster auf Englisch gestellt war oder Windows, macOS oder Linux auf Englisch läuft. Die Knöpfe richten sich jetzt nach der Sprache des Textes. Wer im Agent-Fenster nur zwischen hell und dunkel umschaltet, legt damit nicht mehr die Sprache fest.
- Hält ein Programm einen Neustart aus einem Job auf und jemand startet das Gerät kurz danach von Hand neu, steht der Job nicht mehr auf „Erfolgreich“, sondern auf „Warnung“ (ab Agent 0.103.4). Ein Job, der ein Gerät herunterfährt, ist fertig, sobald es sich abgemeldet hat. Bisher blieb er manchmal auf „Läuft“ stehen und scheiterte später mit „Keine Rückmeldung“.
- **Frisch installierte Geräte** stehen sofort mit Betriebssystem und als online in Bastion. Bisher warteten sie auf das erste vollständige Inventar und erschienen so lange als „Offline“, manchmal mehrere Minuten (ab Agent 0.103.4). Auch später bleibt ein Gerät online, wenn ein Inventar länger dauert.
- Das Symbol neben der Uhr kommt nach der Installation gleich dazu: Bastion Connect lädt jetzt vor PowerShell 7 und ffmpeg. Der erste Schwachstellen-Scan wartet auf das erste Inventar.
- Im Kiosk erscheinen Meldungen zu gescheiterten Installationen jetzt auch auf Englisch, wenn das Agent-Fenster auf Englisch steht.
- Trennt sich ein Gerät mitten in einem Auftrag, etwa bei einem Neustart oder beim Update des Agents, sagt Bastion das jetzt auch so. Bisher stand dort „Bitte Agent aktualisieren“, und im Fehler-Protokoll erschien ein Hinweis auf einen vollen Datenträger. Installationen und Abläufe über mehrere Server machen danach weiter, statt als gescheitert zu gelten.
- **URL im Agentennetz:** Die Weboberfläche der WatchGuard Firebox erschien ohne Gestaltung, meldete fehlendes JavaScript und ließ keine Anmeldung zu. Der Tunnel kommt jetzt damit zurecht, wenn ein Gerät
  - eigene CORS-Freigaben mitschickt (die Ursache bei WatchGuard),
  - Anfragen ohne Referer ablehnt, auch bei der Anmeldung,
  - Prüfsummen ohne Anführungszeichen in die Seite schreibt,
  - Seiten als XHTML oder ohne Content-Type schickt oder mit der Kopfzeile „Refresh“ weiterleitet,
  - Umlaute oder Prozentzeichen in Dateinamen hat,
  - nur wenige Verbindungen gleichzeitig annimmt (ab Agent 0.103.4).
- **URL im Agentennetz, eingebettetes Fenster:** Manche Weboberflächen erkennen, dass sie in einem Rahmen laufen, und lassen dann Kopfleiste und Inhalt weg (WatchGuard Firebox) oder brechen ab. Bastion verbirgt den Rahmen jetzt vor allen Seiten, nicht nur vor denen eines Herstellers.
  - Oberflächen, die selbst aus Rahmen bestehen, blieben leer und erscheinen jetzt. Links und Formulare, die die ganze Seite ersetzen, gehen auch im Fenster.
  - Vollbild und Kopieren in die Zwischenablage sind im Fenster möglich.
  - Scheitert eine Seite trotzdem am Rahmen, bietet Bastion an, sie in einem eigenen Tab zu öffnen.
- Was im Tunnel nicht geladen wurde, steht jetzt mit Grund im Log des Servers, Verbindungsfehler auch im Log des Agents (ab Agent 0.103.4). Dazu kommen Skriptfehler der Seite, Anfragen ohne Antwort und Versuche, einen WebSocket zu öffnen. Angaben hinter „?“ in der Adresse bleiben weg.
- Wer die Seite eines Geräts, Kunden, Standorts, Benutzers oder eines anderen Eintrags öffnet oder neu lädt, den es nicht mehr gibt, landet mit einem kurzen Hinweis in der Liste dazu statt auf einer Fehlerseite.
- Der Reiter „Virenscanner“ bleibt nicht mehr leer, wenn in der Adresse hinter dem # ein unbekanntes Wort wie „constructor“ steht. Eingaben mit Zeilenumbruch stehen im Server-Protokoll immer in einer Zeile.

## [0.107.0] - 2026-12-28

Agent-Version: 0.103.3 (unverändert). Geräte mit älteren Agents bleiben wie bisher verwaltet.

### Neu
- **Rechte viel feiner:** Aus 157 Rechten sind 557 geworden. Ansehen, Bedienen, Ändern und Löschen lassen sich fast überall getrennt vergeben, zum Beispiel Dienste starten ohne Dienste stoppen oder Benutzer ansehen ohne ihre Anmeldungen. Auch jede Einstellungsseite und jede Serverrolle hat eigene Rechte.
- **Seite der Rolle neu:** 16 Bereiche mit Themen zum Aufklappen. Je Bereich und Thema stellst du mit einem Klick „Nichts“, „Ansehen“, „Bedienen“ oder „Ändern“ ein, darunter kannst du jedes Recht einzeln an- und abhaken. Eine Suche und Filter für vergebene, gefährliche und neue Rechte helfen beim Finden.
- **Gefährliche Rechte** sind gekennzeichnet, zum Beispiel eine Shell als SYSTEM, Kennwörter ansehen oder Bastion zurückspielen. Keine Stufe schaltet sie mit ein, du hakst sie immer einzeln an.
- **Rollen vergleichen:** Der Reiter „Vergleichen“ stellt Rollen nebeneinander und zeigt auf Wunsch nur die Unterschiede.
- **Benutzer mit eigenen Rechten:** Auf der Seite des Benutzers siehst du, was er aus seiner Rolle hat und was zusätzlich nur für ihn oder nur für einen Kunden gilt.
- Fehlt ein Recht, nennt die Meldung jetzt genau, welches.
- API und MCP prüfen dieselben Rechte. Die bisherigen Namen der Rechte gelten in der API weiter und stehen dort für alle Rechte, die daraus geworden sind.

### Geändert
- **Beim Update ändert sich für niemanden etwas:** Rollen, Benutzer, API-Keys und KI-Programme dürfen danach genau dasselbe wie vorher. Aus jedem alten Haken werden die passenden neuen.
- Rechte, die mit künftigen Versionen dazukommen, hat ab Werk nur der Vollzugriff.
- Knöpfe, Menüpunkte und Felder, für die du kein Recht hast, erscheinen nicht oder sind gesperrt.
- Wer Benutzer anlegen, aber keine Rollen ändern darf, kann keine Rolle vergeben, die mehr darf als er selbst, und keine Konten ändern, die mehr dürfen.

## [0.106.0] - 2026-12-28

Agent-Version: 0.103.3 (neu, für „Live abfragen“ am Agent-Status und Neustart-Status und für frische Paketlisten aus APT und DNF nötig). Geräte mit älteren Agents bleiben wie bisher verwaltet.

### Neu
- **Rechtsklick-Menü in jeder Liste:** Jede Tabellenzeile in Bastion hat jetzt ein Menü mit dem, was an der Zeile geht: öffnen, in neuem Tab öffnen, Einzelheiten, ihre Knöpfe, ein- und ausschalten, zu den Favoriten, auswählen und löschen. Gefährliches steht unten und fragt wie gewohnt nach. Angeboten wird nur, wofür du die Rechte hast. Kommt später eine neue Liste dazu, hat sie das Menü von selbst.
- **Kopieren per Rechtsklick:** den Wert unter dem Zeiger, die ganze Zeile (passt in jede Tabellenkalkulation) oder den markierten Text. Kennwörter und Schlüssel sind davon ausgenommen, die kopierst du weiter über ihren eigenen Knopf.
- **Eigene Menüs** für Standorte auf der Weltkarte, Kunden, Standorte, Netze und gefundene Adressen in der Topologie, Unterhaltungen im Chat, Alarme im Cockpit, Software-Updates, Ereignisse in der Ereignisanzeige und Checks in einem Check-Paket.
- Drucker, Freigaben, Energiepläne und andere Listen der Infrastruktur bieten im Menü zusätzlich „Gerät öffnen“ und „In neuem Tab öffnen“.
- In Eingabefeldern und mit gedrückter Umschalttaste erscheint wie bisher das Menü des Browsers.
- **Alles gespeichert und live:** Einzelheiten zu VMs und Containern ersetzen nach jeder Live-Abfrage den gespeicherten Stand. Ist das Gerät offline, siehst du den letzten.
- **Nach Aktionen sofort aktuell:** Startest oder beendest du einen Dienst, eine VM oder einen Container, änderst einen Benutzer oder meldest jemanden ab, liest Bastion den betroffenen Teil danach neu, auch bei Aktionen über API und MCP.
- **Agent-Status und Neustart-Status** haben einen eigenen Knopf „Live abfragen“ (ab Agent 0.103.0).
- **Ereignisanzeige:** Antwortet das Gerät nicht, führt ein Knopf zu den gespeicherten Fehlern und Warnungen.
- API und MCP: Mit `refresh` fragen die Listen (Dienste, Software, Updates, Benutzer, Container und mehr) das Gerät live ab.
- OPNsense: Jeder Bereich zeigt, wann er zuletzt gelesen wurde.
- **Paketkataloge:** Unter Einstellungen → „Paketkataloge“ legst du je Quelle (WinGet, Homebrew, APT, DNF) fest, wie oft Bastion den Katalog neu holt: von stündlich bis einmal am Tag, benutzerdefiniert oder nur von Hand. Ab Werk bleibt es bei einmal am Tag. Mit „Jetzt laden“ holst du einen Katalog jederzeit sofort, auch direkt im Patchmanagement.
- Geräte mit APT oder DNF frischen ihre Paketlisten auf, bevor sie den Katalog liefern (ab Agent 0.103.1). So fehlt nichts, was gerade erst erschienen ist.
- **Alte Versionen eigener Pakete löschen, nach Zeitraum und Anzahl:** Bastion löscht eine Version erst, wenn sie älter als der Zeitraum ist und nicht mehr zu den letzten Versionen gehört, die bleiben sollen (Vorschlag: die letzten 10). Beides stellst du unter Einstellungen → „Paketspeicher“ ein und änderst es bei Bedarf am einzelnen Paket. Dort steht auch, welche Versionen es gerade treffen würde. Ab Werk löscht Bastion nichts. Die neueste freigegebene Version bleibt immer, ebenso jede, die eine Konfiguration fest vorgibt.
- **Neue Funde von Windows Defender** meldet das Gerät sofort, nicht erst mit dem nächsten Inventar (ab Agent 0.103.1).
- **Prüfung beim Neustart mit Windows Defender:** Ist das Systemlaufwerk mit BitLocker geschützt, warnt Bastion vorher, denn Windows kann beim Start den Wiederherstellungsschlüssel verlangen. Du siehst auch, ob Bastion den aktuellen Schlüssel gespeichert hat. Auf Wunsch hält ein Kästchen BitLocker nur für diesen Neustart an, ab Werk ist es aus. Über API und MCP startet die Prüfung erst, wenn der Hinweis bestätigt ist.
- Nach der Prüfung beim Neustart steht ihr Ergebnis im Reiter „Virenscanner“, auch wenn sie gar nicht gelaufen ist (ab Agent 0.103.2).
- **Jobs in zwei Reitern:** „Globale Jobs“ zeigt, was über Zuweisungen oder für mehrere Geräte gilt, „Einzelne Geräte“ die Jobs für genau ein Gerät, beide mit Anzahl. Ein Link auf einen Job öffnet gleich den richtigen Reiter. Der Filter „Nur ein Gerät“ entfällt.
- API und MCP: `uninstall_app` deinstalliert auch eigene Pakete.

### Geändert
- **Reiter am Gerät und am Kunden:** Passen nicht alle in eine Zeile, stehen sie jetzt in einer zweiten, statt dass du sie zur Seite schiebst. Am Handy bleibt es bei einer Zeile zum Schieben. Der Schalter unter „Mein Konto“ → „Anzeige“ heißt jetzt „Alle Reiter anzeigen“.
- **PCs haben keinen Reiter „Serverrollen“ mehr:** Läuft auf einem Gerät, das kein Server ist, zum Beispiel eine Sicherung oder Hyper-V, steht das dort als eigener Reiter mit seinem Namen, etwa „Backup“. Auf Servern bleibt alles, wie es ist, und alte Links gehen weiter.
- **Eigene Pakete:** „Hochgeladen von“ und „Hochgeladen am“ sind zwei Spalten, jede mit eigenem Filter.
- **Windows Defender, „Zulassen“:** Defender führt manche Datei unter mehreren Namen und sperrt sie nach dem Zulassen des einen unter dem anderen. Bastion sagt das jetzt vorher. Sperrt Defender eine zugelassene Bedrohung danach noch einmal, steht am Fund „Zulassen wirkt nicht“ (ab Agent 0.103.1), dann hilft eine Ausnahme für die Datei oder den Ordner.
- **Funde aus Downloads:** Bastion speichert die Adresse nur noch ohne den Teil hinter dem Fragezeichen, darin stehen oft Zugangsschlüssel. Vorhandene Einträge kürzt der Server beim ersten Start. In den Einzelheiten steht die Adresse jetzt unter „Heruntergeladen von“.
- Funde, die laut Defender nicht mehr aktiv sind, stehen nicht mehr als „Offen“ da (ab Agent 0.103.2).
- **Jobs:** Wartet ein Gerät, weil dort noch ein anderer Job läuft, steht das jetzt da: „Wartet auf anderen Job“. Bei Nachrichten zeigt der Job, ob sie bestätigt oder beantwortet wurde.
- **Jobs bleiben stehen, wenn es ihr Gerät nicht mehr gibt.** Bisher löschte Bastion einen Job nur für ein Gerät still mit. Jetzt steht am Job „Seine Geräte gibt es nicht mehr“, und im Activity Feed der Grund.
- **History im Patchmanagement:** Fertige Aufträge stehen sofort als fertig da, nicht erst nach 10 bis 20 Sekunden. Auch Installationen, Updates und Deinstallationen am Gerät, über „Ausstehende Software-Updates“, Schwachstellen, Jobs, API und MCP stehen jetzt in der History.
- **Fehlerursachen:** Bastion erkennt mehr Ursachen, zum Beispiel eine fehlende Transform-Datei, ein fehlendes Laufwerk, eine Version, die es in der Paketquelle nicht mehr gibt, oder eine nicht eingetragene Paketquelle. Werbung und Hinweise am Ende der Ausgabe gelten nicht mehr als Ursache. Gibt es kein Protokoll, verweist Bastion auch nicht darauf.

### Behoben
- Eine unvollständige Antwort bei „Weitere Quellen“ ersetzt den gespeicherten Stand nicht mehr.
- Der Neustart-Status mit mehreren Gründen war auf Englisch halb übersetzt.
- Der Ausfallbericht eines Standorts öffnete sich nur, wenn der Server in der Zeitzone UTC lief, sonst kam eine Fehlerseite.
- Mehrere Geräte auf einmal zu einem anderen Kunden oder Standort zu verschieben brach mit einem Fehler ab, wenn sie schon einem Standort zugeordnet waren.
- Große Kataloge aus APT und DNF, etwa Debian „main“ oder Ubuntu „universe“, kamen mit „Die Antwort ist zu groß“ nie an. Mit Agent 0.103.1 kommen sie vollständig.
- Stand die Maus über einem Untermenü links, zum Beispiel im Inventar, bewegte das Mausrad erst die Liste rechts. Jetzt scrollt dort nur das Menü, und es reicht immer bis zum unteren Bildschirmrand.
- Virenscanner: Eine unbekannte Prüfart über API oder MCP lehnt Bastion jetzt ab. Vorher lief still eine Schnellprüfung.
- Windows Defender: Stellst du einen Wert auf „Nicht vorgeben“, sagt Bastion jetzt, dass am Gerät der letzte Wert stehen bleibt. Vorher hieß es „Am Gerät eingestellt“.
- **Fehler 400 beim Löschen eines Paketspeichers:** Hatte sich eine Seite im Hintergrund aktualisiert, fehlte neu dazugekommenen Knöpfen und Formularen der Sicherheitsschlüssel. Der Klick endete dann auf einer Fehlerseite des Browsers. Das betraf alle Seiten.
- Ist eine Seite wirklich zu lange offen, sagt Bastion das jetzt in einfachen Worten und führt zurück, statt „HTTP ERROR 400“ zu zeigen.
- Einen anderen Paketspeicher zum Standard zu machen, brach manchmal mit einem Fehler ab.
- Eine laufende Prüfung mit Windows Defender lässt sich wieder abbrechen (ab Agent 0.103.1).
- Im Activity Feed stehen bei Windows Defender die Namen der Funde statt nur ihrer Nummern.
- Remotedesktop: Die eingebauten Lizenzpakete von Windows zählen nicht mehr als installierte Lizenzen, und die Rolle wird zuverlässig gelesen (teils ab Agent 0.103.1).
- Geräte ohne Akku melden bei Firmware-Updates nicht mehr, dass das Netzteil fehlt (ab Agent 0.103.1).
- **Neustart und Herunterfahren ohne „Programme zwangsweise schließen“ verwerfen keine ungespeicherte Arbeit mehr** (ab Agent 0.103.2). Der Agent meldet zuerst alle Benutzer nacheinander ab, und jedes Programm darf das ablehnen. Dann läuft das Gerät weiter, und der Job sagt, bei wem es hing und wer schon abgemeldet ist. Bei gesperrtem Bildschirm und in getrennten Sitzungen fragt der Agent die Programme selbst und nennt das Programm, das ablehnt (ab Agent 0.103.3). Im Zweifel startet das Gerät nicht neu.
- Ist beim Neustart aus einem Job niemand angemeldet, steht das im Lauf statt einer Vorwarnung, die es nie gab.
- Gibt es ein Paket in der Paketquelle nicht, sagt Bastion genau das. Bei Chocolatey steht als Meldung der Grund statt nur „assistance.“ (ab Agent 0.103.2).
- Wird Chocolatey frisch eingerichtet, sind die Paketquellen gleich danach eingetragen, und die erste Installation klappt (ab Agent 0.103.1).
- Programme wie „WinMerge x64“ erkennt Bastion jetzt als installiert, auch im Kiosk. Sagt WinGet „schon installiert“, springt der Knopf im Kiosk nicht mehr wortlos zurück.
- Installieren als angemeldeter Benutzer mit erhöhten Rechten scheiterte bei WinGet mit 0xC0000022 (ab Agent 0.103.1).
- Eigene Pakete: „Erneut versuchen“ nach einem gescheiterten Testlauf startet wieder einen Testlauf, statt eine Freigabe zu verlangen.
- Prüfung beim Neustart: Bastion meldete Erfolg, auch wenn Windows sie ablehnte. Jetzt wartet der Agent die Antwort von Windows ab. Kurz nach dem Hochfahren versucht er es mehrmals und sagt sonst, woran es liegt (ab Agent 0.103.2).
- Jobs beim Systemstart mit „Sofort nach dem Start“ beginnen wenige Sekunden nach der Verbindung statt erst nach bis zu 50 Sekunden.
- Hat jemand die geplante Aufgabe des Wächters unter Windows deaktiviert, schaltet der Agent sie wieder ein (ab Agent 0.103.2).
- Auswahllisten für Zuweisungen zeigen bei sehr vielen Geräten immer dieselben Einträge.
- Jobs: Ohne ausgewählten Job stand rechts „Kein Job passt zum Filter“, obwohl links welche passten.
- **Lokale Konten unter Windows:** Neu angelegte Konten trugen den Vermerk „Kennwort nicht erforderlich“, auch das Admin-Konto von Bastion. Das Kennwort galt trotzdem, Windows hätte später aber auch ein leeres erlaubt. Der Agent nimmt den Vermerk jetzt weg, bei schon angelegten Konten beim nächsten Kennwortwechsel über Bastion (ab Agent 0.103.3).
- **Installationsbefehle für Windows:** Nach „Fertig“ konnte beim Aufräumen noch eine rote Meldung von `Remove-Item` erscheinen, wenn Windows den Benutzerordner abgekürzt schreibt (etwa `ERIKA~1`). Betroffen waren Bastion Connect und der Agent. Installiert war trotzdem alles, nur der Ordner in Temp blieb liegen.
- Umlaute in den Ausgaben älterer Windows-Programme wie msiexec sind wieder lesbar (ab Agent 0.103.1).

## [0.105.0] - 2026-12-28

Agent-Version: 0.102.0 (neu, für die neuen Dienste unter „Serverrollen“ und für VMware nötig), Bastion Connect: 1.20.0. Geräte mit älteren Agents bleiben wie bisher verwaltet. DHCP-Bereiche, DNS-Zonen, Freigaben und Drucker stehen dort weiter unter „System“.

### Neu
- **„DHCP“ unter „Serverrollen“:** Bereiche mit Belegung, Leases, Reservierungen, Optionen, Filter und Failover. Du legst Bereiche an, prüfst sie vorher auf Konflikte, machst aus einer Lease eine Reservierung und sperrst MAC-Adressen.
- **„DNS“:** Zonen, Einträge, Weiterleitungen und Zwischenspeicher. Einträge, die das Active Directory braucht, sind gesperrt.
- **„Dateiserver“:** Freigaben, offene Dateien, Sitzungen, Laufwerke, Schattenkopien und Kontingente. Dazu DFS mit Ordnern, Zielen und Replikation, auf Wunsch zählt Bastion die wartenden Dateien.
- **„Druckserver“:** Drucker, Aufträge, Treiber und Anschlüsse. „Hängenden Auftrag beheben“ geht Schritt für Schritt vor und startet die Druckwarteschlange nur, wenn es nicht anders geht.
- **„Terminalserver“ ausführlicher:** Sitzungen, Sammlungen, veröffentlichte Programme, Profile und Lizenzen.
- **„WSUS“:** Computer, Updates, Gruppen und Abgleiche, Updates freigeben oder ablehnen, Server aufräumen.
- **„Zertifizierungsstelle“:** ausgestellte und gesperrte Zertifikate, offene Anträge, Vorlagen und Sperrlisten. Bastion warnt vor Vorlagen, mit denen sich jeder ein fremdes Zertifikat holen kann. Den privaten Schlüssel der Stelle liest Bastion nie aus.
- **„Failover-Cluster“:** Knoten, Rollen, Datenträger, Netzwerke und Ereignisse. Bastion sagt, wie viele Knoten noch ausfallen dürfen, und prüft vor dem Leeren, ob der Platz auf den anderen reicht.
- **Hyper-V-Replikation** im Bereich „Hyper-V“: Stand jeder Kopie, Testfailover immer ohne Netzwerk, geplant und im Notfall umschalten, Richtung umdrehen und Replikation einrichten.
- **VMware ESXi und vCenter:** eigene Seite am Netzwerkgerät, abgefragt von einem Agent im selben Netz. Virtuelle Maschinen, Snapshots, Datenspeicher, Netzwerke, Hosts, Hardware und Ereignisse, dazu Starten, Herunterfahren, Snapshots und Wartung.
- **VMware-Alarme:** Bestätigst du einen Alarm in Bastion, ist er auch im vCenter bestätigt. Ohne vCenter bildet Bastion die Alarme aus den Meldungen des Hosts. Auf Wunsch stehen sie auch unter „Alarme“, ab Werk ist das aus.
- **Zwei neue Checks:** „Serverrollen“ meldet, was bei einem Dienst Aufmerksamkeit braucht, „VMware-Alarme“ die Alarme aus vCenter oder ESXi.
- **Inventar und Live-Abfrage** überall. Das Ergebnis ersetzt im Inventar, was sich geändert hat. Ist ein Gerät offline, zeigt Bastion den letzten Stand.
- **Rechtsklick-Menüs** in allen neuen Tabellen, **Suche am Gerät** auch in den neuen Inhalten.
- **Neue Rechte** je Dienst zum Ansehen und Verwalten. Nach dem Update hat sie nur der Vollzugriff.
- API und MCP: Stand und jede Aktion der neuen Dienste und von VMware.
- **Ausführliches Log** im Agent und auf dem Server. Kennwörter und Schlüssel stehen nie im Log.
- Demo: Beispiele für alle neuen Dienste, ein vCenter und drei ESXi-Hosts.

### Geändert
- „DHCP-Bereiche“, „DNS-Zonen“, „Freigaben“ und „Drucker“ unter „System“ führen auf Servern in die neuen Bereiche, sobald der Agent neu genug ist. Auf PCs bleibt alles, wo es war.
- Texte aus mehreren Sätzen übersetzt Bastion jetzt Satz für Satz. Vorher blieben manche halb deutsch.

## [0.104.0] - 2026-12-28

Agent-Version: 0.101.0 (neu, für Datenbanken, Exchange, Webserver und die Benutzung von Zertifikaten nötig), Bastion Connect: 1.20.0. Geräte mit älteren Agents bleiben wie bisher verwaltet. SQL-Server, Webseiten und Exchange stehen dort weiter unter „System“.

### Neu
- **„SQL Server“ unter „Serverrollen“:** Instanzen, Datenbanken mit Größe und letzter Sicherung, Aufträge des SQL-Agents, Sitzungen und Einstellungen. Du sicherst Datenbanken, prüfst sie auf Schäden, startest Aufträge und beendest Sitzungen, die andere aufhalten.
- **Zugriff auf SQL Server einrichten:** Der Agent darf dort ab Werk nichts lesen. Einmal mit einem Konto anmelden oder den angezeigten Befehl selbst ausführen genügt. Bastion speichert das Kennwort nicht.
- **Sicherungen stören Veeam nicht:** Bastion sichert SQL-Datenbanken ab Werk als Kopie, die Kette anderer Programme bleibt heil.
- **„PostgreSQL“ und „MySQL und MariaDB“:** Unter Linux Datenbanken, Sitzungen, Benutzer und Einstellungen, dazu Sichern, Aufräumen, Abfrage abbrechen und Anmeldung sperren. Unter Windows Version, Datenordner und Neustart.
- **„Exchange“:** Zustand, Komponenten, Datenbanken, Postfächer und Warteschlangen, dazu Wartungsmodus und Grenzen je Postfach. Mails nachverfolgen geht nur mit eigenem Recht und zeigt nie den Inhalt.
- **„Webserver“:** IIS, nginx, Apache und Caddy mit Webseiten, Anwendungspools, Zertifikaten und Fehlern aus dem Protokoll. Unter Linux prüft Bastion die Konfiguration, bevor es sie neu lädt.
- **Hinweise in einfachen Worten:** Jeder Dienst zeigt oben, was Aufmerksamkeit braucht, was das bedeutet und was du tun kannst.
- **Seite „Zertifikate“** unter „Updates & Sicherheit“: die Zertifikate aller Geräte mit Restlaufzeit und wer sie benutzt. Ausblenden mit Grund, unbenutzte unter Windows löschen, alles live abfragen. Private Schlüssel liest Bastion nie aus.
- **Grenzen einstellbar:** gelb ab 30 Tagen, rot ab 7, Zertifizierungsstellen gelb ab 60. Zertifikate, die sich selbst erneuern, melden sich nur, wenn das scheitert. Dieselben Grenzen gelten für den Check „Zertifikate“.
- **Live abfragen** überall. Das Ergebnis ersetzt im Inventar, was sich geändert hat.
- **Rechtsklick-Menüs** in allen neuen Tabellen, **Suche am Gerät** auch in den neuen Inhalten.
- **Neue Rechte** je Dienst zum Ansehen und Verwalten, dazu „Mails in Exchange nachverfolgen“ und „Zertifikate ausblenden und löschen“. Nach dem Update hat sie nur der Vollzugriff.
- API und MCP: Stand und jede Aktion der Dienste, dazu „list_certificates“, „refresh_certificates“, „hide_certificates“, „show_certificates“, „delete_certificates“ und „set_certificate_rules“.
- **Ausführliches Log** im Agent und auf dem Server. Kennwörter stehen nie im Log.
- Demo: Beispiele für alle Dienste und Zertifikate.

### Geändert
- „SQL-Server“, „IIS-Webseiten“ und „Exchange“ stehen nicht mehr unter „System“, sondern unter „Serverrollen“, sobald der Agent neu genug ist.

## [0.103.0] - 2026-12-28

Agent-Version: 0.100.0 (neu, für Active Directory, Gruppenrichtlinien und Entra Connect nötig), Bastion Connect: 1.20.0. Domänencontroller mit älteren Agents zeigen die AD-Benutzer weiter im Reiter „Benutzer“.

### Neu
- **„Active Directory“ unter „Serverrollen“:** die Domäne als Baum wie in „Active Directory-Benutzer und -Computer“, mit Suche, Rechtsklick-Menüs und einer Übersicht, was gerade nicht stimmt.
- **Benutzer, Gruppen, Computer, Kontakte und Ordner** anlegen, bearbeiten, umbenennen, verschieben und löschen, auch mehrere auf einmal. Dazu Konten entsperren, Kennwörter zurücksetzen, Mitglieder ändern und alle Attribute ansehen.
- **Verschieben mit Vorschau:** Bastion sagt vorher, welche Gruppenrichtlinien dazukommen und welche wegfallen.
- **„Mitarbeiter ausscheiden lassen“:** Konto deaktivieren, Kennwort ersetzen, aus allen Gruppen nehmen und verschieben, alles in einem Schritt.
- **„Konten prüfen“:** gesperrte, abgelaufene und lange nicht benutzte Konten, Kennwörter, die bald ablaufen, und Konten mit veralteter Verschlüsselung. Bei gesperrten Konten steht dabei, von welchem Gerät die falschen Kennwörter kommen.
- **Computer** sind mit ihren Geräten in Bastion verknüpft. Computer ohne Agent findest du mit einem Klick.
- **Replikation:** welcher Domänencontroller sich mit welchem abgleicht, Fehler in einfachen Worten, Abgleich von Hand anstoßen und Betriebsmasterrollen verschieben.
- **Papierkorb:** gelöschte Konten samt Gruppen wiederherstellen, den Papierkorb einschalten.
- **Kennwortregeln** der Domäne und für einzelne Gruppen ansehen, anlegen und ändern.
- **Gruppenrichtlinien:** alle Richtlinien mit Inhalt, Verknüpfungen und den Geräten, auf denen sie ankommen. „Warum kommt sie nicht an?“ prüft Schritt für Schritt Ordner, Vererbung, Gruppen, Filter und Replikation. Geändert werden Richtlinien weiter in der Konsole von Microsoft.
- **Gruppenrichtlinien am Gerät:** Der Reiter „System“ zeigt, welche Richtlinien dort wirklich gelten und warum andere nicht. „Neu laden“ holt sie sofort.
- **„Entra Connect“ unter „Serverrollen“:** letzter Abgleich, Läufe und Objekte, die nicht in Entra ankommen, mit Ursache und Lösung. Den Abgleich startest du von Hand oder hältst ihn an. Bastion warnt vor Versionen, die ab dem 07.04.2027 nicht mehr abgleichen. Die Bremse gegen zu viele Löschungen hebt Bastion nie auf.
- **Sieben neue Rechte** für Active Directory und Entra Connect. Konten mit Macht über die ganze Domäne ändert nur, wer das eigene Recht dafür hat. Wer bisher Benutzer ansehen oder Kennwörter zurücksetzen durfte, darf das nach dem Update auch hier. Alles andere hat zuerst nur der Vollzugriff.
- **Inventar und Live-Abfrage:** Alles wird gespeichert und lässt sich live abfragen, das Ergebnis ersetzt den gespeicherten Stand. Ist der Server offline, zeigt Bastion den letzten Stand.
- **Suche am Gerät** findet auch Konten, Gruppen, Computer und Richtlinien der Domäne.
- API und MCP: 39 neue Funktionen für Active Directory, Gruppenrichtlinien und Entra Connect.
- **Ausführliches Log:** Agent und Server schreiben mit, was sie lesen und ändern. Neue Kennwörter speichert Bastion nie, sie stehen auch in keinem Log.
- Demo: drei Domänen mit Beispielen für alles davon.

### Geändert
- Die Liste der AD-Benutzer, „Ungenutzte Konten“ und „Domänencontroller“ stehen jetzt unter „Active Directory“, sobald der Agent 0.100.0 auf dem Server läuft.

## [0.102.0] - 2026-12-28

Agent-Version: 0.99.0 (neu, für Proxmox, Synology, Cove, NAKIVO und Acronis sowie zum Abbrechen nötig), Bastion Connect: 1.20.0. Geräte mit älteren Agents bleiben wie bisher verwaltet und zeigen weiter die Sicherungen von Veeam und Windows.

### Neu
- **Reiter „Serverrollen“ am Gerät:** Hyper-V, Proxmox, Docker, Terminalserver und „Rollen & Features“ stehen jetzt unter einem Reiter, links im Menü nach Gruppen. Ein Punkt zeigt, wo etwas nicht stimmt. Auf der Übersicht hat jeder Dienst eine Kachel mit seinem Zustand. Das Menü lässt sich einklappen, am Handy wird es zu einer Auswahl. Alte Links funktionieren weiter. API und MCP: „device_server_roles“.
- **„Backup“ unter „Serverrollen“:** alle Aufträge mit Status, letzter guter Sicherung, Ziel und Zeitplan, dazu die letzten Läufe. Jeder Lauf zeigt seine Maschinen und das Protokoll.
- **Fehler in einfachen Worten:** Ist ein Lauf gescheitert, stehen dort die Ursache, was du tun kannst und die Meldung des Programms im Wortlaut.
- **Weitere Programme:** neben Veeam und der Windows-Sicherung jetzt auch Proxmox Backup Server, Proxmox VE, Active Backup for Business und Hyper Backup von Synology, Cove Data Protection, NAKIVO und Acronis.
- **Veeam Backup & Replication 12 und 13:** Der Agent liest aus dem Modul von Veeam, ob es PowerShell 5.1 oder 7 braucht, und versucht sonst die andere. Fehlt PowerShell 7, installierst du es direkt am Gerät.
- **Starten und abbrechen:** normal oder als Vollbackup, am Proxmox VE auch nur für die fehlgeschlagenen Maschinen. Abbrechen geht sofort, bei manchen Programmen auch nach der aktuellen Maschine. Nicht jedes Programm lässt beides zu, Bastion zeigt nur, was geht.
- **Aufräumen am Proxmox Backup Server:** Vor dem Löschen zeigt eine Vorschau, welche Sicherungen wegfallen.
- **Seite „Backups“:** alle Server mit Backup über alle Kunden, dazu alle Läufe und die Server ohne Backup. Mehrere Aufträge oder alle fehlgeschlagenen startest du auf einmal. Braucht ein Server kein Backup, blendest du ihn mit Grund aus.
- **„Zu alt“:** Kommt eine Sicherung deutlich seltener als üblich, warnt Bastion, auch wenn der letzte Lauf gut war.
- **Live abfragen** am Gerät und auf der Seite „Backups“. Das Ergebnis ersetzt den gespeicherten Stand.
- **Rechtsklick-Menüs** für Aufträge, Läufe und Server.
- **Vier neue Rechte:** „Datensicherung abbrechen“, „Alte Sicherungen aufräumen“, „Anmeldung für Backup-Programme hinterlegen“ und „Server ohne Backup ausblenden“. Nach dem Update hat sie nur der Vollzugriff.
- API und MCP: „list_device_backups“, „device_backups“, „start_backup“, „stop_backup“ und „exempt_from_backup“, das Aufräumen über die Aktionen am Gerät.
- **Ausführliches Log:** Agent und Server schreiben mit, welche Programme sie finden, was sie starten und woran eine Abfrage scheitert. Kennwörter stehen nie im Log.
- Demo: Beispiele für alle Programme außer Synology.

### Geändert
- „Datensicherung“ steht nicht mehr unter „System“, sondern als „Backup“ unter „Serverrollen“.

## [0.101.0] - 2026-12-28

Agent-Version: 0.98.0 (neu, für eigene Pakete nötig), Bastion Connect: 1.20.0 (unverändert). Geräte mit älteren Agents bleiben wie bisher verwaltet, eigene Pakete überspringt Bastion dort.

**Für die compose-Datei:** Damit eigene Pakete in einem Ordner auf dem Host liegen, kommt beim Dienst `server` unter `volumes` die Zeile `- ./pakete:/pakete` dazu. Der Ordner muss dem Benutzer des Containers gehören (`mkdir -p pakete && sudo chown 1654 pakete`). Ohne die Zeile landen die Pakete im Volume `server-data`, es geht trotzdem alles.

### Neu
- **Eigene Pakete im Patchmanagement:** Lade MSI- und EXE-Dateien hoch und verteile sie wie Pakete aus WinGet, mit Konfiguration, Zeitplan, mehreren Zuweisungen, Ausnahmen und History.
- **Bastion erkennt den Installer:** MSI, Inno Setup, NSIS, InstallShield, WiX-Bundle, Squirrel und MSI in EXE. Name, Version und passende Parameter trägt es gleich ein.
- **Versionen:** Eine neue Version probierst du auf Wunsch erst auf einem Gerät aus. Verteilt wird sie, sobald du sie freigibst. Eine Freigabe lässt sich zurücknehmen.
- **Platzhalter in den Parametern:** `{{Paketordner}}` und deine eigenen Felder von Gerät, Standort und Kunde. Die Vorschau zeigt den fertigen Befehl für ein Gerät und was noch fehlt. Fehlt ein Wert, startet nichts. Kennwort-Felder erscheinen nur als Punkte und nie im Log.
- **Bis zu 20 Zusatzdateien** je Version, zum Beispiel Antwortdateien. Pakete gelten auf Wunsch nur für einen Kunden.
- **Schon installiert?** Bastion erkennt ein Paket auch, wenn es jemand von Hand installiert hat. Mit „Installiert als“ hilfst du nach. Es lässt sich dann genauso aktualisieren und deinstallieren.
- **Im Kiosk** bieten Konfigurationen auch eigene Pakete an.
- **Installationsfehler** zeigen auch eigene Pakete, mit Fehlercode, Protokoll und Ursache in einfachen Worten, egal ob nach Zeitplan, von Hand oder aus dem Kiosk.
- **Jobs** können auch eigene Pakete deinstallieren.
- **Einstellungen → System → Paketspeicher:** Pakete liegen lokal, in S3 oder auf SMB, NFS, SFTP, FTPS und WebDAV. Du kannst mehrere Orte anlegen, die Verbindung testen und Pakete umziehen. Dazu Grenzen für Dateigröße, Speicherplatz und gleichzeitige Downloads. Alte Versionen löscht Bastion ab Werk nie.
- **S3 direkt:** Auf Wunsch laden Geräte mit einem befristeten Link direkt vom Speicher. Ab Werk aus.
- **Sicherheit:** Jeder Auftrag ist unterschrieben und gilt nur für ein Gerät. Der Agent prüft jede Datei, bevor er etwas startet.
- **Neues Recht** „Eigene Pakete verwalten“. Nach dem Update hat es nur der Vollzugriff.
- API und MCP für eigene Pakete und den Paketspeicher. Freigeben geht nur in der Oberfläche, hochladen nicht über MCP.
- **Rechtsklick-Menüs** für Pakete und Versionen, und ein ausführliches Log auf Server und Agent.

### Behoben
- Über API und MCP ließ sich keine Konfiguration für Programmpakete anlegen, die Liste der Pakete kam nie an.

## [0.100.0] - 2026-12-28

Agent-Version: 0.97.0 (neu, für Rückfragen aus Jobs und den Reiter „Virenscanner“ nötig), Bastion Connect: 1.20.0 (neu, für das Fenster dazu). Geräte mit älteren Agents bleiben wie bisher verwaltet. Fragt ein Job den Benutzer, meldet Bastion dort, dass der Agent zu alt ist.

### Neu
- **Jobs** unter Automation: Bastion führt Aufgaben nach Zeitplan oder von Hand auf deinen Geräten aus. Zur Wahl stehen CMD-Befehl, Neustarten oder Herunterfahren, Dienste steuern, Software deinstallieren, Wake-on-LAN, Nachricht an Benutzer, Wartungsmodus und Schwachstellen-Scan. PowerShell- und Bash-Skripte folgen später.
- **Für wen:** Ein Job gilt für beliebig viele Zuweisungen, für einzelne Geräte oder für beides. Trifft er ein Gerät mehrfach, läuft er dort trotzdem nur einmal. Neue Geräte kommen von selbst dazu.
- **Zeitplan:** feste Uhrzeiten täglich, wöchentlich, monatlich, vierteljährlich oder jährlich, ein fester Abstand (auf Wunsch ab Systemstart), einmalig, einmal je Gerät oder ganz ohne. Dazu „Beim Systemstart“ mit Verzögerung und das Nachholen verpasster Läufe. Alle Zeiten gelten in der Ortszeit des Geräts.
- **Neustart mit Rückfrage:** Der Benutzer sieht dasselbe Fenster wie nach Windows-Updates und kann bis zu dreimal verschieben. Auf Wunsch startet ein Gerät nur neu, wenn ein Neustart nötig ist oder der letzte lange her ist. „Programme zwangsweise schließen“ ist ab Werk aus.
- **Ausführungen:** jeder Lauf mit Ergebnis, Dauer und Ablauf. Bei Fehlern stehen die Ursache in einfachen Worten, der Fehlercode und die Ausgabe dabei, auf Wunsch alles als Textdatei. Von dort führst du den Job noch einmal aus oder brichst einen Lauf ab.
- **Neustarts:** eine Übersicht aller Geräte mit Laufzeit, ausstehendem und geplantem Neustart. Von dort planst du Neustarts für mehrere Geräte, sagst sie ab oder fragst den aktuellen Stand live ab.
- **Reiter „Jobs“ am Gerät:** die Jobs aus Zuweisungen, die nur für dieses Gerät und der Verlauf. „Neuer Job“ im Gerätemenü legt einen Job nur für dieses Gerät an. „Abbrechen“ beendet ihn mit allen weiteren Terminen, der Verlauf bleibt.
- **Alarme von Jobs:** Unter „Alarme“ gibt es den zweiten Reiter „Jobs“ mit dem letzten Lauf je Job und Gerät. Alarme lassen sich bestätigen, zurückstellen oder mit „Erledigt“ und einem Kommentar schließen. Läuft der Job wieder, schließt sich der Alarm von selbst.
- **In Zuweisungen** lassen sich Jobs direkt auswählen, und jede Zuweisung zeigt, welche Jobs sie benutzen.
- **Inventar:** Hat ein Job Dienste gesteuert oder Programme deinstalliert, fragt Bastion das Inventar des Geräts gleich neu ab.
- **Rechtsklick-Menüs** in allen Listen der Jobs. Das Menü öffnet sich jetzt auch in Fenstern.
- **Einstellungen → Überwachung → Jobs:** Verzögerung nach dem Systemstart, Vorgaben für Nachholen und Alarm und wie lange der Verlauf bleibt.
- **Drei neue Rechte:** „Jobs ansehen“, „Jobs ausführen“ und „Jobs verwalten“. Dazu braucht es immer das Recht für das, was der Job tut. Nach dem Update hat sie nur der Vollzugriff.
- API und MCP: 26 neue Funktionen für Jobs, Läufe, Alarme und Neustarts.
- **Reiter „Virenscanner“ am Gerät:** alle erkannten Virenscanner mit Status, auch auf Windows Server ohne Sicherheitscenter, dazu Linux und Mac. Bastion zeigt, woran es einen Virenscanner erkannt hat.
- **Windows Defender am Gerät** prüfen, aktualisieren und einstellen, Funde entfernen, Dateien aus der Quarantäne holen, Ausnahmen pflegen. Ausschalten geht nur mit eigenem Recht, Grund und auf Zeit, danach schaltet der Agent den Schutz selbst wieder ein.
- **Seite „Windows Defender“ unter „Sicherheit“:** Stand aller Geräte, Vorgaben global, je Kunde, Standort oder Gerät, Ausnahmen, Funde und Quarantäne. Ab Werk gibt Bastion nichts vor.
- Für ESET, Kaspersky und Bitdefender lassen sich Prüfung und Aktualisierung starten, für Sophos die Prüfung, für ClamAV beides.
- **Drei Rechte dafür:** „Virenscanner bedienen“, „Windows Defender einstellen“ und „Windows Defender abschwächen“. Nach dem Update hat sie nur der Vollzugriff. API und MCP können alles davon auch.
- **Ausführliches Log:** Server und Agent schreiben mit, warum ein Job beginnt, wartet, ausfällt oder scheitert.

### Geändert
- „Defender-Ausnahmen“ stehen jetzt im Reiter „Virenscanner“ statt unter „System“.

## [0.99.0] - 2026-12-28

Agent-Version: 0.96.1 (neu, für Kiosk, Paketkatalog und Zusatzparameter nötig), Bastion Connect: 1.19.0 (neu, für den Kiosk nötig). Geräte mit älteren Agents bleiben wie bisher verwaltet.

### Neu
- **Programmpakete im Patchmanagement:** WinGet, Homebrew, APT und DNF haben jetzt eigene Bereiche mit den Reitern „Katalog“, „Konfiguration“, „Ausnahmen“ und „History“. Eigene Pakete folgen später.
- **Katalog:** alle Pakete der Quelle mit Paket-ID, Hersteller, Version und der Angabe, auf wie vielen der gewählten Geräte sie sind und wo ein Update fehlt. Du suchst überall oder nur nach Name, Paket-ID, Hersteller, Schlagwort oder Befehl. Bei WinGet wählst du auf Wunsch eine ältere Version. Bei APT und DNF kommt der Katalog aus den Paketquellen der Geräte.
- **Live abfragen:** Was auf den Geräten installiert ist, kommt aus dem Inventar. „Live abfragen“ fragt die gewählten Geräte sofort und ersetzt damit den gespeicherten Stand. Ist ein Gerät aus, gilt der letzte.
- **Direkt installieren:** Geräte wählen, Paket wählen, fertig. Im Fenster stehen die Zielgeräte, „Ausführen als“ und auf Wunsch zusätzliche Parameter. Ist ein Gerät aus, installiert es, sobald es wieder da ist.
- **Konfiguration:** legt für beliebig viele Zuweisungen fest, welche Pakete Bastion installiert und aktuell hält, nur aktualisiert oder ob es alles aus dieser Quelle aktualisiert. Es gilt immer die neueste oder eine ausgewählte Version. Im Fenster „Pakete zuweisen“ suchst du im Katalog und nimmst mehrere Pakete auf einmal auf. Treffen mehrere Konfigurationen ein Gerät, gelten alle zusammen. Mit Tags ordnest und findest du sie wieder.
- **Zeitplan:** feste Uhrzeiten (bis zu zwölf am Tag) oder ein fester Abstand: jede Stunde, alle 2, 4, 6 oder 8 Stunden oder ein eigener ab 15 Minuten, auf Wunsch gezählt ab dem Systemstart. Dazu „Beim Systemstart durchführen“ und „Verpassten Zeitpunkt nachholen“.
- **Fester Abstand auch für Windows-Updates:** Die Richtlinien kennen jetzt ebenfalls „In festem Abstand“ mit „Ab Systemstart“.
- **Ausnahmen:** Diese Pakete installiert und aktualisiert Bastion nicht, für alle Geräte, einen Kunden oder eine Zuweisung. Das gilt auch von Hand und im Kiosk, und sie zählen nicht als ausstehend.
- **History:** jede Installation, jedes Update und jede Deinstallation mit Auslöser, Konfiguration und Ergebnis. Bei Fehlern stehen die Ursache in einfachen Worten, der Fehlercode und das Protokoll vom Gerät dabei. Von dort versuchst du es noch einmal oder legst eine Ausnahme an. Übersprungenes ist erst einmal ausgeblendet.
- **Rechtsklick-Menüs** in Katalog, Konfiguration, Ausnahmen und History, mit den passenden Aktionen für jede Zeile. Konfigurationen lassen sich dort auch duplizieren.
- **Kiosk im Agent-Fenster:** Benutzer unter Windows, auf dem Mac und unter Linux mit grafischer Oberfläche installieren freigegebene Programme selbst, ohne Administrator-Rechte. Die Programme stehen untereinander, gruppiert nach dem Namen der Konfiguration, mit Suche und Filter. Ob Benutzer auch deinstallieren dürfen, stellst du je Konfiguration ein. Kiosk und Deinstallieren sind ab Werk aus.
- **Schon Installiertes wird erkannt**, egal ob es über Bastion, am Gerät von Hand oder über den Kiosk kam. Unter Windows aktualisiert und deinstalliert Bastion es dann auch, im Kiosk ebenso. Auf dem Mac geht das für Programme, die Homebrew verwaltet, unter Linux für alles aus APT und DNF. Konfigurationen mit Zeitplan lassen von Hand Installiertes in Ruhe und schreiben das in die History.
- **Eigene Paketquellen für Windows:** Fehlt die Paketverwaltung auf einem Gerät, richtet Bastion sie vor der ersten Installation selbst ein, auch über Konfigurationen und den Kiosk. Vor jedem Auftrag prüft der Agent außerdem, ob sie aktuell ist, und aktualisiert sie sonst zuerst. Klappt das nicht, läuft der Auftrag mit der vorhandenen Version weiter, und das Protokoll nennt den Grund.
- Wer Konfigurationen und Ausnahmen ändern darf, regelt das Recht „Patchmanagement verwalten“. Zum Installieren und Deinstallieren gelten die vorhandenen Rechte für Software, für zusätzliche Parameter zusätzlich „Remote-Shell“.
- API und MCP: 22 neue Funktionen für Katalog, Konfigurationen, Ausnahmen und History.
- **Ausführliches Log:** Server und Agent schreiben mit, warum eine Konfiguration läuft, was sie überspringt und wie jede Installation ausging. Zusätzliche Parameter stehen nie im Log.
- Demo: Beispiele für alle vier Quellen.

### Geändert
- Das Agent-Fenster ist etwas breiter.
- Zuweisungen zeigen unter „Wird verwendet in“ auch Paket-Konfigurationen und Ausnahmen.

### Behoben
- Kam eine Anmeldung ohne Benutzernamen oder Passwort an, zum Beispiel von einem Programm ohne Browser, stand das als Absturz im Fehler-Protokoll. Jetzt heißt es einfach „Benutzername oder Passwort falsch“.

## [0.98.0] - 2026-12-27

Agent-Version: 0.95.1 (neu, für das Patchmanagement auf Windows nötig), Bastion Connect: 1.18.1 (neu).

### Neu
- **Patchmanagement für Windows-Updates** unter Updates & Sicherheit → „Patchmanagement“, mit sieben Reitern. WinGet, Homebrew, APT, DNF und eigene Pakete folgen später.
- **Kategorie:** Ab Werk gilt für jedes Update der Schweregrad, den Microsoft ihm gibt. Hat es keinen, zählt der Standard seiner Kategorie, zum Beispiel „Wichtig“ bei Sicherheitsupdates. Stellst du bei einer Kategorie selbst einen ein, geht er vor. Dazu gibt es auf Wunsch eine Verzögerung in Tagen. Neue Kategorien tauchen von selbst auf. Vier stehen von Anfang an da: **„Treiber“**, **„Firmware & BIOS“**, **„Funktionsupdates“** (eine neue Windows-Version wie 26H2) und **„Optionale Updates“**. Für diese Updates zählt nur ihre eigene Kategorie, ab Werk mit „Andere“. In neuen Richtlinien kommt das nur von Hand.
- **Ausstehende Updates:** alle fehlenden Windows-Updates aller Geräte mit der Regel, die dafür gilt, und dem nächsten Termin. Ausgewählte Updates planst du für sofort, für den nächsten Termin einer Richtlinie oder für einen eigenen Zeitpunkt ein, auf Wunsch mit Neustart.
- **Optionale Updates**, zum Beispiel eine Vorschau auf den nächsten Monat, stehen dort als „Optional“ und zählen nirgends als ausstehend. Ab Werk kommen sie nur von Hand, das stellst du bei ihrer Kategorie ein.
- **Richtlinien:** je Schweregrad „Erlauben“, „Manuell“ oder „Ignorieren“, dazu ein Zeitplan (sofort, täglich, wöchentlich, monatlich an einem Tag oder zum Beispiel am zweiten Donnerstag, bis zu vier Uhrzeiten) und sieben Arten, danach neu zu starten. Eine Richtlinie kann beliebig viele Zuweisungen haben. Treffen mehrere ein Gerät, gewinnt die höhere Priorität.
- **Beim Neustart installieren:** Auf Wunsch installiert Bastion zusätzlich zu den Uhrzeiten kurz nach jedem Neustart des Geräts, was die Richtlinie erlaubt.
- **Verpassten Zeitpunkt nachholen:** War das Gerät zur Uhrzeit aus, installiert es auf Wunsch, sobald es wieder da ist, am selben Tag oder bis zum nächsten Termin. Dabei fährt Bastion kein Gerät herunter und startet es nur neu, wenn Windows es braucht.
- **Windows-Updates pausieren:** Solange eine Richtlinie pausiert, installiert weder Bastion noch Windows etwas von selbst. Auf Wunsch gibst du ein Ende an, danach geht es von selbst weiter. Von Hand installierst du in Bastion trotzdem.
- **Neustart mit Rückfrage:** Der angemeldete Benutzer darf den Neustart verschieben, so oft du es erlaubst, jeweils um 15 Minuten bis 8 Stunden. Ist niemand angemeldet, startet das Gerät gleich neu. Die Meldung zeigt Bastion Connect mit deinem Logo und deiner Farbe und den Knöpfen „Verschieben“ und „Jetzt neu starten“. Am Knopf steht die Uhrzeit, bis zu der das Verschieben reicht, zum Beispiel „Bis 16:00 Uhr verschieben“. Dazu steht dort, wie oft schon verschoben wurde und wann das Gerät spätestens von selbst neu startet. Ist Verschieben nicht mehr möglich, kommt 30, 15, 5 und 1 Minute vorher eine Vorwarnung mit der Uhrzeit. Diese Zeiten stellst du je Richtlinie ein.
- **Automatische Updates von Windows** schaltet Bastion nur auf Geräten aus, für die eine aktive Richtlinie gilt. Kunden mit WSUS oder eigener Verwaltung bekommen einfach keine Zuweisung und bleiben unberührt. Wer am Gerät selbst nach Updates sucht, sieht dort weiter alle, auch in Bastion gesperrte. Windows 11 installiert sie dann erst nach einem Klick auf „Alle herunterladen und installieren“. Alle fünf Minuten prüft der Agent, ob sie noch aus sind, und schaltet sie sonst wieder aus. Fällt die Richtlinie weg oder installiert sie nichts mehr, stellt er die alte Einstellung wieder her, und Windows holt sich seine Updates wieder selbst.
- **Updates für andere Microsoft-Produkte** wie SQL Server: Gilt eine aktive Richtlinie, schaltet Bastion die Einstellung von Windows ein. Sie bleibt an, auch wenn die Richtlinie später wegfällt. Geräte, die nie eine hatten, und Geräte mit WSUS bleiben, wie sie sind.
- **Updates sperren:** Regeln nach KB-Nummer, Update-ID, Titel oder Kategorie, für alle Geräte, einen Kunden oder eine Zuweisung. Sie gehen jeder Richtlinie vor. Gesperrte Updates installiert Bastion auch von Hand nicht und zählt sie nirgends mehr als ausstehend.
- **Manuelle Installation** für alles, was du von Hand freigeben willst, und **History** mit allen Installationen, dem Auslöser und bei Fehlern der Ursache in verständlichen Worten samt Protokoll. War ein Update schon installiert, bevor Bastion an der Reihe war, steht dort „Nicht mehr nötig“. Hat Windows ein Update nur mit Fehlern installiert, steht dort „Teilweise fehlgeschlagen“. Meldet Windows Erfolg, bietet das Update nach dem Neustart aber wieder an, steht dort „Steht wieder aus“ mit einem Rat. In den Einzelheiten siehst du auch, wie der ganze Durchgang ausging.
- **Update-Steuerung:** zeigt je Gerät, wer die Updates installiert: Bastion, Windows (auch über einen WSUS) oder niemand, mit dem Grund. Pausierte Geräte stehen eigens da.
- **Am Gerät** zeigt der Reiter „Updates“ die Karte „Geltende Patch-Regeln“ mit allen Zuweisungen, der Richtlinie, die gewinnt, dem nächsten Termin und den Sperr-Regeln. Bekommt ein Gerät gar keine Updates, steht dort ein roter Hinweis mit Grund und Lösung.
- **Agent-Status am Gerät:** Fährst du mit der Maus über „Windows-Automatik gesperrt“, steht dort, was das bedeutet, woher die Updates kommen und wann das Gerät es zuletzt gemeldet hat.
- Zuweisungen: neue Aktion „Patch-Richtlinie“.
- **Zuweisungen zeigen, wo sie verwendet werden:** „Wird verwendet in“ nennt auf der Seite der Zuweisung alle Patch-Richtlinien, Check-Pakete, Sperr-Regeln und Einstellungen sowie andere Zuweisungen, die sie benutzen. „Verwendet selbst“ zeigt die Zuweisungen in ihren eigenen Bedingungen und Ausnahmen. Ein Klick führt direkt dorthin. Die Spalte „Verwendet in“ zählt jetzt alles mit. API und MCP: „assignment_links“.
- Neues Recht „Patchmanagement verwalten“ für Kategorien, Richtlinien und Sperr-Regeln. Einplanen darf, wer Updates installieren darf.
- **Neuer Chat:** Der Knopf auf der Seite „Chat“ und im Chat-Fenster oben beginnt einen Chat, ohne dass du vorher das Gerät öffnest. Du suchst nach Kunde, Standort, Computername, Benutzer, Ansprechpartner oder Telefonnummer, auch Tags, Notizen, eigene Felder, Seriennummern und IP-Adressen zählen. Mit Kunde und Standort grenzt du die Liste ein, „Nur angemeldete“ zeigt, wer gerade am Gerät sitzt.
- **Ansprechpartner im neuen Chat:** Findet die Suche einen Ansprechpartner, stehen er und die Geräte seines Standorts da, Benutzer mit gleichem Namen zuerst. Läuft mit jemandem schon ein Chat, öffnet sich dieser. Ist das Gerät aus oder niemand angemeldet, kommt die Nachricht bei der nächsten Anmeldung an.
- API und MCP: alles aus dem Patchmanagement lesen und ändern. Über MCP geht jede Änderung nur als Plan, außer du hast Änderungen ohne Plan erlaubt.
- **Ausführliches Log:** Der Agent schreibt zu jedem Windows-Update den Anlass und das Ergebnis mit, dazu umgestellte Einstellungen, gesperrte Updates und verschobene Neustarts. Im Log des Servers steht, warum ein Termin läuft, ausfällt oder nachgeholt wird, welche Updates nicht dabei sind und ob danach ein Neustart folgt.
- Demo: Beispiele für Richtlinien, Sperr-Regeln und Kategorien.
- **Seite „Über …“:** Ein Klick auf den Namen unten links öffnet sie. Der Name kommt aus Einstellungen → Branding → „Name“, ohne eigenen Eintrag steht dort „Bastion RMM“. Die Übersicht zeigt Version, Baudatum, Agent-Version, Datenbank, Laufzeit, Lizenz und Quellcode und kann jeder öffnen, der angemeldet ist.
- **Kontakt im Branding:** Firma, Anschrift, E-Mail, Telefon und Webseite stehen auf Wunsch auf der Seite „Über …“, damit jeder weiß, wer bei Fragen hilft. Leere Felder fehlen dort.
- **Fehler-Protokoll:** Der Server merkt sich jede Anfrage, die er mit einem Fehler beantwortet hat (Status 400 bis 599, ohne 401 und 404), Fehler bei Meldungen der Agents und Abstürze im Hintergrund. Zu jedem steht in einfachen Worten, was passiert ist und was du tun kannst, dazu die technischen Angaben zum Kopieren. Es bleiben höchstens 100 Einträge, gleiche Fehler stehen in einer Zeile mit ihrer Anzahl. Kennwörter, Tokens und Schlüssel macht Bastion vor dem Speichern unkenntlich.
- Neues Recht „Fehler-Protokoll ansehen“. Nach dem Update hat es nur, wer Vollzugriff hat.
- **Komponenten:** alle Programme, Bibliotheken und Daten von anderen, die in Bastion stecken, mit Version, Zweck und Lizenz. Die Versionen liest jeder Bau selbst aus den Projektdateien.
- API und MCP: Übersicht, Komponenten und Fehler-Protokoll lesen, Einträge im Fehler-Protokoll löschen und den Kontakt im Branding ändern.
- **Gerätereiter in einer Zeile:** Alle Reiter am Gerät und am Kunden stehen jetzt in einer Zeile, die meistgenutzten zuerst. Passen nicht alle nebeneinander, schiebst du die Zeile mit den Pfeilen zur Seite. Schaltest du „Reiter in einer Zeile“ unter „Mein Konto“ → „Anzeige“ aus, steht der Rest stattdessen unter „Mehr“.
- **Suche in den Einstellungen** findet jetzt auch einzelne Rechte und Seiten, die nicht in den Einstellungen liegen, zum Beispiel „Patchmanagement → Richtlinien“.
- **Deinstallation bis zum Ende verfolgt:** Entfernst du ein Gerät mit Deinstallation, bleibt es als „Wird deinstalliert“ stehen, bis es bestätigt, dass der Agent wirklich weg ist. Bisher verschwand es schon, wenn der Agent anfing.
- **Klappt die Deinstallation nicht**, steht am Gerät die Ursache in verständlichen Worten, dazu der Fehlercode, das Log vom Gerät und ein Befehl für die Deinstallation von Hand. Mit „Erneut versuchen“ startest du sie noch einmal. Kommt 20 Minuten lang keine Antwort, steht dort „Deinstallation nicht bestätigt“. Das braucht den Agent 0.95.0, ältere Agents verschwinden wie bisher sofort. API und MCP zeigen den Stand unter „removal“ und kennen „retry_device_uninstall“.
- **Agent weg, nur ein Rest geblieben:** Hält ein anderes Programm noch eine Datei im Programmordner fest, löscht Windows den Rest beim nächsten Neustart. Am Gerät steht dann „Agent weg, Rest geblieben“ mit dem Knopf „Eintrag löschen“ statt „Erneut versuchen“, das dort nie ankäme. Ist der Agent bis zum Neustart wieder installiert, bleibt alles, wie es ist. Das braucht den Agent 0.95.1.
- **Kunden und Standorte samt Geräten löschen:** Bisher ging das nur, wenn keine Geräte mehr darin waren. Jetzt zeigt eine Warnung alle Geräte mit Namen, auch die gerade offline sind, und dass auf ihnen der RMM-Agent deinstalliert wird. Zum Bestätigen tippst du „entfernen“ ein, wie beim Entfernen eines Geräts. Ohne Geräte bleibt es bei der einfachen Rückfrage.
- **Warten oder sofort löschen:** Entweder bleibt der Kunde oder Standort als „Wird gelöscht“ stehen, bis alle Agents weg sind, mit dem Stand jedes Geräts und „Löschen abbrechen“. Oder alles verschwindet gleich, und jeder Agent deinstalliert sich, sobald er sich das nächste Mal meldet. Das klappt auch mit älteren Agents.
- **Nur wirklich gelöschte Geräte** bekommen diesen Auftrag. Einen Agent, den Bastion bloß nicht kennt, etwa nach dem Einspielen einer älteren Datensicherung, weist es wie bisher nur ab. Installierst du den Agent auf einem gelöschten Gerät neu, meldet er sich dort frisch an und bleibt.
- Mehrere Standorte eines Kunden löschst du auf einmal, auch mit Geräten darin. Solange ein Kunde oder Standort gelöscht wird, kommt kein neues Gerät hinein.
- Zum Löschen mit Geräten brauchst du zusätzlich die Rechte „Geräte entfernen“ und „Agent deinstallieren“. API und MCP: „delete_customer“ und „delete_site“ kennen „withDevices“ und „now“, dazu kommen eine Vorschau und das Abbrechen. Ohne „withDevices“ lehnen sie wie bisher ab, wenn noch Geräte darin sind.

### Geändert
- **Seitenleiste neu geordnet:** Netzwerk sowie Updates & Sicherheit sind eigene Gruppen, die Zeilen stehen enger, und „Einstellungen“ steht immer sichtbar unten. Geplante Funktionen stehen weiter blass dabei, beim Darüberfahren siehst du, dass sie noch folgen. Die Leiste merkt sich, wohin du gescrollt hast.
- **„Benutzer“** steht jetzt in den Einstellungen unter „Sicherheit & Zugang“, „Anmeldungen“ ist dort ein Reiter. Alte Links führen weiter dorthin. Die Zahl der unbestätigten Fehlversuche steht jetzt neben „Einstellungen“.
- **Das Menü „…“ am Gerät** ist in Untermenüs gegliedert und passt damit auf jeden Bildschirm. Das Rechtsklick-Menü ist genauso aufgebaut und kann jetzt auch neu starten, herunterfahren und einen Neustart planen.
- **Mein Konto** sieht aus wie die Einstellungen, mit Reitern und einer gemeinsamen Speicherleiste.
- **Patchmanagement:** Die Tabellen beginnen weiter oben. Die Quellen stehen neben der Überschrift, die Erklärung hinter einem „i“ und die Auswahlfelder hinter dem Knopf „Filter“, der auch zeigt, wie viele gerade etwas ausblenden.
- **„Globale Ausnahmen“** ist jetzt ein Reiter bei „Zuweisungen“. Alte Links führen weiter dorthin.
- **Schalter und Kästchen** lassen sich mit einem Klick irgendwo in ihre Zeile umstellen. Das „i“ und „Standard“ behalten ihre eigene Wirkung.
- Fernwartung und Sensoren: Die Spalte mit dem Text ist breiter und bricht nicht mehr nach jedem zweiten Wort um. „Version“ und „Systeme“ der Sensoren blendest du über „Spalten anpassen“ ein.
- **Alle Seiten aktualisieren sich unbemerkt im Hintergrund**, ohne neu zu laden. Nur was sich geändert hat, wird ausgetauscht. Scrollen, markierte Zeilen, Filter, aufgeklappte Bereiche und angefangene Eingaben bleiben, wie sie sind. Solange ein Fenster offen ist oder du tippst, wartet Bastion damit, und in einem verdeckten Tab holt es die Seite erst nach, wenn du zurückkommst. Als Besuch unter „Zuletzt verwendet“ zählt das nicht, und die Abmeldung bei Untätigkeit verschiebt es nicht.
- **Ein offenes Rechtsklick-Menü bleibt stehen**, auch wenn sich die Seite darunter aktualisiert. Es schließt sich nur noch, wenn du selbst scrollst, daneben klickst oder Esc drückst.
- **MCP: „Änderungen ohne Plan erlauben“ gilt jetzt für alles.** Ist der Schalter für einen API-Key oder ein verbundenes Programm an, fragt Bastion bei nichts mehr nach, auch nicht beim Löschen, bei Eingriffen auf Geräten, bei Änderungen an vielen Geräten und bei Skripten. Bisher brauchte das weiter einen Plan. Grenzen setzt nur noch die Rolle. **Hast du den Schalter schon an, gilt das nach dem Update sofort.** Ab Werk bleibt er aus, und API-Keys anlegen geht über MCP weiterhin nicht.
- Der Verlauf der Windows-Updates speichert jetzt auch Defender-Signaturen und Store-Apps. Im Cockpit zählen sie weiterhin nicht, in der History blendest du sie ein.

### Behoben
- Ging die Datenbank genau während des Abrufs der Schwachstellen kurz weg, beendete sich der ganze Server und startete neu. Jetzt läuft er weiter und holt den Abruf nach.
- Windows-Updates standen im Verlauf um die Zeitzone verschoben, in Deutschland eine oder zwei Stunden zu früh, und in der History deshalb doppelt. Der neue Agent meldet die richtige Zeit, und Bastion berichtigt damit die letzten Einträge jedes Geräts.
- Kurz nach dem Hochfahren lehnt Windows manche Abfragen noch ab. Der Agent fragt dann bald noch einmal, statt viele Warnungen ins Log zu schreiben, auch bei BitLocker. Nennt Windows keinen Grund, steht der Fehlercode da.
- Hat Windows nur einen Teil der Updates installiert, galt der ganze Auftrag als erfolgreich. Jetzt heißt er „Teilweise fehlgeschlagen“, auch in der API und über MCP.
- Ein installiertes Windows-Update, das noch auf den Neustart wartet, bot Bastion nach der nächsten Suche wieder zum Installieren an. Der neue Agent lässt es bis dahin weg.
- Agent-Version → „Zusatzprogramme“: Die Gerätetabelle machte die Seite mehrere Bildschirme lang. Jetzt gibt es dort Reiter, und die Tabelle endet am unteren Bildschirmrand.
- Benutzer: Die Rolle in der Tabelle war abgeschnitten.
- Mein Konto: Der QR-Code für die Authenticator-App war unlesbar und ließ sich nicht scannen.
- **Einstellungen und „Mein Konto“:** Viele Schalter ließen sich mit der Maus nicht umstellen, stattdessen ging die Erklärung auf oder es passierte nichts.
- Auf Englisch ließen sich Geräte und Netzwerkgeräte in der Oberfläche nicht entfernen: Bastion bat um das Wort „remove“, nahm aber nur „entfernen“ an.
- Am Handy ragten manche Menüs, zum Beispiel „…“ am Gerät, über den Bildschirmrand hinaus.
- Trennte sich ein Gerät, während der Server seine Check-Ergebnisse speicherte, stand das als Fehler im Log. Kurz nach dem Verbinden konnten dabei einzelne Ergebnisse verloren gehen.
- **Installation unter Windows:** Scheiterte die erste Installation, brach das Aufräumen danach an einer fehlenden Aufgabe ab und ließ Reste liegen.

## [0.97.2] - 2026-12-27

Agent-Version: 0.93.0, Bastion Connect: 1.17.2 (beide unverändert).

### Neu
- **Alle Einstellungsseiten sind gleich aufgebaut**: oben ein Kopf mit einem Satz, den Knöpfen und den Reitern, darunter Abschnitte mit dem Namen links und dem Feld rechts. Lange Erklärungen stehen hinter einem „i“, Seltenes unter „Erweitert“.
- **Eine Speicherleiste je Seite**: Sobald du etwas änderst, erscheint unten eine Leiste mit der Zahl der Änderungen, „Verwerfen“ und „Speichern“. Geänderte Zeilen sind gelb markiert. Das gilt auch für Schalter, die bisher sofort gespeichert haben.
- **Zurück zum Standard**: Weicht ein Wert ab, steht daneben „Standard: …“. Ein Klick stellt ihn wieder ein.
- **Eigene Regeln**: Bei Agent-Oberfläche, Admin-Kennwörtern, Fernwartung, RustDesk und Chat stehen der globale Standard und die Ausnahmen in eigenen Reitern. „+ Eigene Regel“ fragt nach Ebene und Ziel und öffnet dann das Fenster.
- **Alle Vorlagen lassen sich selbst anlegen, bearbeiten und löschen**, auch die mitgelieferten: für KI-Befehle, OPNsense, MikroTik, Check-Pakete und Zuweisungen. Geänderte und gelöschte mitgelieferte Vorlagen holst du mit einem Klick zurück. Ein Update von Bastion überschreibt deine Änderungen nicht.
- KI-Befehle: „Als Vorlage speichern“ an jedem Befehl. Eine Vorlage hat nie eine KI-Freigabe.
- OPNsense: Neue Vorlagen kannst du Eintrag für Eintrag zusammenstellen, ohne vorher eine Firewall zu öffnen.
- Check-Pakete und Zuweisungen: Ein Stift in der Auswahl öffnet die Vorlage direkt.
- Benachrichtigungen: „Testen“ gibt es jetzt für Telegram, E-Mail und Webhook einzeln.
- **API und MCP-Server** lesen und ändern den Inhalt von Vorlagen, legen KI-Befehle daraus an und setzen Vorlagen zurück. „test_notifications“ hat den neuen Parameter „way“ für einen einzelnen Weg.
- **Neue Seite „Wartungen“** nach „Geräte“: alle Wartungsfenster mit Kunde, Typ, Herkunft, nächstem Slot, Geräten und Status, dazu Suche, Filter und Export als CSV. Ein Klick auf die Zeile öffnet das Fenster, ein Klick auf die Anzahl zeigt die Geräte.
- **Wartungsmodus setzen** mit Name, Beschreibung und Zeitraum: einmalig (auch ohne Ende), täglich, wöchentlich, monatlich oder Hot Standby. Für alle Geräte eines Kunden, einen Standort oder bestimmte Geräte.
- **Hot Standby:** Die Wartung endet je Gerät von selbst, sobald es nach einer Abwesenheit wieder online ist.
- **Checks pausieren:** Auf Wunsch laufen während der Wartung auch keine Checks, sonst werden nur Alarme unterdrückt.
- Am Gerät gibt es den Reiter „Wartung“. Dort legst du Wartungen an, nimmst das Gerät aus einem Fenster oder löschst das Fenster. Anlegen geht auch über das Menü mit den drei Punkten.
- **Rechtsklick auf ein Gerät:** „Wartungsmodus setzen“ öffnet das Fenster direkt dort, wo du gerade bist: in den Gerätelisten, der Seitenleiste, den Favoriten und der Topologie.
- **Update-Neustart:** Startet ein überwachtes Gerät nach Updates neu, unterdrückt Bastion den Alarm, bis es wieder da ist, höchstens 60 Minuten.
- Zuweisungen: neue Aktion „Wartung“ für wiederkehrende Fenster nach Regeln.
- API und MCP: Wartungen lesen, anlegen, ändern und löschen, Geräte herausnehmen und wieder aufnehmen.
- **Checks nach dem Gerätestart:** Startet ein Gerät oder startet es neu, laufen seine Checks erst nach einer Wartezeit, ab Werk nach 10 Minuten. So lösen Dienste, die länger zum Starten brauchen, keinen Alarm mehr aus. Einstellen kannst du das unter „Sensoren & Checks“ im neuen Reiter „Ausführung“. Von Hand läuft ein Check weiterhin sofort. Für Netzwerkgeräte ohne Agent gilt die Wartezeit nicht.

### Geändert
- **API: drei Adressen geändert.** Wartungsfenster ändern, schalten und löschen geht jetzt unter `/maintenance-windows/{window}` statt `/maintenance-windows/{kind}/{id}/{window}`. Eigene Skripte musst du anpassen, im MCP-Server ändert sich für dich nichts.
- Laufende Wartungen und bisherige Wartungsfenster werden beim Update übernommen.
- Neue Reiter, zum Beispiel „Aufbewahrung“, „Speicherplatz“ und „Protokolle“ bei „Daten & Aufbewahrung“ oder „Updates“, „Sicherungen“ und „Protokolle“ bei „Wartung“. Alte Links und die Suche führen weiter an die richtige Stelle.
- Nach dem Speichern bleibt der Reiter offen, in dem du warst.

### Behoben
- Rechtsklick auf ein Gerät beim Kunden, am Standort und in den Favoriten: Dort fehlten die meisten Punkte, zum Beispiel Fernwartung, Shell und BitLocker. Jetzt ist das Menü überall gleich.
- Admin-Kennwörter: In den Einstellungen ließ sich keine eigene Regel für Kunden, Standorte oder Zuweisungen öffnen.
- Der Eintrag „Daten & Aufbewahrung“ brach im Menü links um.
- Englische Oberfläche: Einige Texte in den Einstellungen standen noch auf Deutsch.

## [0.97.1] - 2026-12-27

Agent-Version: 0.93.0, Bastion Connect: 1.17.2 (beide unverändert).

### Neu
- **Vorlagen durchsuchen**: Überall, wo du eine Vorlage auswählst, steht jetzt ein Suchfeld. Das gilt für neue Check-Pakete, neue Zuweisungen, die Vorlagen der KI-Befehle, die fertigen Vorlagen für OPNsense und MikroTik und die Seite „Vorlagen“.
- Mehrere Wörter gehen in beliebiger Reihenfolge, und Umlaute sind egal. Bei den KI-Befehlen wird auch im Skript, im Betriebssystem und in „Nur lesen“ oder „Ändert etwas“ gesucht.
- „Alle auswählen“ bei den Vorlagen der KI-Befehle nimmt nur, was die Suche gerade zeigt. Was du vorher angehakt hast, bleibt angehakt.
- **API und MCP-Server**: „list_templates“ hat den neuen Parameter „q“ für die Suche.

### Geändert
- Die Auswahl des Sensors bei einem neuen Check und die Liste der KI-Befehle suchen genauso: mehrere Wörter, Umlaute egal.
- Beim Anwenden einer Vorlage auf mehrere Firewalls oder Router lässt sich die Liste der Vorlagen immer durchsuchen, auch nach der Beschreibung. Bisher ging das erst ab acht Vorlagen und nur nach dem Namen.

### Behoben
- In der englischen Oberfläche standen die Namen der fertigen Vorlagen für OPNsense und MikroTik auf Deutsch.

## [0.97.0] - 2026-12-27

Agent-Version: 0.93.0, Bastion Connect: 1.17.2 (beide unverändert).

### Neu
- **Einstellungen neu gegliedert**: Statt einer langen Liste gibt es sieben Gruppen: „Allgemein“, „Sicherheit & Zugang“, „Überwachung“, „Netzwerk“, „Geräte & Agent“, „Fernwartung & Chat“ und „System“. Im Menü links ist immer nur eine offen.
- **Übersicht**: Die Einstellungen beginnen mit einer Kachel je Gruppe. Darüber steht, was auf dich wartet, zum Beispiel eine neue Bastion-Version oder ein Agent, den du freigeben musst. Im Menü zeigt ein gelber Punkt die Stelle.
- **Suche in den Einstellungen**: Das Feld oben rechts findet jede einzelne Einstellung, zeigt ihren Wert und springt direkt hin.
- Oben steht der Pfad zur offenen Seite, zum Beispiel „Einstellungen › Überwachung › Schwachstellen“. Am Handy wählst du die Seite über ein Auswahlfeld.

### Geändert
- **Zusammengelegt**: Sprache und Zeitzone stehen auf einer Seite „Sprache & Zeit“. Die Seite „Allgemein“ entfällt.
- **Neue Seite „Inventar & Aufträge“**: Inventarisierung, öffentliche IP, vorgemerkte Aufträge und neu installierte Agents.
- **Neue Seite „Schwachstellen“**: Abruf der CVE-Daten und Scans, bisher unter „Daten“.
- **Umbenannt**: „Überwachung“ heißt jetzt „Ausfälle & Status“, „Zuweisungen“ heißt „Globale Ausnahmen“ und „Netzwerk“ heißt „Kategorien & Ports“.
- Alte Links und Lesezeichen führen auf die neue Stelle. Rechte sowie Adressen und Namen der Funktionen in API und MCP-Server bleiben gleich.

### Behoben
- **Suche**: „kennwort“ findet jetzt auch „Admin-Kennwörter“. Umlaute spielen beim Suchen nach Einstellungen keine Rolle mehr.
- **Suche auf Englisch**: Bei den Treffern stand „AN“ und „AUS“ auf Deutsch, jetzt steht dort „ON“ und „OFF“.

## [0.96.1] - 2026-12-27

Agent-Version: 0.93.0, Bastion Connect: 1.17.2 (beide unverändert).

### Geändert
- **SNMP-MIBs**: Die Gruppen der Hersteller sind zuerst alle zugeklappt. Welche du aufklappst, merkt sich der Browser. Beim Filtern und Sortieren sind weiter alle Treffer zu sehen.
- Das Kästchen „Alle markieren“ wählt dort nur MIBs aus aufgeklappten Gruppen. So löschst du nichts, was gerade nicht zu sehen ist.

## [0.96.0] - 2026-12-27

Agent-Version: 0.93.0 (neu), Bastion Connect: 1.17.2 (unverändert). KI-Befehle laufen auf einem Gerät erst, wenn dort Agent 0.93.0 installiert ist.

### Neu
- **KI-Befehle** (unter „Automation“): fertige Skripte für Windows, Linux und macOS. Kommt ein KI-Programm wie Claude über API und MCP-Server nicht weiter, führt es einen Befehl auf dem Gerät aus und arbeitet mit der Ausgabe weiter. Du selbst startest sie im „…“-Menü des Geräts oder fügst sie in die Shell ein. 21 Vorlagen sind dabei, zum Beispiel Systemüberblick, Fehler der letzten 24 Stunden und offene Ports.
- **KI-Freigabe**: Ein KI-Programm sieht nur Befehle, die du freigegeben hast. Ab Werk ist keiner freigegeben, und den Schalter gibt es nur in der Oberfläche. Ändert ein KI-Programm einen Befehl, ist die Freigabe wieder weg.
- **„Nur lesen“ und „Ändert etwas“**: Freigegebene Befehle mit „Nur lesen“ laufen sofort. Bei „Ändert etwas“ zeigt das KI-Programm zuerst einen Plan mit dem ganzen Skript und braucht dein Ja, auch wenn „Änderungen ohne Plan“ eingeschaltet ist.
- **Eigene Skripte der KI**: Passt kein Befehl, kann ein KI-Programm ein eigenes Skript vorschlagen. Du siehst es ganz, und es läuft erst nach deinem Ja.
- Jede Ausführung steht mit Skript und Ausgabe im Activity Feed. Wie lange, stellst du unter „Daten & Aufbewahrung“ ein (Vorgabe: 90 Tage).
- **MIBs nach Hersteller**: Unter Einstellungen → „SNMP-MIBs“ stehen die Dateien nach Hersteller gruppiert, jede Gruppe lässt sich zuklappen. Erkennt Bastion den Hersteller nicht oder falsch, wählst du ihn selbst oder legst eine eigene Kategorie an, auch für mehrere Dateien zugleich.
- **Hintergrundfarbe im Branding**: Neben der Akzentfarbe stellst du auch den Hintergrund ein, getrennt für das dunkle und das helle Design. Karten, Seitenleiste, Linien und Schrift rechnet Bastion passend dazu aus. Das gilt für die Weboberfläche und die Anmeldeseite, das Fenster am Gerät behält seinen Hintergrund.
- **API und MCP-Server**: neue Funktionen für KI-Befehle, MIB-Kategorien und Hintergrundfarbe, im MCP-Server dazu die Werkzeuge `list_ai_commands` und `run_command`.

### Geändert
- **Neustart nur bei verbundenen Geräten**: Ist ein Gerät offline, lässt es sich nicht mehr neu starten, auch nicht über die Mehrfachauswahl, die API oder den MCP-Server. Bisher merkte Bastion den Neustart vor und führte ihn später aus. Schon vorgemerkte Neustarts bricht Bastion beim Update ab. Geplante Neustarts mit fester Uhrzeit bleiben, wie sie sind.
- Die Frist für vorgemerkte Neustarts unter Einstellungen → „Allgemein“ entfällt damit.
- **Inventar**: Ist ein Teil gerade erst fällig geworden, steht dort „Läuft gleich“. „Überfällig“ erscheint nur noch, wenn wirklich etwas ausgeblieben ist.

### Behoben
- **Wartung → „Updates“**: Bei CVE und bei DB-IP, GeoNames blieb nach dem Laden der alte Stand stehen. Die Tabelle zeigt jetzt den aktuellen.

### Sicherheit
- Drei neue Rechte: „KI-Befehle ausführen“, „Eigene Skripte der KI“ und „KI-Befehle verwalten“. Nach dem Update hat sie nur der Vollzugriff. Die Skripte laufen als SYSTEM bzw. root.
- Über die REST-API laufen nur freigegebene Befehle mit „Nur lesen“. Alles andere geht nur mit einem Plan im MCP-Server.
- Ob ein KI-Programm vor dem Ausführen wirklich fragt, hängt vom Programm ab, wenn es Rückfragen von Bastion nicht unterstützt. Erlaube das Werkzeug `execute_change` dort deshalb nicht dauerhaft.

## [0.95.2] - 2026-12-27

Agent-Version: 0.92.1, Bastion Connect: 1.17.2 (beide unverändert).

### Neu
- **Eigener Name für verbundene KI-Programme**: Auf der Seite „Zugriff auf Bastion erlauben?“ kannst du der Verbindung einen Namen geben, zum Beispiel „Claude am Laptop“. Vorgeschlagen wird der Name des Programms. Unter „Verbundene Programme“ änderst du ihn später mit dem Stift. Er steht auch im Activity Feed. Das Programm und die Adresse, an die der Zugriff geht, bleiben daneben sichtbar.
- **API und MCP-Server**: Die Funktion `rename_ai_program` benennt eine Verbindung um. Ein Programm kann sich nicht selbst umbenennen.

### Behoben
- Ein KI-Programm, das beim Anmelden die Adresse mit einem Zusatz wie `/mcp?v=2` angibt, wird nicht mehr abgelehnt.

## [0.95.1] - 2026-12-27

Agent-Version: 0.92.1, Bastion Connect: 1.17.2 (beide unverändert).

### Geändert
- Die `openapi.json` ist jetzt eingerückt und lässt sich im Browser direkt lesen, auch ohne den Haken „Quelltextformatierung“.

### Behoben
- **Änderungen ohne Plan**: Manche KI-Programme merken sich die Liste der Werkzeuge vom ersten Verbinden. Wer den Schalter danach eingeschaltet hat, bekam das Werkzeug `change` dort nicht zu sehen. Es steht jetzt immer in der Liste und lehnt ab, solange der Schalter aus ist. Fehlt es nach dem Update noch, verbinde das Programm einmal neu und schalte dort „Änderungen ohne Plan“ wieder ein.

## [0.95.0] - 2026-12-27

Agent-Version: 0.92.1, Bastion Connect: 1.17.2 (beide unverändert).

### Neu
- **KI-Programme über die Bastion-Anmeldung verbinden (OAuth)**: Du trägst im Programm nur noch die Adresse ein. Bastion öffnet sich, du meldest dich wie gewohnt mit 2FA an, wählst eine Rolle und klickst auf „Erlauben“. Einen API-Key brauchst du dafür nicht mehr. Damit lässt sich auch ChatGPT im Browser verbinden.
- **Verbundene Programme** unter Einstellungen → „API & MCP“: Die Liste zeigt, wer welches Programm mit welcher Rolle verbunden hat und wann es zuletzt da war. Trennen wirkt sofort.
- Unter „Wer sich verbinden darf“ schaltest du die Anmeldung für Programme aus oder erlaubst weitere Adressen. Erlaubt sind von Anfang an Claude, ChatGPT, Gemini und Programme auf dem eigenen PC.
- **Änderungen ohne Plan erlauben**: Unter „API & MCP“ kannst du je API-Key und je verbundenem Programm einstellen, dass ein KI-Assistent einzelne Änderungen sofort ausführt, etwa einen Check anlegen, einen Alarm bestätigen oder eine Notiz schreiben. Ab Werk ist das aus. Löschen, Eingriffe auf Geräten, Nachrichten, Rechte, Einstellungen und Änderungen an vielen Geräten brauchen weiter einen Plan.
- **Notfallblatt als PDF** unter Einstellungen → „Wartung“: Es erklärt Schritt für Schritt, wie Bastion nach einem Totalausfall auf einem neuen Server zurückkommt. Dazu stehen darauf die Angaben zu deinem Server, die letzten Sicherungen und Zeilen zum Eintragen, wo du Sicherung und Kennwort aufbewahrst. Kennwörter, Schlüssel und Tokens stehen nicht darin.

### Geändert
- Die Anleitung unter „API & MCP“ erklärt jetzt auch ChatGPT und Gemini im Browser. Gemini bietet eigene Server laut Google bisher nur in den USA, auf Englisch und mit privatem Konto an.
- API-Keys gelten weiter wie bisher, auch für schon verbundene Assistenten.

### Behoben
- **Ersteinrichtung**: In der Auswahl der Zeitzone sahen die Einträge wie Knöpfe aus, der gewählte war kaum lesbar.

### Sicherheit
- Ein Programm darf nie mehr als die Person, die zugestimmt hat. Verliert sie ein Recht, verliert es auch das Programm. Zustimmen kann nur, wer das Recht „API-Keys verwalten“ hat.
- Ein Programm verliert den Zugriff, wenn die Person deaktiviert wird oder ein neues Kennwort bekommt, und nach 30 Tagen ohne Benutzung. Benutzt jemand einen alten Zugang noch einmal, trennt Bastion das Programm.
- Änderungen ohne Plan lassen sich nur in der Oberfläche erlauben, nie über MCP oder die API. Einen Plan brauchen auch dann Checks mit gespeichertem Kennwort und zum Beispiel Tags, nach denen sich eine Zuweisung richtet.
- Der Zugang gilt nur für den MCP-Server, nicht für die REST-API. Erfundene Zugänge zählen bei der automatischen Sperre wie falsche Anmeldungen.

## [0.94.0] - 2026-12-27

Agent-Version: 0.92.1, Bastion Connect: 1.17.2 (beide unverändert).

### Neu
- **MCP-Server**: KI-Assistenten wie Claude können jetzt mit Bastion arbeiten, etwa Geräte und Alarme nachsehen, Fehler suchen oder Einstellungen ändern. Die Adresse ist `/mcp`, angemeldet wird mit einem API-Key. Unter Einstellungen → „API & MCP“ steht, wie du Claude, ChatGPT am PC, Gemini CLI, Mistral, Perplexity, Copilot, Cursor, LM Studio, Open WebUI, n8n und andere Programme verbindest. Dort steht auch, was über den MCP-Server nicht geht.
- **Änderungen erst als Plan**: Will ein Assistent etwas ändern, prüft Bastion das zuerst und zeigt, welche Geräte und Kunden es betrifft und welche Werte sich ändern. Ausgeführt wird es in einem zweiten Schritt, nach deinem Ja. Ein Plan gilt einmal und höchstens 30 Minuten. Hat jemand die Werte inzwischen geändert, führt Bastion ihn nicht aus.

### Geändert
- In den Einstellungen heißt der Eintrag „API“ jetzt „API & MCP“.
- Ein API-Key gilt im Header `Authorization` jetzt auch ohne „Bearer“ davor.
- **Swagger**: Alle Einträge sind von Anfang an ausgeklappt.
- Swagger zeigt bei einigen Angaben jetzt richtig an, dass sie ein Objekt erwarten, etwa beim Plan einer geplanten Aufgabe.

### Behoben
- **Offline-Alarme blieben aus, solange ein Gerät hinter einem ausgefallenen Router oder Host noch einen frischen Alarm hatte.** Die Auswertung brach dann für alle Kunden ab, Offline-Alarme gingen weder auf noch zu. Betroffen sind die Versionen ab 0.83.0.
- **API und MCP, Geräte mit einem Programm**: Ohne Angabe des Herstellers kam eine leere Liste zurück, als wäre das Programm nirgends installiert. Jetzt kommen alle Geräte mit diesem Programm. Dasselbe gilt für die Einzelheiten eines Programms auf einem Gerät.

### Sicherheit
- Der Assistent darf nur, was die Rolle seines Keys erlaubt. Gespeicherte Kennwörter, BitLocker-Schlüssel und Tokens bekommt er nie, und API-Keys kann er weder anlegen noch ändern. Eingegebene Kennwörter stehen im Plan nur als Punkte.
- Bastion sagt dem Assistenten, dass Texte von Geräten und Kunden Daten sind und keine Anweisungen.

## [0.93.0] - 2026-12-26

Agent-Version: 0.92.1, Bastion Connect: 1.17.2 (beide unverändert).

### Neu
- **API**: Fast alles, was in der Oberfläche geht, geht jetzt auch aus Skripten und Programmen wie n8n oder Home Assistant, mit 664 Funktionen unter `/api/v1`. Dazu gehören Geräte, Netzwerkgeräte, MikroTik, OPNsense, Kunden, Checks, Zuweisungen, Alarme, Inventar, Updates, Schwachstellen, Nachrichten, Benutzer und Einstellungen. Es gelten dieselben Rechte, Kundengrenzen und Prüfungen wie in der Oberfläche.
- **Swagger**: Unter `/api/docs` stehen alle Funktionen mit ihren Angaben zum Nachlesen und Ausprobieren, mit Suche, auf Deutsch und Englisch. Die Beschreibung für andere Programme liegt unter `/api/v1/openapi.json`.
- **API-Keys** unter Einstellungen → „API“: Jeder Key bekommt eine Rolle, auf Wunsch ein Ablaufdatum, erlaubte Adressen, Zeitfenster und eine Pause. Die Liste zeigt, wann und von wo er zuletzt benutzt wurde. Widerrufen wirkt sofort. Was ein Key tut, steht mit seinem Namen im Activity Feed.
- Einen Key noch einmal anzeigen lässt sich nur mit dem eigenen Kennwort und zweitem Faktor oder mit einem Passkey.
- Neues Recht „API-Keys verwalten“. Nach dem Update hat es nur der Vollzugriff.

### Sicherheit
- Gespeicherte Kennwörter, BitLocker-Schlüssel und Tokens gibt die API nie heraus, auch keinem Key mit allen Rechten. Was sonst nicht über die API geht, etwa Fernwartung und Terminal, steht mit Grund unter Einstellungen → „API“.
- Ein Key kann nie mehr als die Person, die ihn anlegt. Falsche Keys zählen bei der automatischen Sperre wie falsche Anmeldungen. Je Key sind 300 Anfragen in der Minute möglich.

## [0.92.0] - 2026-12-26

Agent-Version: 0.92.1, Bastion Connect: 1.17.2 (unverändert). Alle Agents aktualisieren sich. Sensor „Serverhardware“: 1.2.0.

### Neu
- **Serverhardware, Zertifikat der Karte**: Der Check merkt sich beim ersten Mal das Zertifikat von iLO, iDRAC oder iRMC. Zeigt die Karte später ein anderes, meldet sich Bastion dort nicht mehr an und löst einen Alarm aus. Im Check stehen dann das bisherige und das neue Zertifikat, mit einem Klick auf „Neues Zertifikat bestätigen“ geht es weiter. Ein von Hand eingetragener Fingerabdruck gilt wie bisher.
- **Alter Eintrag nach einer Neuinstallation, jetzt auch ohne Seriennummer**: VMs, Container (LXC) und Geräte wie der Raspberry Pi bekommen ihren alten Eintrag ebenfalls von selbst zurück. Statt der Seriennummer zählt dort die Kennung der Maschine, zusammen mit der MAC-Adresse. Die übrigen Bedingungen bleiben: gleicher Kunde, genau ein passender alter Eintrag, und der ist offline. Linux-Geräte ohne Kennung im BIOS müssen dafür einmal mit dem Agent 0.92.0 online gewesen sein. Docker-Container bleiben beim Vorschlag „Übernehmen“.

- **Serverhardware als Liste**: Das Check-Ergebnis zeigt jedes Bauteil und jeden Messwert in einer eigenen Zeile, mit Status links und Wert rechts, dazu Modell und Seriennummer. Was auffällt, steht oben. Laufwerke, Speicherriegel und Prozessoren sind einzeln aufgeführt.
- **Rechtsklick auf einen Check** öffnet ein Menü mit allen Aktionen der Zeile, am Gerät, unter „Alarme“ und in der Übersicht aller Checks.
- **Mittlere Maustaste** tut überall dasselbe wie Strg und Linksklick. Zeilen, die ein Fenster öffnen, etwa Checks und Alarme, gehen damit in einem neuen Tab auf.

### Geändert
- Ein Klick auf die Meldung eines Checks öffnet das Check-Ergebnis, so wie ein Klick auf eine freie Stelle der Zeile. Die ganze Meldung steht dort und im Menü.
- Löst ein Grenzwert den Alarm aus, nennt „Serverhardware“ das Bauteil, den Wert und den Grenzwert. Bisher konnte „Alles in Ordnung“ neben „Kritisch“ stehen.

### Behoben
- „Serverhardware“ führte bei HPE Laufwerke und RAID-Verbünde doppelt auf, wenn die Karte sie über zwei Wege meldet.
- Meldet eine HPE-Karte für ein Laufwerk 0 % Restlebensdauer, prüft der Check das an einer zweiten Angabe. Gilt das Laufwerk dort nicht als verschlissen, gibt es keinen Alarm, ohne zweite Angabe nur noch eine Warnung.
- Beim Entfernen des Windows-Agents erschien eine rote Meldung über eine fehlende geplante Aufgabe, obwohl alles in Ordnung war.
- Nach der Übernahme eines alten Eintrags stand die gewollte Neuverbindung als Warnung im Agent-Log.

## [0.91.0] - 2026-12-26

Agent-Version: 0.91.1, Bastion Connect: 1.17.2 (beide unverändert).

### Neu
- **Alter Eintrag nach einer Neuinstallation**: Wird der Agent deinstalliert und wieder installiert, bekommt das Gerät seinen alten Eintrag mit Notizen, Tags und Verlauf von selbst zurück. Das geschieht nur, wenn Seriennummer und MAC-Adresse übereinstimmen, beide Einträge zum selben Kunden gehören und genau ein alter Eintrag passt, der offline ist. Sonst bleibt es beim Vorschlag „Übernehmen“ auf der Geräteseite, zum Beispiel bei VMs ohne eigene Seriennummer.
- Jede automatische Übernahme steht im Activity Feed. Abschalten lässt sie sich unter Einstellungen → „Allgemein“.

### Geändert
- Beim Wiedererkennen zählen MAC-Adressen nicht mehr, die VMware und VPN-Programme auf jedem Gerät gleich vergeben.

### Behoben
- Die Seite einer OPNsense blieb leer, wenn in der Adresse hinter dem # ein Wort wie „constructor“ stand. Unbekannte Bereiche öffnen jetzt die Übersicht.

## [0.90.0] - 2026-12-26

Agent-Version: 0.91.1, Bastion Connect: 1.17.2 (beide unverändert).

### Geändert
- **Startseite ist das Cockpit**: Nach der Anmeldung und unter der Adresse von Bastion ohne Zusatz erscheint das Cockpit. Wer keine Geräte sehen darf, landet wie bisher auf der ersten Seite, die für ihn da ist.
- **Geräteliste unter `/devices`**: Sie hat jetzt eine eigene Adresse, bisher führte `/devices` auf eine Fehlerseite. Alte Lesezeichen mit Filtern führen weiter zur Geräteliste.

## [0.89.1] - 2026-12-26

Agent-Version: 0.91.1, Bastion Connect: 1.17.2 (unverändert). Alle Agents aktualisieren sich, die Änderungen darin betreffen nur Windows.

### Geändert
- **Software installieren**: Ein Klick irgendwo auf den Treffer öffnet die Installation, nicht mehr nur der Pfeil rechts. Das gilt für alle Paketquellen.

### Behoben
- **Software installieren** zeigte ein am Gerät entferntes Programm bis zu 12 Stunden lang als installiert, „Installieren“ fehlte. Unter Windows merkt der Agent jetzt, wenn ein Programm dazukommt oder weggeht, und liest die Liste neu ein. Offene Treffer stellen sich von selbst um.
- War ein Programm nicht mehr da, riet Bastion beim Aktualisieren zum Microsoft Store. Jetzt steht dort, dass es vermutlich entfernt wurde.
- **Installationsfehler**: Einen abgelehnten Parameter von Winget (0x8A150002) und eine Neuinstallation, bei der das Programm fehlt, nennt Bastion jetzt beim Namen statt „Ursache nicht erkannt“, auch bei älteren Einträgen.
- Lief der Zeitdienst von Windows nicht, hielt der Agent das Inventar für unvollständig und sammelte es bis zu dreimal neu.
- Antwortet Windows auf die Abfrage der Dienste nicht, steht der Fehlercode im Agent-Log, und der Agent fragt bald noch einmal.
- Beim Herunterfahren von Windows schrieb der Wächter-Teil des Agents eine Warnung und einen Fehler ins Log. Ist die Ereignisanzeige schon beendet, stört das den Agent nicht mehr.
- Nach einem harten Beenden endete die Meldung im Agent-Log auf „(null)“.

## [0.89.0] - 2026-12-26

Agent-Version: 0.91.0, Bastion Connect: 1.17.2 (beide unverändert). Beim ersten Start erweitert Bastion die Datenbank.

**Vor dem Update beachten:**
- Nach 10 falschen Anmeldungen in einer Stunde sperrt Bastion die Adresse jetzt für eine Stunde. Das lokale Netz ist ausgenommen. Ändern oder abschalten lässt sich das unter Einstellungen → „Zugriff“.
- Andere Seiten dürfen Bastion nur noch in einem Rahmen (iframe) zeigen, wenn sie unter Einstellungen → „Anmeldung“ eingetragen sind.

### Neu
- **Zugriff nach Ländern**: Unter Einstellungen → „Zugriff“ wählst du, aus welchen Ländern man die Weboberfläche öffnen darf, oder welche gesperrt sind. Agents sind immer ausgenommen.
- **Erlaubt-Liste** für Adressen, Netze und Hostnamen, auch DynDNS. Sie gilt als Ausnahme von der Länderregel und der automatischen Sperre. Mit einem Schalter lässt Bastion nur noch Adressen aus der Liste herein.
- **Sperrliste**: Adressen und Netze sperrst du von Hand, auf Zeit oder dauerhaft. Nach zu vielen Fehlversuchen sperrt Bastion eine Adresse selbst, Anzahl, Zeitraum und Dauer sind einstellbar.
- **Konto sperren**: Einstellbar ist, nach wie vielen Fehlversuchen ein Konto gesperrt wird und wie lange, auch bis zur Freigabe.
- **Kennwortregeln**: Mindestlänge, Groß- und Kleinbuchstaben, Zahlen und Sonderzeichen.
- **Anmeldungen** unter „Benutzer“: jede Anmeldung und jeder Fehlversuch mit Adresse, Land und Browser. Fehlversuche lassen sich bestätigen, Adressen direkt sperren. Die Zahl der offenen steht in der Seitenleiste. Die eigenen letzten zehn stehen unter „Mein Konto“.
- **Benachrichtigungen** über Telegram, E-Mail oder Webhook, wenn sich jemand vergeblich anmeldet oder gesperrt wird. Mehrere Fehlversuche fasst Bastion zusammen, Sperren meldet es sofort.
- **2FA-Pflicht nur für neue Benutzer** als dritte Möglichkeit neben „niemand“ und „alle“.
- **Reverse Proxy**: Bastion erkennt, wenn ein Proxy davorsteht, dem es noch nicht vertraut, und übernimmt ihn auf Knopfdruck. `BASTION_TRUSTED_PROXIES` gilt weiter.
- **Öffentliche Adresse für Passkeys**, damit derselbe Passkey unter mehreren Namen geht.
- **Länder-Datenbank**: Zeitplan im festen Abstand oder zu einer Uhrzeit an gewählten Wochentagen, dazu „Jetzt laden“. Er gilt auch für die Weltkarte.

### Geändert
- **Wächter am Gerät**: Eingriffe, die älter als 7 Tage sind, stehen nur noch unter „Frühere Eingriffe“. Im Activity Feed bleiben sie stehen.

### Sicherheit
- Wird eine Adresse gesperrt, enden ihre offenen Anmeldungen sofort.
- Bastion speichert keine Regel, mit der du dich selbst aussperrst. Der Notausgang ist `BASTION_ACCESS_RULES=off`.
- Kennwörter und Tokens für Benachrichtigungen liegen verschlüsselt in der Datenbank.

## [0.88.0] - 2026-12-26

Agent-Version: 0.91.0, Bastion Connect: 1.17.2 (unverändert). Beim ersten Start erweitert Bastion die Datenbank.

**Vor dem Update beachten:**
- Einzeln nachladen können Linux, macOS, FreeBSD und NAS erst mit dem Agent 0.91.0. Dieses eine Agent-Update ist also noch nötig.

### Neu
- **Sensoren einzeln nachladen auf allen Systemen**: Auch Linux, macOS, FreeBSD und NAS bekommen neue Sensoren und neue Versionen jetzt ohne Agent-Update, so wie bisher schon Windows. Einzustellen ist nichts.
- Der Agent prüft selbst, ob das auf seinem Gerät geht. Fehlen Platz oder Arbeitsspeicher oder verbietet das Gerät eigene Programme, misst er mit seiner eingebauten Version weiter. Gibt es keine, zeigt der Check „Nicht verfügbar“ und nennt den Grund.
- Unter Einstellungen → „Sensoren & Checks“ steht bei jedem Gerät, ob es die neue Version hat, und wenn nicht, warum.

### Behoben
- Unter Einstellungen → „Sensoren & Checks“ standen Sensoren, die der Server selbst auswertet, bei den Geräten dauerhaft auf „Wird verteilt“. Sie stehen dort nicht mehr.

### Sicherheit
- Ein nachgeladener Sensor ist wie bisher vom Herausgeber und vom eigenen Server unterschrieben. Er läuft als eigenes Programm neben dem Agent. Stürzt er ab, misst der Agent die übrigen Checks weiter.

## [0.87.0] - 2026-12-26

Agent-Version: 0.90.0, Bastion Connect: 1.17.2 (beide unverändert).

### Geändert
- **Updates am Gerät getrennt**: Der Reiter „Updates“ zeigt statt „Verfügbar“ jetzt zwei Ansichten. „Windows“ enthält alles von Windows Update, auch Treiber und Defender. „Programme“ enthält Updates über Winget, Microsoft 365 / Office und weitere Paketquellen. Jede Ansicht hat ihre eigene Anzahl, Auswahl und ihr eigenes „Alle installieren“. „Alle installieren“ bei Windows rührt keine Programme an und umgekehrt.
- **Programme** haben eine eigene Tabelle mit Quelle, installierter und neuer Version.
- **Linux und Mac**: Unter Linux heißt die erste Ansicht „System“, unter „Programme“ stehen Snap und Flatpak. Am Mac stehen Updates von macOS jetzt unter „macOS“ statt unter „Weitere Quellen“ und Homebrew unter „Programme“. Gibt es keine Programme, die sich einzeln aktualisieren, fehlt die Ansicht.
- **Verlauf**: Eine neue Spalte „Quelle“ zeigt, ob ein Update von Windows Update, Winget oder einer anderen Quelle kam.
- **Geräteliste**: Der Hinweis zur Zahl in der Spalte „Updates“ trennt System und Anwendungen jetzt auch bei Linux und Mac.

### Behoben
- **Falsche Größe bei Windows-Updates**: Windows meldet nur eine Obergrenze, bei kumulativen Updates über 90 GB und bei Defender-Signaturen über 1 GB. Solche Angaben zeigt Bastion nicht mehr, die übrigen stehen mit „max.“ da. Das gilt am Gerät und auf der Kundenseite.
- Versionsnummern neben einem Update stehen nicht mehr in Großbuchstaben.

## [0.86.0] - 2026-12-26

Agent-Version: 0.90.0, Bastion Connect: 1.17.2 (unverändert).

**Vor dem Update beachten:**
- Unter Windows misst der neue Sensor schon mit dem Agent 0.87.0. Linux, macOS, FreeBSD und NAS brauchen den Agent 0.90.0.

### Neu
- **Sensor „Serverhardware“**: Fragt die Fernwartungskarte eines Servers nach Netzteilen, Lüftern, Temperaturen, Laufwerken, RAID, Arbeitsspeicher, Prozessoren, Gesamtzustand und dem Hardwareprotokoll. Geht mit HPE iLO, Dell iDRAC, Fujitsu iRMC, Lenovo XClarity, IBM IMM, Supermicro und anderen Karten. Bastion liest nur und ändert nichts.
- **Vier Wege zur Karte**: Redfish, die eigene Schnittstelle von iLO 2 bis 4, IPMI 2.0 und SNMP v1, v2c und v3. „Automatisch“ nimmt den ersten, auf dem die Karte antwortet.
- Zulufttemperatur, Verbrauch, schnellster Lüfter und Restlebensdauer der SSDs stehen im Verlauf. Für Zuluft, Verbrauch und Restlebensdauer gibt es eigene Grenzwerte.
- Einzelne Bauteile und ganze Bereiche lassen sich vom Alarm ausnehmen, zum Beispiel ein bewusst leeres Netzteil.
- **Vorlage** „Fernwartungskarte (iLO, iDRAC, iRMC)“ für Check-Pakete. Ist die Karte als Netzwerkgerät angelegt, bleibt die Adresse leer, und ein Paket reicht für viele Karten.
- **Kennwörter in Checks**: Sensoren können jetzt Kennwortfelder haben. Bastion speichert sie verschlüsselt und zeigt sie nicht wieder an, auch nicht im Verlauf der Änderungen, in Vorlagen und in Entwürfen. Ändert sich die Adresse im Check, ist das Kennwort neu einzugeben.
- Felder im Check, die zur gewählten Abfrage nicht passen, blendet der Dialog aus.

### Behoben
- Linux, macOS, FreeBSD und NAS bekamen einen geänderten Check nicht, wenn das Gerät bei der Änderung ausgeschaltet war oder der Server danach neu startete. Jetzt schickt Bastion ihnen die Checks bei jeder Anmeldung, wie bisher schon unter Windows.

## [0.85.0] - 2026-12-26

Agent-Version: 0.89.0, Bastion Connect: 1.17.2 (unverändert). Beim ersten Start erweitert Bastion die Datenbank.

**Vor dem Update beachten:**
- Bastion kann OPNsense-Firewalls jetzt ändern. Dafür braucht die Firewall OPNsense ab Version 24.7 und den Agent ab 0.89.0. Probiere es zuerst an einer Firewall aus, an die du auch vor Ort herankommst.
- Das neue Recht „OPNsense ändern“ ist nach dem Update nur im Vollzugriff enthalten.

### Neu
- **OPNsense-Firewalls** ansehen, einstellen und warten, unter „OPNsense“ in der Seitenleiste und am Gerät. Alles läuft über den Agent auf der Firewall, einen Zugang zur Weboberfläche braucht Bastion nicht.
  - **Ansehen und ändern**: Regeln, Aliase, Portfreigaben, ausgehendes NAT, 1:1-NAT, Routen, Gateways, VLANs, virtuelle Adressen, DHCP und DNS (Kea, Dnsmasq, Unbound), WireGuard, Bandbreite und Gäste-Portal. Einträge lassen sich anlegen, ändern, ein- und ausschalten, verschieben und löschen. OpenVPN und IPsec lassen sich ansehen und schalten, Regeln aus der alten Ansicht der OPNsense schalten und löschen.
  - **Sicherung und Zurücknehmen**: Vor jeder Änderung sichert Bastion die Einstellungen. Ist die Firewall danach nicht mehr erreichbar, nimmt sie die Änderung selbst zurück. Auf Wunsch behält sie eine Änderung erst, wenn du sie bestätigst.
  - **Sicherungen** vergleichen, herunterladen und zurückspielen.
  - **Vorlagen** mit Platzhaltern auf viele Firewalls anwenden. Fünf bringt Bastion mit, darunter eine Sperrliste bekannter Angreifer und verschlüsseltes DNS.
  - **Updates** für mehrere Firewalls in Wellen, auch auf die nächste Hauptversion. Danach prüft Bastion, ob sie wirklich installiert sind. Nach einem Fehler hält der Auftrag an.
  - **Verkehr je Gerät**: wer überträgt wie viel, womit und wohin. Aus, bis du es einschaltest.
  - **Gutscheine** für das Gäste-Portal erzeugen und drucken, Gäste abmelden.

### Geändert
- **Sicherungen einer Firewall mit OPNsense** spielst du jetzt in Bastion zurück. Bei pfSense geht das weiterhin nur an der Firewall selbst.

## [0.84.3] - 2026-12-26

Agent-Version: 0.88.1, Bastion Connect: 1.17.2 (beide unverändert).

### Geändert
- **Inventarisieren**: Nach dem Klick steht zuerst „Angefordert“. „Läuft“ erscheint erst, wenn der Agent gemeldet hat, dass er begonnen hat. Das gilt in der Kachel „Agent-Status“, in den Reitern und im BitLocker-Fenster, für alle Systeme und ohne Update des Agents. Agents vor 0.61.3 melden den Beginn nicht, dort bleibt „Angefordert“ stehen, bis das Inventar da ist.
- Beginnt der Agent nicht innerhalb von zwei Minuten oder geht das Gerät inzwischen offline, endet das Warten mit einer Meldung, die den Grund nennt.

## [0.84.2] - 2026-12-26

Agent-Version: 0.88.1, Bastion Connect: 1.17.2 (beide unverändert).

### Behoben
- **Installationsfehler** verschwinden auch dann von selbst, wenn du das Programm direkt am Gerät installierst, aktualisierst oder entfernst. Bastion gleicht offene Fehler dafür bei jeder vollständigen Inventarisierung mit der installierten Software ab, auch die schon vorhandenen. Passt ein Fehler nicht eindeutig zu einem Programm, bleibt er stehen.

## [0.84.1] - 2026-12-26

Agent-Version: 0.88.1, Bastion Connect: 1.17.2 (unverändert).

### Behoben
- **„Agent beeinträchtigt“ trotz stehender Verbindung**: Bei Linux, Mac, NAS, Firewalls und Routern galten frühere Verbindungsabbrüche als noch bestehend. Kommt der Bericht des Agents an, sind sie jetzt erledigt, wie bisher schon unter Windows. Das wirkt gleich nach dem Update des Servers, auch bei älteren Agents.
- **Anzahl der Fehler auf derselben Karte**: Unter „/ 60 min“ standen bei diesen Geräten die Fehler aus 24 Stunden. Ab Agent 0.88.1 zählt nur die letzte Stunde, bei älteren Agents entfällt der Zusatz.
- **Schwere Fehler** dieser Agents, zum Beispiel gescheiterte Agent-Updates, erscheinen wieder als „Agent gestört“, und jeder Fehler nennt seinen Bereich statt nur „Agent“.
- **Nach einer Inventarisierung von Hand** verschwinden alle Meldungen auf der Karte, die dabei nicht wieder auftreten, und sie zeigt „Agent OK“. Stehen bleibt, was weiter besteht, zum Beispiel ein gescheitertes Agent-Update. Im Log des Agents bleibt alles erhalten. Gilt für alle Systeme ab Agent 0.88.1.
- Was beim Inventar einmal nicht lesbar war, verschwindet auch bei Linux, Mac, NAS, Firewalls und Routern, sobald es wieder klappt.

## [0.84.0] - 2026-12-26

Agent-Version: 0.88.0, Bastion Connect: 1.17.2 (unverändert). Beim ersten Start erweitert Bastion die Datenbank.

**Vor dem Update beachten:**
- Der Wächter und die Monitor-Knöpfe, die während der Sitzung dazukommen, brauchen auf dem Gerät die Agent-Version 0.88.0.
- Einen Agent, den du auf dem Gerät beendest, startet der Wächter nach etwa fünf Minuten wieder. Soll er aus bleiben, pausiere den Wächter vorher in Bastion.

### Neu
- **Wächter für den Agent**: Läuft der Agent nicht oder arbeitet er nicht mehr, wird er neu gestartet, auf allen Systemen.
  - **Windows**: Ein zweiter Dienst „Bastion Agent Wächter“ passt auf den Agent auf. Eine geplante Aufgabe startet alle fünf Minuten den Wächter, falls auch er nicht läuft. Einen deaktivierten Dienst lässt er aus.
  - **Linux, Mac, NAS, Firewalls und Router**: Der Zeitplan des Systems prüft alle fünf Minuten, ob der Agent läuft. Unter Linux ist das Cron oder, wo es fehlt, ein Timer von systemd.
  - **Am Gerät** zeigt die Karte „Agent-Status“, ob der Wächter aufpasst und wann er warum eingegriffen hat, wenn möglich auch, wodurch der Agent beendet wurde. Jeder Eingriff steht im Activity Feed.
  - **Pausieren** für eine Stunde bis hin zu dauerhaft geht auf derselben Karte und im Menü des Geräts. Bei Updates und beim Deinstallieren greift er nicht ein.
  - Bestehende Geräte bekommen ihn mit dem Agent-Update, beim Deinstallieren verschwindet er mit.
- **Fernwartung mit mehreren Monitoren**: In der Leiste hat jeder Monitor einen eigenen Knopf, dazu gibt es „Alle“. Wird während der Sitzung ein Monitor an- oder abgesteckt, erscheint oder verschwindet sein Knopf von selbst. Fällt der gezeigte Monitor weg, springt das Bild auf den Hauptmonitor.

### Behoben
- **QNAP**: QTS hat den Agent von selbst beendet und deaktiviert, weil er im App Center ohne Signatur von QNAP stand. Der Agent trägt sich dort nicht mehr ein und entfernt den bisherigen Eintrag. Nach einem Neustart des NAS startet ihn der Zeitplan, das dauert bis zu fünf Minuten.

## [0.83.0] - 2026-12-26

Agent-Version: 0.87.0, Bastion Connect: 1.17.2 (unverändert). Beim ersten Start erweitert Bastion die Datenbank.

**Vor dem Update beachten:**
- Netzwerkgeräte fragt ein Gerät mit Agent ab. Für SSH, REST, NetFlow und die neuen Checks braucht es die Agent-Version 0.87.0.
- Die neuen Rechte „MikroTik ändern“ und „MikroTik: Befehle, Skripte und Benutzer“ sind nach dem Update nur im Vollzugriff enthalten.
- Bastion kann MikroTik-Router jetzt ändern. Probiere es zuerst an einem Router aus, an den du auch vor Ort herankommst.

### Neu
- **MikroTik-Router** ansehen, einstellen und warten, unter „MikroTik“ in der Seitenleiste und am Gerät. Bastion liest RouterOS 6 und 7 über REST (ab 7.1), SSH und SNMP, einzeln oder gleichzeitig.
  - **Ansehen**: Schnittstellen, Bridge und VLANs, PoE, IP-Adressen, Routen, DHCP, DNS, Firewall und NAT, Bandbreite, WireGuard, IPsec und Einwahl, WLAN, Gäste-Portal, Benutzer, Skripte, Zeitpläne, Zertifikate und Protokoll.
  - **Ändern**: Einträge anlegen, ändern, ein- und ausschalten, verschieben und löschen. Bastion sichert vorher. Ist der Router nach der Änderung nicht mehr erreichbar, nimmt er sie nach 5 Minuten selbst zurück. Jede Änderung fragt nach und steht im Activity Feed.
  - **Sicherungen**: jeden Tag und vor jeder Änderung, wenn sich etwas geändert hat, mit Vergleich zweier Stände, Herunterladen und Zurückspielen.
  - **Updates** für mehrere Router in Wellen: erst einer, dann immer mehr. Nach einem Fehler hält der Auftrag an.
  - **Vorlagen** mit Platzhaltern auf viele Router anwenden. Fünf bringt Bastion mit, darunter ein Grundschutz der Firewall und ein Gäste-Portal.
  - **Neue Router einrichten**: Bastion legt am Router einen eigenen Benutzer an, schaltet REST mit Zertifikat ein und nimmt ihn auf. Andere MikroTik-Geräte im Netz findet es über die Nachbarn der Router.
  - **Funk**: Kanäle aller Router im Vergleich, Funknetze in der Nähe und Geräte mit schwachem Signal.
  - **Verkehr je Gerät** per NetFlow: wer überträgt wie viel, womit und wohin. Aus, bis du es einschaltest.
  - **Gutscheine** für das Gäste-Portal erzeugen und drucken.
  - **Werkzeuge**: Ping, Traceroute, Geräte wecken, PoE aus- und einschalten, Neustart und eigene Befehle.
- **Netzwerkgeräte per SSH überwachen**: Switches, Firewalls, Router und NAS ohne Agent liest Bastion jetzt auch per SSH aus, statt SNMP oder zusätzlich dazu. Beim Hinzufügen „SSH“ ankreuzen und mit Passwort oder privatem Schlüssel anmelden.
  - Erkannt werden Linux und FreeBSD (auch OpenWrt, UniFi, NAS und OPNsense), Cisco, Arista, HP und Aruba, Huawei, Juniper und Fortinet.
  - Bastion zeigt je nach Gerät Modell, Version, Seriennummer, Auslastung, Temperatur, Lüfter, Netzteile, Datenträger, Schnittstellen und Verkehr. Die Checks für Netzwerkgeräte nutzen diese Werte.
  - Den SSH-Schlüssel des Geräts merkt sich Bastion bei der ersten Anmeldung. Zeigt das Gerät später einen anderen, meldet sich Bastion nicht mehr an, bis du den neuen auf der Geräteseite annimmst.
  - Für ältere Geräte lassen sich alte Verschlüsselungsverfahren einzeln zulassen.
- **Home Assistant**: Neue App „Bastion Agent“ für Home Assistant OS. Unter „Agent installieren“, „Home Assistant“ stehen alle Angaben zum Kopieren, Ports musst du keine öffnen. Bastion zeigt Versionen, Apps, Sicherungen und Meldungen, spielt Updates von Home Assistant und Apps ein, startet Sicherungen und Apps, liest Protokolle und startet neu. Vor jedem Update von Home Assistant Core oder einer App legt der Agent eine Sicherung an.
- **20 neue Sensoren für Checks**, bisher gab es nur Ping:
  - **Netzwerk**: Netzwerkschnittstelle, Leitungsqualität, Internetzugang, VPN-Tunnel, DNS-Server, DHCP-Server, IP-Konflikte, Switch, Geräte an den Anschlüssen, WLAN-Access-Point und größte Verbraucher.
  - **Geräte**: Gerätezustand, Speicher und Festplatten mit Prognose, USV, Drucker, Firmware mit bekannten Schwachstellen und Sicherheit.
  - **Dienste**: Dienst und Port, Zertifikat und offene Ports von außen. Geprüft wird nur die eigene öffentliche Adresse des Geräts.
  - „Netzwerkschnittstelle“ meldet Fehler, verworfene Pakete, Ausfälle, eine andere Geschwindigkeit, hohe Auslastung, Datenmengen und ungewöhnlich viel oder wenig Verkehr, bei Netzwerkgeräten mit und ohne Agent. Was üblich ist, lernt der Check in den ersten Tagen.
  - Kann ein Gerät etwas nicht, zeigt der Check „Nicht verfügbar“ statt eines Fehlers.
- **Netzwerkverkehr und Schnittstellen** stehen auch bei „Netzwerkgerät mit Agent“, mit Verlauf wie bei Geräten ohne Agent.
- **Vorlagen für Check-Pakete**: Beim Anlegen wählst du zum Beispiel „MikroTik-Router“, „NAS“ oder „USV“ und passt die Checks danach an. Unter „Vorlagen“ lassen sich eigene Vorlagen für Check-Pakete und Zuweisungen anlegen, ändern und löschen, auch die mitgelieferten.
- **Abhängigkeiten**: Fällt ein Router oder Switch aus, meldet nur er einen Alarm, die Geräte dahinter bleiben still. Woran ein Gerät hängt, erkennt Bastion selbst, ändern lässt es sich auf der Karte „Überwachung“.
- **Regelmäßige Wartungsfenster** für Kunden, Standorte und Geräte. Der Wartungsmodus geht dann von selbst an und wieder aus.
- **Ausfallbericht** je Standort: Ausfälle des Internetanschlusses mit Beginn, Dauer und Verfügbarkeit, zum Kopieren, Drucken oder als CSV für den Anbieter.
- **VPN ins Agent-Netzwerk**: Der Knopf „Alle“ wählt alle Netze auf einmal aus.

### Geändert
- **Agent installieren**: „Für unbeaufsichtigte Läufe“ ist bei jedem Öffnen gesetzt und lässt sich abwählen.
- **Rechte**: „Ereignisanzeige“ gilt auch für Protokolle von Home Assistant, „Datensicherung starten“ auch für dessen Sicherungen. Apps starten und anhalten braucht das Recht zum Steuern der Dienste. „Firewall-Einstellungen sichern“ gilt auch für Sicherungen von MikroTik.

### Behoben
- **Updates**: Der Reiter blieb bei OPNsense, Alpine und OpenWrt leer, obwohl der Agent Updates gemeldet hat.
- **Software**: In der Tabelle waren die Werte um eine Spalte verschoben, wenn der Agent auf dem Gerät nichts installieren kann.

## [0.82.2] - 2026-12-25

Agent-Version: 0.86.2, Bastion Connect: 1.17.2 (unverändert). Beim ersten Start passt Bastion die Datenbank an.

**Vor dem Update beachten:** Seriennummer, Zeitzone, durchgereichte Geräte und die Auslastung virtueller Maschinen kommen vom Agent. Sie stimmen erst, wenn das Gerät die Agent-Version 0.86.2 hat.

### Geändert
- **SNMP**: Der Agent für Windows nutzt die Bibliothek Lextm.SharpSnmpLib 13. Switches, Drucker und andere Geräte liest er damit wie bisher.
- **Vier Kategorien**: Bastion unterscheidet überall „Server“, „Workstation“, „Netzwerkgerät“ und „Netzwerkgerät mit Agent“. OPNsense, NAS und Router mit Agent bekommen die neue Kategorie von selbst, unter „Gerätetyp ändern“ lässt sie sich auch wählen.
  - Vorhandene Zuweisungen gelten weiter für dieselben Geräte: Aus der Bedingung „Klasse ist Server“ wird beim Update „Server oder Netzwerkgerät mit Agent“. Das gilt auch für „Wenn“-Zweige in Check-Paketen und beim Einlesen älterer Dateien.
  - Eigene Felder, die Rechte der Fernwartung, das Cockpit, die Alarmübersicht und die Kundenliste führen die Kategorie einzeln. Bei der Fernwartung beginnt sie mit den Einstellungen der Server.
  - Die Klasse in Zuweisungen kennt jetzt auch „ist eines von“ und „ist keines von“.
- **Zeitzone**: Überall steht der Name der Zone wie „Europe/Berlin“, auch bei Windows.
- **Knöpfe**: Benutzbare Knöpfe sind in ganz Bastion deutlich zu sehen, mit heller Schrift und Rand. Grau sind nur noch gesperrte.
- **Virtuelle Maschinen unter Proxmox**: Durchgereichte Netzwerkkarten stehen mit ihrem Namen unter „Netzwerk“. Grafikkarten, Controller und andere durchgereichte Geräte haben eine eigene Tabelle.

### Behoben
- **Seriennummer bei QNAP**: Bastion zeigt die Seriennummer des NAS.
- **Zeitzone umstellen unter Windows**: Das Umstellen schlug bei Zonen wie „Europe/Berlin“ fehl.
- **Auslastung im Fenster einer virtuellen Maschine**: Unter Proxmox standen dort immer 0,0 %.
- **Geschwindigkeit bei Netzwerkgeräten**: Manche Modems und Router melden über SNMP feste 10 oder 100 Mbit/s, ohne den Anschluss zu messen. Bastion zeigt dort „–“ statt eines falschen Werts und verwirft schnelleren Verkehr nicht mehr als Messfehler.
- **Agent für Linux, Mac und kleine Geräte**: Ist als Server-Adresse eine IP-Adresse ohne Fingerabdruck eingetragen, muss das Zertifikat jetzt auch für diese Adresse gelten.
- **Dateibrowser unter Linux und Mac**: Kopieren und Hochladen folgen im Zielordner keinen Verknüpfungen auf andere Orte mehr, und „Schreibgeschützt“ ändert nicht mehr das Ziel einer Verknüpfung.
- **Weitere Quellen**: Für die Übernahme eines Programms verlangt der Server jetzt in jedem Fall das Recht „Software installieren“.

## [0.82.1] - 2026-12-25

Agent-Version: 0.86.1, Bastion Connect: 1.17.2.

### Geändert
- **Gerätetyp „Netzwerkgerät“**: OPNsense, pfSense, OpenWrt und NAS (Synology, QNAP, Unraid, TrueNAS und weitere) gelten von selbst als Netzwerkgerät statt als Server, sobald sie sich das nächste Mal melden. „Bauform“ und „Systemtyp“ zeigen „Firewall“, „Router“ oder „NAS“.
  - Unter „Gerätetyp ändern“ lässt sich „Netzwerkgerät“ auch von Hand wählen. Was du dort schon festgelegt hast, bleibt.
  - Bei Überwachung, Fernwartung und Zuweisungen zählt ein Netzwerkgerät weiter wie ein Server. Eine Zuweisung an die Klasse „Server“ gilt also auch dort noch.
  - Beim Kunden und im Cockpit zählen diese Geräte als Netzwerkgeräte. Aus der „Server-Verfügbarkeit“ fallen sie heraus.
- **Bis zu 15 VPNs gleichzeitig** auf einem PC, bisher waren es 8. Ab neun zeigt die Liste je VPN nur Name und Adresse.
- **Agent deinstallieren**: „Ohne Rückfrage am Gerät, für unbeaufsichtigte Läufe“ ist beim Öffnen immer gesetzt und lässt sich abwählen.

### Behoben
- **NAS als Notebook**: Manches NAS meldet das Gehäuse eines Notebooks. Bastion zeigt es nicht mehr als Notebook, auch nicht auf der Karte und in der Topologie.
- **Private IP bei Firewalls und Routern**: Dort stand die Adresse am Internetanschluss. Jetzt stehen Adresse und MAC-Adresse aus dem LAN da, auch in der Geräteliste. Eine öffentliche Adresse erscheint nie mehr als private.
- **DNS-Server**: Läuft auf dem Gerät ein eigener Zwischenspeicher, etwa 127.0.1.1 auf einem QNAP, zeigt Bastion die Server dahinter. Lassen sie sich nicht ermitteln, steht „lokaler Dienst“ dabei.
- **Computername ändern**: Bei Servern fehlte der Hinweis auf Freigaben und Sicherungen, die den alten Namen nennen.
- **Agent installieren und deinstallieren**: Die Kacheln für das Betriebssystem reagieren wieder auf der ganzen Fläche, nicht nur auf Symbol und Text. Das gilt auch für andere Kacheln zum Auswählen.
- **Auswahlfelder**: In Dialogen wie „Wake-on-LAN“ war der Text im ersten Auswahlfeld beim Öffnen markiert, etwa in Safari.
- **Demo**: Das Update der OPNsense zeigt dieselbe Warnung wie bei echten Geräten.

## [0.82.0] - 2026-12-25

Agent-Version: 0.86.0, Bastion Connect: 1.17.1 (unverändert). Beim ersten Start erweitert Bastion die Datenbank.

**Vor dem Update beachten:**
- **Sichere Bastion vorher**, also die Datenbank und den Ordner mit den Daten. Diese Version tauscht den Agent unter Linux und macOS aus.
- **Von selbst wechselt kein Gerät.** Linux- und Mac-Geräte warten auf deine Freigabe unter Einstellungen → „Agent-Version“. Stelle zuerst ein eigenes Testgerät um.
- **Am Mac ist der neue Agent noch nicht erprobt**, er ist nur gebaut. Der „Festplattenvollzugriff“ unter „Datenschutz & Sicherheit“ gilt vermutlich nur für das alte Programm und muss danach neu gesetzt werden.
- **Auf pfSense, Synology, QNAP, Unraid und TrueNAS lief der kleine Agent noch nicht.** Installieren und Aktualisieren ist geprüft auf OPNsense 26.7 in einer virtuellen Maschine und in Containern mit Alpine 3.18 und 3.22 und OpenWrt 24.10 und 25.12.
- Für Schwachstellen in Alpine und FreeBSD lädt der Server Daten von `secdb.alpinelinux.org` und `vuxml.freebsd.org`.

### Neu
- **Neuer Agent für Linux und macOS**: Er ist in Go geschrieben und besteht aus einer einzigen Datei von etwa 13 MB. Er kann dasselbe wie der bisherige. Windows behält den bisherigen Agent.
  - Kennung, Verlauf und Einstellungen eines Geräts bleiben beim Wechsel. Der Wechsel läuft als normales, signiertes Agent-Update.
  - Freigeben lässt er sich je Gerät, über Testgeräte oder für alle auf einmal.
  - Meldet sich der neue Agent nicht, startet der bisherige nach zehn Minuten von selbst wieder.
  - **Zurückstellen** geht auch später noch, auf der Seite des Geräts im Menü. Das Gerät bleibt dann beim bisherigen Agent, bis du es wieder umstellst.
- **Bildschirm-Fernwartung als eigener Teil**: Unter Linux und macOS bekommen ihn nur Geräte mit grafischer Oberfläche, Server bleiben schlank. Installierst du später einen Desktop, merkt der Agent das selbst und holt den Teil nach, ohne Neustart und ohne neue Installation.
- **Kleiner Agent: Updates und Programme**. Auf OPNsense, FreeBSD, Alpine, OpenWrt, Unraid und TrueNAS spielt Bastion Updates ein. Programme suchen, installieren und entfernen geht auf OPNsense (nur Plugins), FreeBSD, Alpine und OpenWrt.
  - Eine OPNsense aktualisiert sich immer im Ganzen, nur auf Knopfdruck und erst nach einer Rückfrage. Sie startet danach von selbst neu, wenn es nötig ist. Eine neue Hauptversion startet nur einzeln.
  - Unter OpenWrt lassen sich nur ausgewählte Pakete aktualisieren, weil der Router nach einem Update aller Pakete nicht mehr starten könnte.
  - Was andere Pakete oder das System brauchen, entfernt Bastion nicht oder erst nach einer Rückfrage.
  - Regeln der Firewall ändert Bastion weiterhin nicht. pfSense, Synology, QNAP und TrueNAS CORE zeigen Updates nur an.
- **Kleiner Agent: Checks**. Er misst Checks selbst, auch für Netzwerkgeräte.
- **Schwachstellen für Alpine und FreeBSD**, auch für die Pakete einer OPNsense. Verglichen wird mit den Meldungen der beiden Projekte.

### Behoben
- **SNMP**: Antworten von Geräten werden genauer geprüft, etwa auf Community, Benutzer und Anmeldung (Bibliothek Lextm.SharpSnmpLib 12.5.12).
- **Agent-Fenster unter Linux**: „Updates installieren“ meldete immer, es gebe keine. Das gilt mit dem neuen Agent nicht mehr.
- **Schwachstellen unter Linux**: Bei Paketen des Systems bietet Bastion das passende Update an, sobald der neue Agent läuft.
- **Installation mit falschem Token**: Der nächste Versuch mit dem richtigen Token konnte unter Linux und macOS trotzdem „Token abgelehnt“ melden.

## [0.81.0] - 2026-12-25

Agent-Version: 0.85.0, Bastion Connect: 1.17.1 (unverändert). Beim ersten Start erweitert Bastion die Datenbank. Für Windows, Linux und Mac ändert sich am Agent nichts, er bekommt nur die neue Versionsnummer.

**Vor dem Update beachten:**
- **Der neue kleine Agent ist auf vielen Systemen noch nicht erprobt.** Geprüft ist er auf OPNsense 26.7 und FreeBSD 14.5 in virtuellen Maschinen und in Containern mit Alpine, OpenWrt, Gentoo und CentOS 6. Auf pfSense, Synology, QNAP, Unraid und TrueNAS lief er noch nicht, auf ARM- und MIPS-Geräten auch nicht. Fange dort mit einem Gerät an, auf das es nicht ankommt.
- **Neues Recht „Firewall-Einstellungen sichern“.** Nach dem Update hat es nur der Vollzugriff.
- **Von jeder OPNsense und pfSense mit Agent sichert Bastion die Einstellungen von selbst**, nach jeder Änderung. Sie enthalten Kennwörter und private Schlüssel und liegen verschlüsselt in der Datenbank. Am Gerät lässt sich das abschalten.
- Der Bau des Images dauert beim ersten Mal ein paar Minuten länger, das Image wird etwa 50 MB größer.

### Neu
- **Kleiner Agent für Geräte, auf denen der bisherige nicht läuft**: OPNsense, pfSense und FreeBSD, NAS von Synology, QNAP, Unraid und TrueNAS, Router mit OpenWrt, Alpine und andere Linux-Systeme ohne systemd, alte Fassungen ab Kernel 3.2, 32-Bit-Systeme und ältere Raspberry Pi. Er besteht aus einer einzigen Datei von etwa 10 MB. Den Befehl zeigt „Agent installieren“ unter „OPNsense, NAS und andere“, auch zum Deinstallieren.
  - Dabei sind: online und offline, Inventar, Taskmanager, Dienste, Software, offene Updates, Benutzer, Shell, Dateibrowser, Nachrichten an offene Konsolen, Neustart, Agent-Log und signierte Updates des Agents mit Rückfall auf die alte Version.
  - Dazu alles rund um Verbindungen: VPN zum Gerät und in sein Netz samt weiteren Netzen und Namen, SSH, RDP, „URL im Agentennetz“, Netzwerkscan, SNMP, TR-064, Wake-on-LAN und Speedtest.
  - Was ein System nicht kann, bietet Bastion dort nicht an oder nennt den Grund. Checks, die Suche nach Schwachstellen, Programme installieren und Updates einspielen fehlen noch, ebenso die Fernwartung des Bildschirms.
- **OPNsense und pfSense**: Der Reiter „System“ zeigt Version und verfügbare Updates, Schnittstellen, Gateways mit Antwortzeit und Paketverlust, VPN-Tunnel (WireGuard, OpenVPN und IPsec), Plugins und wer wann etwas geändert hat. Bastion liest hier nur, Regeln ändert es nicht. Auch die Suche nach Updates lässt die Firewall unverändert, sie läuft in einer Kopie der Paketdatenbank.
- **Sicherung der Firewall-Einstellungen**: Bei „Änderungen an der Konfiguration“ stehen die letzten 50 Stände zum Herunterladen, von selbst oder über „Jetzt sichern“ angelegt.
- **VPN über Firewalls und Router**: Auf OPNsense, pfSense und OpenWrt wählst du beim Verbinden jedes Netz einzeln aus. Das Netz zum Internet steht nicht zur Wahl, und ohne Auswahl kommt keine Verbindung zustande.
- **FreeBSD** steht in der Infrastruktur als eigenes Betriebssystem im Filter.
- In der Demo gibt es eine OPNsense.

### Behoben
- **Demo**: Bei drei Geräten lag das Datum der Registrierung in der Zukunft, ihre Verfügbarkeit blieb deshalb leer.

## [0.80.1] - 2026-12-25

Agent-Version: 0.84.0, Bastion Connect: 1.17.1 (beide unverändert).

### Behoben
- **Server stürzte beim Laden der Schwachstellen ab**: Betroffen war das erste Einlesen des ganzen CVE-Bestands von CVE.org, also ein neu aufgesetzter Server oder einer, der länger als 20 Tage nichts geladen hat. Der Fehler kam mit der 0.80.0.
  - Außerdem geht dieses erste Einlesen schneller. Eine Abfrage an die Datenbank konnte dabei je Block mehrere Minuten dauern.
- **„Software installieren“ meldete zu früh „Kein Paket-Manager auf diesem Gerät“**: Beim ersten Öffnen stand der Hinweis da, während die Prüfung noch lief. Jetzt steht dort bis zum Ergebnis nur, dass geprüft wird. Das gilt für Windows, Linux und macOS.
  - Scheitert die Prüfung, nennt der Dialog den Grund, statt eine fehlende Paketverwaltung zu melden.
  - Während der ersten Suche nach einem Neustart des Agents bleibt der zuletzt gespeicherte Stand für Offline-Geräte erhalten.
- **Reiter „Updates“ am Gerät**: Während Anwendungen geprüft werden, steht dort „Suche läuft“ statt „Installation läuft“.
- **Reiter „Software“ am Gerät**: Die Spalte „Update“ zeigt nicht mehr „Aktuell“, solange die erste Prüfung noch läuft.
- Beim Einlesen der Schwachstellen zählte die Prozentanzeige zu schnell.

## [0.80.0] - 2026-12-25

Agent-Version: 0.84.0, Bastion Connect: 1.17.1 (unverändert). Beim ersten Start erweitert Bastion die Datenbank. Was am Gerät passiert, braucht Agent 0.84.0. Das gilt für die Warteschlange, „Neu installieren“, ganze Ordner, weitere Netze, das Live-Abfragen einzelner Karten, den Abgleich jede Minute und die Erkennung von Containern.

**Vor dem Update beachten:**
- **PowerShell 7 und ffmpeg laden die Windows-Geräte jetzt aus dem Internet**, von `github.com` und `release-assets.githubusercontent.com`. Sind diese Adressen an einem Standort gesperrt, liefert sie wie bisher der Webservice.
- **Neue Versionen der beiden verteilen sich ab Werk von selbst.** Abschalten lässt sich das unter Einstellungen → „Agent-Version“ → „Zusatzprogramme“.
- **Das Zuweisungsfeld „Virtuelle Maschine“ heißt jetzt „Virtuell (VM oder Container)“** und schließt Container ein. Steht es in einer Zuweisung auf „Nein“, trifft sie auf Container nicht mehr zu.
- **Zwei neue Rechte: „Weitere Netze eintragen“ und „Inbetriebnahme ändern“.** Nach dem Update hat sie nur der Vollzugriff.

### Neu
- **Warteschlange für Installationen**: Programme lassen sich weiter anstoßen, während auf dem Gerät schon eines installiert, aktualisiert oder deinstalliert wird. Das gilt für alle Wege, von „Updates“ und „Software“ am Gerät bis zu „Ausstehende Software-Updates“ und „Installationsfehler“. Die Aufträge laufen einer nach dem anderen am Gerät weiter, auch wenn du die Seite schließt oder der Agent neu startet. Ein Fehler hält die übrigen nicht auf, und nichts steht doppelt an.
  - Im Kopf der Geräteseite steht, wie viele Installationen laufen und warten. Ein Klick zeigt Reihenfolge, Stand und Ausgabe. Was noch wartet, lässt sich herausnehmen.
- **Prüfung auf fremde Installationen**: Vor jedem Start sieht der Agent nach, ob auf dem Gerät gerade etwas anderes installiert wird, etwa Windows Installer, Winget, Homebrew, apt oder ein Setup. Dann wartet der Auftrag, nennt den Grund und startet danach von selbst.
- **PowerShell 7 und ffmpeg direkt vom Herausgeber**: Die Geräte laden beide zuerst aus dem Internet, das entlastet den Webservice. Prüfsumme und Signatur prüft der Agent immer. Klappt es nicht, springt der Webservice ein.
- **Updates für PowerShell 7 und ffmpeg** ohne neues Image und ohne neuen Agent, unter Einstellungen → „Agent-Version“ → „Zusatzprogramme“: suchen, automatisch oder nach Freigabe verteilen, Testgeräte, Reihenfolge nach Zuweisungen und zurückziehen, so wie bei Agents und Sensoren. Eine Liste zeigt je Gerät, welche Version da ist und woher sie kam. Eine laufende Fernwartung wartet das Update ab.
- **Spalte „Status“ bei den Quellen der Schwachstellen** (Einstellungen → „Daten & Aufbewahrung“): Sie zeigt laufend, welche Quelle wartet, lädt, eingelesen wird oder fertig ist, mit Prozent und Teilschritt. Das gilt auch für Abrufe im Hintergrund.
- **Container und virtuelle Maschinen erkennen**: Der Agent merkt selbst, ob er in einem Container (LXC, Docker, Podman und andere) läuft. Dort steht jetzt „Container (LXC)“ statt „Physisches Gerät“, bei VMs die Plattform, etwa „Virtuelle Maschine (QEMU/KVM)“. „Proxmox VE“ steht dabei, sobald Bastion den passenden Host kennt, im Kopf steht dann „Container auf …“ oder „VM auf …“.
  - Neu sind das Zuweisungsfeld „Container“ und der Filter „Container“ in der Infrastruktur.
- **Strg+A in allen Shells** markiert die ganze Ausgabe, auch über das Zahnrad als „Alles markieren“. In Shells von Linux und macOS ist es Strg+Umschalt+A, weil Strg+A dort an den Zeilenanfang springt.
- **Neu installieren**: Programme lassen sich neu installieren, etwa wenn ein Update nicht klappt. Das geht unter „Software“ und „Updates“ am Gerät, bei „Ausstehende Software-Updates“, „Installationsfehler“ und den Schwachstellen.
  - „Erst deinstallieren“ entfernt das alte Programm und installiert es frisch. Wo es geht, lädt der Agent vorher das neue Paket. Klappt das nicht, bleibt das alte Programm unverändert.
  - „Darüber installieren“ lässt das Programm da und erneuert nur seine Dateien.
- **Übertragungen abbrechen** im Dateibrowser, einzeln oder alle, beim Hochladen und beim Herunterladen. Die Datei auf dem Gerät wird erst ersetzt, wenn die neue vollständig da ist.
- **Ganze Ordner hochladen**, über den Knopf oder durch Ziehen. Gibt es Dateien schon, fragt Bastion einmal: überspringen oder überschreiben. Leere Unterordner kommen nur beim Ziehen mit, weil der Browser sie beim Auswählen nicht nennt.
- **Sortieren in allen Tabellen und im Dateibrowser**: Ein Klick auf den Spaltennamen sortiert auf, noch einer ab, der dritte stellt die normale Reihenfolge wieder her. Dieselbe Auswahl steht oben im Filtermenü der Spalte, passend zum Inhalt, zum Beispiel „Größte zuerst“ oder „Neueste zuerst“. Die Reihenfolge steht in der Adresse und bleibt beim Neuladen und beim Zurückgehen erhalten.
- **Snapshots als Baum** bei Proxmox und Hyper-V, mit „Jetzt“ an der Stelle, auf der die Maschine gerade steht. In der Liste der VMs und Container steht die Anzahl, ein Klick öffnet den Baum.
- **Weitere Netze** für „VPN ins Agent-Netzwerk“: Erreicht ein Gerät noch andere Netze, trägst du sie im Menü „VPN“ unter „Weitere Netze“ ein, auch mehrere auf einmal. Das geht am Kunden, am Standort und am Gerät. Unten gilt, was oben eingetragen ist, und lässt sich dort einzeln ausschalten.
  - Beim Verbinden wählst du aus, welche Netze das VPN einbindet. „Testen“ prüft, ob das Gerät ein Netz erreicht, und nennt den Grund, wenn nicht.
  - Die Netze gelten auch für SSH und RDP zu anderen Geräten und stehen im Netzwerkscan zur Auswahl.
- **Knopf zum Live-Abfragen an den Karten** Speicher, Allgemeine Informationen, Netzwerk und Hardware und an jedem Abschnitt im Reiter „Hardware“. Er holt nur diesen Teil neu vom Gerät und speichert ihn.
- **„Schwachstellen anzeigen“ je Kunde und Standort**: Ausgeschaltet stehen und zählen die Schwachstellen dort nirgends in Bastion. Gescannt wird weiter, nach dem Einschalten ist der aktuelle Stand sofort da. Ein Standort folgt dem Kunden oder hat seine eigene Einstellung.
- **Bereich „Inbetriebnahme“** bei Kunde und Standort: „In Einrichtung“ laufen dort keine Checks und es gibt keine Alarme, auch nicht für neue Geräte. „Scharfschalten“ startet alle Checks, von Hand ausgeschaltete bleiben aus. Neue Kunden lassen sich gleich „In Einrichtung“ anlegen.
  - In Zuweisungen gibt es dazu das Feld „Kunde scharfgeschaltet“.

### Geändert
- **Container zählen nicht mehr als eigene Hardware.** Sie zeigen die Hardware ihres Hosts nicht mehr als ihre eigene und fehlen in der Summe des Arbeitsspeichers und beim Gerätealter.
- **EUVD**: Bastion lässt zwischen den Abfragen mehr Zeit. Lehnt die Quelle ab, wartet es 2, 5 und 15 Minuten und macht an derselben Stelle weiter. Außerdem schickt es bei jedem Abruf mit, welches Format es annimmt, denn manche Firewalls weisen Abrufe ohne diese Angabe mit „Fehler 403“ ab.
- **Fehler einer Quelle** nennen jetzt die Uhrzeit, die Adresse und den Anfang der Antwort, damit zu sehen ist, wer ablehnt.
- **Welche VM auf welchem Host läuft**, weiß Bastion jetzt innerhalb von etwa einer Minute. Bisher kam das erst mit der nächsten Inventarisierung. Der Agent meldet nur, was sich geändert hat.
- **Homebrew in einem Reiter**: „Software installieren“ auf dem Mac hat statt „Homebrew“ und „Homebrew-Apps“ nur noch einen Reiter. Die Suche zeigt beides, Apps zuerst. Ein Schild sagt, ob es eine App oder ein Programm fürs Terminal ist, und danach lässt sich auch filtern.
- **Kleine Laufwerke** unter 1 GB stehen mit ihrer Größe in MB da statt mit „0,1 GB“.

### Behoben
- Windows Update meldete eine gleichzeitig laufende Installation als unbekannten Fehler (0x80240016). Bastion erklärt ihn jetzt.

## [0.79.0] - 2026-12-25

Agent-Version: 0.83.0, Bastion Connect: 1.17.1 (beide unverändert). Beim ersten Start erweitert Bastion die Datenbank.

**Vor dem Update beachten:** Für die beiden neuen Quellen der Schwachstellen braucht der Server ausgehend HTTPS zu `epss.empiricalsecurity.com` und `euvdservices.enisa.europa.eu`. Sind sie gesperrt, läuft alles andere wie bisher, und die Quelle steht mit einem Fehler in der Liste (Einstellungen → „Daten & Aufbewahrung“).

### Neu
- **Spalte „Checks“ in der Geräteliste**: Farbige Zahlen zeigen, wie viele Checks auf „Kritisch“, „Warnung“ und „OK“ stehen, auch bei Netzwerkgeräten. Beim Darüberfahren stehen die Namen der betroffenen Checks da, ein Klick öffnet den Reiter „Checks“. Bestätigte und zurückgestellte Alarme, Checks ohne Alarm und noch nicht gelaufene stehen in einer grauen Zahl. Dazu kommen die Schnellfilter „Check-Status“, Sortieren und Filtern im Spaltenkopf. Die Spalte erscheint auch, wenn du deine Spalten selbst gewählt hast, und lässt sich ausblenden.
- **In diesem Gerät suchen**: Ein Suchfeld neben den Reitern (Taste F) durchsucht alles, was Bastion zu dem Gerät gespeichert hat, auch wenn es offline ist: Software, Dienste, Hardware, Updates, Benutzer, Netzwerk, Firewall, Checks, Schwachstellen und die Bereiche unter „System“. Die Treffer sind nach Bereichen sortiert, ein Klick springt zum Eintrag und markiert ihn. In der Suche mit Strg+K gibt es dafür den Bereich „/diesesgerät“. Kennwörter und BitLocker-Schlüssel sind nie dabei.
- **Angriffswahrscheinlichkeit bei den Schwachstellen**: Die Werte kommen von EPSS (FIRST.org) und sagen, wie wahrscheinlich eine Lücke in den nächsten 30 Tagen angegriffen wird. Es gibt sie als Spalte je Lücke, als höchsten Wert je Gerät und Programm, als Filter (ab 1, 10 oder 50 %) und zum Sortieren.
- **EUVD als weitere Quelle**: Die Schwachstellen-Datenbank der EU-Behörde ENISA springt ein, wo NVD, CVE.org und Microsoft eine Lücke noch nicht kennen oder gerade ausfallen. Jede CVE steht trotzdem nur einmal da. Dazu kommen die EUVD-Kennung mit Link und die Liste der ausgenutzten Lücken der EU, die sich mit der von CISA ergänzt. Wie bisher lädt Bastion Listen und vergleicht selbst, Angaben über deine Geräte gehen nicht nach außen.
- **Höhe der Tabellen** unter „Mein Konto“: Entweder endet eine lange Liste wie bisher am Bildschirmrand und scrollt in sich, oder sie zeigt in voller Länge so viele Einträge, wie du bei „pro Seite“ wählst, und die ganze Seite scrollt. Die Spaltenköpfe bleiben dabei oben stehen.
- **Papierkorb für Checks**: Gelöschte Checks liegen ohne zeitliche Grenze im Papierkorb, mit allen Einstellungen. Du findest ihn am Gerät und am Netzwerkgerät im Reiter „Checks“, von dort stellst du sie wieder her oder löschst sie endgültig, auch mehrere auf einmal.
- **Einstellungen → „Sensoren & Checks“** mit zwei Reitern. Neu ist die Liste aller Checks aus Paketen, an Geräten und an Netzwerkgeräten: wo sie laufen, mit welchem Stand, zum Suchen, Filtern, Bearbeiten, Schalten und Löschen. Dort steht auch der Papierkorb aller Geräte zusammen.
- **Schalter in der Liste der Zuweisungen**: „Aktiv“ ist jetzt ein Schalter, du musst die Zuweisung dafür nicht mehr öffnen.

### Geändert
- **Bestätigte und zurückgestellte Alarme zählen nicht mehr.** Das gilt für die Kacheln „Kritisch“ und „Warnung“, die Zahlen in der Seitenleiste und im Cockpit, die Geräteliste und den Punkt am Reiter „Checks“. Ist die Frist beim Zurückstellen vorbei und das Problem noch da, zählt der Alarm wieder.
- **Beim Zurückstellen ist die Notiz freiwillig.**
- **Checks aus einem Paket koppeln erst beim Speichern ab.** „Vom Paket abkoppeln und bearbeiten“ öffnet nur noch das Fenster. Mit „Abbrechen“ bleibt der Check unverändert am Paket, erst „Speichern und abkoppeln“ löst ihn. „Nur abkoppeln (ohne zu bearbeiten)“ wirkt wie bisher sofort.

### Behoben
- **„Bearbeiten“ in den Alarmen** öffnete erst die Geräteseite, und man musste dort noch einmal auf „Bearbeiten“ klicken. Jetzt geht das Fenster sofort auf, und du bleibst bei den Alarmen. Dasselbe gilt für das Cockpit.
- In schmalen Fenstern zerdrückten die Knöpfe im Kopf der Geräteseite den Namen des Geräts.

## [0.78.0] - 2026-12-25

Agent-Version: 0.83.0, Bastion Connect: 1.17.1 (unverändert). Beim ersten Start erweitert Bastion die Datenbank. Die neuen Bereiche im Inventar, der Computername und die Version der Sensoren je Gerät brauchen Agent 0.83.0.

**Vor dem Update beachten:**
- **Agents und Sensoren aktualisieren sich jetzt ab Werk von selbst.** Das gilt auch für vorhandene Installationen: Agent 0.83.0 geht nach dem Update ohne deine Freigabe an alle Geräte. Hast du „Agent-Updates automatisch installieren“ früher selbst ausgeschaltet, bleibt es aus. Beides lässt sich einzeln abschalten, unter Einstellungen → „Agent-Version“ und „Sensoren“. Hochgeladene Pakete warten weiter auf dich.
- **„Computername ändern“ ist ein neues Recht.** Nach dem Update hat es nur der Vollzugriff.

### Neu
- **Mehr im Inventar**, am Gerät und über alle Kunden:
  - **Laufzeitumgebungen**: .NET, Java, Visual C++, PowerShell und Python mit Version und Ende der Unterstützung.
  - **Programmnutzung**: wann ein installiertes Programm zuletzt gestartet wurde. Gespeichert werden nur das Programm und das letzte Datum, nicht wer es benutzt hat.
  - **Akku**: Restkapazität und Ladezyklen.
  - **Gerätealter**: geschätzt aus Prozessor und BIOS-Datum, mit „Bald austauschen“ ab 5 und „Austauschen“ ab 7 Jahren.
  - **Secure-Boot-Zertifikate**: ob das Gerät die neuen Zertifikate von 2023 schon hat.
  - **Härtung**: Benutzerkontensteuerung, alte Anmeldeverfahren (NTLM, LLMNR), SMB-Signatur und die ASR-Regeln von Defender, jeweils mit Ampel und Erklärung.
  - **Überwachungsrichtlinien**: was Windows im Sicherheitsprotokoll festhält und was davon empfohlen ist.
  - **Kamera, Mikrofon, Standort**: welche Apps zugreifen dürfen.
- **Zwei Geräte vergleichen**: Software, Dienste und Einstellungen nebeneinander, auf Wunsch nur die Unterschiede. In der Geräteliste zwei Geräte markieren und „Vergleichen“ wählen oder am Gerät über das „…“-Menü.
- **Computername ändern** im „…“-Menü am Gerät: Das ändert den Namen im Betriebssystem unter Windows, Linux und macOS. Der Name in Bastion ist davon getrennt. Bastion warnt vorher bei Domänenmitgliedern und Servern, deren Dienste am Namen hängen, und sperrt es bei Domänencontrollern, Zertifizierungsstellen, Exchange, Failoverclustern und Proxmox VE. Ein Domänenkonto wird nur an das Gerät weitergegeben und nicht gespeichert.
- **Sensor-Updates wie bei den Agents** (Einstellungen → „Sensoren“): automatisch installieren, Reihenfolge je Zuweisung mit Wartezeit und Uhrzeit, eigener Suchabstand, „Jetzt suchen“ und eine Liste, welches Gerät welche Version hat. Die Einstellungen für Agents und Sensoren sind getrennt, die Quelle auf GitHub ist gemeinsam.
- **Suchabstand und Wartezeit „Benutzerdefiniert“** bei Agents, Sensoren und Erweiterungen. Versionen von Sensoren lassen sich jetzt auch löschen, wie bei den Agents.
- **Alle Gründe für einen Neustart**: Fährst du mit der Maus über „Neustart ausstehend“, stehen dort alle Gründe untereinander, zum Beispiel Windows-Update und Dateien, die beim Neustart ersetzt werden. Das geht am Gerät, in der Geräteliste, hinter der Kachel im Cockpit und in der Übersicht des Kunden.
- **Globale Ausnahmen direkt löschen**: In einer Zuweisung und in einem Check-Paket hat jede globale Ausnahme jetzt einen Papierkorb, ohne Umweg über die Einstellungen. Die Warnung sagt, dass sie überall gelöscht wird, und zeigt, wo dadurch Geräte dazukommen. Nötig ist dasselbe Recht wie in den Einstellungen.
- **Knopf „Anpassen“ bei den Sensoren** (Einstellungen → „Sensoren“): Er öffnet die Standardwerte für neue Checks direkt aus der Liste. Im Fenster des Sensors heißt „Ändern“ jetzt ebenfalls „Anpassen“.

### Geändert
- **Einstellungen der Suche kompakter** („Mein Konto“ → „Suche“): Die Bereiche stehen in bis zu drei Spalten statt in einer langen Tabelle. Beide Schalter je Bereich bleiben.

### Behoben
- Die Zeile zur Vorschau-Liste unter den Sensoren klebte am linken Rand der Karte.

## [0.77.0] - 2026-12-25

Agent-Version: 0.82.0, Bastion Connect: 1.17.1 (beide unverändert). Die Datenbank ändert sich nicht.

### Neu
- **Globale Ausnahmen mit zwei Schaltern** unter Einstellungen → „Zuweisungen“: Je Ausnahme legst du fest, ob sie für Zuweisungen, für Check-Pakete oder für beides gilt. Beide Schalter sind an, auch bei vorhandenen Ausnahmen, nach dem Update ändert sich also nichts. Sind beide aus, steht „Ohne Wirkung“ dabei.
- **Mehrere globale Ausnahmen auf einmal umstellen**: markieren und oben die Schalter für alle markierten ein- oder ausschalten. Haben sie verschiedene Stände, steht der Schalter in der Mitte.
- Vor dem Speichern zeigt Bastion wie bisher, auf welchen Geräten sich etwas ändert, der Activity Feed nennt die umgestellten Schalter. In Zuweisungen und Check-Paketen stehen unter „Ausnahmen“ nur die globalen, die dort gelten.

## [0.76.2] - 2026-12-25

Agent-Version: 0.82.0, Bastion Connect: 1.17.1 (beide unverändert). Die Datenbank ändert sich nicht. Bastion arbeitet wie vorher, nur schneller.

### Geändert
- **Seiten öffnen schneller.** Steht die Maus auf einem Punkt der Seitenleiste oder der Verwaltung, holt der Browser die Seite schon. Beim Klick ist sie meist da. Das geht in Chrome und Edge, andere Browser laden wie bisher beim Klick. Geräte sind ausgenommen, damit unter „Zuletzt verwendet“ nur steht, was du wirklich geöffnet hast.
- **Weniger Daten**: Seiten, Skripte und Design kommen gepackt an, der erste Aufruf braucht etwa ein Drittel der bisherigen Menge. Skripte und Design behält der Browser bis zum nächsten Update, statt sie nachzufragen.
- **Seitenwechsel ohne Zwischenbilder**: Die alte Seite bleibt stehen, bis die neue fertig ist. Die Seitenleiste flackert nicht mehr, das Schild am Chat verschwindet nicht mehr kurz.
- **Alarme** zeigen die Liste sofort, ohne sie erst nachzuladen.
- **Listen laden kein Inventar mehr mit.** Geräteliste, Kunden, Standorte, Favoriten, Weltkarte und die Seitenleiste lasen bisher zu jedem Gerät auch Software, Dienste und Hardware aus der Datenbank, obwohl sie davon nichts zeigen. Das Cockpit liest die Alarme nur noch einmal statt zweimal.

## [0.76.1] - 2026-12-25

Agent-Version: 0.82.0, Bastion Connect: 1.17.1 (unverändert). Beim ersten Start erweitert Bastion die Datenbank. Protokolle fehlgeschlagener Installationen, mehr als 50.000 SNMP-Werte und das Erkennen von VMs an der UUID brauchen Agent 0.82.0.

**Vor dem Update beachten:**
- **Globale Ausnahmen gelten jetzt auch für Check-Pakete.** Stehen unter Einstellungen → „Zuweisungen“ schon welche, verlieren diese Geräte nach dem Update die Checks aus Paketen. Je Paket lassen sich die globalen Ausnahmen abschalten.
- **Protokoll von PostgreSQL ansehen:** Dafür braucht der Dienst `db` in der `docker-compose.yml` neue Zeilen (`command`). Mit einer eigenen Datei zeigt Bastion sie auf der Seite an. Der Datenbank-Container wird dabei neu erstellt, die Daten bleiben.
- **Netzwerkgeräte mit SNMP** lesen alle Werte jetzt von selbst, die Grenze steht auch bei vorhandenen auf 100.000.

### Neu
- **Globale Suche in allen Bereichen**: Neu dabei sind Check-Pakete, Checks, offene Alarme, VMs und Container, Installationsfehler, Schwachstellen, Dienste, Tags, eigene Felder, Installations-Tokens (nur die Bezeichnung), der Activity Feed und alle Seiten. Kennwörter, BitLocker-Schlüssel und Tokens findet sie nie.
  - **„/“ zeigt die Bereiche**, zum Beispiel `/geräte` oder `/einstellungen`. Mit Pfeiltasten, Enter, Tab oder Maus wählen, danach sucht sie nur dort und zeigt mehr Treffer. `/geräte kasse` geht auch in einem Zug.
  - „Mein Konto“ → „Suche“: je Bereich zwei Schalter, einer für die normale Suche und einer für das Menü nach „/“.
  - Software, Dienste, Inventar und Activity Feed suchen ab drei Zeichen.
- **Favoriten**: Kunden, Geräte, Netzwerkgeräte, Zuweisungen und Check-Pakete haben einen Stern. Alles Markierte steht auf der neuen Seite „Favoriten“, in der Suche stehen Favoriten bei gleich guten Treffern oben. Jeder Benutzer hat seine eigenen.
- **Gerät und VM verknüpft**: Ist ein Gerät eine VM auf einem deiner Proxmox- oder Hyper-V-Hosts, steht im Kopf „VM auf …“ und führt direkt dorthin. Auf dem Host führt „Zum Gerät“ zurück. Bastion erkennt sie an der MAC-Adresse oder der UUID, von Hand auswählen geht auch.
- **Seite „Installationsfehler“**: Was beim Installieren, Aktualisieren und Deinstallieren über Bastion schiefging, mit verständlicher Ursache, einem Rat, dem Fehlercode und dem Protokoll des Installationsprogramms. Zusammengefasst nach Programm, Gerät oder Ursache, mit „Erneut versuchen“. Der Knopf „Ursache und Protokoll“ steht auch am Gerät. Bastion blendet Kennwörter und Lizenzschlüssel aus, die es erkennt.
- **Protokolle von Bastion und PostgreSQL** unter Einstellungen → „Wartung“: live, mit Pause, Zurückblättern, Suche und Herunterladen. Aufbewahrt werden sie 30 Tage, höchstens 100 MB je Protokoll, beides einstellbar. Der Docker-Socket ist dafür nicht nötig.
- **Ausnahmen in Check-Paketen**: Kunden, Standorte, Geräte, Zuweisungen und Tags lassen sich ausnehmen, je Paket oder global.
- **Vorschau-Liste der Sensoren**: Unter „Neuer Check“ → „Vorschau“ stehen jetzt 110 geplante Checks in 11 Kategorien. Neue Fassungen der Liste holt Bastion signiert von GitHub, ohne Update.
- **Eigene Standardwerte je Sensor** unter Einstellungen → „Sensoren“: Takt, Grenzwerte und Einstellungen, mit denen jeder neue Check beginnt.
- **Cockpit-Karte „Aktuelle Alarme“** über die ganze Breite, mit eigenem Filter je Benutzer.
- **Benutzer verwalten**: Benutzernamen ändern und Passwort zurücksetzen über „…“. Einstellungen → „Anmeldung“ macht 2FA für alle zur Pflicht, einzelne Benutzer lassen sich ausnehmen.
- **Überwachung auch bei Clients und Netzwerkgeräten**: Den Schalter „Überwachen, ob … offline geht“ gibt es jetzt bei jedem Gerät. Bei Servern und Netzwerkgeräten ist er an, bei Clients aus.
- **Einfügen in die Konsole einer VM**: Strg+V tippt die Zwischenablage in die Konsole, bei Proxmox und Hyper-V. Strg+Umschalt+V schickt das Tastenkürzel selbst.
- **Links zu den MIBs der Hersteller** unter Einstellungen → „SNMP-MIBs“. Am Netzwerkgerät steht, von welchem Hersteller noch eine fehlt.
- Das Verbindungsfenster zeigt die Version von Bastion Connect und bei einer alten das neue Setup.
- „Alarme“ hat eine Spalte „Intervall“, ebenso die Checks an Netzwerkgeräten. Ein Klick auf einen Alarm zeigt den Verlauf mit dem Knopf „Zum Gerät“.

### Geändert
- **Cockpit**: Die Kachel „Störungen“ entfällt. „Geräte offline“ ersetzt „Server offline“ und zählt Server, Netzwerkgeräte und überwachte Clients, die ohne Ankündigung weg sind. Ein Klick zeigt alle, die nicht online sind, auch heruntergefahrene und solche in Wartung. „Offene Alarme“ öffnet immer die Seite „Alarme“.
- **Alarme**: Im Filter lassen sich mehrere Einträge zugleich wählen. „Letzter Kontakt“ gibt es bei allen überwachten Geräten, bei Netzwerkgeräten nur ohne Ping-Check.
- **SNMP**: Alle Werte liest Bastion im eingestellten Intervall und gleich nach dem Anlegen. Die Grenze steht jetzt auf 100.000 Werten.
- **Vorschau bei Zuweisungen und Check-Paketen**: Links stehen die betroffenen Geräte, rechts getrennt die, die beim Speichern wegfallen.
- **Angeheftete Geräte** in der Seitenleiste lassen sich mit gedrückter Maustaste verschieben. Ein Besuch ändert ihre Reihenfolge nicht mehr.
- Die Rollen-Matrix ist höher, die Texte zu Speicherplatz und Aufbewahrung sind verständlicher.
- „Alle Checks ausführen“ im Menü „…“ zeigt jetzt „Ausführung angefordert“.

## [0.76.0] - 2026-12-25

Agent-Version: 0.81.0, Bastion Connect: 1.17.1 (unverändert). Beim ersten Start erweitert Bastion die Datenbank. Checks, die stille Deinstallation und die Änderungen am Mac brauchen Agent 0.81.0. **Die neuen Rechte „Checks ansehen“ und „Checks ändern und ausführen“ sind nach dem Update nur im Vollzugriff enthalten.**

### Neu
- **Checks**: Bastion überwacht deine Geräte. Ein Check misst direkt am Gerät und läuft dort auch weiter, wenn es Bastion gerade nicht erreicht. Die Ergebnisse kommen dann später nach. Der erste Sensor ist **Ping** mit Antwortzeit, Paketverlust und eigenen Grenzwerten für Warnung und Kritisch. Weitere folgen.
  - Reiter „Checks“ am Gerät mit Status, Meldung und Quelle. Ein roter oder orangefarbener Punkt am Reiter zeigt offene Alarme. Jeder Check lässt sich einzeln ausführen, oder alle auf einmal.
  - Einzelansicht mit Verlauf, Kennzahlen und allen Messungen. Ein Klick auf eine Meldung zeigt sie ganz, mit „Kopieren“.
  - **Takt**: alle 1 Minute bis alle 12 Stunden, benutzerdefiniert, einmal oder mehrmals täglich zu festen Uhrzeiten (in der Zeitzone des Geräts, auf Wunsch mit Nachholen beim Hochfahren) oder **„Live“**. Dann misst das Gerät ständig, und die Ansicht läuft mit.
  - „Neuer Check“ zeigt unter „Vorschau“, welche Sensoren geplant oder in Entwicklung sind. Noch ist die Liste leer.
- **Check-Pakete**: Reiter neben den Zuweisungen. Ein Paket bündelt Checks und bringt sie per Zuweisung auf die passenden Geräte. Mit „Wenn“, „Sonst wenn“ und „Sonst“ bekommen Geräte im selben Paket verschiedene Checks.
  - Je Check zwei Schalter: „Ausrollen“ (liegt er auf den Geräten?) und „Freigegeben“ (läuft er dort?).
  - Kacheln zeigen vor dem Speichern, wie viele Geräte es trifft und wie viele Ergebnisse am Tag entstehen.
  - Am Gerät lässt sich ein Check aus einem Paket abkoppeln und eigen einstellen, später wieder verknüpfen oder gleich im Paket ändern.
- **Alarme**: Warnung und Kritisch öffnen einen Alarm, OK schließt ihn. Die neue Seite „Alarme“ zeigt sie als Liste, Tabelle oder je Gerät, mit Filtern und Vorlagen. Alarme lassen sich bestätigen und zurückstellen, einzelne Checks auf „Ohne Alarm“ stellen. Ausführen, Bestätigen und Zurückstellen stehen direkt in der Zeile und bleiben auch beim seitlichen Scrollen rechts sichtbar. „Nur wiederkehrende (30 Tage)“ zeigt Checks mit mindestens drei Alarmen in dieser Zeit. Auch ein Server, der offline geht, öffnet einen Alarm. Im Cockpit gibt es passende Kacheln. Nachrichten nach außen, etwa per E-Mail, verschickt Bastion noch nicht.
- **Netzwerkgeräte haben eigene Checks**: Das überwachende Gerät misst nur, Check und Alarm gehören zum Netzwerkgerät. Der Haken „Ping“ legt den passenden Check selbst an. Fällt das überwachende Gerät aus, steht das am Netzwerkgerät.
- **Sensoren** sind eigene, signierte Pakete mit eigener Version. Neue holt Bastion von GitHub, ohne Update von Bastion oder Agent. Ein Gerät lädt nur die Sensoren, für die es dort einen Check gibt. Einstellungen → „Sensoren“: Versionen, Testgeräte und Freigabe.
- **Standorte** haben jetzt eine vollständige Adresse (Straße, Zusatz, PLZ, Ort, Land), Telefon, E-Mail und mehrere Ansprechpartner. Eine schon eingetragene Adresse bleibt erhalten. Das Land wählst du bei Kunden und Standorten aus einer durchsuchbaren Liste.
- **Programme mit Inno Setup oder NSIS** deinstalliert Bastion jetzt still, auch wenn sie selbst keinen stillen Befehl nennen.

### Geändert
- **Filter kennen überall drei Zustände**: Der erste Klick auf einen Wert zeigt nur diesen (grün), der zweite alles außer diesem (rot), der dritte hebt es auf.
- Ein Klick auf einen Bereich in der Seitenleiste setzt dessen gemerkte Filter zurück. Der Pfeil zum Einklappen der Seitenleiste sitzt auf der Trennlinie und springt dorthin, wo die Maus ist.
- **Verfügbarkeit**: Zeit im Wartungsmodus und ein Neustart von Bastion zählen nicht mehr als Ausfall der Geräte.

### Behoben
- Mac: Apps ohne Homebrew ließen sich nicht ersetzen („Operation not permitted“). Die alte App bleibt jetzt erhalten, bis die neue da ist. Braucht macOS eine Freigabe, sagt Bastion, welche.
- In der englischen Oberfläche standen im Editor der Zuweisungen viele Felder auf Deutsch.

## [0.75.1] - 2026-12-24

Agent-Version: 0.80.1, Bastion Connect: 1.17.1.

### Behoben
- **Hersteller, Modell und Seriennummer waren nach dem Herunterfahren oder Starten eines PCs leer.** In diesen Momenten antwortet Windows auf manche Abfragen nicht, und Bastion hielt das für den neuen Stand. Jetzt bleibt stehen, was schon bekannt war, und der Agent fragt später noch einmal nach. Mit älteren Agents hilft das auch schon, aber nur bei diesen Angaben und den Laufwerken.
- **Dasselbe Problem an weiteren Stellen**, unter Windows, Linux und macOS:
  - Domäne, Organisationseinheit, Gerätetyp (ein Server konnte als Workstation erscheinen) und Notebook-Erkennung
  - Laufwerke (SSD-Angabe, Partitionen ohne Buchstaben), Arbeitsspeicher, Monitore, Grafik, BIOS und Mainboard
  - Software, zum Beispiel Programme eines Benutzers, der sich gerade an- oder abmeldet. Sie standen dann auch als „entfernt“ im Änderungsverlauf.
  - Dienste unter Linux und macOS, Benutzer in Proxmox und wer in einer Domäne Administrator ist
  - Virenschutz und die Bereiche im Reiter „System“, wenn nur ein Teil geantwortet hat
- Was wirklich weg ist, verschwindet weiterhin, zum Beispiel deinstallierte Programme. Antwortet ein Bereich auch beim vierten Mal in Folge nicht vollständig, übernimmt Bastion, was da ist.
- **Chat und Fernwartung überlappten sich**: Die Chat-Meldung und das Fenster „Fernwartung aktiv“ lagen in derselben Ecke. Jetzt stapeln sie sich, unter Windows, Linux und macOS.

## [0.75.0] - 2026-12-24

Agent-Version: 0.80.0, Bastion Connect: 1.17.0 (beide unverändert). **Das neue Recht „Wartung und Sicherung“ ist nach dem Update nur im Vollzugriff enthalten.** Damit Bastion Updates selbst installieren kann, braucht es den Docker-Socket. In der `docker-compose.yml` stehen die zwei Stellen dafür, auskommentiert und mit Hinweis. Ohne ihn geht alles andere trotzdem.

### Neu
- **Bastion sichern und wiederherstellen**: eine Datei mit Datenbank, Einstellungen, Schlüsseln und allen hochgeladenen Dateien, mit deinem Kennwort verschlüsselt. Einspielen geht in den Einstellungen oder auf einem frischen Server gleich in der Ersteinrichtung. Vorher prüft Bastion die Datei und zeigt, was sie enthält und welche Geräte erst danach dazukamen. Geht etwas schief, bleibt alles, wie es war. Nicht enthalten sind `docker-compose.yml`, `.env` und der Ordner `certs`.
- **Einstellungen → „Wartung“**:
  - Sicherungen erstellen, herunterladen, einspielen und löschen.
  - Nach Updates suchen: Bastion, Agent, Bastion Connect, PostgreSQL, RustDesk, Erweiterungen, Schwachstellen- und Standortdaten.
  - Ein Update von Bastion installieren. Vorher sichert sich Bastion selbst. Startet die neue Version nicht, kommt die alte mit ihrer Datenbank von selbst zurück. Ein selbst gebautes Image ersetzt es nur nach einer Bestätigung.
  - Bastion neu starten.
- **Chat in der Fernwartung**: Der Knopf „Chat“ klappt die Unterhaltung rechts neben dem Bild auf, auch im Vollbild, mit Zähler für neue Nachrichten. Bei mehreren Benutzern ist der gewählt, dessen Sitzung du siehst.
- **Filtervorlagen** lassen sich mit dem aktuellen Filter überschreiben (mit „Rückgängig“), umbenennen und einfärben. Der Knopf zeigt die gewählte Vorlage und ob der Filter davon abweicht. Das gilt für Geräteliste, Benutzer, Inventar und Activity Feed.

## [0.74.0] - 2026-12-24

Agent-Version: 0.80.0, Bastion Connect: 1.17.0 (unverändert). Beim ersten Start erweitert Bastion die Datenbank. Das Agent-Log auf dem Server, die Defender-Ausnahmen, die Einzelheiten je Sicherungslauf und die Platzwarnungen des Veeam Agent brauchen Agent 0.80.0. **Die neuen Rechte „Defender-Ausnahmen ändern“ und „Veeam-Platzwarnungen ändern“ sind nach dem Update nur im Vollzugriff enthalten.**

### Neu
- **Agent-Log auf dem Server**: Die Agents schicken ihr Log laufend an Bastion, Warnungen und Fehler nach spätestens einer Minute. Unter „Agent-Log“ am Gerät lässt es sich so auch lesen, durchsuchen und herunterladen, wenn das Gerät aus ist. Einstellungen → „Daten & Aufbewahrung“: Aufbewahrung (Vorgabe 30 Tage), Größe je Gerät (Vorgabe 10 MB gepackt) und ein Schalter, der es ganz abstellt.
- **Defender-Ausnahmen anlegen und entfernen**: Ordner und Dateien, Dateiendungen und Prozesse, am Gerät unter „System“ oder für mehrere Geräte im Inventar. Bastion warnt vor riskanten Ausnahmen wie einem ganzen Laufwerk. Was eine Richtlinie oder der Manipulationsschutz festhält, umgeht der Agent nicht, sondern meldet den Grund.
- **Einzelheiten zu jedem Sicherungslauf**: Ein Klick auf einen Eintrag im Sicherungsverlauf oder auf ein Kästchen am Auftrag zeigt Beginn und Ende, verarbeitete, gelesene und übertragene Daten, Geschwindigkeit, Engpass, gesicherte Systeme und Meldungen, soweit das Sicherungsprogramm sie nennt.
- **Platzwarnungen des Veeam Agent** ansehen und ändern, am Gerät unter „System“ oder für mehrere Geräte im Inventar: Grenze für „Sicherungsziel fast voll“ und die Warnung für gesicherte Laufwerke. Für das Sicherungsziel hat Veeam keinen Ausschalter, „Praktisch aus“ warnt erst unter 1 %.
- **Bastion Connect** erklärt im Fenster, wofür es da ist und dass man es nur auf einem PC ohne Agent braucht.

### Geändert
- **Heruntergefahrene Geräte**: Wer ein Gerät kontrolliert herunterfährt, erzeugt keinen Ausfall mehr. Die Zeit bekommt in der Verfügbarkeit eine eigene Farbe und zählt nicht in die Prozente. Für frühere Zeiträume gilt das, soweit der Activity Feed das Herunterfahren noch kennt.
- Ist ein Gerät aus, steht beim Inventar „Wartet“ statt „Überfällig“, und der Neustart-Status sagt, wie lange es bis zum Herunterfahren lief.
- Beim Kunden sind die Standorte zuerst zugeklappt. Welche du aufklappst, merkt sich der Browser.
- Demo: Bastion Connect, die Installation und gesperrte Downloads zeigen eine Erklärung statt „Fehler 403“.
- Veeam Agent: Als Ergebnis zählen nur noch Meldungen, die das Ende eines Laufs nennen.

### Behoben
- Über Intune festgelegte Defender-Ausnahmen, deren Name auf 0 endet, zeigte Bastion ohne die Null.
- Auf Englisch blieben einige Texte deutsch: Bedingungen und Aktionen im Editor der Zuweisungen, die Karten zu Datensicherung und Energie am Gerät und einzelne Spaltenköpfe unter „System“.

## [0.73.0] - 2026-12-24

Agent-Version: 0.79.1 (unverändert), Bastion Connect: 1.17.0. Beim ersten Start erweitert Bastion die Datenbank. Nach dem Update bleibt alles deutsch, bis du etwas anderes einstellst.

### Neu
- **Bastion auf Englisch**: Weboberfläche, Anmeldeseite, Meldungen und CSV-Dateien.
  - Jeder Benutzer wählt Sprache und Datumsformat unter „Mein Konto“. Die Vorgabe für alle steht unter Einstellungen → „Sprache“, auf Wunsch „Wie im Browser“.
  - Auf der Anmeldeseite lässt sich die Sprache vor dem Anmelden umschalten.
- **Sprachdateien**: eine JSON-Datei je Sprache zum Herunterladen, Ändern und Hochladen. So lassen sich auch weitere Sprachen ergänzen. Fehlende Texte bleiben deutsch und werden aufgelistet.
- **Bastion Connect** richtet sich jetzt überall nach der Sprache des Geräts, auch beim Einrichten und in der VPN-Liste. Das Agent-Fenster konnte das schon.

### Geändert
- **Geräteliste**: Der Bereich über der Tabelle braucht weniger Platz, dadurch sind mehr Geräte zu sehen. Die Tabelle selbst ist gleich geblieben.

## [0.72.0] - 2026-12-24

Agent-Version: 0.79.1, Bastion Connect: 1.16.0. Ohne `DEMO_MODE` bleibt im normalen Betrieb alles wie bisher.

### Neu
- **Demo-Modus** zum Vorzeigen auf einem öffentlichen Server: `DEMO_MODE=true` in der `.env`, Einrichtung im [README](README.md#demo).
  - Bastion legt sieben erfundene Firmen mit 45 Geräten an, samt Inventar, Schwachstellen, Netzwerkgeräten, Chat und Verlauf der letzten Monate.
  - Anmeldung mit admin / Admin. Beide Felder und der Code für den zweiten Faktor sind schon ausgefüllt, der Passkey ist zu sehen.
  - Aufträge an Geräte spielt der Server nach: Dienste, Updates, Software, VMs, Container, Benutzer, Chat, Scans und Speedtest.
  - Fernwartung, Shell, Dateibrowser, Uploads und echte Agents sind gesperrt. Benutzer, Kennwörter und Branding lassen sich nur ansehen, und der Server ruft nichts aus dem Internet ab.
  - Jede Nacht um 4 Uhr und über „Demo zurücksetzen“ entsteht alles neu.
  - Auf einer Datenbank mit echten Daten startet der Demo-Modus nicht, eine Demo-Datenbank startet nicht im normalen Betrieb.

### Behoben
- Normale PCs meldeten „Agent beeinträchtigt“, weil der Agent dort Domänencontroller und ungenutzte Konten abfragte. Das macht er jetzt nur noch auf Domänencontrollern.
- Zeitabgleich und Windows-11-Eignung scheiterten auf Windows mit einem Fehler zu „de-de“.

## [0.71.0] - 2026-12-24

Agent-Version: 0.79.0, Bastion Connect: 1.16.0. Beim ersten Start erweitert Bastion die Datenbank. Neue Inventar-Bereiche, das Ändern von Freigaben, Druckern und Energie, die Datensicherung und der neue Registrierungs-Editor brauchen Agent 0.79.0. **Die neuen Rechte sind nach dem Update nur im Vollzugriff enthalten**, andere Rollen bekommen sie unter Einstellungen → „Rollen & Rechte“.

### Neu
- **35 neue Bereiche im Inventar**, am Gerät im Reiter „System“ und über alle Kunden:
  - **Programme**: Browser-Erweiterungen, andere Fernwartungsprogramme, Store-Apps, Office-Lizenz, Standardprogramme, Container.
  - **Gerät**: angeschlossene Geräte, RAM-Steckplätze, Mobilfunk, Energie, Datensicherung, Zeitabgleich, Windows-11-Eignung mit Grund und Support-Ende von Windows und Linux.
  - **Sicherheit**: Defender-Ausnahmen, SSH-Schlüssel, Schutz des Mac, Verwaltungsprofile.
  - **Benutzer**: Benutzerprofile mit Größe und letzter Nutzung, Netzlaufwerke, OneDrive, Outlook-Dateien, Entra ID & Intune, Gruppenrichtlinien.
  - **Netzwerk**: WLAN-Profile (nur Namen), VPN-Verbindungen.
  - **Server**: SQL-Server, IIS, DHCP, DNS, Exchange, Domänencontroller, ungenutzte Konten, Lizenzen, Cronjobs und Timer.
- **Suche im ganzen Inventar**: ein Begriff über alle Bereiche, mit Fundstelle und CSV-Export.
- **Datensicherung**: Veeam Backup & Replication, Veeam Agent und Windows-Sicherung mit letztem Lauf, Ergebnis und Verlauf. Aufträge lassen sich starten, der Fortschritt läuft mit.
- **Freigaben** anlegen, ändern und entfernen, samt den Rechten am Ordner. Vorher gesetzte Rechte sichert Bastion und stellt sie auf Wunsch wieder her. Unter Linux mit Samba, auf dem Mac mit der Dateifreigabe.
- **Drucker** umbenennen, freigeben, auf eine andere IP-Adresse umstellen, anhalten und löschen, Testseite drucken und die Warteschlange leeren.
- **Energie**: Energiesparplan, Zeiten, Tasten, Zuklappen und Schnellstart ändern, auch für mehrere Geräte auf einmal.
- **Registrierungs-Editor**: Rechtsklickmenü, Umbenennen, Export als .reg, Berechtigungen ansehen und Suche in der ganzen Registrierung mit Filtern und CSV.
- **Dienste löschen**: mit Rückfrage und Sicherung zum Wiederherstellen. Systemdienste und der Bastion-Agent sind gesperrt.
- **Benutzer und Gruppen**: beim Anlegen eines Benutzers gleich die Gruppen wählen. Lokale Gruppen anlegen, umbenennen, füllen und löschen.
- **Cronjobs** unter Linux und auf dem Mac anlegen und bearbeiten.
- **Benutzerprofile löschen** (Windows), nur wenn der Benutzer nicht angemeldet ist.
- **Standardprogramme vorgeben** (Windows): für Webseiten, E-Mail-Links, PDF und andere Dateien. Eine vorhandene fremde Richtlinie überschreibt Bastion nicht.
- **Dateibrowser als angemeldeter Benutzer** (Windows): mit seinen Rechten und Netzlaufwerken.
- **Felder & Tags** (Einstellungen): alle Tags mit ihrer Verwendung, anlegen, zuweisen, umbenennen, färben und löschen.
- **Agent-Symbol**: neues Rechtsklickmenü unter Windows mit Symbolen und Zahlen, dazu „Jetzt inventarisieren“ auf allen Systemen.
- **Internetanbieter** am Gerät unter der öffentlichen IP und als Spalte in der Geräteliste. Bastion sucht ihn auf dem eigenen Server.
- **Netzwerkgeräte**: Grenze beim Lesen aller SNMP-Werte und Hersteller-OIDs direkt am Gerät einstellen, Rohdaten als JSON, passende MIB-Dateien am Gerät.
- **Chat**: Wird eine Unterhaltung erledigt, bekommt der Benutzer eine Rückmeldung. Text einstellbar und abschaltbar.

### Geändert
- **Inventar**: Ein Klick auf eine Zeile zeigt die Einzelheiten, zum Gerät geht es über den Namen. Ob sie in der Mitte oder rechts stehen, wählst du unter „Mein Konto“.
- **Tags** haben drei Stufen: „Nur hier“, „Hier und vererben“ und „Nur vererben“. Beim Eintragen mehrerer Tags bleibt die Wahl stehen.
- **RustDesk** kann den Zugriff von der Fernwartung übernehmen, nicht mehr umgekehrt. Was bisher galt, bleibt nach dem Update gleich.
- **Zuweisungen**: Bedingungen mit Kennungen wie der Kundennummer zeigen den Namen dazu. Kunden und Geräte lassen sich über den Namen suchen.
- **Letzter Benutzer** steht überall als „Gerät\Benutzer“ oder „Domäne\Benutzer“.
- **Versteckte Dateien** blendet ein Auge in jedem Dateibrowser und jeder Ordnerauswahl ein (Standard: aus).
- Knöpfe zum Entfernen und Löschen sind überall rot. Wer ein ganzes Laufwerk vom Schwachstellen-Scan ausnimmt, bekommt eine Warnung.
- Auf schmalen Bildschirmen wählst du den Bereich im Inventar aus einer Liste.

### Behoben
- Konnte ein Gerät einen Teil des Inventars nicht lesen, sah es so aus, als gäbe es nichts. Jetzt stehen dort die Geräte ohne Stand und der Grund.
- Nach dem Abschalten von „immer sichtbar“ blieb das Agent-Symbol neben der Uhr. Es geht jetzt an seinen vorherigen Platz zurück.
- Sicherungen aus derselben Millisekunde konnten in falscher Reihenfolge stehen.

### Bekannte Grenzen
- Noch nicht auf echten Geräten geprüft: alles Neue unter Windows und macOS, darunter Veeam, Exchange und die Serverrollen. Unter Linux ist es geprüft.
- Veeam Backup & Replication: Der Agent läuft als SYSTEM und braucht in Veeam die Rolle „Veeam Backup Administrator“. Ab Version 13 ist PowerShell 7 auf dem Server nötig.
- Beim Veeam Agent unter Windows braucht der Start die Kennung des Auftrags, wenn es mehrere gibt. Den Veeam Agent für Linux und Mac liest Bastion nicht aus.
- Standardprogramme gelten in einer Domäne oder mit Entra ID ab der nächsten Anmeldung, sonst nur für Benutzer, die sich zum ersten Mal anmelden.
- Das Ende der Unterstützung für macOS bleibt „Unbekannt“, Apple nennt kein Datum. Bei der Windows-11-Eignung prüft Bastion die Grafik nicht.

## [0.70.4] - 2026-12-24

Agent-Version: 0.78.0, Bastion Connect: 1.15.0. Beim ersten Start erweitert Bastion die Datenbank. Vormerken, mehr Inventar, Sitzungen, Flatpak und Snap, Tool-Updates und SNMP-Werte brauchen Agent 0.78.0. Für die Weltkarte braucht der Server ausgehend HTTPS zu `download.db-ip.com` und `download.geonames.org`.

### Neu
- **Vormerken bei Offline-Geräten**: Was du an einem ausgeschalteten Gerät änderst, merkt sich Bastion und führt es beim nächsten Verbinden aus.
  - Das gilt für Benutzer und Gruppen, Dienste, Autostart, Aufgaben, Firewall-Regeln, Software, Updates, Name, Zeitzone, Neustart und Nachrichten.
  - Am Gerät steht, was wartet und wer es beauftragt hat. Bis zur Ausführung lässt es sich zurücknehmen.
  - Aufträge verfallen nach 30 Tagen, ein Neustart nach 24 Stunden (Einstellungen → „Allgemein“).
- **Mehr Inventar**: Neuer Reiter „System“ mit Sicherheit (TPM, Secure Boot, Aktivierung), Netzwerk, offenen Ports, Freigaben, Druckern, Treibern, Zertifikaten sowie Fehlern und Warnungen. Dazu Einzelheiten zu VMs und Containern.
  - Alles bleibt gespeichert und ist auch offline zu sehen. „Live abfragen“ holt den Stand von jetzt.
  - Die Inventarisierung läuft zusätzlich nach dem Start, beim Herunterfahren und nach einer unterbrochenen Verbindung.
  - Der Agent schickt nur noch, was sich geändert hat. Wann alles neu übertragen wird, steht unter Einstellungen → „Überwachung“: von stündlich bis alle 30 Tage, auf Wunsch zu einer festen Uhrzeit.
- **Weltkarte**: zeigt, wo deine Geräte stehen. Der Ort kommt von Hand, aus der Adresse des Standorts oder ungefähr aus der öffentlichen IP. Bastion sucht ihn auf dem eigenen Server, keine IP geht an einen fremden Dienst. Straßen von OpenStreetMap lassen sich zuschalten (Standard: aus).
- **Topologie**: zeichnet vom Internet über Router und Netze bis zum Gerät, was Agents, Netzwerkgeräte und der Netzwerkscan melden. Mit Filtern, Vollbild und verschiebbaren Kästen.
- **Wer ist angemeldet?** Die Geräteliste zeigt in „Benutzer“ und „Sitzung“, ob jemand aktiv ist, gesperrt hat, getrennt oder abgemeldet ist, und seit wann. Dasselbe steht oben am Gerät und unter „Benutzer / Gruppen“.
- **Suche**: findet mehrere Wörter in beliebiger Reihenfolge, auch unvollständig, zum Beispiel „muster dc01“. Dazu Tags, eigene Felder, Notizen, Zuweisungen und Gerätekategorien. Kennwort-Felder durchsucht sie nie.
- **Flatpak und Snap**: suchen, installieren, aktualisieren und entfernen, auch Flatpaks einzelner Benutzer. Aus der Softwareliste lassen sich unter Linux auch APT- und RPM-Pakete entfernen.
- **SNMP-MIBs** (Einstellungen → „SNMP-MIBs“): MIB-Dateien der Hersteller hochladen, einzeln, mehrere oder als ZIP. Fehlt ein Modul, nennt Bastion es.
  - An Netzwerkgeräten liest „Alle Werte lesen“ alles aus, was das Gerät per SNMP meldet. Es steht als Baum oder Liste da, mit Namen, Suche und CSV-Export.
- **Tools im Hintergrundmodus aktualisieren**: automatisch nach 30 Tagen oder in einem anderen Abstand (Einstellungen → „Fernwartung“) und sofort mit „Tools aktualisieren“. Klappt es nicht, bleibt die vorhandene Fassung.
- **Schwachstellen-Scan zur festen Uhrzeit**: statt eines Zeitfensters, auf Wunsch wird ein verpasster Scan nachgeholt.
- **Sensoren** (Einstellungen → „Sensoren“): Seite für die spätere Überwachung, der Katalog ist noch leer.

### Geändert
- **Mehrere Einträge auf einmal löschen** geht jetzt in fast allen Listen.
- **Nicht gespeicherte Änderungen**: Alle Formulare merken sich angefangene Eingaben und bieten sie beim nächsten Öffnen wieder an. Kennwörter, Tokens und Schlüssel bleiben dabei außen vor.
- An Netzwerkgeräten stehen „Bearbeiten“, „Fernwartung einstellen“ und „Entfernen“ im Menü „…“.

### Behoben
- Angefangene Eingaben in Fenstern enthielten auch den Schlüssel von RustDesk. Geheime Felder merkt sich der Browser nicht mehr.
- In einigen Meldungen standen große Zahlen in englischer Schreibweise.

### Bekannte Grenzen
- Nicht vormerken lassen sich Herunterfahren, Fernwartung, Taskmanager, Dateien, Aufräumen, das Ein- und Ausschalten der ganzen Firewall, die Suche nach Updates und die Steuerung von VMs und Containern. Software lässt sich nur mit genauer Paketkennung vormerken.
- Aus der öffentlichen IP ergibt sich oft nur die nächste größere Stadt.
- Die Topologie kennt keine Anschlüsse an Switches. Netze ohne gemeldete Maske nimmt sie als /24 an und zeichnet sie gestrichelt.
- Der Mac liefert statt des Systemprotokolls nur Absturzberichte.
- Noch nicht auf echten Geräten geprüft: alles Neue unter Windows und macOS, dazu Snap mit dem echten Store. Unter Linux ist es geprüft.

## [0.70.3] - 2026-12-24

Agent-Version: 0.77.0, Bastion Connect: 1.14.0. Beim ersten Start erweitert Bastion die Datenbank. Verknüpfungen, Branding am Gerät, die Ordnerauswahl und „Server nach der Sitzung sperren“ brauchen Agent 0.77.0. Regeln für die Fernwartung und das automatische Abmelden ändern nach dem Update nichts, bis du sie einstellst.

### Neu
- **Branding** (Einstellungen → „Branding“): Name, Untertitel, Farbe und Logo deiner Firma.
  - Weboberfläche: oben links, im Browser-Tab, auf der Anmeldeseite und als installierte App. Bastion passt die Farbe für das helle und dunkle Design an, damit alles lesbar bleibt.
  - Agent: Titel, Untertitel und eigenes Symbol neben der Uhr, je eins für dunkle und helle Taskleisten. Logo und Farbe eines Kunden gehen vor.
  - Anmeldeseite: eigenes Hintergrundbild und einstellbare Deckkraft des Anmeldefensters.
  - Eine Vorschau zeigt alles vor dem Speichern. Was leer bleibt, zeigt weiter Bastion.
- **Regeln für die Fernwartung** (Einstellungen → „Fernwartung“): 17 Funktionen einzeln erlauben oder sperren, zum Beispiel Terminal, Dateibrowser, VPN und Router steuern. Getrennt für Workstations, Server und Netzwerkgeräte, global und je Kunde, Standort, Gerät und Zuweisung. Der Server setzt sie durch, auch für Administratoren.
  - Dazu abschaltbar: das Entschlacken des Bildschirms. Auf Wunsch sperrt Bastion Server nach der Sitzung und nennt dem Benutzer die Dauer.
- **Activity Feed** mit Farben, Schweregrad, IP-Adresse und Filtern. Ein Klick auf einen Eintrag zeigt alle Einzelheiten: wer, wann, wo, Dauer und was sich geändert hat, vorher und nachher.
  - Neuer Reiter „Zeiten“: wie lange Fernwartung, Terminal, Dateibrowser, VPN und die anderen Werkzeuge offen waren, mit Filtern, Summen und CSV-Export.
  - Am Gerät heißt der Reiter „Änderungen“ jetzt „Activity Feed“ und zeigt Aktionen und Änderungen in einer Liste.
- **Automatisch abmelden** (Einstellungen → „Anmeldung“): beim Schließen des Browsers, beim Sperren des PCs (Chrome und Edge) und nach einer Zeit ohne Eingabe, auch „Unbegrenzt“. Unter „Mein Konto“ kann jeder strenger sein.
- **Verknüpfungen zum Agent-Fenster** auf dem Desktop und im Startmenü (Einstellungen → „Agent-Oberfläche“, Standard: aus). Gelöschte legt der Agent wieder an.
- **Benutzer in lokale Gruppen aufnehmen**: mit Auswahl aus allen lokalen Benutzern des Geräts.
- **Ordner live auswählen**: „Durchsuchen“ zeigt beim Schwachstellen-Scan die Ordner eines Geräts, das gerade online ist.
- **Globale Ausnahmen**: mehrere markieren und zusammen entfernen.

### Geändert
- **Löschen fragt immer nach**, auch bei Bedingungen, Einträgen in Listen, Kacheln im Cockpit und Tags am Gerät.
- **Auswahlfelder** öffnen sich nur beim Klick auf das Feld selbst und schließen sich beim Klick daneben.
- Die Zeit bis zum automatischen Abmelden (Standard: 12 Stunden) zählt jetzt ab der letzten echten Eingabe. Eine offene Seite, die sich selbst aktualisiert, hält die Anmeldung nicht mehr. Eine offene Fernwartung hält sie weiter.

### Behoben
- Nach „Benutzerdefiniert“ ließ sich bei Zeitabständen kein fester Wert wie „Täglich“ mehr wählen.

### Bekannte Grenzen
- Was vorher und nachher galt, steht erst bei Einträgen ab dieser Version. Bei Notizen, Skripten und Zugangsdaten steht nur, dass sie geändert wurden.
- Eine neue Sperre beendet laufende Sitzungen nicht. Wer das Kennwort von RustDesk kennt, erreicht das Gerät weiter, und ein VPN ins Netz erreicht dort auch gesperrte Netzwerkgeräte.
- „Unbegrenzt“ gilt bis zum nächsten Neustart des Servers, danach müssen sich alle neu anmelden.
- Verknüpfungen, eigenes Symbol, das Sperren nach der Sitzung und das Abmelden beim Sperren des PCs sind noch nicht auf echten Geräten geprüft. Unter Linux verrät das System die Farbe der Leiste nicht, dort gilt das Symbol für dunkle Leisten.

## [0.70.2] - 2026-12-24

Agent-Version: 0.76.0, Bastion Connect: 1.13.0. Beim ersten Start erweitert Bastion die Datenbank. Vieles davon braucht Agent 0.76.0. Zuweisungen, eigene Felder und Einstellungen gelten nach dem Update weiter wie bisher. Die Schwachstellen-Daten von NVD und Microsoft lädt Bastion einmal neu, das dauert etwas.

### Neu
- **Zuweisungen mit Wenn, Dann und Sonst**:
  - Eine Zuweisung kann mehrere Regeln enthalten, jede mit eigenen Bedingungen und eigenem „Dann“: Agent-Updates, Agent-Oberfläche und Fernwartung. „Sonst“ gilt für Geräte, auf die keine Regel zutrifft. UND und ODER lassen sich mischen, UND gehört enger zusammen und ist umrahmt.
  - Ausnahmen für Geräte, Kunden, Standorte, Tags und andere Zuweisungen, mit Notiz. Sie gehen allen Regeln vor. Unter Einstellungen → „Zuweisungen“ gelten sie für alle Zuweisungen.
  - Neue Bedingungen: Gerät, Kunde, Standort und Zeitfenster. Regeln lassen sich ausschalten oder zeitlich begrenzen.
  - „Gerät prüfen“ zeigt, was auf ein Gerät zutrifft und warum. Eine Vorschau nennt vor dem Speichern, was sich ändert. Bastion warnt bei Widersprüchen und markiert Regeln, die nie greifen.
  - Änderungen lassen sich zuerst auf einzelnen Geräten testen und schrittweise ausrollen. Der Verlauf holt frühere Stände zurück. Dazu Vorlagen, Export und Import.
  - Zuweisungen haben Tags. Die Liste zeigt, wie viele Geräte betroffen sind, ein Klick nennt sie.
  - Geräte, Kunden und Standorte zeigen ihre Zuweisungen. Von dort aus kannst du sie auch ausnehmen.
- **Eigene Felder**:
  - Wo ein Feld steht, legst du mit Schaltern fest: Kunde, Standort, Server, Clients, Mac, Linux, Netzwerkgeräte. Jede Ebene hat ihren eigenen Wert. Mit „Vererben“ gilt ein Wert auch darunter, und du wählst, wer erbt.
  - „Nur bei“ beschränkt ein Feld auf einzelne Kunden, Standorte, Geräte, Tags oder Zuweisungen.
  - Neue Typen, zum Beispiel Auswahl mit Farben, Mehrfachauswahl, mehrzeiliger Text und Verknüpfung. Dazu Pflichtfelder, Verlauf je Wert, Reihenfolge per Ziehen, CSV-Import und ein Wert für mehrere Geräte auf einmal.
  - Ein Skript kann ein Feld am Gerät füllen. Es läuft mit der Inventarisierung, „Testen“ zeigt das Ergebnis vorab.
- **Tags vererben**: Je Tag ein Schalter bei Kunde und Standort. Am Gerät steht der Tag dann mit „vererbt von …“. Standorte haben jetzt eigene Tags, und Zuweisungen können ihre an alle betroffenen Geräte weitergeben.
- **Benutzer / Gruppen am Gerät**: Der Reiter zeigt jetzt auch alle lokalen Gruppen mit Mitgliedern. Im Inventar stehen sie für alle Geräte.
- **Verknüpfungen** zu Webseiten an Geräten, Netzwerkgeräten und Kunden.
- **Gerätename**: Der Name in Bastion lässt sich ändern und auf „Automatisch“ zurücksetzen. Der Computername bleibt, wie er ist.
- **Gerätekategorien** für Netzwerkgeräte: eigene anlegen, mit Symbol und Farbe (Einstellungen → „Netzwerk“). Die Ports für den Netzwerkscan stehen dort im eigenen Reiter.
- **Zeitzone für Zeitpläne** je Kunde, Standort und Gerät. „02:00 Uhr“ meint dann 2 Uhr nachts beim Kunden.
- **Verfügbarkeit**: für Arbeitsplätze abschaltbar, global und je Kunde, Standort und Gerät. Der angezeigte Zeitraum ist einstellbar.
- **Ausgenommene Dienste**: eine Liste mit Platzhaltern (Einstellungen → „Überwachung“). Sie wirkt erst mit der späteren Überwachung der Dienste.
- **Mehrere Geräte auf einmal**: neu starten, Nachricht senden, inventarisieren, auf Schwachstellen scannen und eigene Felder setzen.
- **Rechtsklickmenüs** bei zuletzt verwendeten Geräten und bei Zuweisungen. Zuletzt verwendete Geräte lassen sich anheften.
- **Agent-Symbol**: Der Rechtsklick zeigt die Bereiche und öffnet sie direkt. Unter Windows 11 (ab 22H2) und Server 2025 kann Bastion das Symbol dauerhaft neben der Uhr zeigen (Standard: aus).
- **RustDesk-Zugangsdaten** im Menü „…“: ID und Kennwort, verdeckt und zum Kopieren.
- **Speedtest** lässt sich abbrechen.

### Geändert
- **„Infrastruktur“ heißt jetzt „Inventar“**. Alte Adressen funktionieren weiter.
- **Schwachstellen**: Hängt eine Lücke an einem anderen Programm oder einer Hardware, prüft Bastion das. Fehlt die Voraussetzung, zählt die Lücke nicht. Ist es unklar, steht dort „Bedingt“ mit Grund, getrennt gezählt. Geräte ohne Schwachstellen fehlen in der Geräteliste.
- **BitLocker** steht bei allen Windows-Geräten im Menü, auch bei Windows Home. Geht es nicht, nennt Bastion den Grund.
- **Fenster schließen** mit einem Klick daneben. Angefangene Eingaben bleiben als Entwurf erhalten, Kennwörter nicht.
- **Rollen & Features** als Baum: Übergeordnetes oben, Untergeordnetes eingerückt.
- **Ziehen und Ablegen** zeigt überall, was du bewegst und wohin es kommt.
- **Zeitleiste der Verfügbarkeit**: größere Knöpfe, Hervorhebung beim Überfahren. Das Mausrad scrollt an der Zoomgrenze nicht mehr die Seite.
- **Agent-Fenster** öffnet immer mit „Ihr Gerät“.
- **Chat**: Auch im kleinen Chat-Fenster lässt sich eine Unterhaltung als erledigt markieren.
- **Seriennummer** genau so, wie das BIOS sie meldet, auch bei selbst gebauten PCs.
- **Speedtest-Fenster** breiter, der Verlauf passt ohne Scrollen hinein.

### Behoben
- Das Schild „Antwort im Chat“ in „Nachrichten an Benutzer“ war zu groß.
- Farbigen Schildern wie „Hauptsitz“ fehlte der Rand.

### Bekannte Grenzen
- Voraussetzungen von Lücken in den Microsoft 365 Apps wertet Bastion nicht aus.
- „Immer neben der Uhr“ und BitLocker unter Windows Home sind noch nicht auf echten Geräten geprüft.

## [0.70.1] - 2026-12-24

Agent-Version: 0.75.0, Bastion Connect: 1.12.0. Beim ersten Start erweitert Bastion die Datenbank. Vieles davon braucht Agent 0.75.0. Regeln für lokale Gruppen sind nach dem Update ausgeschaltet.

### Neu
- **Chat**: Beide Seiten sehen, wenn die andere gerade schreibt, und können Bilder und Dateien schicken, auch per Einfügen und Ziehen. Größe und ob Benutzer Dateien schicken dürfen, ist einstellbar.
  - Der Chat hat einen eigenen Eintrag in der Seitenleiste. Das Symbol oben klappt ein kleines Chat-Fenster auf und wieder zu, die Seite dahinter bleibt, wo sie war.
- **Nachricht an Benutzer** im Aussehen von Bastion Connect, mit Auswahl der Empfänger auf Terminalservern. Du siehst, wer sie gesehen und mit OK bestätigt hat. Eine Antwort kommt als Chat bei dir an.
- **Admin-Kennwörter**:
  - Der Name des eigenen Kontos ist wählbar. Ein schon angelegtes Konto benennt Bastion um, außer auf dem Mac.
  - „Sofort“ wechselt das Kennwort, sobald das Fenster mit dem Kennwort zu ist.
  - Wer ein Kennwort ansieht, nennt einen Grund, der im Activity Feed steht (abschaltbar).
  - Das Konto lässt sich bei der Windows-Anmeldung ausblenden und nur bei Bedarf einschalten. Erreicht das Gerät den Server länger nicht, schaltet der Agent das Konto selbst frei (Standard: nach 15 Minuten).
- **Lokale Gruppen** (Infrastruktur und Gerät → „Benutzer“): festlegen, wer auf Windows-Geräten Administrator oder Benutzer sein darf. Bastion meldet Abweichungen oder gleicht sie an. Vor dem Speichern siehst du, was sich auf welchem Gerät ändert. Den letzten nutzbaren Administrator entfernt Bastion nie. Das neue Recht „Lokale Gruppen festlegen“ ist nach dem Update nur im Vollzugriff enthalten.
- **Schwachstellen**:
  - Der Scan zeigt den Fortschritt in Prozent.
  - Wie oft und in welchem Zeitfenster Bastion scannt, ist ab stündlich einstellbar, für alle oder je Kunde, Standort, Zuweisung und Gerät.
  - Ordner lassen sich ignorieren, auch mit Platzhaltern wie `C:\Users\*\Downloads`. Funde daraus stehen mit Grund unter „Ausgeblendet“.
  - Am Gerät gibt es Suche und Filter nach Schweregrad, Update und Art.
- **Updates, „Weitere Quellen“**: Kästchen zum Auswählen und „Alle installieren“ auf allen Systemen, die Ausgabe erscheint sofort. Ein geöffnetes Programm kann Bastion beenden, aktualisieren und wieder starten.
- **Geräteliste**: neue Spalte „Updates“ mit Filter, zum Beispiel „mindestens 1“.
- **Spalten in allen Tabellen**: Das Symbol rechts im Tabellenkopf öffnet „Spalten anpassen“. Dort blendest du Spalten ein und aus und änderst die Reihenfolge, durch Ziehen oder mit den Pfeilen. Die Breite ziehst du am Rand der Spalte, ein Doppelklick passt sie dem Inhalt an. Bastion merkt sich alles je Benutzer. Kleine Tabellen in Fenstern sind ausgenommen.
- **Installations-Tokens**: „Token anlegen“ legt jetzt nur ein Token an, mit Kunde, Standort, System (auch „Alle“), Gültigkeit, höchster Zahl an Verwendungen und Notiz. Die Liste zeigt, wann und von wem ein Token erstellt wurde.
- **Verfügbarkeit**: Die Zeitleisten lassen sich mit dem Mausrad zoomen und durch Ziehen verschieben. Ein Klick auf einen Ausfall zeigt die Stelle in der Zeitleiste.
- **Hardware-Übersicht**: Betriebssystem, Funktionsupdate und Build in eigenen Spalten. Prozessor und Grafikkarte stehen kurz da, der volle Name erscheint beim Überfahren. Die Seriennummer lässt sich kopieren, und die Gerätespalte bleibt beim Blättern zur Seite stehen.
- **„Benutzerdefiniert“** bei Wartungsdauer, Aufbewahrung, Admin-Kennwörtern, Inventar, Neustart, Nachrichten und CVE-Abruf.

### Geändert
- **Agent installieren**: Die Skripte prüfen vorab Rechte, System, Server und Token und nennen den Grund, wenn etwas nicht geht. Bei einem Fehler läuft der alte Agent weiter. Ein zweiter Aufruf ändert nichts, deshalb geht die Installation auch per Gruppenrichtlinie.
- **Hintergrundmodus flüssiger**: Bisher holte der Agent alle Fenster nacheinander, höchstens zwölfmal in der Sekunde. Jetzt zeichnet jedes Fenster für sich, und das vordere hat Vorrang. Unten steht, wie viele Bilder gerade ankommen.
- **Chat-Nachrichten kommen sofort an**, bisher dauerte es bis zu ein paar Sekunden. Ein Klick auf die Meldung öffnet das normale Agent-Fenster mit allen Bereichen.
- **Automatische Antwort im Chat** kommt auch in einer offenen Unterhaltung, wenn länger kein Techniker geschrieben hat (Standard: 30 Minuten).
- **Zeilen aufklappen**: In Listen genügt ein Klick irgendwo auf die Zeile.
- **Cockpit**: Die Leiste „Updates ausstehend“ ist weg, „Software-Updates ausstehend“ bleibt. Das Logo oben links öffnet das Cockpit.

### Behoben
- Beim Scrollen im Chat-Fenster scrollte die Seite dahinter mit.
- Nach dem Anmelden führte „Zurück“ wieder auf die Anmeldeseite.
- Schwachstellen: Die Updater von Edge und Chrome galten als veralteter Browser, WebView2 stand doppelt da, und dieselbe CVE zählte mehrfach.
- Ein Filter auf einer ausgeblendeten Spalte war nicht zu erkennen. Der Hinweis über der Tabelle nennt sie jetzt.
- „Alle auswählen“ bei den Updates markierte nicht immer alle sichtbaren Einträge.
- Die virtuelle Grafikkarte von QEMU stand nur als Nummer da.
- Einen Hinweis der Code-Prüfung (CodeQL) nachgebessert.

### Bekannte Grenzen
- Lokale Gruppen verwaltet Bastion nur unter Windows, nicht auf Domänencontrollern.
- Fehlt Bastion Connect am Gerät, zeigt das Betriebssystem die Nachricht. Ob sie jemand bestätigt hat, sieht Bastion dann nicht.

## [0.70.0] - 2026-12-23

Agent-Version: 0.74.0, Bastion Connect: 1.11.0. Beim ersten Start erweitert Bastion die Datenbank. Hintergrundmodus, Admin-Kennwörter und Chat brauchen Agent 0.74.0. Admin-Kennwörter und Chat sind nach dem Update ausgeschaltet.

### Neu
- **Hintergrundmodus für Windows** (Gerät → „Werkzeuge“): eine eigene, verborgene Arbeitsfläche, auf der du arbeitest, ohne den Benutzer zu stören. Alles läuft als SYSTEM.
  - Unten steht eine Leiste mit den offenen Fenstern. Programme und eigene Dateien lassen sich direkt starten.
  - Dazu 298 Werkzeuge von Sysinternals und NirSoft. Das Gerät lädt sie direkt vom Hersteller, vor jedem Start prüft der Agent Signatur oder Prüfsumme. Programme, die Kennwörter oder Zugangsdaten auslesen, sind nicht dabei.
  - Liefert das Gerät kein Bild, steht der Grund da, mit „Neu starten“, „Normale Fernwartung“ und „Agent-Log“.
  - Reißt die Verbindung ab, bleiben die Fenster 10 Minuten offen. Jeder Start steht im Activity Feed.
- **Admin-Kennwörter**: Bastion setzt auf jedem Gerät ein eigenes, langes Kennwort für ein lokales Admin-Konto und wechselt es regelmäßig, auf Wunsch auch nach dem Ansehen.
  - Einstellbar überall, je Kunde, Standort, Zuweisung und Gerät. Übersicht und Archiv stehen unter Infrastruktur.
  - Domänencontroller und Geräte mit Windows LAPS bleiben ausgenommen.
  - **Wichtig:** Der Schlüssel liegt als Datei `keys/admin-passwords.key` im Datenordner des Servers (Volume `server-data`), nicht in der Datenbank. Ohne diese Datei lassen sich die Kennwörter nicht mehr lesen. Sichere sie getrennt von der Datenbank.
- **Chat mit Benutzern**: Du schreibst vom Gerät oder auf der Seite „Chat“, der Benutzer bekommt eine Meldung neben der Uhr und antwortet im Agent-Fenster. Das geht auch, wenn das Agent-Fenster ausgeschaltet ist.
  - Jeder Benutzer sieht nur seine eigene Unterhaltung. Auf dem Sperrbildschirm steht nur, dass es eine Nachricht gibt.
  - Einstellbar sind unter anderem, ob Benutzer selbst schreiben dürfen, der Name deiner Firma, eine automatische Antwort und die Aufbewahrung.
- **Suche (Strg+K)** findet jetzt auch Ansprechpartner mit Telefon und E-Mail, einzelne Einstellungen mit ihrem Stand, Rechte und CVE-Nummern mit den betroffenen Geräten.
- **Schwachstellen-Scan abbrechen**: für ein Gerät oder für alle. Wie viele Scans gleichzeitig laufen, ist einstellbar (Standard: 10).
- **Rechte**: Die neuen Rechte für Hintergrundmodus, Admin-Kennwörter und Chat sind nach dem Update nur im Vollzugriff enthalten.

### Geändert
- **Schwachstellen-Scan durchsucht alle festen Laufwerke**, auch den Windows-Ordner. Er dauert dadurch länger als bisher.
- **Schwachstellen-Ansicht**: Die Leiste rechts ist breiter und lässt sich ziehen. Sie zeigt das fehlende Update (KB), die Seite des Herstellers, zusammengehörende CVEs und einen ausführlicheren Nachweis. Beim Kunden gibt es die Schweregrade als Ring, und Geräte lassen sich aufklappen.
- **Agent-Log**: zeigt Ergebnis und Dauer jedes Auftrags, springt zu einem Datum und blättert durch den ganzen Zeitraum. „Ausführliches Log“ schreibt 24 Stunden lang alles mit. Kennwörter, Skripte und Chat-Nachrichten stehen nie darin.
- **Weniger Arbeitsspeicher**: Der Agent braucht im Leerlauf deutlich weniger und gibt nach Inventar, Scan und Fernwartung wieder frei, was er nicht mehr braucht. Gemessen unter Linux: 34 statt 138 MB, nach einem Scan 44 statt 268 MB. Auf der Platte belegt er dafür rund 50 MB mehr, der Download bleibt gleich groß.

### Behoben
- **Schwachstellen-Scan blieb bei „Scan startet gleich …“ stehen**, wenn ein Programm unsichtbare Zeichen in seinem Namen hatte. Danach startete auch auf anderen Geräten kein Scan mehr. Solche Zeichen entfernt Bastion jetzt überall, beim Auslesen am Gerät und vor dem Speichern.

### Bekannte Grenzen
- Hintergrundmodus: Moderne Apps wie die Windows-Einstellungen können dort schwarz bleiben. Virenscanner melden einige Werkzeuge von NirSoft.
- Auf dem Mac entsperrt das Admin-Konto von Bastion keine FileVault-Festplatte beim Start.

## [0.69.0] - 2026-12-23

Agent-Version: 0.73.0, Bastion Connect: 1.10.0 (unverändert). Beim ersten Start erweitert Bastion die Datenbank. Danach lädt der Server einmalig rund 1 GB an CVE-Daten, das dauert einige Minuten. Die Datenbank wächst dabei um etwa 700 MB, in dieser Zeit braucht der Server rund 1 GB Arbeitsspeicher.

### Neu
- **Schwachstellen** (Menüpunkt „Sicherheit“, dazu ein Reiter an jedem Gerät und Kunden): zeigt bekannte Sicherheitslücken in Windows, macOS, Linux-Paketen und Programmen, mit Schweregrad, behobener Version und Hinweis, ob die Lücke schon ausgenutzt wird. Ein Klick auf die CVE öffnet die Seite bei der NVD.
  - Der Server lädt die öffentlichen Listen von CVE.org, NVD, CISA, Microsoft, Debian, Ubuntu, Red Hat, AlmaLinux, Rocky Linux und openSUSE und vergleicht selbst. Angaben über deine Geräte gehen nicht nach außen.
- **Zweite Prüfung am Gerät**: Zu jedem Treffer sieht der Agent nach, ob das Programm wirklich da ist und in welcher Version. Der Nachweis zeigt beide Prüfungen mit Fundstelle, zum Beispiel dem Schlüssel in der Registrierung oder dem Dateipfad.
- **Programme ohne Installation und alte Setup-Dateien**: Der Scan findet auch Programme, die nur als Datei auf dem Gerät liegen, etwa unter „Downloads“. Abschaltbar in den Einstellungen.
- **Scannen**: einmal am Tag von selbst und von Hand für ein Gerät, einen Standort, einen Kunden oder eine Zuweisung. Geräte, die offline sind, kommen beim nächsten Verbinden dran.
- **Beheben**: „Größte Hebel“ zeigt, welches Update die meisten Lücken schließt. „Überall beheben“ startet es nach einer Rückfrage mit Geräteliste auf allen betroffenen Geräten. Den Knopf gibt es nur, wenn Bastion ein passendes Update kennt.
- **Ignorieren und Fehlalarm**: für ein Gerät, einen Standort, einen Kunden oder überall, mit Begründung und jederzeit rücknehmbar.
- **Verlauf** am Gerät: welche Lücken es einmal hatte, wann sie gefunden und wann und wodurch sie behoben wurden.
- **Daten & Aufbewahrung** (Einstellungen): wie lange Bastion die Verläufe aufhebt, je Bereich. Voreingestellt sind die bisherigen Fristen. Bevor beim Kürzen etwas gelöscht wird, fragt Bastion nach. BitLocker-Schlüssel werden nie automatisch gelöscht.
  - Dort steht auch, wie groß die Datenbank und die Volumes von Server und Datenbank sind.
  - CVE-Daten lassen sich von Hand aktualisieren, der Abstand ist einstellbar von stündlich bis „nur von Hand“ (Standard: alle 6 Stunden).
- **Rechte**: „Schwachstellen ansehen“ und „Schwachstellen scannen und ausblenden“ sind nach dem Update nur im Vollzugriff enthalten.

### Bekannte Grenzen
- Office in der Abo-Fassung (Microsoft 365) lässt sich nicht abgleichen, die Fassungen LTSC 2021 und 2024 schon.
- Lücken, für die eine Linux-Distribution noch keine Korrektur hat, zählen erst mit dem Schalter „Auch ohne Korrektur der Distribution“.
- Programme, die nur am Namen erkannt werden, sind im Nachweis so gekennzeichnet.

## [0.68.8] - 2026-12-23

Agent-Version: 0.72.0, Bastion Connect: 1.10.0 (unverändert). Beim ersten Start erweitert Bastion die Datenbank. Danach müssen sich alle Benutzer neu anmelden.

### Neu
- **Menü „Werkzeuge“** am Gerät (bisher „Shell starten“): enthält jetzt auch Autostart und Aufgaben, Netzwerkscan und Speedtest. Den Reiter „Autostart“ gibt es nicht mehr.
- **Autostart und Aufgaben**: Einträge lassen sich löschen, geplante Aufgaben anlegen und bearbeiten. Dafür gibt es ein eigenes Recht, das nach dem Update nur im Vollzugriff enthalten ist.
- **Filter in jeder Tabelle**: Der Trichter im Spaltenkopf zeigt alle Werte mit Anzahl, mehrere lassen sich ankreuzen. Die Auswahl steht in der Adresse und übersteht das Neuladen.
- **BitLocker-Archiv** (Infrastruktur → „BitLocker“): Schlüssel entfernter Geräte bleiben erhalten, bis du sie von Hand löschst. Ändert sich ein Schlüssel, bleibt der alte unter „Frühere Schlüssel“ stehen.
- **Mit Passkey anmelden**: direkt auf der Anmeldeseite, ohne Benutzername und Passwort.
- **Neustart ausstehend**: Unter Einstellungen → „Überwachung“ wählst du, welche Gründe zählen. In den Tabellen ist der Hinweis jetzt farbig.
- **Inventarisierung**: Abstand einstellbar von 15 Minuten bis einmal am Tag.
- **Agent neu starten** (Menü „…“): startet nur den Agent-Dienst, nicht das Gerät.
- **Skripte zum Deinstallieren** für Windows, Linux und Mac: unter „Agent installieren“ → „Deinstallieren“ und an den Agent-Releases auf GitHub.

### Geändert
- **Speedtest**: misst jetzt standardmäßig über die öffentlichen Server von M-Lab, also die Internetverbindung des Geräts und nicht den Anschluss deines Bastion-Servers. Zur Wahl stehen „Mehrfach“ und „Einzeln“. Er braucht Agent 0.72.0.
  - M-Lab veröffentlicht jede Messung mit der öffentlichen IP-Adresse des Geräts. Das steht vor dem Start im Dialog.
- **Agent-Log**: bleibt 30 Tage (höchstens 50 MB) und übersteht Neustarts. Es ist ausführlicher und lässt sich durchsuchen und nach Stufe filtern.
- **Deinstallieren** entfernt den Agent auf jedem Weg restlos, auch die alten Zugangsdaten. Nach einer Neuinstallation wird das Gerät deshalb nicht mehr von allein wiedererkannt, Bastion schlägt den alten Eintrag aber weiter zum Übernehmen vor.
- **RustDesk**: Der Knopf bleibt auch bei Geräten aktiv, die offline sind.
- **BitLocker** steht im Menü „…“ nur noch, wo es möglich ist.
- **Anmeldung**: Nach einem Neustart oder Update des Servers müssen sich alle Benutzer neu anmelden.

### Behoben
- **Agent-Update blieb hängen**: Riss beim Herunterladen die Verbindung ab, etwa im Ruhezustand, nahm der Agent bis zum Neustart kein Update mehr an. Jetzt bricht er nach 60 Sekunden ohne Daten ab und versucht es neu. Hängende ältere Agents startet der Server selbst neu, sonst steht ein Hinweis unter „Agent-Status“.

## [0.68.7] - 2026-12-23

Agent-Version: 0.71.0, Bastion Connect: 1.10.0 (unverändert). Beim ersten Start legt Bastion zwei neue Tabellen an.

### Neu
- **Autostart und geplante Aufgaben** (neuer Reiter „Autostart“): zeigt, was mit dem System, bei der Anmeldung oder nach Zeitplan startet, mit Befehl, Benutzer, nächstem und letztem Lauf und Ergebnis.
  - Einträge lassen sich ein- und ausschalten, Aufgaben von Hand starten. Vor dem Ausschalten von Einträgen des Betriebssystems fragt Bastion nach.
  - Windows: Registrierung, Autostart-Ordner und Aufgabenplanung. Linux: systemd-Timer, cron und der Autostart der Oberfläche. Mac: LaunchAgents und LaunchDaemons.
- **Änderungsverlauf** (neuer Reiter „Änderungen“): hält ein Jahr lang fest, was sich an Software, Hardware, Benutzern, IP-Adressen und Betriebssystem geändert hat, mit Wert vorher und nachher. Er füllt sich ab dem Update.
- **Speedtest** (Menü „…“ am Gerät): misst Herunterladen, Hochladen und Antwortzeit, wahlweise bis zum eigenen Bastion-Server oder ins Internet über M-Lab. Er startet nur per Klick, nennt vorher den Datenverbrauch und zeigt frühere Ergebnisse.
  - M-Lab veröffentlicht jede Messung mit der öffentlichen IP-Adresse des Geräts. Das steht auch im Dialog, voreingestellt ist der eigene Server.
- **Rechte**: „Autostart und Aufgaben ansehen“, „Autostart und Aufgaben ändern“ und „Speedtest“ sind nach dem Update nur im Vollzugriff enthalten.

### Geändert
- **Erweiterungen** bleiben nach einem Update der Erweiterung eingeschaltet. Bestätigen musst du nur noch beim ersten Einschalten. Haben sich die Hinweise geändert, zeigt Bastion sie an, schaltet aber nichts ab.
- **Geräteseite**: Passen nicht alle Reiter nebeneinander, stehen sie in mehreren Zeilen statt am Rand zu verschwinden.

## [0.68.6] - 2026-12-23

Agent-Version: 0.70.0, Bastion Connect: 1.10.0. Beim ersten Start legt Bastion zwei neue Tabellen an.

### Neu
- **Chocolatey mit eigener Paketquelle** (Einstellungen → „Paketquellen“): Trag einen eigenen NuGet-Feed ein (zum Beispiel Nexus oder ProGet) oder einen Ordner im Netz, dann installiert und aktualisiert Bastion Programme darüber. Ohne Quelle bleibt Chocolatey aus.
  - Mehrere Quellen mit Reihenfolge, Benutzer und Kennwort, für alle Geräte oder nur für die aus einer Zuweisung. „Testen“ prüft die Quelle von einem Gerät aus.
  - Bastion nutzt nur die Quellen aus dieser Liste und lässt von Hand eingetragene unberührt. Das öffentliche Verzeichnis von Chocolatey lässt sich wegen der Nutzungsbedingungen nicht eintragen.
  - Chocolatey selbst kommt aus der eigenen Quelle, auf Wunsch gleich auf allen Geräten, und hält sich von dort aktuell.
  - Das Kennwort liegt verschlüsselt in der Datenbank und steht weder im Protokoll noch im Activity Feed.
- **Programme übernehmen** (Automation → „Übernahme“): eine Liste aller Programme auf allen Geräten, für die es in deiner Quelle ein Paket gibt.
  - Übernehmen geht für einzelne Geräte oder für alle Kunden auf einmal, immer erst nach einer Rückfrage. Was offline ist, holt es nach, Wartendes lässt sich abbrechen.
  - Passt ein Paket nur vielleicht, bestätigst du es einmal. Bastion merkt sich das für alle Geräte.
  - Was Winget schon aktuell hält, ist ausgeblendet und lässt sich dazuschalten.
- **Erweiterungen aus mehreren GitHub-Repositorys**: Jedes hat einen eigenen Token und zeigt, wann Bastion zuletzt nachgesehen hat und was schiefging. Die bisherige Adresse bleibt erhalten.
- **Agent-Fenster, Reihenfolge der Bereiche**: Unter „Agent-Oberfläche“ ziehst du die Bereiche in die gewünschte Reihenfolge, global und in jeder eigenen Regel.
- **Dateisuche im Agent-Fenster**: Ein Klick auf eine Spalte sortiert nach Name, Ordner, Größe oder Änderungsdatum, das Fenster merkt sich die Wahl. Pfad, Name und Ordner lassen sich kopieren.

### Behoben
- **Eingabefelder im Agent-Fenster**: Markieren, Kopieren, Ausschneiden, Einfügen und Rückgängig gehen jetzt, mit Tastatur, Maus und Rechtsklick. Auf dem Mac mit der Command-Taste.

## [0.68.5] - 2026-12-23

Agent-Version: 0.69.0, Bastion Connect: 1.9.0 (unverändert)

### Neu
- **Erweiterungen** (Einstellungen → „Erweiterungen“): Eine signierte Datei fügt Bastion eine weitere Paketquelle für Windows hinzu. Server und Agent prüfen beide die Signatur, fremde oder veränderte Dateien lehnen sie ab. Erweiterungen bleiben bei einem Update von Bastion erhalten und lassen sich jederzeit ausschalten oder entfernen.
- **Erweiterungen von GitHub**: Mit der Adresse eines Repositorys sucht Bastion dort nach neuen Fassungen, auch in einem privaten mit Lese-Token. Eingespielt wird erst nach einem Klick. Der Token wird verschlüsselt gespeichert und nicht mehr angezeigt.

### Entfernt
- **Chocolatey** ist wegen der Nutzungsbedingungen nicht mehr Teil von Bastion. Bereits installierte Programme bleiben auf den Geräten.

## [0.68.4] - 2026-12-23

Agent-Version: 0.68.0, Bastion Connect: 1.9.0 (unverändert)

### Neu
- **Proxmox und Docker**: Ein Klick auf die Zeile öffnet die Einzelheiten.
  - Proxmox (VMs und LXC): System, Prozessor, Arbeitsspeicher, Netzwerk mit IP-Adressen und VLAN, Festplatten mit belegtem Platz, daneben der Reiter „Snapshots“. Betriebssystem, Rechnername und IP-Adressen einer VM kommen vom QEMU-Gast-Agent.
  - Docker: Image, Laufzeit, Neustartregel, Auslastung und Grenzen, Netzwerke, Ports und Volumes. Von Umgebungsvariablen erscheinen nur die Namen, die Werte verlassen das Gerät nicht.
- **Registrierungs-Editor je Benutzer**: Unter `HKEY_CURRENT_USER` wählst du aus, wessen Einträge du siehst und änderst. Vorausgewählt ist der angemeldete Benutzer. Auch nicht angemeldete Benutzer lassen sich öffnen, ihre Einträge lädt der Agent nur für den einzelnen Zugriff. Unter `HKEY_USERS` steht der Name neben der SID, das Protokoll nennt den Benutzer.

### Behoben
- **Hyper-V**: Im Dialog einer VM waren die Reiter „Übersicht“ und „Prüfpunkte“ auf kleineren Bildschirmen zusammengedrückt und lange Angaben unter „System“ abgeschnitten. „Prüfpunkte“ zeigt jetzt auch die Anzahl.
- **Registrierungs-Editor**: `HKEY_CURRENT_USER` zeigte die Einträge von SYSTEM, ohne darauf hinzuweisen. Bei älteren Agents steht das jetzt dabei.

## [0.68.3] - 2026-12-23

Agent-Version: 0.67.1, Bastion Connect: 1.9.0 (unverändert)

### Neu
- **Fehlgeschlagene Updates**: Im Reiter „Updates“ gibt es nach „Verlauf“ die Ansicht „Fehlgeschlagen“ mit Quelle, Zeitpunkt und Grund. Steht das Update noch an, lässt es sich dort erneut versuchen. Hat es später geklappt, verschwindet der Eintrag.

### Geändert
- **RustDesk**: „Installieren“, „Konfigurieren“ und „Deinstallieren“ stehen im Menü des Geräts immer in dieser Reihenfolge und hängen nicht mehr voneinander ab. Den Zugriff legst du auch vor der Installation fest.
- „Aus“ in der Konfiguration am Gerät sperrt nur noch die Verbindung über Bastion, RustDesk bleibt installiert. Global oder beim Kunden ausgeschaltet wird es wie bisher entfernt.

### Behoben
- **Office** ließ sich nicht aktualisieren, wenn auf dem Gerät sonst nichts offen war. Es kam nur die Meldung „Es sind keine Updates verfügbar“. Dafür braucht das Gerät den neuen Agent.
- **Mac**: Der Reiter „Updates“ fehlte. Er ist jetzt immer da, auch vor der ersten Suche und ohne Homebrew. Scheitert die Suche in einer Quelle, erscheinen die übrigen trotzdem.
- **Mac**: Apps ohne Homebrew standen im Reiter „Software“ auf „Nicht vergleichbar“, obwohl Bastion ihre neueste Version kennt. Jetzt steht dort „Aktuell“ oder die neue Version. Das gilt auch für Microsoft Edge.

## [0.68.2] - 2026-12-23

Agent-Version: 0.67.0, Bastion Connect: 1.9.0

### Neu
- **Bastion Connect per Skript installieren**: Der Dialog zeigt wie beim Agent einen Befehl für Windows, Linux und Mac. Oben steht die aktuelle Version neben der auf deinem PC installierten.
- **Microsoft 365 und Office**: Der Agent meldet Version und Update-Kanal, der Server kennt die neueste Version je Kanal. Veraltetes Office steht im Reiter „Updates“, zählt bei „Software-Updates“ mit und lässt sich im Hintergrund aktualisieren, ohne offene Programme zu schließen. Als aktualisiert gilt es erst, wenn die Version danach wirklich neuer ist.
- **Ende der Unterstützung**: Ein Hinweis am Gerät und eine Spalte in der Geräteliste zeigen, wie lange Windows, Windows Server, Debian, Ubuntu und Proxmox VE noch Updates bekommen und ob es eine neue Hauptversion gibt.
- **Ansicht „Weitere Quellen“** im Reiter „Updates“. Nichts davon läuft über „Alle installieren“, jede Zeile hat ihren eigenen Knopf.
  - **Windows**: Updates für andere Microsoft-Produkte einschalten, Apps aus dem Microsoft Store anstoßen, BIOS und Treiber von Dell, HP und Lenovo suchen und einspielen. Ein BIOS-Update geht nur am Netzteil, BitLocker hält Bastion dafür bis zum nächsten Neustart an. Bastion startet nie selbst neu.
  - **Mac**: Updates von macOS selbst (mit Neustart nur als Anzeige), Apps ohne Homebrew mit neuerer Version samt Übernahme in Homebrew, Apps mit eigenem Updater.
  - **Linux**: neuere Images für laufende Docker-Container, Dienste, die nach einem Update noch mit alten Dateien laufen, und Firmware über fwupd. Bei den Diensten gibt es einen Knopf zum Neustarten, der Rest ist nur Anzeige.
- **Snap, Flatpak und Microsoft AutoUpdate** (Word, Excel, Teams und weitere auf dem Mac) stehen bei den übrigen Software-Updates und lassen sich dort einspielen.

### Geändert
- **Lange Listen** enden auf allen Seiten am unteren Rand des Fensters. Es scrollt nur noch die Liste und nicht zusätzlich die Seite. Ist das Fenster dafür zu niedrig, scrollt nur die Seite.
- Im Reiter „Updates“ wechselst du zwischen „Verfügbar“, „Weitere Quellen“ und „Verlauf“, statt an der ersten Liste vorbeizuscrollen.
- „RustDesk deinstallieren“ ist im Menü rot wie „Gerät entfernen“.

## [0.68.1] - 2026-12-23

Agent-Version: 0.66.0 (unverändert), Bastion Connect: 1.8.0 (unverändert)

### Behoben
- **Firewall**: Mit vielen Regeln ließ sich die Seite neben der Liste weit über ihr Ende hinaus scrollen, Seitenleiste und Liste hörten dann mitten im Bild auf.

## [0.68.0] - 2026-12-23

Agent-Version: 0.66.0, Bastion Connect: 1.8.0

### Neu
- **Laufwerke im Dateibrowser**: Er beginnt jetzt mit einer Übersicht aller Laufwerke als Karten, mit Belegung, freiem Platz und Dateisystem. „Laufwerke“ oben links führt immer dorthin zurück.
- **Speicheranalyse** in jedem Ordner und auf jeder Laufwerkskarte. Der Agent zählt einmal, danach geht es ohne Warten in die Unterordner. Während er zählt, siehst du den Fortschritt und kannst abbrechen. Das frühere Limit von 2 Minuten gibt es nicht mehr.
- **Dateisuche** über alle Laufwerke oder nur im aktuellen Ordner, mit Filtern für Größe, Datum und Dateityp, zum Beispiel alle Videos über 1 GB. Treffer erscheinen laufend. Auf Windows-Laufwerken mit NTFS liest der Agent das Dateiverzeichnis direkt, das ist deutlich schneller.
- **Aus Analyse und Suche heraus** löschen, herunterladen und den Ordner öffnen.
- **Aufräumen**: Zeigt, wie viel Platz temporäre Dateien, Papierkorb und Reste von Updates belegen, und löscht nach einer Rückfrage, was du auswählst. Temporäre Dateien erst, wenn sie älter als 7 Tage sind. Dafür braucht es das Recht „Dateien bearbeiten“.
- **Reiter „Firewall“** am Gerät: Unter Windows siehst und schaltest du die Firewall für Domäne, Privat und Öffentlich und kannst eingehende und ausgehende Regeln ansehen, anlegen, ändern, schalten und löschen. Unter Linux geht das mit ufw und firewalld, auf dem Mac mit der Firewall des Systems, jeweils soweit das System es zulässt. Ohne bekannte Firewall fehlt der Reiter.
- **Firewall offline und live**: Jede Inventarisierung speichert den Stand, er bleibt sichtbar, wenn das Gerät offline ist. „Live abfragen“ holt ihn sofort.
- **Schutz vor dem Aussperren**: Nach jeder Änderung an der Firewall prüft der Agent, ob er den Server noch erreicht, und nimmt sie sonst zurück. Was eine Gruppenrichtlinie oder die Geräteverwaltung vorgibt, ist gekennzeichnet und gesperrt.
- **Rechte „Firewall ansehen“ und „Firewall ändern“**: Nach dem Update hat sie nur der Vollzugriff. Jede Änderung steht im Activity Feed.
- **Dateisuche im Agent-Fenster**: Benutzer finden Dateien nach dem Namen und öffnen den Ordner dazu. Die Suche läuft mit ihren eigenen Rechten, Dateien aus Ordnern anderer Benutzer tauchen nicht auf. Der Bereich ist in bestehenden Regeln aus und lässt sich unter Einstellungen → „Agent-Oberfläche“ einschalten.
- **Automatischer Test mit alten Agents**: Vor jedem neuen Image prüft GitHub, ob sich veröffentlichte Agents ab 0.57.0 am neuen Server anmelden und selbst aktualisieren.

### Geändert
- Software-Updates zählen Programme nicht mehr mit, die winget zwar anzeigt, aber nicht einspielen kann. Sie stehen im Dialog „Software installieren“ unter „Nicht über Winget“ mit dem Grund. Erscheint eine neuere Version, zählt das Update wieder.
- Dateigrößen im Dateibrowser stehen mit Komma und ab 1.024 GB in TB.

### Behoben
- **Winget-Updates**, die mit „No applicable upgrade found“ oder „No installed package found“ endeten: Bastion suchte nur nach maschinenweiten Installationen. Jetzt folgt ein Versuch ohne diese Einschränkung und danach einer im Konto des angemeldeten Benutzers.
- Bei Fehlern von winget steht eine Erklärung auf Deutsch statt der Fehlernummer.
- Ein Update, das winget gar nicht eingespielt hatte, meldete Bastion als erfolgreich.
- Das Server-Image enthält jetzt auch Sicherheitsupdates von Ubuntu, die im Basis-Image noch fehlen, zurzeit für Perl.

## [0.67.0] - 2026-12-23

Agent-Version: 0.65.0, Bastion Connect: 1.7.0

### Neu
- **Tab, Fenster oder Overlay**: Unter „Mein Konto“ stellst du getrennt ein, wo Fernwartung, Shells, Dateien, Ereignisanzeige, Registrierungs-Editor, Netzwerkscan und „URL im Agentennetz“ aufgehen. Ohne Auswahl bleibt es beim eigenen Fenster.
- **Overlay**: ein Fenster, das auf der Seite schwebt. Es lässt sich verschieben, in der Größe ändern, maximieren und in einen eigenen Tab umziehen, mehrere gehen gleichzeitig. Klickst du in Bastion weiter, bleibt es offen und die Verbindung bestehen. Größe und Platz merkt sich der Browser. Beim Schließen des Browser-Tabs fragt Bastion vorher nach.
- **„In eigenem Tab öffnen“** steht jetzt auch in der Leiste von Shell, Dateien, Ereignisanzeige, Registrierungs-Editor und Netzwerkscan. Ordner, Protokoll und Schlüssel bleiben dabei gewählt, bei der Shell startet eine neue.
- **Zuweisung löschen und duplizieren**: Beides geht jetzt auch auf der Seite der Zuweisung. Die Kopie öffnet sich gleich und ist zuerst inaktiv. Vor dem Löschen zeigt Bastion, welche Regeln und Einstellungen die Zuweisung verwenden. Solange es welche gibt, lässt sie sich nicht löschen.
- **Referenzierende Regeln**: „Wird verwendet in“ listet auf der Seite der Zuweisung alle Regeln, die sie über „Mitglied von Regel“ oder „Name der Zuweisung“ verwenden, jede als Link. Darunter steht unter „Verwendet selbst“, nach welchen Regeln diese Zuweisung in ihrem Filter fragt.
- **Gerät nach Neuinstallation wiedererkennen**: Wird der Agent am Gerät deinstalliert und später neu installiert, bekommt das Gerät seinen bisherigen Eintrag zurück, mit Notizen, Tags, eigenen Feldern und Verlauf. Das gilt für Deinstallationen ab Agent 0.65.0, solange das Gerät noch in Bastion steht. Nennt das Token einen anderen Standort beim selben Kunden, zieht das Gerät dorthin um.
- **„Gab es dieses Gerät schon?“**: Nach einer Neuinstallation des Betriebssystems oder wenn ein älterer Agent entfernt wurde, schlägt die Geräteseite passende alte Einträge beim selben Kunden vor, erkannt an Seriennummer, MAC-Adresse oder Name. Mit „Übernehmen“ führt das Gerät den alten Eintrag weiter, mit „Anderes Gerät“ bleiben beide getrennt. Dafür braucht es die Rechte zum Bearbeiten und Entfernen von Geräten.
- **Rückfrage beim Deinstallieren**: Wer den Agent über die Programmliste von Windows entfernt, bestätigt das vorher in einem Fenster im Aussehen von Bastion Connect. „Gerät entfernen“ in Bastion und die Skripte laufen weiter ohne Rückfrage. Fehlt Bastion Connect 1.7.0 auf dem Gerät, fragt Windows mit einem einfachen Fenster.

### Geändert
- Beim Deinstallieren am Gerät bleibt eine Datei mit den alten Zugangsdaten zurück, lesbar nur für Administratoren und das System. Nur wer sie hat, bekommt den Eintrag von selbst zurück, ein Installationstoken allein genügt nicht. Ein Gerät, das noch verbunden ist, wird nie übernommen. Bei „Gerät entfernen“ in Bastion bleibt nichts zurück.

### Behoben
- **„URL im Agentennetz“** zeigt den Inhaltsbereich der FRITZ!Box jetzt mit Gestaltung. Die Box lädt ihre Stile über eine Adresse ohne Protokoll, und bei Bastion hinter HTTPS ging diese Anfrage an das falsche Ziel.
- Eine Zuweisung ließ sich löschen, obwohl eine andere sie über „Name der Zuweisung“ verwendete. Bei verneinten Bedingungen traf die andere danach mehr Geräte.
- „Verwendung“ in der Liste der Zuweisungen zählte Verweise aus anderen Regeln nicht mit.
- „Wird verwendet in“ und „Betroffene Geräte“ zeigen nach dem Speichern sofort den neuen Stand.
- Unter „Geräte am Router“ steht beim Router selbst kein Knopf „Sperren“ mehr, und der Server lehnt diese Sperre ab.
- In der Programmliste von Windows fehlte das Symbol beim „Bastion RMM Agent“. Installierte Agents bekommen es mit dem Update.

## [0.66.0] - 2026-12-23

Agent-Version: 0.64.0, Bastion Connect: 1.6.1

### Neu
- **Netzwerkgeräte ohne Agent**: Switches, NAS, Drucker, Firewalls und andere Geräte legst du mit „Netzwerkgerät hinzufügen“ in der Geräteliste an. Ein Gerät mit Agent beim selben Kunden überwacht sie per Ping, SNMP oder TR-064 und braucht dafür Agent 0.62.0.
- **SNMP** in den Versionen v1, v2c und v3 mit Systeminformationen, Schnittstellen und einem Verlauf des Netzwerkverkehrs über bis zu 30 Tage. Neue Geräte mit v3 nutzen SHA-256 und AES-128, ältere Verfahren sind mit Hinweis wählbar.
- **TR-064 für FRITZ!Box und ähnliche Router**: Modell, Version, Internetverbindung, öffentliche IP und die Geräte im Netz. Liegt die Schnittstelle nicht am üblichen Port, fragt Bastion den Router danach.
- **Router über TR-064 steuern**, auf der Seite des Netzwerkgeräts: neu starten, Internet neu verbinden, WLAN schalten und Portfreigaben ändern. Bei der FRITZ!Box dazu Gast-WLAN, Geräte im Netz wecken, ihr Internet sperren und freigeben, Updates suchen und installieren, FRITZ!DECT-Steckdosen schalten und die Einstellungen als Datei sichern. Angeboten wird nur, was der Router selbst als Funktion meldet.
- **Portfreigaben mit Ziel und Bereich**: Das Ziel wählst du aus den Geräten am Router oder gibst seine IP-Adresse ein. Bereiche wie 5000-5010 gehen auch, höchstens 64 Ports auf einmal. TR-064 kennt nur einzelne Ports, darum bekommt der Router für jeden einen Eintrag. In Bastion steht der Bereich als eine Zeile und lässt sich zusammen entfernen. Bereiche brauchen Agent 0.64.0.
- **Portfreigaben bei der FRITZ!Box**: Sie nimmt Freigaben laut AVM nur von dem Gerät an, für das sie gelten. Läuft auf dem Ziel ein Agent, trägt Bastion sie deshalb über ihn ein. Er bekommt dafür die Zugangsdaten des Routers und speichert sie nicht.
- **Bestätigung an der FRITZ!Box**: Verlangt sie einen Tastendruck oder einen Anruf, zeigt Bastion, was vor Ort zu tun ist, und macht danach von selbst weiter.
- **Recht „Router steuern“**: Nach dem Update hat es nur der Vollzugriff. Jede Aktion steht im Activity Feed. Zum Steuern braucht das überwachende Gerät Agent 0.63.0.
- **„Verbindung testen“** im Dialog zeigt vor dem Speichern, ob Ping, SNMP und TR-064 gehen und woran es sonst liegt.
- **Weboberfläche öffnen** über das VPN oder als „URL im Agentennetz“, auch per Rechtsklick.
- **„Übernehmen“ im Netzwerkscan** legt ein gefundenes Gerät mit ausgefülltem Dialog an. Die Spalte „In Bastion“ zeigt, was schon da ist: „Mit Agent“, „Netzwerkgerät“ oder „Nein“.
- **Klasse „Netzwerkgerät“** in Geräteliste und Zuweisungen, dazu die Netzwerkgerät-Kategorie als Bedingung. Zur Wahl stehen 25 Kategorien, darunter Router, Modem, Telefonanlage, Videorekorder (NVR), Virtualisierungs-Host und Smart Home. Tags, eigene Felder und Notizen gehen auch hier. Kunden- und Standortseiten zählen sie mit.
- **Fernwartung in einem Tab**: Mit „In eigenem Tab öffnen“ in der Leiste zieht die Fernwartung aus ihrem Fenster in einen Browser-Tab um.
- **„URL im Agentennetz“ in einem Tab**: Mit „In eigenem Tab öffnen“ schließt sich das Fenster, der Tunnel bleibt offen. Offene Tunnel stehen beim nächsten Öffnen am Gerät und lassen sich dort beenden, ohne Nutzung schließen sie nach 15 Minuten.
- **Hinweis auf ein neues Bastion Connect**: Ist auf deinem PC eine ältere Version installiert, steht das oben in der Leiste, mit beiden Versionen und dem Download. Bastion kennt die installierte Version, sobald du dich von dort einmal verbunden hast. PCs mit Agent aktualisieren sich selbst und zeigen nichts an.
- **„Agent deinstalliert“**: Entfernt jemand den Agent am Gerät selbst, über die Systemsteuerung oder mit dem Skript, steht das mit Uhrzeit am Gerät statt „Offline“. Bei Servern gibt es dann keine Warnung und keine Störung.

### Behoben
- Beim Entfernen eines Geräts in Bastion brach die Deinstallation am Gerät ab, wenn der Agent dort noch nie aktualisiert worden war.
- Die Beschreibung am Schalter „Namen beim Kunden nachschlagen (DNS)“ im Menü „VPN“ blieb stehen, wenn die Maus nach oben wanderte, und verdeckte die Einträge darüber. Hinweise verschwinden jetzt überall, sobald die Maus das Element verlässt, auch nach einem Klick oder einem geschlossenen Dialog.
- **„URL im Agentennetz öffnen“** zeigte bei Oberflächen mit vielen Dateien, zum Beispiel einem Synology-NAS, oft nur eine weiße Seite. Fordert der Browser sehr viele Dateien auf einmal an, warten sie jetzt, statt mit einem Fehler zu enden. Ein neuer Agent ist dafür nicht nötig.
- **„URL im Agentennetz öffnen“** blieb bei manchen Geräten, zum Beispiel DrayTek-Modems, am Ladesymbol stehen, weil Bastion auch reine Daten wie eine Webseite behandelt und damit verändert hat. Außerdem können die Oberflächen jetzt neue Cookies und eigene Kopfzeilen des Geräts lesen und Hintergrundskripte (Worker) starten.
- **„URL im Agentennetz öffnen“** zeigt nachgeladene Seiten mit ihrer Gestaltung an. Oberflächen wie die der FRITZ!Box prüfen, welche Stylesheets schon geladen sind, und sahen dabei bisher andere Adressen als erwartet.

## [0.65.0] - 2026-12-23

Agent-Version: 0.61.3, Bastion Connect: 1.6.1

### Neu
- **Fernwartung für Linux** mit Bild, Maus, Tastatur und Zwischenablage, für Geräte mit grafischer Oberfläche. Sie läuft unter X11 und Wayland, auch mit mehreren Monitoren.
- **Fernwartung für den Mac**, der Knopf „Fernwartung“ ist dort wieder da. Einmalig muss jemand am Mac „Bastion Fernwartung“ zwei Freigaben geben, eine für das Bild und eine für Maus und Tastatur. Fehlt eine, steht die Anleitung in der Fernwartung, passend zur Version von macOS. In der Leiste lässt sich einstellen, dass Strg wie ⌘ wirkt.
- **Abfrage beim Benutzer**: Unter Einstellungen, Fernwartung stellst du „Mit Abfrage“ oder „Unbeaufsichtigt“ ein, getrennt für Workstations und Server. Der Benutzer nimmt die Verbindung am Gerät an oder lehnt sie ab. Ohne Antwort wird nach 30 Sekunden abgelehnt, Wartezeit und Verhalten sind einstellbar. Ist niemand angemeldet, verbindet Bastion ohne Abfrage, auch das ist abschaltbar.
- **Die Regeln gibt es auf jeder Ebene**: global, je Kunde, je Standort, je Gerät und über Zuweisungen. Sie sind unabhängig von RustDesk, mit „Zugriff wie bei RustDesk“ gilt dessen Einstellung mit. Jede Antwort steht im Activity Feed.
- **Meldung beim Benutzer**: Unten rechts, auf dem Mac oben rechts, steht, wer seit wann und wie lange verbunden ist, mit einem Knopf zum Beenden. Der Benutzer kann sie einklappen, abschalten lässt sie sich nur in Bastion.
- **Agent-Fenster auch unter Linux** mit Symbol im Infobereich. Zeigt der Desktop keine Symbole, öffnet „Bastion Agent“ im Startmenü das Fenster. Es gelten dieselben Einstellungen wie für Windows und Mac.
- **Bereich „Fernwartung“ im Agent-Fenster** auch auf Mac und Linux.
- **Tastenkombinationen an das Gerät schicken** lässt sich im Profil dauerhaft einschalten.
- **Netzwerkscan** im Menü „VPN“ am Gerät: Das Gerät sucht in seinem Netz nach Druckern, NAS, Routern und PCs und zeigt Name, IP, MAC, Hersteller und offene Ports. Von dort geht es direkt zur Weboberfläche, per SSH, RDP oder VPN weiter. Neue Geräte seit dem letzten Scan sind markiert. Er läuft nur, wenn ihn jemand startet. Die geprüften Ports stehen unter Einstellungen, Allgemein.
- **Eigene IP-Bereiche im Netzwerkscan**, zum Beispiel für ein zweites Netz hinter einem Router: 192.0.2.0/24, 192.0.2.10-50 oder einzelne Adressen, mehrere mit Komma getrennt, zusammen höchstens 2048 Adressen. Bastion merkt sie sich je Gerät. Bleibt das Feld leer, wird wie bisher das Netz des Geräts durchsucht.
- **Zusätzliche Ports im Netzwerkscan** lassen sich direkt im Scanfenster angeben. Sie kommen zu den Ports aus den Einstellungen dazu, Bastion merkt sie sich je Gerät.
- **Namen im VPN**: Beim „VPN ins Agent-Netzwerk“ fragt dein PC den DNS-Server, der am Gerät eingetragen ist, und findet damit die Namen aus dem Netz des Kunden. Dazu haben Geräte mit Agent eigene Namen wie `pc-01.muster-gmbh.bastion.internal`. Der Schalter „Namen beim Kunden nachschlagen (DNS)“ geht auch bei laufendem VPN, die letzte Wahl bleibt gemerkt.
- **Weitere Parameter für winget und Chocolatey** beim Installieren. Dafür ist das Recht für die Shell nötig.
- **Entwürfe**: Verlässt du eine Seite mit ungespeicherten Eingaben, merkt sich der Browser sie und bietet sie beim nächsten Öffnen wieder an. Passwörter gehören nie dazu.

### Geändert
- **Fernwartung startet so groß wie der Bildschirm**, auch aus dem Rechtsklickmenü und wenn das Fenster schon offen war.
- **Das Bild der Fernwartung füllt das Fenster**, auch wenn der entfernte Bildschirm kleiner ist. „Originalgröße“ zeigt es weiter 1:1.
- **„Läuft“ steht am Inventar auch bei der stündlichen Inventarisierung** und wenn der Benutzer sie im Agent-Fenster startet.
- **Ausgabe beim Aktualisieren** ist übersichtlicher, ohne wiederholte Fortschrittszeilen.
- „Jetzt inventarisieren“ steht im Agent-Fenster oben unter „Ihr Gerät“.
- Rückfragen erscheinen überall als Dialog von Bastion, nie mehr als Meldung des Browsers.

### Behoben
- **SSH unter Windows** nahm das Kennwort nicht an.
- **„Desktop entschlacken“** stellt nach der Fernwartung und beim Ausschalten wieder alle Windows-Effekte her, nicht nur das Hintergrundbild.
- **„URL im Agentennetz öffnen“** zeigte bei der FRITZ!Box und anderen neueren Oberflächen nur eine leere Seite, weil nachgeladene Skripte nicht durch den Tunnel gingen. Die Seiten bleiben dabei von deiner Anmeldung an Bastion getrennt.
- Beim Neustart stand ein Gerät als „Heruntergefahren“ da. Jetzt steht dort „Startet neu“.
- Der öffentliche Schlüssel von RustDesk ist in den Einstellungen verdeckt und lässt sich einblenden.
- Lange Hinweistexte in der Fernwartung liefen über den Rand hinaus. Sie bleiben jetzt auch lange genug zum Lesen stehen.

### Sicherheit
- Funde aus dem Code Scanning von GitHub durchgegangen: Werte in den Zuweisungen und in Dialogen werden zusätzlich maskiert, Zeilenumbrüche kommen nicht mehr ins Server-Log, und Bastion Connect begrenzt die Größe von Antworten.

### Hinweis zum Update
- Fernwartung für Linux und Mac, Abfrage, Meldung und das Agent-Fenster unter Linux brauchen am Gerät Agent 0.61.0. Stellst du „Mit Abfrage“ ein, sind Geräte mit älterem Agent bis zu dessen Update nicht erreichbar, denn er kann nicht fragen.
- Netzwerkscan, Namen im VPN, weitere Parameter, „Läuft“ beim stündlichen Inventar, „Startet neu“ und das Zurückstellen der Windows-Effekte brauchen Agent 0.61.2, eigene IP-Bereiche im Netzwerkscan 0.61.3. Namen im VPN und SSH brauchen auf deinem PC Bastion Connect 1.6.1.
- Fehlen einem Windows-Gerät noch Effekte, schalte in der Fernwartung „Desktop entschlacken“ mit dem neuen Agent einmal ein und wieder aus.
- Der Netzwerkscan kann beim Kunden eine Meldung der Firewall oder des Virenschutzes auslösen.
- Der Zugriff bleibt nach dem Update unbeaufsichtigt. Neu ist, dass Benutzer die Meldung sehen, solange jemand verbunden ist.
- Unter Wayland sind Anmelde- und Sperrbildschirm nicht zu sehen, auf dem Mac das Anmeldefenster.
- Das Agent-Fenster bleibt, wie es eingestellt war. Wo es schon an ist, erscheint es nach dem Agent-Update auch auf Linux-Geräten mit grafischer Oberfläche.

## [0.64.0] - 2026-12-22

Agent-Version: 0.60.0, Bastion Connect: 1.5.0

### Geändert
- **RustDesk kommt nur noch auf Wunsch auf ein Gerät.** Das Einschalten in den Einstellungen legt nur noch Server und Zugriff fest und installiert nichts.
- **Standort am Gerät**: Die Auswahl zeigt nur noch die Standorte des eigenen Kunden. Zu einem anderen Kunden geht es weiter über „Zu anderem Kunden verschieben“ im Menü „…“.
- **Fernwartung beim Mac**: Der Knopf „Fernwartung“ ist beim Mac vorerst ausgeblendet, weil der Agent dort noch kein Bild überträgt. RustDesk geht weiter.

### Neu
- **Agent-Fenster auch auf dem Mac**: Das Symbol sitzt in der Menüleiste, das Fenster hat dieselben Bereiche wie unter Windows, noch ohne „Fernwartung“. Neue Versionen von macOS installiert der Benutzer weiter in den Systemeinstellungen, das Fenster öffnet sie dort.
- **Agent-Oberfläche auf jeder Ebene**: global, je Kunde, je Standort, je Gerät und über Zuweisungen. Die genauere Regel gewinnt: Gerät, Zuweisung, Standort, Kunde, global. Treffen mehrere Zuweisungen zu, zählt die höhere Priorität.
- **Ausgabe beim Aktualisieren**: Der Reiter „Updates“ am Gerät zeigt live, was die laufende Aktualisierung ausgibt, bei winget, Chocolatey, Homebrew und den Linux-Paketverwaltungen. Bei Windows Update steht dort jedes Update mit Ergebnis.
- **Fernwartung im Profil einstellen**: Bildgröße, Qualität, Bildrate, Codec, entfernten Mauszeiger ausblenden, Desktop entschlacken, Zwischenablage und Originalgröße. Gilt auf jedem Rechner, an dem du dich anmeldest.
- **Dateibrowser**: Strg+Klick markiert einzelne Einträge, Umschalt+Klick einen Bereich.
- **Assistent bei der Ersteinrichtung** für Benutzer und Zeitzone. Er erscheint, wenn im Stack kein Admin-Passwort steht, und verlangt den Code aus dem Log des Servers. Werte im Stack gelten wie bisher.
- **Einstellungen, Allgemein** mit der Zeitzone des Servers. Ohne Auswahl gilt weiter `TZ` aus dem Stack.
- **Tastenkombinationen in der Fernwartung, auch im Fenster**: Mit dem neuen Knopf in der Leiste gehen Windows-Taste, Alt+Tab, Strg+W und Ähnliches an das Gerät, solange du im Bild arbeitest. Beim Klick daneben gehören sie sofort wieder deinem PC. Dafür braucht dein PC Windows und Bastion Connect ab 1.4.0. Mit einem Agent ab 0.60.0 holt er es sich selbst. Im Vollbild reicht Chrome oder Edge die Tasten ohne Programm durch. Strg+Alt+Entf und Windows+L behält Windows immer selbst, Strg+Alt+Entf gibt es weiter im Menü.
- **„RustDesk installieren“ und „RustDesk deinstallieren“** im Menü „…“ am Gerät. Für mehrere Geräte gibt es beides in der Geräteliste unter „Ausführen“. Deinstallieren geht auch bei einem RustDesk, das schon vor Bastion da war, nach einer eigenen Rückfrage.
- **„RustDesk“ im Rechtsklickmenü** der Gerätelisten startet die Verbindung.
- **RustDesk-Updates**: Bastion sucht beim Hersteller nach neuen stabilen Versionen und verteilt sie, ohne andere Angabe 3 Tage nach Erscheinen. Ein Update wartet, solange jemand über RustDesk verbunden ist. Unter Einstellungen, RustDesk lässt es sich abschalten und von Hand starten. Es betrifft nur Geräte, auf denen Bastion RustDesk installiert hat.
- **Übersicht „RustDesk“ in der Infrastruktur** mit Gerät, Kunde, Standort, ID, Passwort, Zugriff, Stand und Version. Die ID hat einen Kopierknopf. Passwörter sind verdeckt und lassen sich einzeln anzeigen oder kopieren, beides steht im Activity Feed. Dafür gibt es das neue Recht „RustDesk-Passwörter ansehen“, nach dem Update nur im Vollzugriff.

### Behoben
- Das Menü „Ausführen“ in der Geräteliste war am Rand der Filterleiste abgeschnitten.
- **Mac**: In der Übersicht fehlten Gateway, DNS, Netzwerkkarten, Kerne, Grafik und mehr, die Zeitzone war falsch und neue MacBooks galten nicht als Notebook.
- **Mac**: Nach „Sofort herunterfahren“ steht das Gerät als „Heruntergefahren“ da statt als „Offline“.
- Fortschrittsanzeigen standen in der Ausgabe von Installationen mehrfach hintereinander.

### Sicherheit
- Bastion Connect nutzt golang.org/x/net 0.65.0.

### Hinweis zum Update
- Wo Bastion RustDesk schon installiert hat, bleibt es und wird künftig aktualisiert.
- RustDesk-Updates und das Deinstallieren eines fremden RustDesk brauchen am Gerät Agent 0.60.0.
- Agent 0.60.0 brauchen auch das Fenster und die vollständige Übersicht auf dem Mac sowie die Ausgabe im Reiter „Updates“.
- Das Agent-Fenster bleibt, wie es eingestellt war. Wo es für einen Kunden schon an ist, erscheint es nach dem Agent-Update auch auf dessen Macs.

## [0.63.0] - 2026-12-22

Agent-Version: 0.58.0, Bastion Connect: 1.3.1

### Neu
- **Agent-Updates über Zuweisungen**: Unter Einstellungen, Agent-Version legst du mit „Reihenfolge“ fest, welche Geräte eine freigegebene Version wann bekommen: sofort, nach 1 bis 30 Tagen oder nur von Hand, auf Wunsch nur zu bestimmten Uhrzeiten. Das gilt auch, wenn sich neue Versionen automatisch verteilen.
- **Anhalten bei Fehlern**: Scheitert eine Version auf einem Gerät, bekommen Geräte mit Wartezeit sie vorerst nicht. Das lässt sich abschalten.
- **„Jetzt aktualisieren“ und „Jetzt an alle“** übergehen die Wartezeit. Wann ein Gerät dran ist, steht in der Liste und auf der Geräteseite.
- **Zuweisungen** haben den neuen Typ „Agent-Updates“ und zeigen, ob sie dafür verwendet werden. Eine verwendete Zuweisung lässt sich nicht löschen.

### Hinweis zum Update
- Ohne eigene Reihenfolge bleibt alles wie bisher.

## [0.62.0] - 2026-12-22

Agent-Version: 0.58.0, Bastion Connect: 1.3.1

### Neu
- **RustDesk als zweite Fernwartung**: Neben „Fernwartung“ gibt es am Gerät den Knopf „RustDesk“. Er öffnet RustDesk auf deinem PC, ID, Server und Passwort sind schon ausgefüllt. Der Agent installiert RustDesk auf Windows, Macs und Linux mit grafischer Oberfläche, richtet es ein und meldet die ID.
- **Eigener oder offizieller Server**: einstellbar unter Einstellungen, RustDesk, global und je Kunde. Für den eigenen Server liegt eine fertige Compose-Datei in `rustdesk/`, die Schritte stehen im README.
- **Mit Abfrage oder unbeaufsichtigt**: global und je Kunde getrennt für Workstations und Server, dazu für jedes Gerät einzeln. Unbeaufsichtigt bekommt jedes Gerät sein eigenes zufälliges Passwort, das Bastion verschlüsselt speichert.
- **Schon vorhandenes RustDesk** bleibt unverändert. Du wählst „Übernehmen“, „Vorhandenes nutzen“ oder „So lassen“, auch für mehrere Geräte auf einmal. Deinstalliert wird später nur, was Bastion selbst installiert hat.
- **Rechte „Mit RustDesk verbinden“ und „RustDesk am Gerät einstellen“**: Nach dem Update hat sie nur der Vollzugriff. Jede geöffnete Verbindung steht im Activity Feed.

### Hinweis zum Update
- RustDesk ist nach dem Update aus. Die Geräte brauchen dafür Agent 0.58.0.
- Am Mac muss jemand RustDesk einmal selbst Bildschirmaufnahme und Bedienungshilfen erlauben.

## [0.61.0] - 2026-12-22

Agent-Version: 0.57.0, Bastion Connect: 1.3.1

### Neu
- **Suchintervall für neue Agents**: Unter Einstellungen, Agent-Version, Paketquelle lässt sich wählen, wie oft Bastion auf GitHub nachsieht, von jeder Stunde bis wöchentlich. Standard bleibt alle 6 Stunden.

## [0.60.0] - 2026-12-22

Agent-Version: 0.57.0, Bastion Connect: 1.3.1

### Neu
- **Agent-Updates automatisch installieren**: Schalter unter Einstellungen, Agent-Version. Ist er an, gehen neue Versionen von GitHub und aus dem Image ohne Freigabe an alle Geräte. Hochgeladene Pakete, zurückgezogene Versionen und solche, die auf einem Gerät gescheitert sind, warten weiter auf die Freigabe. Nach dem Update ist der Schalter aus.

## [0.59.1] - 2026-12-22

Agent-Version: 0.57.0, Bastion Connect: 1.3.1

### Geändert
- **Paketquelle für Agents**: Der öffentliche Schlüssel des Herausgebers ist jetzt fest hinterlegt. Bastion holt neue Agents damit ohne weitere Einstellung aus den GitHub-Releases. Ein selbst eingetragener Schlüssel bleibt erhalten.

## [0.59.0] - 2026-12-22

Agent-Version: 0.57.0, Bastion Connect: 1.3.1

### Neu
- **Agent-Version** unter Einstellungen: Neue Agents gehen zuerst an ausgewählte Testgeräte und nach „Für alle freigeben“ an den Rest. Die Seite zeigt je Gerät den Stand und warum ein Update nicht geklappt hat. Eine Freigabe lässt sich zurückziehen.
- **Neue Agents ohne neues Image**: Bastion holt sie aus den GitHub-Releases des Herausgebers und übernimmt nur, was mit dessen Schlüssel signiert ist. Alternativ lädt man ein selbst gebautes Paket mit seiner Prüfsumme hoch. Der Webdienst startet dafür nicht neu. Gibt es mehrere Versionen, gilt die höchste.
- **Update mit Probelauf und Rückfall**: Ab Agent 0.57.0 startet die neue Version zuerst neben der alten und muss sich am Server anmelden können. Meldet sie sich nach dem Wechsel 10 Minuten lang nicht, setzt der Agent von selbst die alte wieder ein.
- **Recht „Agent-Versionen verteilen“**: Nach dem Update hat es nur der Vollzugriff.
- **Freie Software**: Bastion RMM steht jetzt unter der AGPL-3.0. Der Quellcode ist unten in der Seitenleiste verlinkt, die Lizenzen der verwendeten Teile stehen in `THIRD-PARTY-NOTICES.md`. Das README beschreibt den Betrieb für andere.

### Geändert
- **Geräteklasse in Zuweisungen**: „Linux“ und „Server“ zusammen treffen Linux-Server, „Linux“ und „Workstation“ zusammen Linux-Workstations. Ein Linux-Gerät zählt als Server, solange sein Gerätetyp nicht auf Workstation gestellt ist. Ein Mac ist nur Mac.

### Hinweis zum Update
- **Agents aktualisieren sich nach diesem Update nicht mehr von allein.** Agent 0.57.0 wartet unter Einstellungen, Agent-Version auf die Freigabe. Auf diese Version tauschen die Agents noch ohne Probelauf, erst danach greift der Rückfall.
- Regeln mit „Geräteklasse ist gleich Server“ treffen jetzt wieder auch Linux-Server. Sollen sie nur für Windows gelten, kommt die Bedingung „Geräteklasse ist nicht gleich Linux“ dazu.

## [0.58.0] - 2026-12-22

Agent-Version: 0.56.0, Bastion Connect: 1.3.1

### Neu
- **Mac: Dienste** im Reiter „Dienste“ mit Status und Starttyp, auch in der Inventarisierung. Starten, stoppen, neu starten, aktivieren und deaktivieren geht wie bei Windows und Linux. Von macOS geschützte Dienste lassen sich nicht ändern, dann steht der Grund in der Meldung.
- **Mac: Software** im Reiter „Software“: Apps aus den Programmordnern und alles aus Homebrew. Neuere Versionen aus Homebrew stehen daneben und lassen sich von dort oder über „Ausstehende Software-Updates“ installieren. Apps, die zu macOS selbst gehören, sind nicht dabei.
- **Mac heruntergefahren**: Fährt ein Mac kontrolliert herunter oder startet neu, zeigt Bastion das an, statt ihn als offline zu melden.
- **Fortschritt der Software-Updates**: Nach „Aktualisieren“ zeigt die Seite einen Balken über alle Geräte und je Gerät Status, Dauer und Konsolenausgabe. „Zurück zur Auswahl“ geht auch, während es noch läuft. Der Stand bleibt beim Neuladen erhalten.
- **BitLocker in der Infrastruktur**: Jedes Gerät steht nur noch einmal in der Liste, mit allen Laufwerken. „Anzeigen“ öffnet denselben Dialog wie am Gerät: Schlüssel ansehen, verschlüsseln, anhalten, fortsetzen und entschlüsseln, mit denselben Rechten und Rückfragen.
- **Agent unter den Anwendungen**: „Bastion RMM Agent“ steht jetzt mit Version in der Software-Liste. Unter Windows erscheint er auch unter „Installierte Apps“ und lässt sich dort mit Administratorrechten deinstallieren. In Bastion entfernt man ihn weiter über „Gerät entfernen“.

### Geändert
- **Geräteklasse in Zuweisungen**: zur Auswahl stehen Mac, Linux, Workstation und Server. Linux-Geräte zählten hier bisher als Server. Regeln mit „Geräteklasse ist gleich Server“, die auch Linux treffen sollen, brauchen zusätzlich „Linux“.
- **Inventarisierung**: Solange sie läuft, steht in der Kachel „Agent-Status“ „Läuft“ in Blau statt „Bereit“, auch wenn sie jemand anderes angestoßen hat.

### Hinweis zum Update
- Dienste, Software und Herunterfahren am Mac sowie der Eintrag des Agents kommen mit Agent 0.56.0.

## [0.57.0] - 2026-12-22

Agent-Version: 0.55.0, Bastion Connect: 1.3.1

### Neu
- **BitLocker am Gerät steuern**: Der Dialog „BitLocker“ unter „Sicherheit“ zeigt jetzt den aktuellen Stand jedes Laufwerks und kann es verschlüsseln, den Schutz anhalten und fortsetzen oder das Laufwerk dauerhaft entschlüsseln. Der Fortschritt steht in Prozent daneben.
- **Verschlüsseln**: wahlweise nur der belegte Speicher oder das ganze Laufwerk, sofort oder nach einem Neustart mit Hardwaretest. Das Systemlaufwerk entsperrt der TPM-Chip, Datenlaufwerke entsperrt Windows nach dem Start automatisch. Dafür muss das Systemlaufwerk verschlüsselt sein.
- **Vorher geprüft**: TPM-Chip, Windows-Ausgabe und auf Servern das Feature „BitLocker-Laufwerkverschlüsselung“. Fehlt etwas, steht der Grund am Laufwerk. Bastion installiert nichts von selbst nach.
- **Schutz anhalten**: beim Systemlaufwerk für 1 bis 15 Neustarts oder bis ihn jemand fortsetzt, bei Datenlaufwerken bis zum Fortsetzen. Solange steht ein Hinweis oben auf der Geräteseite.
- **Entschlüsseln**: Hängt das automatische Entsperren eines Datenlaufwerks noch vom Systemlaufwerk ab, nennt Bastion das Laufwerk und beginnt nicht. Gespeicherte Wiederherstellungsschlüssel bleiben mit Datum erhalten.
- Vom Hersteller vorab verschlüsselte PCs, bei denen der Schutz noch nie eingeschaltet war, lassen sich mit einem Klick aktivieren.
- Infrastruktur → BitLocker unterscheidet „Angehalten“, „Wird verschlüsselt“ und „Wird entschlüsselt“.

### Behoben
- Kam dasselbe Inventar zweimal, konnte das Speichern installierter Updates fehlschlagen und der Agent-Status auf „beeinträchtigt“ springen.

### Sicherheit
- Die Verschlüsselung beginnt erst, wenn der Wiederherstellungsschlüssel auf dem Server gespeichert und von dort zurückgelesen ist. Klappt das nicht, bleibt das Laufwerk unverändert.
- Neues Recht „BitLocker steuern“, getrennt vom Ansehen der Schlüssel. Nach dem Update hat es nur der Vollzugriff. Jede Aktion steht mit Laufwerk im Activity Feed, der Schlüssel nie.

### Hinweis zum Update
- Steuern lässt sich BitLocker, sobald das Gerät Agent 0.55.0 hat. Bitte zuerst an einem Testgerät ausprobieren.

## [0.56.0] - 2026-12-22

Agent-Version: 0.54.0, Bastion Connect: 1.3.1 (beide unverändert)

### Neu
- **Seite „Infrastruktur“** unter „Kunden & Geräte“: das gespeicherte Inventar aller Kunden an einer Stelle, auch von Geräten, die gerade offline sind. Links im Untermenü stehen Software, Hardware, BitLocker, Dienste, Netzwerk sowie Rollen & Features.
- **Software**: Suche nach Programm und Publisher, dazu die Zahl der Versionen und Geräte. Aufgeklappt lassen sich die Geräte nach Version eingrenzen, mit Kunde, Standort und Installationsdatum.
- **Hardware**: Filter für RAM, Hersteller, Grafikkarte, Geräteklasse und Virtualisierung. „Spalten anpassen“ legt Auswahl und Reihenfolge fest, auch mit eigenen Feldern.
- **BitLocker**: Schutz je Laufwerk und ob ein Wiederherstellungsschlüssel in Bastion liegt. Der Schlüssel selbst steht nicht in der Liste. Ein Klick öffnet den geschützten Dialog am Gerät.
- **Dienste** und **Rollen & Features**: aufgeklappt mit den Geräten, bei Diensten auch mit Status und Starttyp.
- **Netzwerk**: IP, MAC, Gateway, DNS, öffentliche IP und Domäne je Gerät.
- Überall gibt es Filter für Kunde und Kunden-Tag, Vorlagen im Benutzerprofil und einen CSV-Export der gefilterten Liste. Die Seitengröße kommt aus dem Profil.

### Sicherheit
- Jeder Bereich braucht das passende Recht. Alle Listen und Zahlen enthalten nur Geräte von Kunden, für die der Benutzer dieses Recht hat.

### Hinweis zum Update
- Rollen und Features gibt es nur von Windows-Servern. Windows-Dienste, die für jede Anmeldung neu angelegt werden, erscheinen als ein Eintrag.

## [0.55.0] - 2026-12-22

Agent-Version: 0.54.0, Bastion Connect: 1.3.1

### Neu
- **Cockpit selbst zusammenstellen**: „Anpassen“ öffnet einen Bearbeitungsmodus. Kacheln am Griff ziehen (oder mit den Pfeiltasten verschieben), mit dem X entfernen, mit „Kachel hinzufügen“ dazuholen. Zurücksetzen, Abbrechen und Speichern stehen oben. Die Auswahl gilt je Benutzer in jedem Browser.
- **66 Kacheln** in neun Gruppen mit Suche: Verfügbarkeit, Windows-Updates, installierte Programme und Pakete, Virenschutz, fehlgeschlagene Dienste, Speicher, BitLocker, Anmeldungen, Fernwartung und Inventar. Bei den meisten öffnet ein Klick genau die Geräte hinter der Zahl.
- **BitLocker-Wiederherstellungsschlüssel**: Im „…“-Menü und im Rechtsklickmenü von Windows-Geräten unter „Sicherheit“. Je Laufwerk stehen dort Schutz, Verschlüsselung, Schlüssel-ID und der verdeckte Schlüssel zum Anzeigen und Kopieren. Die Schlüssel kommen mit dem Inventar und sind auch für Geräte da, die offline sind. Ältere Schlüssel eines Laufwerks bleiben mit Datum erhalten.
- Der Agent meldet Virenschutz mit Signaturstand, den BitLocker-Status, fehlgeschlagene Dienste und den Update-Verlauf auch auf macOS und mit dnf.

- **Agent-Oberfläche auf Terminalservern**: eigener Schalter unter Einstellungen → „Agent-Oberfläche“, global und je Kunde. Jeder angemeldete Benutzer bekommt sein eigenes Symbol und sieht nur Fernwartungen auf seinem eigenen Bildschirm.

### Geändert
- Für Terminalserver zählt nur noch ihr eigener Schalter, nicht mehr der für Server. Den Bereich „VPN“ gibt es dort nicht, weil ein VPN für alle angemeldeten Benutzer gälte.

### Sicherheit
- Neues Recht „BitLocker-Schlüssel ansehen“, je Kunde vergebbar. Nach dem Update hat es nur der Vollzugriff.
- BitLocker-Schlüssel liegen verschlüsselt in der Datenbank. Der Browser bekommt einen Schlüssel erst auf Klick, und jedes Anzeigen und Kopieren steht im Activity Feed (ohne den Schlüssel). In Logs, Suche, Export und Agent-Fenster erscheinen sie nie. Wer eine vollständige Sicherung der Datenbank hat, kann sie trotzdem entschlüsseln, deshalb Sicherungen gut schützen.
- Beim Entfernen eines Geräts werden seine Schlüssel mit gelöscht. Der Dialog weist darauf hin.

### Hinweis zum Update
- Das Agent-Fenster ist auf Terminalservern nach dem Update aus, auch wenn es bisher über den Schalter für Server an war.
- Virenschutz, BitLocker und fehlgeschlagene Dienste brauchen Agent 0.54.0. Bis zum ersten Inventar zeigen die Kacheln „–“.
- Installierte System-Updates sammelt Bastion erst ab diesem Update dauerhaft. Schweregrad und Dauer bis zur Installation gibt es nur für Updates, die vorher als offen gemeldet waren.
- Ohne Kachel bleiben vorerst Alarme, Backup, Jobs, automatische Updates, CVEs und eine Integritätsbewertung, weil Bastion dafür noch keine Daten hat.

## [0.54.0] - 2026-12-22

Agent-Version: 0.53.0, Bastion Connect: 1.3.0

### Neu
- **Agent-Fenster mit Symbol neben der Uhr** (Windows): „Ihr Gerät“, Hardware, Software, Tools, Windows Updates, Fernwartung und VPN, hell oder dunkel, Deutsch oder Englisch, mit Name, Logo und Farbe des Kunden.
- **Einstellungen → „Agent-Oberfläche“**: ein globaler Standard und je Kunde „erbt global“ oder eine eigene Regel, mit Suche und Kunden-Tags. Einstellbar sind die einzelnen Bereiche, die Anzeige auf Servern und ob Benutzer Windows-Updates installieren dürfen. Änderungen gelten auf verbundenen Geräten sofort.
- **Fernwartung**: Der Benutzer sieht, wer gerade auf seinen Bildschirm schaut, und kann die Fernwartung beenden. Der Techniker bekommt das im Browser gemeldet.
- **VPN im Agent-Fenster**: Verbindungen mit IP-Adresse, zum Kopieren und Trennen. Der Bereich erscheint nur auf PCs, von denen schon ein VPN aufgebaut wurde.
- Inventarisieren, Updates suchen und installieren sowie das Beenden der Fernwartung aus dem Fenster stehen im Protokoll, mit dem Windows-Konto.

### Geändert
- **Cockpit mit mehr Farbe**: farbige Symbole und Kacheln nach Bedeutung (blau Bestand, grün in Ordnung, rot Störung, orange Warnung, grau ohne Wertung), Verlauf in Grün und „Heruntergefahren“ im Ring grau statt blau.
- „Anpassen“ im Cockpit speichert die Auswahl der Kacheln jetzt im Profil statt im Browser. Eine vorhandene Auswahl wird übernommen.
- Es gibt immer nur ein Symbol. Ist auf einem PC der Agent und Bastion Connect installiert, übernimmt jetzt der Agent. Erreicht er den Server nicht, springt Bastion Connect ein.
- Endet eine Fernwartung, bleibt die letzte Meldung des Geräts im Browser stehen.

### Sicherheit
- Die Werkzeuge öffnen sich mit den Rechten des angemeldeten Benutzers, nie als SYSTEM. Jede Aktion prüft der Agent-Dienst selbst, das Fenster entscheidet nichts.
- Auf Servern lassen sich aus dem Fenster nie Updates installieren. Neu gestartet wird nie von selbst.

### Hinweis zum Update
- Das Agent-Fenster ist nach dem Update überall aus. Es braucht Agent 0.53.0 auf Windows x64.
- Bei einem aktiven VPN ist das Symbol auch dann da, wenn die Oberfläche ausgeschaltet ist.

## [0.53.0] - 2026-12-22

Agent-Version: 0.52.0, Bastion Connect: 1.2.0

### Neu
- **Bastion Connect für Linux** (x64 und ARM): ein .deb-Paket für Debian und Ubuntu, dein Server ist schon eingetragen. SSH öffnet sich im Terminal, RDP mit Remmina, FreeRDP, KRDC oder GNOME Verbindungen, je nachdem, was installiert ist.
- **Bastion Connect für den Mac** (Apple-Chip und Intel): Die Installation läuft über einen Befehl im Terminal, den Bastion anzeigt. Beim Herunterladen im Browser würde macOS das unsignierte Programm sperren.
- **Symbol in der Leiste** unter Linux und in der Menüleiste am Mac, mit Geräten, IP-Adressen, Kopieren und Trennen. Zeigt der Desktop keine solchen Symbole an, öffnet „Bastion Connect“ aus dem Startmenü dieselbe Liste.
- **Der Agent für Linux und Mac baut VPN, SSH und RDP jetzt auch selbst auf**, wenn das Gerät eine grafische Oberfläche hat. Beim ersten Mal fragt der PC einmal nach, wie unter Windows.
- Bastion bietet den Download passend zum eigenen PC an. Die anderen Systeme stehen unter „Bastion Connect“ im Profilmenü.

### Geändert
- Lehnt der Server das Inventar ab, trennt der Agent die Verbindung nicht mehr.

### Hinweis zum Update
- Auf einem Debian mit GNOME sind Symbole in der Leiste erst mit der Erweiterung „AppIndicator“ zu sehen (Paket gnome-shell-extension-appindicator). Ubuntu bringt sie mit.
- Der Agent lädt Bastion Connect nur auf Linux-Geräte mit grafischer Oberfläche.

## [0.52.1] - 2026-12-22

Agent-Version: 0.51.0, Bastion Connect: 1.1.0 (beide unverändert)

### Behoben
- **Gerät wechselte alle paar Sekunden zwischen online und offline.** Auslöser war ein Programm, dessen Name in der Windows-Registrierung mit einem unsichtbaren Nullzeichen endet. PostgreSQL lehnte dadurch das ganze Inventar ab, und der Agent baute die Verbindung jedes Mal neu auf. Der Server entfernt solche Zeichen jetzt aus allen Angaben der Agents.
- Lässt sich ein Teil des Inventars nicht speichern, bleibt das Gerät online und alle übrigen Teile werden übernommen. Der Agent-Status zeigt, was fehlt.

### Neu
- Agent-Log: Knopf „Kopieren“. „Herunterladen“ speichert genau die angezeigten Zeilen als Textdatei mit Gerätename und Zeitpunkt.

### Hinweis zum Update
- Nur der Server ändert sich. Die Agents müssen nicht aktualisiert werden.

## [0.52.0] - 2026-12-22

Agent-Version: 0.51.0, Bastion Connect: 1.1.0

### Neu
- **Mehrere VPNs gleichzeitig**, bis zu acht, zu Geräten und in Agent-Netzwerke. Haben zwei Kunden denselben Adressbereich, bekommt das später geöffnete Netz eigene Ersatzadressen. Jede Verbindung lässt sich einzeln trennen.
- Die Netze bleiben voneinander getrennt: Der PC leitet nichts zwischen ihnen weiter.
- **Symbol neben der Uhr** (Windows), solange ein VPN aktiv ist. Ein Klick zeigt die verbundenen Geräte und Netze mit IP-Adresse, zum Kopieren und zum Trennen. Es erscheint auch, wenn der Agent das VPN aufbaut.
- **Setup von Bastion Connect im Design von Bastion**, mit Fortschritt und Abschluss in einem Fenster. Auch die Rückfrage beim ersten Verbinden, Fehlermeldungen und das Entfernen sehen so aus.
- Bastion weist beim Verbinden darauf hin, wenn es eine neuere Version von Bastion Connect gibt.

### Geändert
- Ein neues VPN beendet das bisherige nicht mehr. Nur dasselbe Ziel vom selben PC wird ersetzt.

### Hinweis zum Update
- Das Setup lässt sich einfach über eine ältere Version installieren. Offene Verbindungen enden dabei, eingetragene Server bleiben.
- Mit Agent braucht der eigene PC Agent 0.51.0, Bastion Connect lädt er selbst. Windows blendet neue Symbole oft hinter dem Pfeil „^“ neben der Uhr aus, von dort lassen sie sich in die Leiste ziehen.

## [0.51.0] - 2026-12-22

Agent-Version: 0.50.0, Bastion Connect: 1.0.0 (unverändert)

### Neu
- **Der eigene PC wird bei SSH, RDP und VPN von selbst erkannt.** Ein Klick im Menü „VPN“ öffnet einen Link, und den nimmt der Agent auf dem PC entgegen, an dem du sitzt. Die Auswahl „Das ist mein PC“ und der Code entfallen.
- Beim ersten Mal fragt der PC einmal nach, ob du das warst. Die Rückfrage erscheint dort, wo der Browser läuft, auch per Remotedesktop. Danach reicht der Klick.
- **Öffentliche IP** auch bei Geräten im selben Netz wie Bastion: Der Agent erfragt sie bei ident.me, ersatzweise bei api.ipify.org und icanhazip.com. Abschalten lässt sich das unter Einstellungen, Überwachung.

### Geändert
- Unter „Bastion Connect“ stehen nur noch die PCs, von denen aus du dich schon verbunden hast, und der Download.

### Behoben
- Beim Verknüpfen kam „An diesem PC ist gerade niemand angemeldet“, wenn ein anderer PC gewählt war als der, an dem man sitzt.

### Hinweis zum Update
- Die Erkennung und die Abfrage der öffentlichen IP brauchen Agent 0.50.0. Bereits verknüpfte PCs bleiben verknüpft.
- Windows-PCs öffnen dafür Links der Form bastion-connect:// mit dem Agent. Ist Bastion Connect installiert, bleibt es dafür zuständig. Auf Windows Server gibt es die Erkennung nicht.

## [0.50.0] - 2026-12-22

Agent-Version: 0.49.0, Bastion Connect: 1.0.0 (unverändert)

### Neu
- Die **Übersicht am Gerät** zeigt drei Blöcke: **Allgemeine Informationen**, **Netzwerk** und **Hardware**. Neu sind unter anderem AD-Organisationseinheit, DNS-Hostname, private und öffentliche IP, Gateway, DNS-Server, Bauform, Virtualisierung, CPU-Sockel und Grafikkarte. Fehlt eine Angabe, steht dort „—“.
- IP-Adressen, MAC-Adresse, Gateway, DNS-Server, Seriennummer und Geräte-ID lassen sich mit einem Klick kopieren.
- Linux-Geräte melden ihre DNS-Domäne.

### Geändert
- **Fernwartung** wird bei Linux-Geräten nicht mehr angeboten, weder auf der Geräteseite noch im Rechtsklickmenü. Shell, Dateien, SSH, VPN und die Proxmox-Konsolen bleiben.
- „Registriert“ und „Geräte-ID“ stehen jetzt in der Kachel „Agent-Status“, die Architektur im Reiter „Hardware“.

### Behoben
- Bei Geräten in einer Arbeitsgruppe mit Punkt im Namen stand in der Spalte „DNS-Name“ der Geräteliste ein falscher Name.

### Hinweis zum Update
- Die öffentliche IP ist die Adresse, von der aus sich der Agent bei Bastion meldet. Steht das Gerät im selben Netz wie der Server, bleibt das Feld leer.
- Den genauen Systemtyp und die Domäne bei Linux gibt es ab Agent 0.49.0. Alles andere zeigt die Übersicht auch mit älteren Agents.

## [0.49.0] - 2026-12-22

Agent-Version: 0.48.0, Bastion Connect: 1.0.0

### Neu
- Menü **„VPN“** neben „Shell starten“ und im Rechtsklickmenü der Geräte: **SSH**, **RDP**, **VPN zum Gerät** und **VPN ins Agent-Netzwerk**. Der Verkehr läuft verschlüsselt über Bastion (HTTPS) zum Agent. Beim Kunden muss kein Port offen sein und dort wird nichts zusätzlich installiert.
- Läuft auf dem eigenen Windows-PC ein Agent, baut er die Verbindung auf. Der PC wird dafür einmal verknüpft und die Verknüpfung am PC selbst bestätigt.
- Ohne Agent übernimmt das kleine Programm **„Bastion Connect“** (Windows x64). Den Download gibt es beim ersten Verbinden und im Profilmenü oben rechts, dort stehen auch die verknüpften PCs.
- Hängt der eigene PC im gleichen IP-Bereich wie das Netz beim Kunden, bekommt das Kundennetz Ersatzadressen und Bastion weist darauf hin.
- Aktive Verbindungen stehen oben in der Leiste und lassen sich dort trennen. Die virtuelle Netzwerkkarte gibt es nur, solange ein VPN aktiv ist.
- Neue Rechte „SSH, RDP und VPN zum Gerät“ und „VPN ins Agent-Netzwerk“. Aufbau und Ende jeder Verbindung stehen im Activity Feed.

### Geändert
- „Offline“ wird rot angezeigt, so wie „Online“ grün.
- **Agent-Status** zeigt nur noch Probleme, die gerade bestehen, in zwei Stufen: „Agent beeinträchtigt“ und „Agent gestört“. Je Problem stehen Anzahl, Bereich und Meldung da. Verbindungsfehler sind erledigt, sobald der Agent wieder verbunden ist. Die Übersicht der letzten 24 Stunden entfällt, im Agent-Log bleiben alte Fehler stehen.

### Hinweis zum Update
- SSH, RDP und VPN brauchen am Zielgerät Agent 0.48.0. Agents mit automatischem Update holen ihn sich selbst.
- Bastion Connect ist noch nicht signiert, Windows warnt deshalb beim Ausführen des Setups.
- Es gibt immer nur ein VPN gleichzeitig. Namen aus dem Kundennetz löst es noch nicht auf, Geräte sind über ihre IP-Adresse erreichbar. IPv6 läuft nicht durch das VPN.
- Der Bau des Images lädt zusätzlich das Go-Image und den Treiber Wintun von www.wintun.net.

## [0.48.0] - 2026-12-22

Agent-Version: 0.47.0 (unverändert)

### Neu
- **Webdienst und Agent haben getrennte Versionen.** Die Agent-Version steigt nur, wenn sich am Agent etwas ändert. Nach einem reinen Update des Webdienstes bleiben die Agents, wie sie sind. Unten links stehen beide Versionen.
- Hinweis „Neuerer Agent nötig“ auf der Geräteseite mit den Funktionen, für die der Agent zu alt ist. Startet man eine davon, nennt die Meldung die nötige und die installierte Version.

### Geändert
- Ist am Agent nichts geändert, kann Docker die Agent-Pakete beim Bauen aus dem Cache nehmen.

### Hinweis zum Update
- Agents mit 0.47.0 aktualisieren sich bei diesem Update nicht. Ältere Agents gehen wie gewohnt von selbst auf 0.47.0.

## [0.47.0] - 2026-12-22

### Neu
- Bastion unterscheidet **heruntergefahren** und **nicht mehr erreichbar**. Der Agent meldet kurz vorher, dass das Gerät herunterfährt oder neu startet. Ein kontrolliert heruntergefahrenes Gerät steht als „Heruntergefahren“ da und ist keine Störung.
- **Warnung und Störung** bei Servern: Fehlt ein Server ohne Ankündigung, steht er nach 5 Minuten als „Offline“ und „Warnung“ da, nach 10 Minuten als „Offline“ und „Störung“. Das gilt auch, wenn er nach einem Neustart nicht zurückkommt. Im Wartungsmodus gibt es beides nicht. Workstations und Notebooks stehen nur als „Offline“ da.
- Beide Zeiten sind unter Einstellungen, **Überwachung** änderbar. Dafür gibt es das neue Recht „Globale Einstellungen ändern“.
- Schalter „Überwachen, ob der Server offline geht“ auf der Geräteseite. Er ist bei allen Servern eingeschaltet. Ist er aus, steht der Server nur als „Offline“ da.
- Schnellfilter „Störung“ in der Geräteliste, Kachel „Störungen“ im Cockpit und Anzahl beim Kunden. Der Hinweis am Status nennt den Zeitpunkt.
- Herunterfahren und Neustart eines Geräts stehen im Activity Feed.

### Hinweis zum Update
- Die Meldung kommt erst von Agents ab 0.47.0 unter Windows und Linux. Ältere Agents und macOS können sie nicht senden: Ein so heruntergefahrener Server wird nach 5 Minuten zur Warnung und nach 10 Minuten zur Störung.
- Nach einem Start von Bastion laufen beide Zeiten neu, damit sich die Agents wieder verbinden können. Wird ein Server heruntergefahren, während Bastion selbst nicht läuft, kommt die Meldung nicht an.

## [0.46.0] - 2026-12-22

### Neu
- **Activity Feed** neu aufgebaut: Zeitpunkt, Akteur, Ziel, Aktion, Ergebnis und Kontext, mit Filtern nach Zeitraum, Kunde, Gerät, Klasse, Mitarbeiter und Tags. Alle Aktionen werden erfasst, auch fehlgeschlagene und abgewiesene. Passwörter und andere geheime Werte stehen nie darin.
- **Rollen statt Gruppen**: Unter Einstellungen gibt es „Rollen & Rechte“ mit einer Liste der Rollen und einer Tabelle Bereich × Rolle. Jeder Benutzer hat genau eine Rolle.
- Seite **Benutzer** in voller Breite: Rolle direkt in der Zeile ändern, Status und 2FA als Badge, Spaltenfilter, Vorlagen, CSV-Export und ein Dialog zum Anlegen.
- **Wartungsmodus** auch für Kunden und Standorte. Er gilt für alle Geräte darunter und wird dort beendet, wo er gesetzt wurde. Ein oranger Kasten zeigt Grund, Ende und wer ihn gesetzt hat. Neu ist auch ein fester Zeitpunkt als Ende.
- Reiter **Terminalserver** bei Servern mit der Rolle Remotedesktop-Sitzungshost: angemeldete Benutzer mit Status, Anmeldezeit und Leerlauf, Abmelden nach Rückfrage.
- **Geräte zu einem anderen Kunden verschieben**, auch für mehrere Geräte. Ohne Standort kommen sie zum Hauptsitz.
- Dienste: **Starttyp** festlegen (Automatisch, Automatisch verzögert, Manuell, Deaktiviert; unter Linux Autostart an oder aus).
- Rollen eines Servers: Spalte „Übergeordnet“.
- Seitenleiste: „Workflows“ unter Automation, die Funktion folgt später.

### Geändert
- Die Reiter Dienste, Software, Rollen, Hyper-V, Terminalserver, Docker, Proxmox, Updates und Benutzer zeigen sofort den Stand der letzten Inventarisierung, auch wenn das Gerät offline ist. „Live abfragen“ holt den aktuellen Stand vom Gerät. Der Taskmanager bleibt live.
- „Jetzt inventarisieren“ lädt die Seite nicht mehr neu. Die Einträge bleiben stehen und werden ersetzt, sobald das neue Inventar da ist.
- Ist ein Gerät offline, sind Fernwartung, Shell und Dateien ausgegraut.
- Alle Auswahllisten sind im Bastion-Design statt im Standard des Browsers.

### Hinweis zum Update
- Aus Gruppen werden beim ersten Start Rollen. Die Rechte jedes Benutzers bleiben gleich. „Administratoren“ heißt jetzt „Administrator“. Wer in mehreren Gruppen war, bekommt eine Rolle mit der Summe dieser Rechte, zum Beispiel „Nur lesen + Techniker“.
- Hyper-V, Docker, Proxmox, Terminalserver und Updates haben erst einen gespeicherten Stand, wenn der Agent auf 0.46.0 ist und einmal inventarisiert hat.

## [0.45.1] - 2026-12-22

### Behoben
- Fernwartung, Dateien, Shell, Konsole und Viewer bei einem Gerät, das offline ist: Es öffnet sich kein Fenster mit der Geräteseite mehr. Bastion fragt beim Klick den aktuellen Status ab und zeigt die Meldung auf der Seite, auf der man gerade ist.
- Ist ein Fenster schon offen und das Gerät geht offline, zeigt es beim Neuladen einen Hinweis mit „Erneut versuchen“ statt der Geräteseite.
- Die Meldung dazu ist jetzt rot statt grün.

## [0.45.0] - 2026-12-22

### Neu
- Rechtsklickmenü der Geräteliste jetzt auch auf der Kundenseite (Reiter „Geräte“ und „Standorte“) und auf der Standortseite.
- Mein Konto: **Einträge pro Seite** (25, 50, 100 oder 250) gilt für alle Listen mit Seiten. In einer einzelnen Liste lässt sich weiterhin abweichen, bis der Wert im Profil geändert wird.
- Seiten zum Blättern in weiteren Listen: Geräte beim Kunden und am Standort, Windows Updates, Ansprechpartner, Zuweisungen, Benutzer, Gruppen und Software eines Geräts. Die Fußzeile erscheint ab 26 Einträgen.

### Geändert
- „Agent installieren“: Kunde und Standort sind durchsuchbare Auswahllisten im Bastion-Design, wie bei den Zuweisungen.
- Activity Feed: zeigt so viele Einträge pro Seite wie im Profil eingestellt (bisher fest 200).

## [0.44.0] - 2026-12-22

### Neu
- Kundenseite: Reiter **Ansprechpartner** (Name, Position, Standort, E-Mail, Telefon, Mobil, Notiz, Hauptansprechpartner) und **Verknüpfungen** (Webadressen zum Kunden, öffnen in einem neuen Tab).
- Kundenseite: Reiter **Updates** mit „Software-Updates“ (wie die Seite „Ausstehende Software-Updates“, nur für diesen Kunden) und „Windows Updates“ (Filter nach Geräteklasse, Gerät, Kategorie und Suche; markierte Updates auf Online-Geräten sofort installieren). Der Agent meldet die Windows-Updates dafür mit dem Inventar.
- Kundenseite: **Nachricht an alle Geräte**, wahlweise nur ein Standort oder nur Workstations bzw. Server. Erreicht werden Geräte, die online sind.
- Firmendaten: Logo (PNG, JPEG, GIF, WEBP bis 2 MB), Grundfarbe und drei Freitexte (Markdown) für spätere Berichte.
- Übersicht: ausstehende Neustarts und Updates, Zahl der Ansprechpartner, Kundennummer und Kunden-ID zum Kopieren.

### Geändert
- Kundenübersicht und Firmendaten als Blöcke mit Symbol. Standorte als eigene Blöcke mit Gerätetabelle und „…“-Menü (Bearbeiten, Agent installieren, Hauptsitz, Löschen); zugeklappte Standorte bleiben zugeklappt.
- Geräte- und Kundentabellen: höhere Zeilen, größere Spaltenköpfe, abwechselnd schattierte Zeilen. Auf der Kunden- und Standortseite steht die LAN-Adresse statt der öffentlichen IP.

### Behoben
- Verfügbare Software-Updates erschienen in Cockpit und Übersicht erst nach dem nächsten Inventar. Der Agent meldet das Ergebnis jetzt höchstens 30 Sekunden nach jedem Suchlauf (automatisch, „Jetzt suchen“, nach Installationen). Beim Öffnen der Reiter „Software“ und „Updates“ übernimmt der Server den Stand ebenfalls. Nach einem Agent-Neustart bleibt der letzte Stand stehen, bis neu gesucht wurde.
- Windows: Anwendungs-Updates zählten im Cockpit doppelt, einmal als System-Update.
- Geräteseite: „Jetzt inventarisieren“ und die anderen Aktionen aus dem „…“-Menü springen nicht mehr in die Übersicht, der offene Reiter bleibt offen.

## [0.43.0] - 2026-12-22

### Neu
- Geräteliste: „…“-Menü mit **Spalten** und **Export (CSV)**.
  - „Spalten anpassen“ legt fest, welche Spalten in welcher Reihenfolge erscheinen. Die Auswahl liegt im Benutzerprofil und gilt auf jedem Rechner.
  - Neue Spalten: DNS-Hostname, Kundennummer, Ansprechpartner, Hersteller, Modell, Seriennummer, OS-Version, CPU, RAM, MAC-Adresse, Domäne, Angelegt am, Systemstartzeit, Betriebszeit, Neustart benötigt, Geplanter Neustart, Agent-Zustand, Tags und Notizen.
  - Eigene Felder kommen automatisch als Spalten dazu, gruppiert nach Kategorie. Es gilt der wirksame Wert (Gerät vor Standort vor Kunde vor Standard). Kennwort-Felder sind ausgenommen.
  - Der CSV-Export (Semikolon, UTF-8) enthält genau die eingeblendeten Spalten und die gefilterten Geräte.
- Die Suche in der Geräteliste durchsucht die eingeblendeten Spalten.

## [0.42.1] - 2026-12-22

### Geändert
- Geräte- und Kundenliste haben höhere Zeilen und einen kräftigeren Namen; in der Geräteliste steht vor dem Namen ein Symbol für Server oder Workstation.

## [0.42.0] - 2026-12-22

### Neu
- Seite „Ausstehende Software-Updates“ (/software-updates): links alle Programme aus winget, Chocolatey und Homebrew mit neuerer Version (Quelle, Geräte- und Kundenzahl), Filter nach Kunde, Suche und Software-Typ, Schalter „Nur Online-Geräte“. Rechts die betroffenen Geräte mit installierter und verfügbarer Version; markierte Online-Geräte lassen sich direkt aktualisieren (Recht „Software installieren“, Protokoll-Eintrag je Gerät).
- Cockpit: neue Leiste „Software-Updates ausstehend“, sie öffnet diese Seite. Windows- und Linux-System-Updates zählen dort nicht mit.
- Der Agent meldet die ausstehenden Software-Updates mit dem Inventar (höchstens 500 je Gerät).

## [0.41.1] - 2026-12-22

### Behoben
- Klick auf „Geräte“ in der Seitenleiste (oder aufs Logo) setzt die Filter der Geräteliste zurück. Sortierung und Einträge pro Seite bleiben.

## [0.41.0] - 2026-12-22

### Neu
- Filter-Vorlagen der Geräteliste liegen jetzt im Benutzerprofil statt im Browser, also auf jedem Rechner gleich. Vorhandene Vorlagen aus dem Browser werden beim ersten Öffnen einmalig übernommen.

## [0.40.0] - 2026-12-22

### Neu
- Kundenliste neu: Spalten Kunden-Nr., Matchcode, E-Mail, Telefon, Ort, Server und Workstations, Kunden-Tags unter dem Namen, Filter nach Tag, Suche, Sortierung und Blättern. „Kunde anlegen“ fragt Name, Kundennummer und Matchcode ab.
- Kundenseite mit Kopfbereich (Kundennummer, Matchcode, Ort) und Reitern:
  - **Geräte**: alle Geräte des Kunden mit Suche und Sortierung.
  - **Übersicht**: Stammdaten, Kontakt und Anschrift (Bearbeiten über den Stift), Zustand (Geräte offline), „Auf einen Blick“, Kunden-Tags und Notiz.
  - **Firmendaten**: Firmierung, abweichende Anschrift fürs Impressum, Register und Steuern, Kontakt fürs Impressum.
  - **Standorte**: aufklappbare Standorte mit Hauptsitz-Kennzeichen und Gerätetabelle, „Standort anlegen“, Hauptsitz festlegen.
  - **Eigene Felder**.
- Zuweisungen: neue Filterfelder „Kundennummer“ und „Kunden-Tags“ (mit Vorschlägen).

### Geändert
- Kundendaten entfernen jetzt Steuerzeichen.

## [0.39.0] - 2026-12-22

### Geändert
- „Zuletzt verwendete Geräte“ stehen jetzt im Benutzerprofil statt nur im Browser: An jedem Rechner erscheint dieselbe Liste, Anheften und Entfernen gelten überall. Gespeichert werden nur Geräte-IDs; Name und Standort kommen beim Anzeigen frisch aus der Datenbank, und nur Geräte mit Leserecht erscheinen. Die alte Liste aus dem Browser wird beim ersten Aufruf einmalig übernommen.
- Datenbank: neue Spalte users.recent_devices_json (Migration läuft beim Start).

## [0.38.2] - 2026-12-22

### Behoben
- Das Badge „Vollzugriff“ bei Benutzer und Gruppen war ein großer runder Block: Die Stilregel des Logos oben links (Klasse „brand“) galt auch für Badges in Markenfarbe. Sie gilt jetzt nur noch für das Logo.

### Geändert
- Installations-Tokens stehen nicht mehr im Untermenü der Verwaltung, nur noch in der Seitenleiste.

## [0.38.1] - 2026-12-22

### Geändert
- Scrollbalken sind schmal (6 px), dezent und ohne Pfeile, in der Seitenleiste und überall mit eigener Scrollfläche. Die Seitenleiste hält den Platz frei, damit nichts springt.

## [0.38.0] - 2026-12-22

### Neu
- Installations-Tokens: Mehrfachauswahl per Kästchen (auch per Klick auf die Zeile, Kopf-Kästchen markiert alle sichtbaren). Die Leiste neben der Suche widerruft alle markierten aktiven Tokens oder entfernt alle markierten ungültigen auf einmal, jeweils mit Rückfrage. Nur Tokens, für die das Recht besteht, sind markierbar.

### Behoben
- Die Spaltenköpfe der Token-Tabelle brechen nicht mehr um.

## [0.37.0] - 2026-12-22

### Geändert
- Verwaltung mit Untermenü links: Eigene Felder, Benutzer, Gruppen & Rechte und Installations-Tokens teilen sich jetzt eine Seite „Verwaltung“ mit eigener Navigation. Es erscheinen nur Bereiche, für die das Recht besteht. Der Seitenkopf der Bereiche steht als Karte rechts daneben.
- Profil oben rechts in der Kopfzeile: Initialen, Name und Rolle, Menü mit „Mein Konto“ und „Abmelden“. Unten in der Seitenleiste stehen nur noch „Agent installieren“ und die Version.
- Seitenleiste größer und klarer gegliedert: breiter, größere Schrift und Symbole, Überpunkte mit farbigem Symbolfeld und Trennlinie, Unterpunkte eingerückt an einer Führungslinie.

## [0.36.0] - 2026-12-22

### Neu
- Eigene Felder: Die Zahl in der Spalte „Werte“ ist anklickbar und öffnet eine Liste aller Kunden, Standorte und Geräte, an denen ein Wert gesetzt ist, mit Ebene, Zugehörigkeit, Wert und Änderungszeit. Reiter Alle/Kunden/Standorte/Geräte, Suche, Klick auf eine Zeile öffnet das Ziel. Passwörter erscheinen nur als Punkte; Ziele bei Kunden ohne Leserecht werden nur gezählt.

## [0.35.1] - 2026-12-22

### Behoben
- Installations-Tokens: Die Spaltenfilter bei Kunde, Standort und Status sind wieder kleine Symbole neben dem Spaltennamen. Seit 0.26.0 hatte das Filterfenster der Geräteliste denselben Klassennamen und machte daraus große Kästen samt waagerechtem Scrollbalken.
- Das Filtermenü am rechten Rand klappt nach links auf, statt abgeschnitten zu werden.

## [0.35.0] - 2026-12-22

### Neu
- Benutzer-Reiter unter Linux: root steht jetzt in der Liste (integriertes Konto, immer Admin, nicht löschbar). Bisher fehlten Server ohne Konto ab UID 1000 ganz.
- Proxmox-Hosts zeigen zusätzlich die Benutzer der Proxmox-Oberfläche (z. B. name@pve, name@pam) mit Kennzeichen „Proxmox“. Admin = Rolle Administrator auf „/“ (direkt oder über eine Gruppe). Aktivieren, Deaktivieren und Löschen gehen per pvesh, das Kennwort lässt sich für Benutzer im Realm pve setzen. root@pam lässt sich weder löschen noch deaktivieren.
- Fernwartung: neuer Knopf „Zwischenablage als Tastenanschläge tippen“ und im Dialog „Text senden“ die Schaltfläche „Als Tastenanschläge“. Der Agent drückt echte Tasten nach dem Tastaturlayout des Geräts (mit Umschalt und AltGr), damit der Text auch in einer Hyper-V-Konsole (vmconnect) ankommt. Höchstens 10.000 Zeichen.
- Proxmox-VM-Konsole: derselbe Knopf tippt die Zwischenablage per VNC in die VM. Ohne Leserecht auf die Zwischenablage öffnet sich ein Feld zum Einfügen.

## [0.34.0] - 2026-12-22

### Neu
- Geräteliste: Rechtsklick auf ein Gerät öffnet ein Menü mit Bildschirm ansehen, Datei-Explorer, Shells (Windows: cmd, Windows PowerShell, PowerShell 7; Linux/macOS: bash, sh), Aufwecken (Wake-on-LAN, nur offline), URL im Agentennetz, Ereignisanzeige und Registrierungs-Editor (Windows), Wartungsmodus setzen, Gerät öffnen und In neuem Tab öffnen. Es erscheint nur, wofür das Recht beim Kunden des Geräts besteht; Aktionen, die ein Online-Gerät brauchen, sind offline ausgegraut. Umschalt + Rechtsklick zeigt das Browsermenü.
- Geräteseite: /devices/{id}?open=wake-dialog bzw. ?open=maintenance-dialog öffnet den Dialog direkt.

### Behoben
- Regel-Editor: Aufgeklappte Listen im Filter werden nicht mehr am unteren Rand der Karte abgeschnitten.

### Hinweise
- Skript ausführen, Neuer Job, SupRemo und BitLocker-Schlüssel fehlen im Menü, bis es die Funktionen in Bastion gibt.

## [0.33.0] - 2026-12-22

### Geändert
- Aufklappmenüs wie „Vorlagen“, „Ausführen“, „Shell starten“ oder „…“ schließen sich bei einem Klick daneben und mit Esc.

## [0.32.0] - 2026-12-22

### Geändert
- Regel-Editor: Bei „ist eines von“ und „ist keines von“ stehen die Werte als Chips mit × im Feld, dahinter tippt man weiter. Die Vorschlagsliste zeigt nur, was noch nicht gewählt ist. Enter oder Komma übernimmt den getippten Wert, die Rücktaste entfernt den letzten.
- Regel-Vorschau: Der Knopf „Neu berechnen“ ist zusätzlich wieder da; automatisch neu gerechnet wird weiterhin bei jeder Änderung.

## [0.31.0] - 2026-12-22

### Geändert
- Regel-Editor: Die Auswahlfelder in den Filterbedingungen (Feld, Vergleich, eigenes Feld und Auswahlwerte wie Ja/Nein, Regel oder Einträge einer Auswahl) sehen aus wie die Kundenauswahl und lassen sich durchsuchen. Tippen zeigt nur passende Einträge, Pfeiltasten und Enter wählen aus, danach springt der Cursor ins nächste Feld der Bedingung. Eine neue Bedingung setzt den Cursor gleich ins Feld.

## [0.30.0] - 2026-12-22

### Neu
- Eigene Felder: neuer Typ „Passwort“. Der Wert liegt verschlüsselt in der Datenbank, wird verdeckt angezeigt und lässt sich über das Auge einblenden (nach 30 Sekunden wieder verdeckt). Einblenden darf, wer Kunde bzw. Gerät bearbeiten darf; es steht im Activity Feed, das Passwort selbst nie. Passwörter haben keinen Standardwert und taugen nicht als Filter in Zuweisungen.

### Geändert
- Eigene Felder an Kunde, Standort und Gerät: Werte ändert man erst nach Klick auf den Stift (oder Doppelklick auf die Zeile) und speichert mit dem Haken (Enter), × bzw. Esc bricht ab. Ja/Nein ist dabei ein Schalter und wird danach als Badge JA oder NEIN angezeigt. Die Tabelle zeigt Typ und Zeitpunkt der letzten Änderung; der Papierkorb entfernt den eigenen Wert, danach gilt wieder der geerbte.

## [0.29.0] - 2026-12-22

### Neu
- Eigene Felder (Verwaltung › Einstellungen): Felder global anlegen mit Kategorie, technischem Namen, Anzeigename, Typ (Text, Zahl, Ja/Nein, Auswahl, Datum), Ziel (Kunde, Standort oder Gerät), Plattform (bei Gerätefeldern), Eingabe-Maske (regulärer Ausdruck, bei Text), Standardwert und Beschreibung. Kategorien lassen sich anlegen, umbenennen und löschen; die Feldliste hat Reiter pro Kategorie.
- Werte eigener Felder an Kunde, Standort und Gerät (neuer Gerätereiter „Eigene Felder“). Ein Feld lässt sich an seinem Ziel und an allen Ebenen darüber festlegen; der genauere Wert gewinnt: Gerät vor Standort vor Kunde vor Standardwert. Die Tabelle zeigt, welcher Wert ohne eigenen Wert gilt und woher er kommt. Neues Recht „Eigene Felder verwalten“, Änderungen stehen im Activity Feed.
- Zuweisungen, neue Filterfelder: Ist Laptop, Rolle / Feature, AD-Organisationseinheit (OU), Name der Zuweisung (Gerät ist Mitglied einer anderen Regel mit passendem Namen) und Eigene Felder (Vergleiche je nach Feldtyp, bei Datum vor/nach).
- Agent: meldet Rollen und Features (Windows Server), ob das Gerät ein Laptop ist (Windows, Linux über den Gehäusetyp, macOS) und die AD-Organisationseinheit (Windows in einer Domäne). Der Reiter „Rollen“ zeigt die gespeicherte Liste auch, wenn das Gerät offline ist.
- Regel-Editor: Beim Tippen eines Werts schlägt eine Liste passende Werte aus den eigenen Geräten vor (Anwendungen, Dienste, Rollen, Betriebssysteme, Hersteller, Modelle, OUs, Tags, Kunden, Standorte, Regelnamen, Werte eigener Felder). Bei „ist eines von“ wird der Teil nach dem letzten Komma ergänzt.
- Regel-Editor: Typ-Auswahl mit farbiger Beschriftung und Beschreibung je Typ, neuer Typ „Wartungsmodus“. „Wird verwendet in“ zeigt „Ausgewertet von“ mit farbigen Bereichen.

### Geändert
- Regel-Editor: UND und ODER sind immer farbig, die gewählte Verknüpfung kräftig, die andere gedämpft.
- Regel-Editor: Kunden- und Standortauswahl mit Suche direkt im Feld, Haken in der Liste, Pfeiltasten, „Auswahl leeren“ und Rücktaste zum Entfernen. Die Liste bleibt beim Auswählen offen. „Für alle Kunden“ bzw. „Für alle Standorte“ einschalten leert die Auswahl darunter.
- Regel-Editor: Die Vorschau rechnet bei jeder Änderung sofort neu, der Knopf „Neu berechnen“ ist weg.
- Den Agent gibt es nur noch über „Agent installieren“ unten links. Die Seite „Agent-Pakete“ und der Knopf in der Geräteliste sind weg; „Agent für diesen Standort“ öffnet den Dialog mit dem Standort vorausgewählt. Alte Links auf /install öffnen den Dialog.

### Hinweise
- Netzwerkgerät-Kategorie fehlt weiter als Filterfeld: Bastion verwaltet noch keine Netzwerkgeräte (SNMP).
- Checks und Alarme sind pausiert.
- Datenbank-Migration: neue Spalten am Gerät (Laptop, OU, Rollen) und Tabellen für eigene Felder. Läuft beim Start automatisch.

## [0.28.0] - 2026-12-22

### Neu
- Zuweisungen (Automation › Zuweisungen): Regeln wählen Geräte aus, später für Check-Pakete, Jobs und Patch-Richtlinien. Die Liste zeigt Name, Priorität, Typ, Verwendung und Aktiv, mit Suche, Typ-Filter, Duplizieren, Löschen sowie Aktivieren, Deaktivieren und Löschen für markierte Regeln. „Neue Regel“ fragt nur den Namen ab und öffnet dann den Editor.
- Regel-Editor: Name, Priorität (0–1000, Standard 100), Typ (Patch, Monitoring, Job, Antivirus, Alle), Aktiv, „Für alle Kunden“ oder eine Kundenauswahl und bei genau einem Kunden die Standorte. Oben stehen „Wird verwendet in“ und „Betroffene Geräte“, unten eine Vorschau „x von y Geräten getroffen“ mit Suche, die sich bei jeder Änderung neu berechnet.
- Filter mit beliebig verschachtelten Gruppen, je Gruppe UND oder ODER. Bedingungen und Gruppen lassen sich löschen und am Griff per Drag & Drop verschieben, auch in andere Gruppen. Eine Gruppe lässt sich nicht in sich selbst ziehen.
- Filterfelder: Gerätename, Geräteklasse, Betriebssystem, Hersteller, Modell, Virtuelle Maschine (erkannt an Hersteller und Modell), Anwendung, Software mit Version, Dienstname, Domäne/Arbeitsgruppe, Geräte-ID, Geräte-Tags, Kundenname, Standort-Name und Mitglied von Regel. Vergleiche: ist (nicht) gleich, ist eines/keines von, enthält (nicht), beginnt (nicht) mit, endet (nicht) auf, ist (nicht) leer; bei Versionen mindestens, höchstens, neuer als und älter als.
- Neue Rechte „Zuweisungen ansehen“ und „Zuweisungen bearbeiten“. Anlegen, Ändern, Duplizieren und Löschen stehen im Activity Feed.
- Überall in der Oberfläche öffnet ein Klick auf eine freie Stelle einer Tabellenzeile den Eintrag (Geräte, Kunden, Standorte, Benutzer, Gruppen, Zuweisungen). Strg- oder Mittelklick öffnet einen neuen Tab. Kästchen, Links und Knöpfe behalten ihre Funktion.

### Hinweise
- Check-Pakete sind als Reiter vorhanden und kommen mit den Checks im Agent. Bis dahin verwendet noch nichts die Regeln.
- Noch nicht als Filterfeld: Ist Laptop, Netzwerkgerät-Kategorie, Rolle/Feature, AD-Organisationseinheit, Kundennummer, Kunden-Tags, Kunde scharfgeschaltet und Eigene Felder. Dafür sammelt Bastion noch keine Daten. Aus demselben Grund fehlt „Kunden per Tag“.

## [0.27.0] - 2026-12-22

### Neu
- Cockpit (Überblick › Cockpit): Begrüßung, Leiste „Updates ausstehend“ (System- und Anwendungs-Updates, Klick zeigt die Geräte), Kacheln Geräte gesamt, Online-Geräte mit Verlauf, Server offline, Clients offline, Kunden, Agent beeinträchtigt, In Wartung, Neue Geräte und Entfernte Geräte (30 Tage). Die Kacheln öffnen die passend gefilterte Geräteliste. Dazu der Heartbeat-Verlauf der letzten 24 Stunden mit Durchschnitt und Tabelle sowie die Status-Verteilung als Ring. „Anpassen“ blendet Kacheln aus (im Browser gespeichert). Es zählt nur, was der Benutzer sehen darf.
- Agent: Sucht alle 12 Stunden im Hintergrund nach Updates und meldet die Anzahl mit dem Inventar. Unter Windows zählen Windows-Updates und Anwendungs-Updates (winget, Chocolatey) getrennt, unter Linux und macOS die Paket-Updates.
- Geräteübersicht: Schnellfilter „Updates ausstehend“ und Badge „↑ Anzahl“ in der Spalte Agent.
- Dateibrowser, Eigenschaften: Berechtigungen als Tabelle mit Konto, Rechten und Art (Zulassen/Verweigern, geerbt). Unter Windows die ACL, unter Linux und macOS Besitzer, Gruppe und rwx, unter Linux auch POSIX-ACLs (getfacl). Mit dem Recht „Dateien bearbeiten“ lassen sich „Schreibgeschützt“ und unter Windows „Versteckt“ ändern, das steht im Activity Feed.

### Geändert
- Eigenschaften eines Ordners berechnen die Größe erst auf Klick („Größe berechnen“), dadurch öffnet sich der Dialog sofort.

## [0.26.0] - 2026-12-22

### Neu
- Geräteübersicht neu aufgebaut: Schnellfilter „Nur Workstations“, „Nur Server“, „Nur Online“, „Agent-Probleme“ (Agent veraltet, wiederholte Fehler oder wird entfernt) und „In Wartung“, jeweils mit Anzahl. Dazu eine Suche über alle Spalten, Filter nach Kunde/Standort und Geräte-Tag sowie „Filter zurücksetzen“.
- Tabelle mit den Spalten Name (mit Tags), Kunde, Standort, Letzter Benutzer, Klasse, Status, Betriebssystem, IP-Adresse, Agent und Letzter Heartbeat. Ein Klick auf einen Spaltenkopf sortiert, das Trichter-Symbol filtert nach Werten. Unten lässt sich die Anzahl pro Seite wählen und blättern. Ein Klick auf ein Tag filtert danach.
- Aktionen für markierte Geräte: Entfernen (wahlweise mit Deinstallation des Agents, Bestätigung mit „entfernen“), Wartungsmodus, Tags hinzufügen oder entfernen, Standort ändern und „Ausführen“ (Inventarisieren, Agent aktualisieren, Sofort neu starten, Sofort herunterfahren). Jedes Gerät wird gegen die Rechte seines Kunden geprüft, alles landet im Activity Feed.
- „Vorlagen“ speichern die aktuellen Filter unter einem Namen (im Browser). Filter und Sortierung bleiben beim nächsten Aufruf erhalten.
- Reiter „Benutzer“: Ist das Gerät offline, zeigt er die Benutzer aus der letzten Inventarisierung mit Zeitstempel, so wie die Dienste. Ändern geht erst wieder online. Die Benutzer kommen mit jedem Inventar, auf Domänencontrollern die AD-Benutzer (höchstens 2.000).
- Geräteseite: Oben rechts blättert „2 von 4“ zum vorherigen bzw. nächsten Gerät der gefilterten Liste.

### Geändert
- Die Liste lädt alle 15 Sekunden nur noch die Daten nach statt der ganzen Seite. Markierungen bleiben dabei erhalten.

### Hinweise
- Noch nicht enthalten: Spalte und Filter „Checks“, Kunden-Tags, „Eigenes Feld setzen“ und „Netzwerkgerät hinzufügen“. Sie kommen mit Checks und den weiteren Funktionen.

## [0.25.0] - 2026-12-22

### Neu
- Globale Suche: Strg+K (am Mac Cmd+K) oder die Lupe oben rechts öffnet ein Suchfenster über der abgedunkelten Seite. Ohne Eingabe zeigt es „Springe zu“ mit den vorhandenen Bereichen, beim Tippen Treffer zu Geräten (Name, letzter Benutzer, Seriennummer, öffentliche IP, mit Online-Punkt), Kunden, Standorten, Benutzern und Gruppen. Es erscheint nur, was der angemeldete Benutzer sehen darf. Pfeiltasten und Enter wählen aus, Strg+Enter öffnet in einem neuen Tab.

### Geändert
- Rückfragen und Eingaben erscheinen als Dialog im Bastion-Design statt als Browserfenster, auf allen Seiten und in den Popup-Fenstern (Dateibrowser, Registrierung, Fernwartung). Gefährliche Aktionen haben einen roten Knopf mit dem passenden Verb, z. B. „Löschen“ oder „Widerrufen“.

## [0.24.0] - 2026-12-22

### Neu
- Wake-on-LAN: Statt sofort zu senden, öffnet sich ein Dialog „Senden über“. Zur Auswahl stehen alle Geräte des Kunden, die gerade online sind, nach Standort gruppiert, auch an anderen Standorten. „Automatisch“ verhält sich wie bisher (Geräte am selben Standort oder im selben Netz).
- Sendet ein Gerät an einem anderen Standort, geht das Weckpaket zusätzlich gerichtet an die zuletzt gemeldeten IP-Adressen des Zielgeräts und deren /24-Broadcast.

### Hinweise
- Über Standortgrenzen hinweg kommt das Paket nur an, wenn Router bzw. VPN gerichtete Broadcasts (UDP 9/7) ins Zielnetz weiterleiten.
- Der Server lässt als Sender nur Geräte desselben Kunden (oder derselben öffentlichen IP) zu, die online sind.

## [0.23.0] - 2026-12-22

### Neu
- Dialog „Software installieren“: Ein Klick auf das Installieren-Symbol öffnet eine Detailansicht mit „Version“ (Standard „Neueste“, sonst eine Liste der verfügbaren Versionen bei winget, Chocolatey, apt, dnf und zypper) und „Ausführen als“ (Standard „System (Dienstkonto)“, bei winget auch „Angemeldeter Benutzer“ mit Benutzerinstallation).
- „Laufende und abgeschlossene Installationen“: Jede Installation, Aktualisierung und Deinstallation erscheint mit Paketverwaltung, Status (Ladekreis, Haken oder Kreuz) und der Konsolenausgabe, die live mitläuft. Die Ausgabe lässt sich ein- und ausklappen, fertige Einträge lassen sich entfernen. Mehrere Aufträge laufen nacheinander. Am Ende kommt eine Benachrichtigung oben rechts, auch wenn der Dialog geschlossen ist.
- Reiter „Software“: In der Spalte „Update“ steht „↑ neue Version“ mit dem Knopf „Aktualisieren“, der das Update direkt installiert und die Ausgabe zeigt. Von winget oder Chocolatey erkannte Anwendungen tragen in „Quelle“ ein entsprechendes Badge. Die Spalte gibt es jetzt auch unter Linux und macOS.
- Kopf der Geräteseite: Steht ein Neustart aus, erscheint das Badge „Neustart ausstehend“, die Gründe zeigt der Hinweis beim Darüberfahren.

### Geändert
- „Aktualisieren“ in der Liste „Updates verfügbar“ startet ohne Rückfrage.

### Hinweise
- „Angemeldeter Benutzer“ (winget in der Sitzung am Bildschirm) ist auf echtem Windows noch nicht getestet. Getestet: Detailansicht, Versionen und Ausgabe mit apt.

## [0.22.1] - 2026-12-22

### Behoben
- Dialog „Software installieren“: Der Fortschrittsbalken während einer Installation war rund 240 Pixel hoch statt ein schmaler Streifen. Er ist jetzt schmal und läuft hin und her, solange der Auftrag läuft.

## [0.22.0] - 2026-12-22

### Neu
- Reiter „Docker“ auf Linux-Geräten mit Docker: Container mit Status, Image, Ports, CPU und RAM, Compose-Projekt und Health. Starten, stoppen, neu starten, anhalten und fortsetzen. Logs mit wählbarer Zeilenzahl und Mitlaufen.
- Reiter „Proxmox“ nur auf Proxmox-VE-Hosts: VMs und Container (LXC) mit Status, CPU, RAM, Disk, Laufzeit, Tags und Vorlagen. Starten, herunterfahren, ausschalten, neu starten, anhalten und fortsetzen. Snapshots anlegen, zurücksetzen und löschen. Ein Proxmox-Host mit Docker zeigt beide Reiter.
- VM-Konsolen: Proxmox-VMs im eigenen Fenster über noVNC (der Agent öffnet per vncproxy einen Einmal-Zugang), Proxmox-Container als Terminal (pct enter). Hyper-V: Knopf „Konsole“ startet vmconnect auf dem Host und öffnet die Fernwartung.
- Dialog „Software installieren“ im „…“-Menü: Reiter je Paketverwaltung mit Suche, „Installieren“, „Updates verfügbar“ mit „Aktualisieren“ und Deinstallieren. Windows: winget und Chocolatey. Linux: apt, dnf, zypper oder pacman, je nachdem, was vorhanden ist. macOS: Homebrew (Formeln und Apps).
- Fehlt die Paketverwaltung, zeigt der Dialog den Hinweis „Kein Paket-Manager auf diesem Gerät“ mit „Jetzt installieren“: Chocolatey (offizielles Skript), winget (offizielles Release von GitHub, ab Windows 10 1809 bzw. Server 2019), Homebrew (offizielles .pkg von GitHub, Besitzer wird der angemeldete Benutzer).
- Updates unter Windows auch über winget und Chocolatey: Die Liste zeigt „Installiert: alt → neu“ und je Zeile „Aktualisieren“. Im Reiter „Software“ gibt es die Spalte „Update“.
- Updates unter Linux auch mit zypper und pacman, unter macOS mit Homebrew.
- Neue Rechte (nur Administratoren haben sie sofort): Docker ansehen/steuern, Proxmox ansehen/steuern/Snapshots/Konsole, Hyper-V-Konsole, Software installieren.

### Geändert
- Meldungen erscheinen jetzt als Benachrichtigung oben rechts statt als Balken über der Seite. Sie fliegen von rechts herein, stapeln sich untereinander, zeigen auf der Geräteseite den Gerätenamen als Titel, haben einen farbigen Rand (grün für Erfolg, rot für Fehler) und ein X zum Schließen. Nach 5 Sekunden verschwinden sie von selbst (Fehler nach 8), solange die Maus darüber steht, bleiben sie stehen.
- Nach „Jetzt inventarisieren“ lädt die Geräteseite die neuen Daten nach einigen Sekunden selbst nach (nicht, solange ein Dialog offen ist oder etwas eingegeben wird).

### Hinweise
- noVNC 1.7.0 (MPL-2.0) liegt unverändert unter wwwroot/lib/novnc.
- Auf echter Hardware noch nicht getestet: Proxmox (getestet mit nachgebautem pvesh und einem VNC-Server), Hyper-V-Konsole, winget, Chocolatey, zypper, pacman und Homebrew. Getestet: Docker, apt.
- winget läuft als SYSTEM und sieht nur maschinenweite Installationen. Homebrew läuft als Besitzer der Brew-Installation, weil brew root ablehnt. Unter Arch heißt „Aktualisieren“ ein ganzes Systemupdate (pacman -Syu).

## [0.21.0] - 2026-12-22

### Neu
- Reiter „Hardware“ ausgebaut: „Firmware & Mainboard“ mit CPU, logischen und physischen Kernen, CPU-Sockeln, Architektur, BIOS-Hersteller, -Version und -Datum, Mainboard-Hersteller, -Modell und -Seriennummer sowie der Grafikkarte. Dazu die Tabellen „Netzwerkadapter“ (Typ, Status, MAC, IPv4 und IPv6, Gateway, DNS-Server, Geschwindigkeit, DHCP, Metrik, primärer Adapter markiert), „Arbeitsspeicher“ (Slot, Kapazität, Typ, Takt, Hersteller, Teilenummer) und „Monitore“ (Auflösung, Bildrate, Hersteller, Anschluss, Seriennummer, Diagonale). Alle Tabellen lassen sich sortieren. Die Daten kommen mit der Inventarisierung.
- Lokale Benutzer lassen sich löschen (nicht die integrierten Konten, der Benutzerordner bleibt erhalten).
- Beim Anlegen und beim Zurücksetzen des Kennworts gibt es die Option „Kennwort läuft nie ab“, auch für AD-Benutzer auf Domänencontrollern. Die Liste zeigt solche Konten an.

### Geändert
- Linux-Geräte gelten immer als Server (über „Gerätetyp“ im „…“-Menü weiter änderbar).
- Unter Linux bietet „Shell starten“ nur noch bash und sh an, keine PowerShell 7.
- Im Dialog „Agent installieren“ gibt es nur noch die Gültigkeit in Tagen (0 = unbegrenzt, sonst 1 bis 365). Das Feld für die Höchstzahl an Geräten ist entfallen.
- Auf der Seite „Installations-Tokens“ ist der Knopf „Agent-Pakete“ entfallen.

### Hinweise
- Arbeitsspeicher-Riegel unter Linux nur, wenn dmidecode installiert ist.
- Die Hardware-Angaben unter Windows (WMI, EDID der Monitore aus der Registrierung) sind auf echtem Windows noch nicht getestet.
- Neue Spalten in agents, die Migration läuft beim Start automatisch.

## [0.20.0] - 2026-12-22

### Neu
- Reiter „Benutzer“: lokale Benutzer mit vollständigem Namen, Status, Admin-Rechten, letzter Kennwortänderung und letzter Anmeldung. Benutzer anlegen (mit Kennwort-Generator, optional als Administrator, Kennwortwechsel bei der nächsten Anmeldung), Kennwort zurücksetzen, Admin-Rechte geben oder entziehen, aktivieren und deaktivieren. Unter Windows und Linux.
- Auf Domänencontrollern zeigt der Reiter stattdessen die AD-Benutzer mit Organisationseinheit, Sperrstatus und Domänen-Admins. Dort lassen sich Kennwörter zurücksetzen (optional mit Wechsel bei der nächsten Anmeldung), gesperrte Konten entsperren und Konten aktivieren oder deaktivieren.
- Reiter „Updates“: verfügbare Updates mit KB-Nummer, Kategorie, Schweregrad und Größe sowie der Verlauf der installierten Updates. Suchen und alle oder ausgewählte Updates installieren, mit Fortschritt; Hinweis bei ausstehendem Neustart und auf die Update-Quelle (WSUS, Microsoft Update). Windows über den Windows-Update-Dienst, Linux über apt bzw. dnf.
- Software und Dienste kommen jetzt mit der Inventarisierung und werden auf dem Server gespeichert. Der Reiter „Software“ ist dadurch sofort da und auch bei Geräten, die offline sind. „Neu laden“ holt die Liste direkt vom Gerät, nach einer Deinstallation aktualisiert sie sich von selbst. „Dienste“ zeigt online weiterhin den Live-Stand, offline den Stand der letzten Inventarisierung.
- Software: neue Spalte „Bereich“ mit „Maschine“ oder „Benutzer NAME“. Ist eine Anwendung bei mehreren Benutzern installiert, steht sie für jeden Benutzer in einer eigenen Zeile. Erfasst werden auch Benutzer, die gerade nicht angemeldet sind. Der Installationspfad steht unter dem Namen.
- Neue Seite „Installations-Tokens“: alle Tokens mit Kennung, Kunde, Standort, System, Ablauf, Verwendungen und Status. Suchen, sortieren, nach Kunde, Standort und Status filtern, seitenweise anzeigen, widerrufen, löschen und „Ungültige entfernen“. „Token anlegen“ öffnet den Dialog „Agent installieren“.
- Tokens können unbegrenzt gelten (0 Tage) und auf eine Höchstzahl an Geräten beschränkt werden.
- Die bisherige Installationsseite heißt jetzt „Agent-Pakete“.
- „Protokoll“ heißt jetzt „Activity Feed“ und steht oben unter „Überblick“.
- Neue Rechte „Lokale Benutzer ansehen“, „Kennwörter zurücksetzen“, „Lokale Benutzer verwalten“, „Updates ansehen“ und „Updates installieren“. Alle Aktionen stehen im Activity Feed, Kennwörter nie.

### Behoben
- Der Dialog „Agent installieren“ schloss sich auf der Geräteliste nach einigen Sekunden durch das automatische Neuladen. Die Liste lädt jetzt nur noch neu, wenn kein Dialog offen ist und nichts eingegeben wird.
- Die Seitenleiste scrollt nicht mehr mit der Seite weg.
- Lange Deinstallationen brechen nicht mehr nach 45 Sekunden ab, sie laufen im Hintergrund weiter.
- Lange Befehle im Installationsdialog werden umgebrochen statt abgeschnitten.

### Hinweise
- Die neuen Rechte haben zunächst nur Administratoren (Vollzugriff).
- Die Software-Liste füllt sich, sobald ein Agent mit 0.20.0 seine nächste Inventarisierung gemeldet hat. Bis dahin wird sie wie bisher live geholt.
- Neue Spalten in install_tokens und agents, die Migrationen laufen beim Start automatisch.
- Auf echtem Windows und auf Domänencontrollern noch nicht getestet (Benutzer, AD, Windows Update, Profile nicht angemeldeter Benutzer).

## [0.19.0] - 2026-12-22

### Neu
- Reiter „Software“: alle installierten Anwendungen mit Version, Hersteller, Installationsdatum, Größe und Quelle (MSI oder Setup, 32/64 Bit), auch die nur für einen angemeldeten Benutzer installierten. Suchen, filtern, sortieren und still deinstallieren (MSI per msiexec, sonst über den stillen Deinstallationsbefehl des Herstellers). Unter Linux die Pakete aus dpkg bzw. rpm (nur Anzeige).
- Reiter „Rollen“ (nur bei Windows Servern): installierte Rollen, Rollendienste und Features, filterbar nach Art.
- Reiter „Hyper-V“ (nur wenn die Rolle installiert ist): alle VMs mit Status, CPU, Arbeitsspeicher, Laufzeit und Prüfpunkten. Starten, Herunterfahren, Ausschalten, Anhalten, Fortsetzen und Zustand speichern. Ein Klick auf eine VM öffnet den Detaildialog mit „Übersicht“ (System mit Gastsystem und FQDN, Generation, Konfigurationsversion, Integrationsdienste, automatische Startaktion; Prozessor; Arbeitsspeicher mit dynamischem Speicher; Netzwerk mit Switch, IPs, MAC und VLAN; Festplatten mit Typ, Größe und Belegung) und „Prüfpunkte“ (anlegen, zurücksetzen, löschen).
- „Agent installieren“ unten in der Seitenleiste: Dialog mit Betriebssystem, Kunde, Standort und Gültigkeit des Tokens (1 bis 365 Tage). „Installer herunterladen“ liefert ein fertiges Skript, „Skript anzeigen“ zeigt Einzeiler, Skript-Adresse, Token, Server und das ganze Skript. Das Skript lädt den passenden Agent, prüft die SHA-256-Prüfsumme, meldet das Gerät am gewählten Standort an und richtet den Dienst ein. Unter Windows fordert es fehlende Administratorrechte selbst per Benutzerkontensteuerung an.
- Befristete Installations-Tokens gelten nur für ihren Standort. Die Seite „Installations-Tokens“ listet alle gültigen Tokens mit Ablauf und Zahl der angemeldeten Geräte, sie lassen sich dort widerrufen.
- Seitenleiste neu gegliedert in „Überblick“, „Kunden & Geräte“, „Automation“ und „Verwaltung“. Die Gruppen lassen sich einklappen, die ganze Leiste über den Pfeil am Rand auf Symbole verkleinern. Geplante Bereiche stehen schon drin und sind als „folgt“ markiert.
- „Zuletzt verwendete Geräte“ in der Seitenleiste, zum Anheften und Entfernen (wird im Browser gespeichert).
- Die Karte „Verfügbarkeit“ lässt sich über den Pfeil rechts einklappen, der Browser merkt sich den Zustand.
- Neue Rechte „Software ansehen“, „Software deinstallieren“, „Rollen und Features ansehen“, „Hyper-V ansehen“, „Hyper-V steuern“ und „Hyper-V-Prüfpunkte verwalten“. Deinstallationen, VM-Aktionen, Prüfpunkte und Installations-Tokens stehen im Protokoll.

### Hinweise
- Die neuen Rechte haben zunächst nur Administratoren (Vollzugriff). Anderen Gruppen unter Benutzer → Gruppen zuweisen.
- Die Reiter „Rollen“ und „Hyper-V“ erscheinen, sobald ein Agent mit 0.19.0 seine nächste Inventarisierung gemeldet hat (stündlich und bei jeder Verbindung, sofort über „Jetzt inventarisieren“ im „…“-Menü).
- Neue Tabelle install_tokens, die Migration läuft beim Start automatisch.

## [0.18.0] - 2026-12-22

### Neu
- Geräteseite mit Reiterleiste. Neu sind die Reiter „Taskmanager“ und „Dienste“, sichtbar je nach Recht.
- Taskmanager (live, alle 2,5 Sekunden): Auslastung von CPU, Arbeitsspeicher, Datenträger und Netzwerk mit Verlauf, alle Prozesse mit PID, CPU-Anteil, Speicher, Benutzer und Sitzung. Sortieren, filtern, anhalten und Prozesse beenden. Kritische Windows-Prozesse (csrss, lsass, winlogon …) und der Agent selbst lassen sich nicht beenden.
- Dienste: alle Dienste mit Anzeigename, Status, Starttyp (auch „Automatisch (verzögert)“) und PID, Filter nach Status und Starttyp, Starten, Stoppen und Neu starten. Unter Linux über systemd. Den Bastion-Agent selbst kann man dort nicht stoppen.
- Neue Rechte „Taskmanager ansehen“, „Prozesse beenden“, „Dienste ansehen“ und „Dienste steuern“. Beenden und Dienststeuerung stehen im Protokoll.

### Geändert
- Gerätetypen: Bastion unterscheidet nur noch Server und Workstation. Laptops zählen als Workstation, auch bei bereits gemeldeten Geräten und unter „Gerätetyp ändern“.

### Hinweise
- Die neuen Rechte haben zunächst nur Administratoren (Vollzugriff). Anderen Gruppen unter Benutzer → Gruppen zuweisen.

## [0.17.1] - 2026-12-22

### Geändert
- Dateibrowser: Markiert wird nur noch über das Kästchen vorne in der Zeile (Umschalt+Klick markiert einen Bereich). Ein Klick auf die Zeile markiert nichts mehr, Doppelklick öffnet wie bisher. Rechtsklick auf eine nicht markierte Zeile gilt nur für diese Zeile.
- Die Aktionsleiste steht immer da („Nichts ausgewählt“, Aktionen ausgegraut), damit die Liste beim Markieren nicht springt.

## [0.17.0] - 2026-12-22

### Neu
- Geräteseite, rechte Spalte nach Vorlage: Agent-Status zeigt „Agent OK“ bzw. „Agent meldet Fehler“ mit Zeitpunkt des letzten Berichts, wiederkehrende Warnungen und Fehler aus dem Agent-Log (mindestens 3-mal in 24 Stunden), den installierten Agent mit Windows-Update-Einstellung (z. B. „Windows-Automatik gesperrt“, „Nur benachrichtigen“, „Update-Dienst deaktiviert“) und die Inventarisierung mit Status „Bereit“ oder „Überfällig“ und letztem Lauf.
- Karte „Neustart-Status“: ausstehender Neustart (Windows-Update, Windows-Komponenten, Dateiersetzungen, Umbenennung; unter Linux /var/run/reboot-required), nächster geplanter Neustart und letzter Start.
- Karte „Ansprechpartner“: fester Ansprechpartner aus den Bastion-Benutzern, Änderungen stehen im Protokoll.
- Speicher: unter Windows auch Partitionen ohne Laufwerksbuchstaben (EFI-Systempartition, Wiederherstellungspartition, sonstige Volumes) mit Kennzeichen SYSTEM und SSD sowie Dateisystem. Laufwerke mit Bezeichnung zeigen den Namen und darunter den Laufwerksbuchstaben.

### Hinweise
- Die neuen Angaben kommen mit dem nächsten Inventar nach dem Agent-Update (spätestens nach einer Stunde oder über „Inventarisieren“).
- Datenbank-Migration `DeviceSidebar` (Spalten `health_json`, `contact_user_id`), läuft beim Start automatisch.

## [0.16.0] - 2026-12-22

### Neu
- Dateibrowser mit Rechtsklick-Menü: Öffnen, Herunterladen (Ordner und Mehrfachauswahl als ZIP), Speicheranalyse, Kopieren, Ausschneiden, Einfügen, Kopieren nach …, Verschieben nach …, Als ZIP packen, Umbenennen, Pfad kopieren, Eigenschaften, Löschen. Rechtsklick auf die freie Fläche: Einfügen, Neuer Ordner, Neu laden, Speicheranalyse, Pfad kopieren, Eigenschaften des Ordners.
- Mehrfachauswahl mit Kästchen, Strg+Klick und Umschalt+Klick, „Alle auswählen“ im Tabellenkopf. Die Aktionsleiste zeigt „N ausgewählt“ mit Herunterladen, Kopieren, Ausschneiden, Kopieren nach, Verschieben nach, Als ZIP packen, Löschen und Auswahl aufheben.
- Kopieren und Verschieben direkt auf dem Gerät. Gleiche Namen bekommen wie im Explorer „ - Kopie“, „ - Kopie (2)“. Ein Ordner lässt sich nicht in sich selbst kopieren.
- Speicheranalyse: Größe aller Unterordner und Dateien als Balken, sortiert nach Größe, mit Klick in Unterordner.
- Eigenschaften: Größe, Anzahl Dateien und Ordner, Datum, Attribute und Besitzer.
- Tastatur im Dateibrowser: Strg+A, Strg+C, Strg+X, Strg+V, Entf, F2, Enter, Rücktaste (Ordner hoch), Esc. Strg+V mit Dateien aus dem Explorer lädt weiterhin hoch.
- Fernwartung: Option „Entfernten Mauszeiger ausblenden“ im Zahnrad-Menü. Der Zeiger des Geräts wird dann nicht ins Bild gezeichnet, am Gerät bleibt er sichtbar.
- Bastion lässt sich als App installieren (Chrome/Edge: Symbol in der Adressleiste oder Menü → „App installieren“). Aus der App öffnen sich Fernwartung, Shell und Dateien als eigene Fenster ohne Adresszeile.

### Geändert
- Fernwartung: Die Kopfleiste ist flacher, der Hinweistext unter dem Bild ist weg.
- Kopieren, Verschieben, Packen und ZIP-Downloads stehen im Protokoll.

### Behoben
- URL im Agentennetz: Oberflächen wie Synology DSM, QNAP und Proxmox blieben weiß oder hingen bei „Loading…“. In der abgeschotteten Ansicht des Tunnels sind Cookies per JavaScript und der lokale Speicher des Browsers gesperrt, die Skripte brachen ab. Beides gibt es jetzt als Ersatz, der an den Tunnel gebunden ist.

### Hinweise
- Durch den Tunnel gehen weiterhin keine WebSockets, z. B. für die VM-Konsole (noVNC) in Proxmox.
- Der lokale Speicher im Tunnel bleibt nur, solange das Tunnelfenster offen ist.

## [0.15.0] - 2026-12-22

### Neu
- PowerShell 7 und ffmpeg werden mitgeliefert: Beide liegen im Server-Image (PowerShell 7.6 portabel, ffmpeg als LGPL-Build ohne x264, nur ffmpeg.exe) und Windows-Agents holen sie nach Installation oder Update im Hintergrund, wenn sie fehlen. Signiert und geprüft wie Agent-Updates, abgelegt im Agent-Ordner (`tools\`), beim Entfernen des Agents mit weg. Bis PowerShell 7 da ist, startet „PowerShell 7“ die Windows PowerShell mit Hinweis. Mit ffmpeg gibt es in der Fernwartung auch VP9 und AV1.
- Fernwartung mit einem Fenster pro Monitor: Beim Ziehen mit gedrückter Maustaste über den Bildrand hinaus geht die Maus auf dem Nachbarmonitor weiter, z. B. um ein Fenster auf den anderen Monitor zu schieben. Kommt die Maus in das andere Monitorfenster, bekommt es auch die Tastatur.

### Geändert
- Zeitleiste der Verfügbarkeit: Kurze Unterbrechungen unter 2 Minuten (Neuverbindung nach Update, Netzwechsel, Server-Neustart) zählen als online. Ein durchgängig erreichbares Gerät erscheint so als ein Zeitraum statt in vielen Stücken.
- Inventarisierung einmal pro Stunde statt alle 15 Minuten (weiterhin zusätzlich bei jeder Verbindung und über „Inventarisieren“).
- Shell-Menü: „cmd“ heißt jetzt „Eingabeaufforderung (cmd)“.

### Behoben
- URL im Agentennetz: Umleitungen auf einen anderen Host (z. B. google.de → www.google.com oder http → https) verließen den Tunnel, der Rahmen zeigte dann „hat die Verbindung abgelehnt“. Andere Hosts laufen jetzt im selben Tunnel weiter, ebenso absolute Links, Bilder, Stylesheets und fetch-Aufrufe dorthin.

### Hinweise
- Das Server-Image wird durch PowerShell 7 und ffmpeg rund 300 MB größer. Beim ersten Bau lädt Docker beides von GitHub, danach kommt es aus dem Cache.
- Sprünge per JavaScript auf einen fremden Host (`location.href = "https://…"`) lassen sich nicht abfangen und landen weiter außerhalb des Tunnels.

## [0.14.0] - 2026-12-22

### Neu
- Fernwartung: Video-Codecs H.264, VP9 und AV1 zusätzlich zu JPEG. Auswahl im Zahnrad-Menü unter „Codec“: „Automatisch“ nimmt H.264, sonst VP9, sonst JPEG. Der Browser dekodiert mit WebCodecs (Chrome, Edge, Firefox ab 130, Safari ab 16.4). Video braucht für bewegte Inhalte nur einen Bruchteil der Bandbreite; nach dem Stillstand wird das Bild noch etwa eine Sekunde nachgeschärft.
- Bitrate-Stufen: Automatisch (nach Auflösung und Bildrate) oder fest 1, 2, 4, 8, 16, 30 Mbit/s. Eine feste Bitrate gilt als echte Obergrenze, auch für JPEG.
- Windows-Agent: H.264 über den eingebauten Encoder von Windows (Media Foundation), ohne Zusatzsoftware. VP9 und AV1 (und H.264 unter Linux/macOS) nutzen ffmpeg, falls auf dem Gerät vorhanden (im PATH oder über die Umgebungsvariable BASTION_FFMPEG).
- Die Statuszeile zeigt den aktiven Codec. Nicht verfügbare Codecs sind im Menü mit Grund gekennzeichnet („nicht auf dem Gerät“ / „nicht im Browser“).

### Hinweise
- Klappt ein Codec auf dem Gerät oder im Browser nicht, schaltet die Fernwartung mit einem Hinweis selbst auf JPEG zurück.
- Der H.264-Weg über Media Foundation ist auf echtem Windows noch ungetestet (hier nur Linux mit ffmpeg und Testbild). Fällt er aus, greift der JPEG-Rückfall.

## [0.13.0] - 2026-12-21

### Neu
- Fernwartung: Dateien übertragen, ohne das Fenster zu wechseln. Dateien auf das Bild ziehen, mit Strg+V einfügen (im Explorer kopierte Dateien) oder über „Dateien hochladen“ auswählen: Sie landen auf dem Desktop des angemeldeten Benutzers bzw. im gewählten Ordner. Seitenleiste „Dateien“ mit Ordnerliste; Doppelklick lädt eine Datei vom Gerät herunter (Browser können Dateien nicht in die lokale Zwischenablage legen).
- Fernwartung: „Jeden Monitor in eigenem Fenster“ im Zahnrad-Menü. Jeder weitere Monitor des Geräts öffnet sich in einem eigenen Fenster; mit der Fensterverwaltung von Chrome/Edge direkt auf deinen weiteren Bildschirmen. Die Maus wechselt einfach mit, wenn du sie ins nächste Fenster bewegst. Titel und Kennzeichnung zeigen, welcher Monitor es ist.
- Strg+V nutzt jetzt das Einfüge-Ereignis des Browsers: Text kommt ohne Berechtigungsabfrage an, kopierte Dateien werden übertragen.

### Hinweise
- Hochladen braucht das Recht „Dateien bearbeiten“, die Seitenleiste „Dateien ansehen“. Übertragungen landen wie im Dateibrowser im Protokoll.

## [0.12.0] - 2026-12-21

### Neu
- „URL im Agentennetz öffnen“ (Menü „Shell starten“): Webseiten von Geräten im Netz des Agents, z. B. Router, Drucker, NAS oder USV, im eigenen Fenster öffnen. Der Agent ruft die Seiten ab und schickt sie über das Relay, am Gerät muss nichts freigegeben werden. Adresszeile mit zuletzt benutzten Zielen, Neu laden, Öffnen in eigenem Tab.
- Links, Weiterleitungen, Formulare, Stylesheets, fetch/XMLHttpRequest und Cookies der Geräte werden auf den Tunnel umgeschrieben, Anmeldungen am Gerät funktionieren. Zertifikatsfehler der Geräte (selbstsigniert) werden nicht beanstandet.
- Abschottung: Die Seiten der Geräte laufen in einer Sandbox mit eigenem Ursprung und kommen nicht an die Bastion-Anmeldung. Bastion-Cookies gehen nie an das Gerät. Zugriff nur über ein zufälliges Token in der Adresse; der Tunnel schließt nach 15 Minuten ohne Nutzung, spätestens nach 8 Stunden oder mit „Schließen“.
- Neues Recht „URL im Agentennetz öffnen“, jeder geöffnete Tunnel landet mit Ziel im Protokoll.

### Bekannte Grenzen
- WebSockets werden noch nicht durchgereicht (manche Oberflächen zeigen dann keine Live-Daten).
- Seiten, die Adressen per JavaScript aus festen Hostnamen zusammenbauen, können am Tunnel vorbeizeigen.

## [0.11.0] - 2026-12-21

### Neu
- Remote-Shell als echtes Terminal wie eine lokale PowerShell: Prompt, Cursor, Farben, Tab-Vervollständigung, Verlauf mit Pfeiltasten, Strg+C bricht den laufenden Befehl ab, Vollbildprogramme funktionieren. Windows nutzt die Pseudo-Konsole (ConPTY, ab Windows 10 1809 / Server 2019), Linux/macOS das Werkzeug `script`; im Browser läuft xterm.js. Strg+C mit Markierung bzw. Rechtsklick kopiert, Strg+V oder Rechtsklick fügt ein.
- Zahnrad im Terminal: Shell wechseln, Schriftgröße, und unter Windows „Ausführen als“ SYSTEM oder als angemeldeter Benutzer (Auswahl, wenn mehrere angemeldet sind).
- Geräteseite: „Shell starten“ als Aufklappmenü mit cmd, Windows PowerShell und PowerShell 7+ (pwsh), dazu Ereignisanzeige und Registrierungs-Editor. „URL im Agentennetz öffnen“ ist schon zu sehen und folgt.
- Ereignisanzeige (Windows) im eigenen Fenster: Windows-Protokolle und Anwendungs-/Dienstprotokolle, Filter nach Ebene, Ereignis-ID und Text, ältere Einträge nachladen, Details mit Meldungstext.
- Registrierungs-Editor (Windows) im eigenen Fenster: Baum, Pfad direkt eingeben (auch HKLM\…), Werte aller gängigen Typen anlegen, bearbeiten und löschen, Schlüssel anlegen und löschen.
- Neue Rechte: „Ereignisanzeige“, „Registrierung ansehen“ und „Registrierung bearbeiten“. Öffnen und jede Änderung landen im Protokoll. Die Startgruppe „Techniker“ bekommt bei neuen Installationen die Ereignisanzeige.
- Dateibrowser: Einfacher Klick markiert, Doppelklick öffnet den Ordner bzw. lädt die Datei herunter. Versteckte und Systemdateien sind standardmäßig ausgeblendet und lassen sich über das Auge oben rechts oder den Hinweis über der Liste einblenden.

### Geändert
- F5 in Fernwartung, Remote-Shell und Dateibrowser baut im selben Fenster eine neue Sitzung auf, statt zur Geräteseite zu springen.
- Agent-Log: sehr lange Ausgaben werden auf die letzten 200.000 Zeichen gekürzt, damit die Antwort sicher ankommt.

## [0.10.0] - 2026-12-21

### Neu
- Remote-Shell als eigenes Fenster: PowerShell oder Eingabeaufforderung (Windows, als SYSTEM), bash oder sh (Linux/macOS, als root). Befehlsverlauf mit ↑/↓, mehrzeilige Eingabe mit Umschalt+Enter, „Abbrechen“ bzw. Strg+C startet die Shell neu. Ohne Terminal-Emulation: Programme mit Rückfragen oder Vollbild funktionieren nicht.
- Dateibrowser als eigenes Fenster: Laufwerke und Ordner durchsuchen, filtern, Dateien herunterladen (bis 2 GB), hochladen (Knopf, Ziehen und Ablegen oder Strg+V mit kopierten Dateien, bis 4 GB), Ordner anlegen, umbenennen, löschen. Hochgeladene Dateien entstehen erst unter einem temporären Namen. Übertragungen mit Fortschritt.
- Neue Rechte: „Remote-Shell“, „Dateien ansehen“ (nur lesen und herunterladen) und „Dateien bearbeiten“. Ohne „Dateien bearbeiten“ filtert der Server schreibende Anfragen heraus. Shell-Start, Downloads, Uploads, Umbenennen und Löschen landen im Protokoll.
- Fernwartung: Bildrate jetzt auch 60 und 90 Bilder/s (die GDI-Aufnahme schafft bei vollem Bild derzeit eher 20–40).

## [0.9.1] - 2026-12-21

### Behoben
- Fernwartung: Nach dem Trennen blieben „Desktop entschlacken“ (schwarzer Hintergrund, keine Animationen) und eine geänderte Bildschirmauflösung aktiv. Der Agent hat den Sitzungs-Helfer sofort beendet, bevor er zurückstellen konnte. Jetzt schließt er erst die Verbindung und wartet bis zu 5 Sekunden, bis der Helfer alles zurückgestellt hat.

## [0.9.0] - 2026-12-21

### Neu
- „…“-Menü auf der Geräteseite: Jetzt inventarisieren, Sofort neu starten, Sofort herunterfahren (beides mit Verzögerung und Hinweis für Benutzer), Wake-on-LAN, Neustart planen, Benachrichtigung an Benutzer, Agent jetzt aktualisieren, Agent-Log abrufen, Gerätetyp ändern, Zeitzone festlegen, Zu anderem Kunden verschieben, Wartungsmodus und Gerät entfernen.
- Geplanter Neustart: Der Server löst ihn zur gewählten Zeit aus und warnt angemeldete Benutzer zwei Minuten vorher. Ist das Gerät offline, wird er bis zu einer Stunde nachgeholt. Hinweis mit „Abbrechen“ auf der Geräteseite.
- Wake-on-LAN: Ein anderes Gerät am selben Standort (oder mit derselben öffentlichen IP), das online ist, sendet das Weckpaket ins lokale Netz.
- Benachrichtigung: Hinweisfenster bei allen angemeldeten Windows-Benutzern (auch Windows Home), unter Linux an alle Terminals.
- Agent-Log: Der Agent hält die letzten 2000 Log-Zeilen im Speicher. Ansicht mit Download auf eigener Seite.
- Wartungsmodus mit Dauer und Notiz, Kennzeichnung auf der Geräteseite.
- Hardware-Reiter: Netzwerkkarten mit MAC- und IPv4-Adressen (der Agent meldet sie jetzt im Inventar).
- Neue Rechte, je Kunde beschränkbar: Inventar anfordern, Neustarten und Herunterfahren, Benachrichtigung senden, Geräteeinstellungen ändern, Wartungsmodus, Agent aktualisieren, Agent-Log abrufen. Alle Aktionen landen im Protokoll. Bestehende Gruppen bekommen die neuen Rechte nicht automatisch, Vollzugriff deckt sie ab.

### Noch nicht möglich (im Menü als „folgt“ markiert)
- Software installieren, Neuer Job, Skript ausführen und Alle Checks ausführen: Dafür fehlen noch Softwareverteilung, Jobs, signierte Skripte und Checks.
- BitLocker-Wiederherstellungsschlüssel und Fremd-Fernwartungstools sind nicht eingeplant.

## [0.8.0] - 2026-12-21

### Neu
- Fernwartung: Einstellungs-Panel über das Zahnrad mit Übertragungsgröße (Original, bis 1080p/720p/540p), Qualität, Bildrate, Monitorwahl, Ziel-Sitzung, Originalgröße 1:1, Bildschirmauflösung am Gerät (wird beim Trennen zurückgestellt) und „Desktop entschlacken“ (Hintergrundbild und Animationen aus, ebenfalls mit Rückstellung). Die Einstellungen merkt sich der Browser.
- Fernwartung: Zwischenablage in beide Richtungen. Strg+V fügt die lokale Zwischenablage auf dem Gerät ein, auf dem Gerät Kopiertes landet lokal.
- Fernwartung: Menü mit Tastenkombinationen (Strg+Alt+Entf, Strg+Umschalt+Esc, Windows-Taste, Win+R/E/D/X, Alt+Tab, Alt+F4, Strg+Esc, Druck, Win+Umschalt+S), „Text senden“ (in die Zwischenablage des Geräts oder unabhängig vom Tastaturlayout eintippen) und „Gerät sperren“.
- Fernwartung: Kopfleiste zeigt Auflösung, Codec, Bilder pro Sekunde, Bandbreite und Sitzungsdauer.
- Verfügbarkeit: Hinweise beim Darüberfahren. Tagesbalken zeigen Datum, Prozent, Online-Zeit und Ausfallzeit, Abschnitte der Zeitleisten Status, Von–Bis und Dauer.

### Behoben
- Fernwartung: Nach Strg+Alt+Entf blieb „Bildschirm nicht verfügbar: Zugriff verweigert“ stehen. Der Helfer öffnet den Eingabedesktop nach einem Fehler neu und die Meldung verschwindet, sobald wieder Bilder kommen.
- Fernwartung: Im maximierten Fenster wurde das Bild in der Höhe nicht eingepasst und unten abgeschnitten.

### Noch offen
- Videokodierung (H.264), virtuelles Display, Datei-Upload per Ziehen und Ablegen, Bildaufnahme unter Linux und macOS.

## [0.7.0] - 2026-12-21

### Neu
- Benutzerverwaltung: beliebig viele Benutzer mit eigenem Passwort, Anzeigename und E-Mail. Benutzer lassen sich deaktivieren, Passwörter zurücksetzen (auf Wunsch mit Pflicht zum Ändern bei der nächsten Anmeldung).
- Gruppen: Benutzer in Gruppen sammeln, Rechte an Gruppen oder direkt an Benutzer vergeben. Startgruppen „Administratoren“, „Techniker“ und „Nur lesen“.
- Feine Rechte je Funktion: Geräte ansehen, bearbeiten, entfernen, Agent deinstallieren, Bildschirm ansehen, Gerät steuern, Kunden ansehen, bearbeiten, anlegen, löschen, Agent installieren, Tokens erneuern, Benutzer ansehen und verwalten, Protokoll ansehen sowie Vollzugriff. Die meisten Rechte lassen sich auf einzelne Kunden beschränken. Menüs, Knöpfe und Listen zeigen nur, was der Benutzer darf.
- Fernwartung „nur ansehen“: Ohne das Recht „Gerät steuern“ filtert der Server Maus, Tastatur und Strg+Alt+Entf heraus.
- Zwei-Faktor-Anmeldung mit Authenticator-App (TOTP), Passkeys (WebAuthn) oder beidem, dazu Wiederherstellungscodes. 2FA lässt sich pro Benutzer zur Pflicht machen.
- Seite „Mein Konto“: Profil, Passwort ändern, 2FA einrichten.
- Protokoll: Anmeldungen, Fehlversuche und Änderungen an Benutzern, Rechten, Geräten, Kunden und Standorten, mit Filter (12 Monate).
- Schutz vor Aussperren: Der letzte aktive Benutzer mit Vollzugriff lässt sich nicht löschen, deaktivieren oder entrechten. Notfall-Zurücksetzen über `BASTION_ADMIN_RECOVER=true`.
- Konten sperren sich nach 5 Fehlversuchen für 15 Minuten.
- Die Fernwartung öffnet sich in einem eigenen Fenster ohne Tabs und Menü.

### Geändert
- Das bisherige Admin-Konto aus `BASTION_ADMIN_USER` / `BASTION_ADMIN_PASSWORD` wird beim ersten Start automatisch als Benutzer mit Vollzugriff übernommen. Danach gilt die Benutzerverwaltung, das Passwort in der `.env` wird nicht mehr gebraucht.
- Die Weboberfläche nutzt die volle Bildschirmbreite.
- Das Anmelde-Limit zählt nur noch Formular-Absendungen, nicht mehr Seitenaufrufe.

## [0.6.1] - 2026-12-21

### Neu
- Klick auf einen Tagesbalken der Verfügbarkeit öffnet den Tagesverlauf: Verfügbarkeit und Online-Zeit des Tages, Zeitleiste von 00 bis 24 Uhr und die Ausfälle an diesem Tag. Mit den Pfeilen oder den Pfeiltasten blättert man zum Vortag bzw. Folgetag.

## [0.6.0] - 2026-12-21

### Neu
- Neue Geräteseite: Kopfbereich mit Gerätesymbol, Status, Gerätetyp, Kunde und Standort, Betriebssystem und zuletzt angemeldetem Benutzer. Rechts „Fernwartung“ und ein „…“-Menü (dort jetzt „Gerät entfernen“).
- Reiter „Übersicht“ und „Hardware“.
- Verfügbarkeit: Tagesbalken für 30 Tage, Zeitleiste der letzten 24 Stunden, Gesamtwert und die letzten Ausfälle ab 5 Minuten. Grundlage ist der neue Verbindungsverlauf, den der Server ab dieser Version mitschreibt (90 Tage).
- Allgemeine Informationen: Gerätetyp, Version und Build des Betriebssystems, Systemstart, Zeitzone, Hersteller, Modell, Seriennummer und Domäne bzw. Arbeitsgruppe.
- Kacheln für Agent-Status, Standort (direkt umstellbar), Tags, Notizen und Speicher (Belegung je Laufwerk).
- Der Agent meldet dafür zusätzlich Hersteller, Modell, Seriennummer, angemeldeten Benutzer, Startzeit und Laufwerke (Windows über WMI).

## [0.5.0] - 2026-12-21

### Neu
- Geräte entfernen: Auf der Geräteseite gibt es „Gerät entfernen“. Ein Dialog erklärt die Folgen, zum Bestätigen muss man „entfernen“ eintippen.
- Optional deinstalliert sich der Agent dabei vollständig (Dienst, Programm, Konfiguration und Zugangsdaten), unter Windows, Linux und macOS.
- Offline-Geräte werden als „Wird entfernt“ vorgemerkt und deinstallieren sich bei der nächsten Meldung. Meldet sich ein Gerät 7 Tage lang nicht, wird nur der Eintrag gelöscht. Die Frist lässt sich mit `Bastion__RemovalGracePeriod` ändern. Ein vorgemerktes Entfernen lässt sich abbrechen.

### Geändert
- Der Agent verbindet sich nach einem Abbruch über seine eigene Schleife neu und merkt dadurch sofort, wenn der Server ihn nicht mehr kennt. Wird ein Gerät ohne Deinstallation entfernt, meldet sich ein weiterlaufender Agent gleich als neues Gerät an.

## [0.4.1] - 2026-12-21

### Behoben
- Docker-Image: Ohne `--build-arg VERSION=…` wurden Server und Agents fälschlich als Version 0.1.0 gebaut. Jetzt gilt ohne Build-Argument die Version aus `Directory.Build.props`. Agents, die als 0.1.0 installiert wurden, enthalten bereits das Auto-Update und aktualisieren sich mit diesem Image selbst auf 0.4.1.

## [0.4.0] - 2026-12-21

### Neu
- Bildschirm-Fernwartung im Browser (vorerst Windows): Auf der Geräteseite startet „Fernwartung“ eine Sitzung mit Bild, Maus und Tastatur. Alles läuft über denselben HTTPS-Port wie die Weboberfläche, der Server reicht die Daten nur durch. Kein MeshCentral, kein zusätzlicher Port.
- Die Fernwartung zeigt alle Monitore samt Mauszeiger und funktioniert auch auf Anmelde-, Sperr- und UAC-Bildschirm. Knopf für Strg+Alt+Entf, Qualitätsstufen, Einpassen und Vollbild.
- Übertragen werden nur geänderte Bildbereiche als JPEG. Der Agent wartet auf Bestätigungen des Browsers, damit bei langsamer Leitung nichts hinterherläuft.
- Automatische Agent-Updates: Agents aktualisieren sich selbst auf die Version des Servers. Updates sind mit einem Ed25519-Schlüssel des Servers signiert, den sich jeder Agent beim ersten Verbinden merkt. Der Agent prüft außerdem die Prüfsumme und startet die neue Version einmal zur Probe, bevor er sie installiert.
- Auf der Geräteseite steht, wenn ein Agent-Update ansteht.
- Neue Einstellung `BASTION_AGENT_AUTO_UPDATE` (Standard `true`) zum Abschalten der Auto-Updates.

### Geändert
- Für Strg+Alt+Entf setzt der Agent unter Windows bei Bedarf die Richtlinie `SoftwareSASGeneration` auf „Dienste“.
- Die Agent-Pakete sind durch die Bildkodierung (SkiaSharp) etwas größer.

### Hinweis
- Einmalig müssen alle Agents von Hand auf 0.4.0 gebracht werden (Installationsbefehl erneut ausführen, die Registrierung bleibt erhalten). Danach kommen neue Versionen automatisch.

## [0.3.0] - 2026-12-21

### Neu
- Kunden und Standorte: Neue Seite „Kunden & Standorte“ zum Anlegen, Bearbeiten und Löschen von Kunden und ihren Standorten (mit Adresse und Notizen).
- Jeder Standort hat ein eigenes Enrollment-Token. Auf „Agent installieren“ lässt sich ein Standort wählen, die Befehle enthalten dann dessen Token und neue Geräte erscheinen direkt an diesem Standort. Das Token lässt sich auf der Standortseite erneuern.
- Geräteseite mit allen Details und Auswahl des Standorts. Geräte lassen sich jederzeit einem anderen Standort zuordnen.
- Geräteliste mit Spalte „Kunde / Standort“ und Filter nach Kunde, Standort oder „nicht zugeordnet“.

### Geändert
- Kunden, Standorte und Geräte sind intern nur über IDs verknüpft. Namen lassen sich ändern, ohne dass Zuordnungen verloren gehen.
- `BASTION_ENROLLMENT_TOKEN` ist jetzt optional. Ohne Standort registrierte Geräte erscheinen als „nicht zugeordnet“.
- Kunden mit Standorten und Standorte mit Geräten lassen sich nicht versehentlich löschen.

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
