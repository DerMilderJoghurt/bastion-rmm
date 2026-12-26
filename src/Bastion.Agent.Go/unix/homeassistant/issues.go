//go:build unix

package homeassistant

import (
	"strings"

	"bastion-agent/unix/ha"
	"bastion-agent/unix/sys"
)

// Was der Supervisor von sich aus meldet, in Home Assistant steht es unter „Reparaturen“.

var issueTexts = map[string]string{
	"app_port_conflict": "Eine App braucht einen Port, den schon etwas anderes benutzt", "boot_fail": "Der letzte Start ist gescheitert", "corrupt_docker": "Docker ist beschädigt",
	"corrupt_repository": "Eine App-Quelle ist beschädigt", "corrupt_filesystem": "Das Dateisystem ist beschädigt", "deprecated_app": "Eine App wird nicht mehr weiterentwickelt",
	"deprecated_arch_app": "Eine App unterstützt dieses Gerät nicht mehr", "detached_app_missing": "Die Quelle einer App fehlt", "detached_app_removed": "Eine App gibt es in ihrer Quelle nicht mehr",
	"device_access_missing": "Eine App kommt nicht an ein Gerät", "disabled_data_disk": "Der Datenträger ist abgeschaltet", "disk_lifetime": "Der Datenträger ist fast verbraucht", "dns_loop": "Die Namensauflösung fragt sich selbst",
	"duplicate_os_installation": "Home Assistant OS ist doppelt installiert", "dns_server_failed": "Der DNS-Server antwortet nicht", "dns_server_ipv6_error": "Der DNS-Server beantwortet Fragen nach IPv6 falsch",
	"docker_config": "Docker ist falsch eingestellt", "docker_ratelimit": "Docker Hub lässt gerade keine weiteren Downloads zu", "fatal_error": "Schwerer Fehler", "free_space": "Wenig Speicherplatz frei",
	"ipv4_connection_problem": "Keine Verbindung über IPv4", "missing_image": "Ein Image fehlt", "mount_failed": "Ein Netzwerkspeicher ist nicht erreichbar", "multiple_data_disks": "Mehrere Datenträger tragen denselben Namen",
	"no_current_backup": "Es gibt keine aktuelle Sicherung", "ntp_sync_failed": "Die Uhrzeit lässt sich nicht abgleichen", "pwned": "Ein Kennwort steht in bekannten Datenlecks", "reboot_required": "Das Gerät muss neu starten",
	"rpi_firmware_update_blocked": "Das Update der Firmware ist blockiert", "security": "Sicherheitsproblem", "systemd_unit_failed": "Ein Systemdienst ist ausgefallen", "update_failed": "Ein Update ist gescheitert",
	"update_rollback": "Ein Update wurde zurückgenommen", "watchdog_restart_failed": "Der Watchdog konnte eine App nicht neu starten", "trust": "Ein Bestandteil ist nicht vertrauenswürdig",
}

var hintTexts = map[string]string{
	"adopt_data_disk": "Datenträger übernehmen", "clear_full_backup": "Alte vollständige Sicherungen löschen", "clear_port_config": "Port der App zurücksetzen", "create_full_backup": "Vollständige Sicherung anlegen",
	"disable_boot": "App nicht mehr von selbst starten", "enable_ntp": "Zeitabgleich einschalten", "execute_reboot": "Gerät neu starten", "execute_rebuild": "Neu bauen", "execute_reload": "Neu laden", "execute_remove": "Entfernen",
	"execute_repair": "Reparieren", "execute_reset": "Zurücksetzen", "execute_restart": "Neu starten", "execute_start": "Starten", "execute_stop": "Stoppen", "execute_update": "Aktualisieren", "move_local_data": "Daten verschieben",
	"registry_login": "Bei Docker Hub anmelden", "rename_data_disk": "Datenträger umbenennen",
}

// Gründe, aus denen Home Assistant ein System als „nicht unterstützt“ oder „nicht in Ordnung“ führt.
var reasonTexts = map[string]string{
	"apparmor": "AppArmor fehlt", "cgroup_version": "Falsche Fassung von cgroup", "connectivity_check": "Die Prüfung der Internetverbindung ist abgeschaltet", "custom_update_source": "Fremde Quelle für Updates", "dbus": "D-Bus fehlt",
	"dns_server": "Eigener DNS-Server im Container", "docker_configuration": "Docker ist anders eingestellt als vorgesehen", "docker_version": "Docker ist veraltet", "home_assistant_core_custom_image": "Eigenes Image für Home Assistant Core",
	"home_assistant_core_version": "Home Assistant Core ist veraltet", "job_conditions": "Prüfungen vor Aufträgen sind abgeschaltet", "lxc": "Läuft in einem LXC-Container", "network_manager": "NetworkManager fehlt oder ist veraltet",
	"os": "Kein unterstütztes Betriebssystem", "os_agent": "OS Agent fehlt oder ist veraltet", "os_version": "Home Assistant OS ist veraltet", "privileged": "Der Supervisor läuft ohne die nötigen Rechte",
	"restart_policy": "Ein Container startet nicht wie vorgesehen neu", "software": "Fremde Container auf dem Gerät", "supervisor_version": "Der Supervisor ist veraltet", "systemd": "systemd fehlt", "systemd_journal": "Das Journal von systemd fehlt",
	"systemd_resolved": "systemd-resolved fehlt", "virtualization_image": "Falsches Image für eine virtuelle Maschine", "system_architecture": "Diese Bauart unterstützt Home Assistant nicht mehr",
	"data_filesystem_check_error": "Fehler im Dateisystem der Daten", "docker": "Docker arbeitet nicht richtig", "docker_gateway_unprotected": "Das Netz von Docker ist ungeschützt", "duplicate_os_installation": "Home Assistant OS ist doppelt installiert",
	"oserror_bad_message": "Lesefehler auf dem Datenträger", "os_filesystem_check_error": "Fehler im Dateisystem des Betriebssystems", "setup": "Der Supervisor ist nicht vollständig gestartet", "supervisor": "Der Supervisor hat sich nicht aktualisiert", "untrusted": "Nicht vertrauenswürdige Bestandteile",
}

var placeTexts = map[string]string{"addon": "App", "app": "App", "core": "Home Assistant Core", "dns_server": "DNS-Server", "mount": "Netzwerkspeicher", "os": "Home Assistant OS", "plugin": "Systemdienst", "supervisor": "Supervisor", "store": "App-Quelle", "system": "Gerät"}

// named nimmt den deutschen Text, bei Neuem die Kennung in lesbar.
func named(texts map[string]string, id string) string {
	// Bis zur Umbenennung hießen Apps Add-ons, die Kennungen dazu kommen weiter so.
	return or(texts[strings.ReplaceAll(id, "addon", "app")], or(texts[id], strings.ReplaceAll(id, "_", " ")))
}

func issues() (any, error) {
	n, err := ha.State("/resolution/info")
	if err != nil {
		return nil, err
	}
	apps := map[string]string{}
	if known, err := ha.Apps(); err == nil {
		for _, a := range known {
			apps[a.Slug] = a.Name
		}
	}
	rows := []row{}
	for _, reason := range n.Get("unhealthy").Items() {
		rows = append(rows, row{"title": named(reasonTexts, reason.Text()), "ident": reason.Text(), "place": placeTexts["system"]}.badge("bad", "Nicht in Ordnung"))
	}
	for _, reason := range n.Get("unsupported").Items() {
		rows = append(rows, row{"title": named(reasonTexts, reason.Text()), "ident": reason.Text(), "place": placeTexts["system"]}.badge("warn", "Nicht unterstützt"))
	}
	about := func(x sys.Node) string { return x.Get("context").Text() + "|" + x.Get("reference").Text() }
	hints := map[string][]string{}
	for _, s := range n.Get("suggestions").Items() {
		hints[about(s)] = append(hints[about(s)], named(hintTexts, s.Get("type").Text()))
	}
	for _, i := range n.Get("issues").Items() {
		place, subject := named(placeTexts, i.Get("context").Text()), i.Get("reference").Text()
		if name := apps[subject]; name != "" {
			subject = name
		}
		r := row{"title": named(issueTexts, i.Get("type").Text()), "ident": i.Get("type").Text(), "place": place}.badge("warn", "Offen").put("subject", subject)
		if list := hints[about(i)]; len(list) > 0 {
			r["hint"] = strings.Join(list, "\n")
		}
		rows = append(rows, r)
	}
	return rows[:min(len(rows), maxRows)], nil
}
