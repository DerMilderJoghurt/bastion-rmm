# Ende-zu-Ende-Verschlüsselung der Fernwartung

Ab Server 0.113.0 und Agent 0.107.0 handeln Browser und Agent für jede Fernwartung einen eigenen Schlüssel aus. Der Server reicht die Nachrichten weiter, lesen kann er sie nicht.

## Was geschützt ist

- Geschützt: Bild, Maus, Tastatur, Zwischenablage, Einstellungen und alle Meldungen einer Fernwartung.
- Nicht geschützt, sondern wie bisher bis zum Server verschlüsselt (TLS): Dateiübertragung, Hintergrundmodus, Shell, Ereignisse und die übrigen Werkzeuge. Dort prüft und protokolliert der Server einzelne Anfragen.
- Der Browser gibt die nötigen Funktionen nur über HTTPS her. Ohne HTTPS läuft die Fernwartung unverschlüsselt weiter, und das Schild-Symbol sagt das.

## Grenzen

Das Programm im Browser kommt vom Bastion-Server. Wer den Server übernimmt, kann ein verändertes Programm ausliefern. Gegen reines Mitlesen und gegen einen Lauscher auf dem Weg hilft die Verschlüsselung, gegen einen übernommenen Server nur, solange dessen Seiten noch echt sind. Zwei Dinge machen einen Angriff auffällig:

- **Sicherheitscode:** sechs Ziffern, im Browser am Schild-Symbol und am Gerät in der Meldung zur Fernwartung. Sind sie gleich, sitzt niemand dazwischen.
- **Schlüssel des Geräts:** Der Browser merkt ihn sich beim ersten Verbinden. Ist er später ein anderer, fragt der Browser nach, bevor er etwas schickt. Nach einer Neuinstallation des Agents ist das normal.

## Ablauf

Alle Schlüssel liegen auf der Kurve P-256, Punkte stehen unkomprimiert (65 Byte) und in Base64 im JSON. Nachrichten des Austauschs beginnen mit `0x7E`, `sitzung` ist die Kennung der Sitzung ohne Striche in Kleinbuchstaben.

1. Browser: `{"v":1,"commit":SHA256(pubB)}`. Er legt sich damit auf seinen Schlüssel fest, ohne ihn zu zeigen. Sonst könnte jemand dazwischen so lange probieren, bis der Code passt.
2. Agent: `{"v":1,"pub":pubA,"id":Geräteschlüssel,"sig":Unterschrift}`. Unterschrieben (ECDSA, SHA-256, 64 Byte r‖s) ist `"bastion-e2e-1" ‖ sitzung ‖ commit ‖ pubA`.
3. Browser: prüft Unterschrift und Geräteschlüssel, dann `{"v":1,"pub":pubB}`. Der Agent prüft `pubB` gegen die Zusage aus Schritt 1.

Kann der Browser nicht verschlüsseln, schickt er `{"v":0}`, danach geht es ohne weiter. Das entscheidet nur der Browser.

Aus dem gemeinsamen Geheimnis (ECDH, x-Koordinate) entstehen mit HKDF-SHA256 und dem Salz `SHA256(sitzung ‖ pubB ‖ pubA)`:

| Info | Zweck |
|---|---|
| `bastion-e2e-1 agent` | 32 Byte, Agent → Browser |
| `bastion-e2e-1 browser` | 32 Byte, Browser → Agent |
| `bastion-e2e-1 code` | 4 Byte (Big Endian) modulo 1.000.000 = Sicherheitscode |

Jede weitere Nachricht: `0x7F`, Zähler (u64, Big Endian, ab 1), AES-256-GCM über die eigentliche Nachricht samt Typ, 16 Byte Prüfsumme. Die Nonce sind vier Nullbytes und der Zähler. Fehlt eine Nummer, kommt eine doppelt oder stimmt die Prüfsumme nicht, trennt die Seite.

## Wer jetzt prüft

Weil der Server nicht mehr hineinsieht, setzt der **Agent** durch, was ein Benutzer nicht darf: „nur ansehen“ und die gesperrten Arten von Nachrichten (`Deny` in `RemoteDesktopRequest`). Eingabesperre und Aufnahme meldet der Agent dem Server für den Activity Feed.

## Im Code

`Remote/RemoteSeal.cs` (Agent für Windows), `unix/screen/seal.go` (Linux, Mac), `wwwroot/js/remote-seal.js` (Browser). Alle drei müssen gleich rechnen, die Tests prüfen es mit denselben festen Werten.
