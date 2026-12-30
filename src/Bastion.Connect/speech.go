package main

import (
	"regexp"
	"slices"
	"strings"
	"sync"
	"sync/atomic"
)

// Sprache der Fenster und Menüs von Bastion Connect (ab 1.17.0). Im Programm steht Deutsch, auch in Fehlern: Sie gehen genauso an
// den Server, und der übersetzt für seine Benutzer selbst. Erst was hier zu sehen ist, geht durch tr.

const (
	speechUnknown = iota
	speechGerman
	speechEnglish
)

var speech atomic.Int32

func setSpeech(english bool) {
	if english {
		speech.Store(speechEnglish)
	} else {
		speech.Store(speechGerman)
	}
}

func inEnglish() bool {
	if speech.Load() == speechUnknown {
		setSpeech(deviceLook().English)
	}
	return speech.Load() == speechEnglish
}

// tr liefert den Text in der Sprache des Geräts. Unbekanntes bleibt, wie es ist.
func tr(text string) string {
	if text == "" || !inEnglish() {
		return text
	}
	return toEnglish(text)
}

func toEnglish(text string) string {
	if e, ok := connectEnglish[text]; ok {
		return e
	}
	if e, ok := english[text]; ok {
		return e
	}
	for _, p := range connectPatterns() {
		m := p.find.FindStringSubmatch(text)
		if m == nil {
			continue
		}
		out := p.english
		for _, value := range m[1:] {
			out = strings.Replace(out, "%s", toEnglish(value), 1)
		}
		return out
	}
	return text
}

type speechPattern struct {
	find    *regexp.Regexp
	english string
	length  int
}

// connectPatterns sind die Texte mit einem Platz für Werte, die genauesten zuerst.
var connectPatterns = sync.OnceValue(func() (out []speechPattern) {
	for german, e := range connectEnglish {
		if strings.Contains(german, "%s") {
			find := regexp.MustCompile(`(?s)^` + strings.ReplaceAll(regexp.QuoteMeta(german), "%s", "(.+?)") + `$`)
			out = append(out, speechPattern{find, e, len(german)})
		}
	}
	slices.SortFunc(out, func(a, b speechPattern) int {
		if a.length != b.length {
			return b.length - a.length
		}
		return strings.Compare(a.find.String(), b.find.String())
	})
	return out
})

// spoken übersetzt ein Fenster von Bastion Connect. Zeilen mit Namen und Adressen bleiben.
func (v View) spoken() View {
	v.Heading, v.Text, v.Note, v.Step = tr(v.Heading), tr(v.Text), tr(v.Note), tr(v.Step)
	v.Buttons, v.Rows = slices.Clone(v.Buttons), slices.Clone(v.Rows)
	for i := range v.Buttons {
		v.Buttons[i].Label = tr(v.Buttons[i].Label)
	}
	for i := range v.Rows {
		v.Rows[i].Label = tr(v.Rows[i].Label)
	}
	return v
}

var connectEnglish = map[string]string{
	// Einrichten
	"%s installieren": "Install %s", "%s reparieren": "Repair %s", "%s aktualisieren": "Update %s", "Installieren": "Install", "Neu installieren": "Reinstall", "Aktualisieren": "Update",
	"Damit öffnest du SSH, RDP und VPN zu deinen Geräten direkt aus Bastion.":    "Lets you open SSH, RDP and VPN to your devices straight from Bastion.",
	"Windows fragt danach einmal nach Administratorrechten.":                     "Windows will then ask once for administrator rights.",
	"Diese Version ist schon installiert. Du kannst sie noch einmal einrichten.": "This version is already installed. You can set it up again.",
	"%s, bisher %s": "%s, currently %s", "Das dauert nur einen Moment.": "This only takes a moment.", "%s ist installiert": "%s is installed", "Fertig": "Done",
	"Klicke in Bastion noch einmal auf den gewünschten Punkt im Menü „VPN“. Dein Browser fragt beim ersten Mal, ob er den Link öffnen darf.": "In Bastion, click the item you want in the “VPN” menu again. The first time, your browser asks whether it may open the link.",
	"%s wird installiert": "Installing %s", "%s wird entfernt": "Removing %s", "%s entfernen?": "Remove %s?", "Entfernen": "Remove", "%s wurde entfernt": "%s was removed",
	"Offene Verbindungen werden dabei getrennt. SSH, RDP und VPN aus Bastion gehen von diesem PC aus danach nur noch, wenn hier ein Bastion-Agent läuft.": "Open connections will be closed. After that, SSH, RDP and VPN from Bastion only work on this PC if a Bastion agent is running here.",
	"Das Setup kannst du jederzeit wieder in Bastion herunterladen.":                                                                                      "You can download the setup from Bastion again at any time.",
	"%s deinstallieren?": "Uninstall %s?", "Deinstallieren": "Uninstall",
	"Überwachung, Fernwartung und Updates über Bastion gehen auf diesem Gerät danach nicht mehr.": "Monitoring, remote support and updates through Bastion will no longer work on this device.",
	"Windows kann danach noch nach Administratorrechten fragen.":                                  "Windows may then ask for administrator rights.",
	"Warte auf deine Zustimmung in Windows":                                                       "Waiting for your approval in Windows", "Installation fehlgeschlagen": "Installation failed", "Nicht installiert": "Not installed", "Noch einmal": "Try again",
	"Frühere Version wird beendet": "Stopping the previous version", "Dateien werden kopiert": "Copying files", "Links werden eingerichtet": "Setting up links", "Dienst wird gestartet": "Starting the service",
	"Dienst wird beendet": "Stopping the service", "Dateien werden entfernt": "Removing files", "Installation fehlgeschlagen. %s": "Installation failed. %s", "Installation fehlgeschlagen: %s": "Installation failed: %s",
	"Der Dienst ließ sich nicht einrichten: %s":                                          "The service could not be set up: %s",
	"Ohne Administratorrechte lässt sich %s nicht installieren.":                         "%s cannot be installed without administrator rights.",
	"Die Installation wurde unerwartet beendet.":                                         "The installation ended unexpectedly.",
	"%s ist hier nicht installiert.":                                                     "%s is not installed here.",
	"In diesem Setup fehlt die Adresse des Servers. Bitte in Bastion neu herunterladen.": "This setup does not contain the server address. Please download it from Bastion again.",
	"Im Paket fehlt die Adresse des Servers. Bitte in Bastion neu herunterladen.":        "This package does not contain the server address. Please download it from Bastion again.",
	"Das Programm liegt nicht in einem App-Paket.":                                       "The program is not inside an app bundle.",

	// Nachfrage vor der ersten Verbindung
	"Verbindung von diesem PC aus erlauben?": "Allow connections from this PC?", "Nicht erlauben": "Don't allow", "Erlauben": "Allow", "Benutzer": "User", "Gerät": "Device",
	"Stimme nur zu, wenn du gerade selbst in Bastion darauf geklickt hast.":                                 "Only agree if you have just clicked it in Bastion yourself.",
	"Danach darf dieser Benutzer von hier aus SSH, RDP und VPN öffnen, ohne dass der PC noch einmal fragt.": "After that, this user may open SSH, RDP and VPN from here without the PC asking again.",
	"Soll das ein Computer von %s werden?":                                                                  "Make this one of %s's computers?", "Dieser Computer": "This computer", "Konto": "Account",
	"Danach darf dieser Benutzer von hier aus SSH, RDP und VPN öffnen, ohne dass der Computer noch einmal fragt.": "After that, this user may open SSH, RDP and VPN from here without the computer asking again.",
	"Computer wird in Bastion eingetragen": "Adding the computer to Bastion",
	"Bei der Installation ist keine Kennung für diesen Computer entstanden. Bitte das Setup noch einmal ausführen.": "The installation did not create an ID for this computer. Please run the setup again.",
	"Bastion hat den Computer nicht eingetragen (Code %s).":                                                         "Bastion did not add the computer (code %s).",

	// Liste der VPNs und Menü am Symbol
	"Bastion VPN: keine Verbindung": "Bastion VPN: no connection", "Bastion VPN: %s Verbindungen": "Bastion VPN: %s connections", "und %s weitere": "and %s more", "Netz %s": "Network %s", "%s hier als %s": "%s here as %s",
	"In Bastion öffnest du es am Gerät im Menü „VPN“.": "Open one in Bastion from the “VPN” menu of a device.", "%s, seit %s": "%s, since %s", "Gerade ist kein VPN offen": "No VPN is open",
	"IP-Adresse kopieren": "Copy IP address", "Verbindungen anzeigen": "Show connections", "%s ist unter %s erreichbar.": "%s can be reached at %s.",

	// Verbindungen
	"Verbindung nicht möglich": "Connection not possible", "Das hat nicht geklappt": "That did not work", "Unbekannter Link.": "Unknown link.", "Unbekannter Aufruf.": "Unknown call.", "Unbekannter Auftrag.": "Unknown request.",
	"Der Server hat etwas anderes geschickt als angefordert.": "The server sent something other than requested.", "Getrennt.": "Disconnected.",
	"Der Bastion-Agent auf diesem PC antwortet nicht.": "The Bastion agent on this PC is not responding.", "Das ist nicht der Bastion-Agent.": "This is not the Bastion agent.",
	"Ungültige Adresse des Servers.": "Invalid server address.", "Ungültiger Benutzername.": "Invalid user name.",
	"%s kennt den Server %s nicht. Bitte das Setup von dort herunterladen und ausführen.": "%s does not know the server %s. Please download and run the setup from there.",
	"%s ist auf dem Gerät nicht erreichbar (Port %s): %s":                                 "%s cannot be reached on the device (port %s): %s",
	"Auf diesem PC ließ sich kein Port öffnen.":                                           "No port could be opened on this PC.",
	"Der Link ist abgelaufen. Bitte in Bastion noch einmal klicken.":                      "The link has expired. Please click it in Bastion again.",
	"Bastion hat die Verbindung abgelehnt. Der Grund steht in Bastion.":                   "Bastion refused the connection. The reason is shown in Bastion.",
	"Bastion ist nicht erreichbar: %s":                                                    "Bastion cannot be reached: %s", "Das Gerät hat sich nicht gemeldet.": "The device did not respond.",
	"Der Server zeigt kein Zertifikat.": "The server does not show a certificate.", "Das Zertifikat wechselt.": "The certificate is changing.",
	"Das Zertifikat des Servers ist nicht das erwartete.": "The server's certificate is not the expected one.", "unerwartete Nachricht": "unexpected message", "Nachricht zu groß": "message too large",
	"Verbindung zu Bastion getrennt.": "The connection to Bastion was lost.", "Die Verbindung wurde getrennt.": "The connection was closed.", "Das Ziel antwortet nicht.": "The target is not responding.",
	"Hier ist nur ein VPN möglich.":                                         "Only a VPN is possible here.",
	"Der Dienst von %s läuft nicht. Bitte das Setup noch einmal ausführen.": "The %s service is not running. Please run the setup again.",
	"Die virtuelle Netzwerkkarte ist ausgefallen.":                          "The virtual network adapter has failed.",
	"Auf diesem PC sind schon %s VPNs offen. Trenne zuerst eins davon.":     "%s VPNs are already open on this PC. Disconnect one of them first.",
	"Der Agent hat kein Netz gemeldet, das sich einbinden lässt.":           "The agent did not report a network that can be connected.",
	"Virtuelle Netzwerkkarte: %s":                                           "Virtual network adapter: %s", "Adresse: %s": "Address: %s", "Routen: %s": "Routes: %s", "Der Dienst braucht root.": "The service needs root.",
	"Auf diesem PC fehlt der SSH-Client von Windows (Einstellungen, Optionale Features, OpenSSH-Client).":                            "The Windows SSH client is missing on this PC (Settings, Optional features, OpenSSH Client).",
	"Auf diesem PC fehlt SSH. Installiere es mit: %s":                                                                                "SSH is missing on this PC. Install it with: %s",
	"Windows hat den Zugang für Remotedesktop nicht angenommen.":                                                                     "Windows did not accept the credentials for Remote Desktop.",
	"Das gespeicherte Kennwort lässt sich hier nicht übergeben, dafür braucht dieser Computer das Programm FreeRDP.":                 "The saved password can't be handed over here, this computer needs the program FreeRDP for that.",
	"Auf diesem PC fehlt ein Programm für Remotedesktop. Installiere zum Beispiel Remmina: %s":                                       "A remote desktop program is missing on this PC. Install Remmina, for example: %s",
	"Auf diesem Mac fehlt ein Programm für Remotedesktop. Installiere die kostenlose „Windows App“ von Microsoft aus dem App Store.": "A remote desktop program is missing on this Mac. Install the free “Windows App” by Microsoft from the App Store.",
	"Ein anderes VPN wird gerade noch aufgebaut.":                                                                                    "Another VPN is still being set up.", "Die Verbindung ist beendet.": "The connection has ended.",
	"Auf diesem PC wurde kein Terminal gefunden.": "No terminal was found on this PC.", "Das Terminal hat sich nicht geöffnet.": "The terminal did not open.", "Eingabetaste zum Schließen ": "Press Enter to close ",
	"Aufruf: bastion-connect [list|status|version|open <Link>]": "Usage: bastion-connect [list|status|version|open <link>]", sshHint: "Password rejected? Many Linux servers do not let root sign in with a password, use another user then.",
}
