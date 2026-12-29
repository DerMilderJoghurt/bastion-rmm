package main

import (
	"fmt"
	"strings"
	"time"
)

// Texte des Agent-Fensters. Es steht bei Kunden, deshalb „Sie“.

var english = map[string]string{
	"schreibt gerade …": "is typing …", "schreiben gerade …": "are typing …", "Bild": "Image", "Bild wird geladen …": "Loading image …", "Speichern": "Save", "wird gespeichert …": "saving …", "Schließen": "Close",
	"Gespeichert unter Downloads:": "Saved to Downloads:", "Die Datei ließ sich nicht speichern.": "The file could not be saved.", "Die Datei ließ sich nicht lesen.": "The file could not be read.",
	"Ordner lassen sich nicht schicken. Packen Sie sie vorher in eine ZIP-Datei.": "Folders cannot be sent. Please put them into a ZIP file first.", "Die Datei ist leer.": "The file is empty.",
	"Eine Datei darf höchstens %d MB groß sein.": "A file can be up to %d MB.", "Mehr Dateien auf einmal gehen nicht.": "That is as many files as you can send at once.",
	"Die Datei hat sich geändert. Hängen Sie sie bitte noch einmal an.": "The file has changed. Please attach it again.", "Der Server nimmt eine Datei dieser Größe nicht an.": "The server does not accept a file of this size.",
	"Zum Auswählen fehlt ein Programm. Kopieren Sie die Datei und fügen Sie sie hier mit Strg+V ein.": "No file chooser is installed. Copy the file and paste it here with Ctrl+V.",
	"Ihr Gerät": "Your device", "Hardware": "Hardware", "Software": "Software", "Tools": "Tools", "Windows Updates": "Windows Updates", "macOS-Updates": "macOS updates", "Fernwartung": "Remote support", "VPN": "VPN",
	"Hell": "Light", "Dunkel": "Dark", "Verbunden": "Connected", "Getrennt": "Disconnected",
	"System": "System", "Netzwerk": "Network", "Agent": "Agent", "Computername": "Computer name", "Betriebssystem": "Operating system", "Angemeldet als": "Signed in as", "Hersteller": "Manufacturer",
	"Modell": "Model", "Seriennummer": "Serial number", "Domäne": "Domain", "Letzter Start": "Last start", "IP-Adresse": "IP address", "Öffentliche IP": "Public IP", "MAC-Adresse": "MAC address",
	"Gateway": "Gateway", "DNS-Server": "DNS servers", "Version": "Version", "Verbindung": "Connection", "Letzte Inventarisierung": "Last inventory", "Jetzt inventarisieren": "Run inventory now",
	"Inventarisierung läuft …": "Inventory running …", "Kopiert": "Copied", "Mainboard": "Motherboard", "BIOS": "BIOS", "Prozessor": "Processor", "Bezeichnung": "Name", "Kerne": "Cores",
	"Architektur": "Architecture", "Arbeitsspeicher": "Memory", "Gesamt": "Total", "Grafikkarte": "Graphics", "Laufwerke": "Drives", "Bauart": "Type", "Speicher": "Memory",
	"Software suchen": "Search software", "Programme": "programs", "Stand": "As of", "Name": "Name", "Quelle": "Source", "Nichts gefunden.": "Nothing found.",
	"Kiosk": "Kiosk", "Programm suchen": "Search programs", "Nicht installiert": "Not installed", "Update verfügbar": "Update available", "Aktuell": "Up to date", "Installieren": "Install",
	"Deinstallieren": "Uninstall", "Update": "Update", "Installiert": "Installed", "neueste": "latest", "Wartet …": "Waiting …", "Wird installiert …": "Installing …", "Wird aktualisiert …": "Updating …",
	"Wird deinstalliert …": "Uninstalling …", "Wird bearbeitet …": "In progress …", "Fertig nach einem Neustart": "Done after a restart", "Von Ihrer IT gesperrt": "Blocked by your IT",
	"Wirklich deinstallieren? Speichern Sie vorher, was in dem Programm offen ist.":           "Really uninstall? Please save anything you have open in this program first.",
	"Diese Programme hat Ihre IT freigegeben. Administrator-Rechte brauchen Sie dafür nicht.": "Your IT has approved these programs. You do not need administrator rights to install them.",
	"Übersicht": "Overview", "Systeminformationen": "System information", "Computerverwaltung": "Computer management", "Taskmanager": "Task manager", "Ressourcenmonitor": "Resource monitor",
	"Ereignisanzeige": "Event viewer", "Programme und Features": "Programs and features", "Windows Update": "Windows Update", "Geräte-Manager": "Device manager", "Drucker und Scanner": "Printers and scanners",
	"Energieoptionen": "Power options", "Datenträgerbereinigung": "Disk cleanup", "Systemsteuerung": "Control panel", "Dienste": "Services", "Registrierungs-Editor": "Registry editor",
	"Eingabeaufforderung": "Command prompt", "PowerShell": "PowerShell", "Die Werkzeuge öffnen sich mit Ihren eigenen Rechten.": "The tools open with your own permissions.",
	"Das Werkzeug ließ sich nicht öffnen.": "The tool could not be opened.",
	"Aktivitätsanzeige":                    "Activity Monitor", "Konsole": "Console", "Softwareupdate": "Software Update", "App Store": "App Store", "Festplattendienstprogramm": "Disk Utility",
	"Systemeinstellungen": "System Settings", "Terminal": "Terminal", "Softwareupdate öffnen": "Open Software Update",
	"Neue Versionen von macOS zeigt und installiert der Mac in den Systemeinstellungen.": "Your Mac shows and installs new versions of macOS in System Settings.",
	"auf": "to", "Updates": "Updates", "Systemüberwachung": "System monitor", "Protokolle": "Logs", "Softwareverwaltung": "Software manager", "Aktualisierungen": "Software updates",
	"Laufwerke verwalten": "Manage drives", "Festplattenbelegung": "Disk usage", "Drucker": "Printers", "Dateien": "Files",
	"Der Computer braucht einen Neustart, um Updates abzuschließen.": "The computer needs a restart to finish installing updates.", "Es stehen keine Updates aus.": "No updates are pending.",
	"Ausstehend": "Pending", "Verlauf": "History", "Alle": "All", "Erfolgreich": "Successful", "Fehlgeschlagen": "Failed", "Datum": "Date", "Ergebnis": "Result", "Status": "Status", "Updates suchen": "Search updates",
	"Nach Updates suchen": "Check for updates", "Alle installieren": "Install all", "Jetzt installieren": "Install now", "Abbrechen": "Cancel", "Suche nach Updates …": "Checking for updates …",
	"Updates werden installiert …": "Installing updates …", "Agent ist beschäftigt …": "Agent is busy …", "Es stehen keine Windows-Updates aus.": "No Windows updates are pending.",
	"Noch nicht nach Updates gesucht.": "No update check yet.", "Heruntergeladen": "Downloaded", "Verfügbar": "Available", "Wartet auf Neustart": "Waiting for restart",
	"Windows braucht einen Neustart, um Updates abzuschließen.":               "Windows needs a restart to finish installing updates.",
	"Offene Dokumente vorher speichern. Der PC startet nicht von selbst neu.": "Save open documents first. The PC does not restart by itself.",
	"Niemand sieht gerade Ihren Bildschirm.":                                  "Nobody is viewing your screen.", "Verbindet sich jemand per Fernwartung, steht es hier und lässt sich beenden.": "When somebody connects remotely, it shows up here and you can end it.",
	"sieht Ihren Bildschirm": "is viewing your screen", "seit": "since", "Beenden": "End", "Die Fernwartung wurde beendet.": "Remote support was ended.",
	"Gerade ist kein VPN offen.": "No VPN is open.", "In Bastion öffnet es sich am Gerät über das Menü „VPN“.": "Open one in Bastion from the “VPN” menu of a device.", "Trennen": "Disconnect", "Alle trennen": "Disconnect all",
	"VPN zum Gerät": "VPN to the device", "VPN ins Agent-Netzwerk": "VPN into the agent network", "VPN verbunden": "VPN connected",
	"Der Agent antwortet gerade nicht.": "The agent is not responding right now.", "Daten werden geladen …": "Loading …",
	"Dazu fehlt die Verbindung zum Server.": "There is no connection to the server.", "Es läuft gerade schon etwas. Bitte kurz warten.": "Something is already running. Please wait a moment.",
	"Bitte eine Minute warten.": "Please wait a minute.", "Das ist hier nicht erlaubt.": "This is not allowed here.", "Das hat sich schon erledigt.": "This is already done.",
	"Inventarisierung gestartet.": "Inventory started.", "Suche gestartet.": "Check started.", "Installation gestartet.": "Installation started.", "frei von": "free of", "Netzwerkkarten": "Network adapters",
	"hier als":   "here as",
	"Dateisuche": "File search", "Name oder Teil davon, zum Beispiel rechnung oder *.pdf": "Name or part of it, for example invoice or *.pdf", "Mehr als %d Treffer": "More than %d results",
	"Sucht … %d Treffer": "Searching … %d results", "%d Treffer": "%d results", "Dateien auf diesem Computer finden": "Find files on this computer",
	"Gesucht wird auf allen Laufwerken nach dem Namen, mindestens zwei Zeichen. Sie sehen nur, worauf Sie selbst Zugriff haben.": "Searches all drives by name, at least two characters. You only see what you can access yourself.",
	"Ein Klick zeigt die Datei in ihrem Ordner, ein Rechtsklick kopiert den Pfad.":                                               "Click a file to show it in its folder, right-click to copy its path.", "Größe": "Size", "Geändert": "Modified",
	"Rückgängig": "Undo", "Ausschneiden": "Cut", "Kopieren": "Copy", "Einfügen": "Paste", "Alles markieren": "Select all", "Pfad kopieren": "Copy path", "Namen kopieren": "Copy name", "Ordner kopieren": "Copy folder", "Im Ordner zeigen": "Show in folder",
	"Der Ordner ließ sich nicht öffnen.": "The folder could not be opened.", "Ordner": "Folder",
	"Chat": "Chat", "Senden": "Send", "Nachricht schreiben …": "Write a message …", "gelesen": "read", "gesendet": "sent", "Heute": "Today", "Gestern": "Yesterday", "Automatische Antwort": "Automatic reply",
	"Wir fragen hier nie nach Ihrem Kennwort. Schreiben Sie es bitte auch nicht von sich aus.":           "We never ask for your password here. Please do not send it on your own either.",
	"Diese Unterhaltung ist beendet. Zum Antworten muss Ihnen zuerst jemand schreiben.":                  "This conversation has ended. You can reply once somebody writes to you.",
	"Gerade besteht keine Verbindung zum Server. Ihre Nachrichten erscheinen, sobald sie wieder da ist.": "There is no connection to the server right now. Your messages appear once it is back.",
	"Hier erreichen Sie Ihre IT-Betreuung. Schreiben Sie einfach, worum es geht.":                        "This is where you reach your IT support. Just write what it is about.",
	"Aktiv": "Active", "Nicht verbunden": "Not connected", "Agent-Fenster öffnen": "Open agent window",
	"Die Inventarisierung ist fertig.": "The inventory is complete.", "Die Inventarisierung hat nicht geklappt.": "The inventory did not work.",
}

func (p *Panel) t(text string) string {
	if p.english {
		if e, ok := english[text]; ok {
			return e
		}
		if e, ok := kioskEnglish[text]; ok {
			return e
		}
		if e, ok := actionEnglish[text]; ok {
			return e
		}
	}
	return text
}

// actionError übersetzt die Kennung aus InterfaceResult. Alles andere ist schon ein Satz.
func (p *Panel) actionError(err error) string {
	known := map[string]string{"offline": "Dazu fehlt die Verbindung zum Server.", "busy": "Es läuft gerade schon etwas. Bitte kurz warten.", "wait": "Bitte eine Minute warten.",
		"denied": "Das ist hier nicht erlaubt.", "none": "Das hat sich schon erledigt."}
	if text, ok := known[err.Error()]; ok {
		return p.t(text)
	}
	return p.t(err.Error())
}

func (p *Panel) time(t *time.Time) string {
	if t == nil || t.IsZero() {
		return "–"
	}
	if p.english {
		return t.Local().Format("2006-01-02 15:04")
	}
	return t.Local().Format("02.01.2006 15:04")
}

func (p *Panel) bytes(n int64) string {
	value, unit := float64(n)/(1<<30), "GB"
	if value >= 1024 {
		value, unit = value/1024, "TB"
	} else if value < 1 {
		value, unit = value*1024, "MB"
	}
	text := fmt.Sprintf("%.1f", value)
	if value >= 100 && unit != "TB" {
		text = fmt.Sprintf("%.0f", value)
	}
	if text = strings.TrimSuffix(text, ".0"); !p.english {
		text = strings.Replace(text, ".", ",", 1)
	}
	return text + " " + unit
}

func sourceLabel(source string) string {
	switch source {
	case "msi", "msi32":
		return "MSI"
	case "exe", "exe32":
		return "Setup"
	}
	return source
}
