# Bastion Agent

*English version below.*

Diese App verbindet Home Assistant OS mit deinem eigenen Bastion RMM. Du brauchst dafür einen laufenden Bastion-Server.

## Einrichten

1. In Bastion „Agent installieren“ öffnen, Kunde und Standort wählen, dann **Home Assistant**. Bastion zeigt Server-Adresse und Installations-Token zum Kopieren.
2. Hier in der App oben auf **Konfiguration** gehen, beides eintragen und speichern.
3. Unter **Info** auf **Starten** klicken. Nach etwa einer Minute steht das Gerät in Bastion.

Der Fingerabdruck ist nur nötig, wenn dein Bastion-Server ein selbst signiertes Zertifikat nutzt. Bastion zeigt ihn dann mit an. In der App steht das Feld unter „Nicht verwendete optionale Konfigurationsoptionen anzeigen“.

Ports musst du keine öffnen, die App baut die Verbindung selbst auf.

## Was in Bastion geht

- Online, offline und Auslastung des Geräts
- Versionen von Home Assistant, Betriebssystem, Supervisor und Apps, samt Updates. Vor dem Update von Home Assistant oder einer App legt Bastion eine Sicherung an.
- Sicherungen ansehen und anlegen
- Apps starten, beenden, neu starten und deinstallieren
- Protokolle ansehen
- Neustart und Herunterfahren
- Dateien in den Ordnern, die Home Assistant für Apps freigibt: `/homeassistant`, `/app_configs`, `/local_apps`, `/backup`, `/media`, `/share` und `/ssl`
- Shell in der App, mit dem Befehl `ha`

Die Shell läuft in der App, nicht im Betriebssystem darunter. Was dort außerhalb der Ordner oben geändert wird, ist nach einem Neustart der App weg.

## Updates

Der Agent aktualisiert sich über Bastion, genau wie auf anderen Geräten. Die App selbst kann sich nicht aktualisieren, das erlaubt Home Assistant nicht. Updates der App spielst du in Home Assistant ein oder schaltest dort „Automatische Updates“ ein. Sie sind selten nötig.

## Rechte

Die App braucht die Rolle „manager“, um Updates einzuspielen, Sicherungen anzulegen und das Gerät neu zu starten. Den geschützten Modus kannst du eingeschaltet lassen. Wer in Bastion auf dieses Gerät zugreifen darf, kann auch die Dateien oben lesen, darunter die Zugangsdaten in der Home-Assistant-Konfiguration.

## Wenn etwas nicht klappt

Unter **Protokoll** steht in Klartext, woran es liegt, etwa an einem abgelaufenen Token oder einem Server, der nicht antwortet.

- **Token abgelaufen:** In Bastion ein neues erzeugen und eintragen. Ein schon angemeldetes Gerät braucht kein neues.
- **Anderer Bastion-Server:** Adresse und Token ändern und die App neu starten, das Gerät meldet sich dort neu an.

---

# Bastion Agent (English)

This app connects Home Assistant OS to your own Bastion RMM. You need a running Bastion server.

## Setup

1. In Bastion open "Install agent", choose customer and site, then **Home Assistant**. Bastion shows the server address and the installation token, ready to copy.
2. Open **Configuration** at the top of this app, enter both and save.
3. Click **Start** under **Info**. The device appears in Bastion after about a minute.

The fingerprint is only needed if your Bastion server uses a self-signed certificate. Bastion shows it in that case. You find the field under "Show unused optional configuration options".

You do not have to open any ports, the app makes the connection itself.

## What you can do in Bastion

- Online state and load of the device
- Versions of Home Assistant, the operating system, the Supervisor and apps, including updates. Bastion creates a backup before it updates Home Assistant or an app.
- View and create backups
- Start, stop, restart and uninstall apps
- View logs
- Restart and shut down
- Files in the folders that Home Assistant shares with apps: `/homeassistant`, `/app_configs`, `/local_apps`, `/backup`, `/media`, `/share` and `/ssl`
- A shell inside the app, with the `ha` command

The shell runs inside the app, not in the operating system below it. Changes outside the folders above are gone after the app restarts.

## Updates

Bastion updates the agent, just like on other devices. The app cannot update itself because Home Assistant does not allow it. Install updates of the app in Home Assistant or turn on automatic updates there. They are rarely needed.

## Permissions

The app needs the "manager" role to install updates, create backups and restart the device. You can leave protection mode on. Anyone who may access this device in Bastion can also read the files above, including credentials in the Home Assistant configuration.

## Troubleshooting

The **Log** tab says in plain words (in German) what is wrong, for example an expired token or a server that does not answer.

- **Token expired:** Create a new one in Bastion and enter it. A device that is already registered does not need a new one.
- **Another Bastion server:** Change address and token and restart the app. The device registers there again.
