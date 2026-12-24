using Bastion.Agent.Services;
using Bastion.Server;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Webdienst und Agent haben ab 0.48.0 eigene Versionen.</summary>
public class AgentVersionTests
{
    private static readonly Dictionary<string, string> NoArgs = [];

    [Fact]
    public void Server_kennt_die_Version_der_mitgelieferten_Agents()
    {
        Assert.Equal(InventoryCollector.AgentVersion, AppInfo.AgentVersion);
    }

    [Fact]
    public void Agent_Version_faellt_nie_hinter_die_letzte_gemeinsame_zurueck()
        => Assert.True(UpdateSignature.CompareVersions(AppInfo.AgentVersion, "0.47.0") >= 0);

    [Fact]
    public void Mitgelieferter_Agent_kann_alle_Funktionen()
    {
        Assert.All(AgentFeatures.All, f => Assert.True(UpdateSignature.IsValidVersion(f.MinVersion)));
        Assert.All(AgentFeatures.All, f => Assert.True(AgentFeatures.Supports(AppInfo.AgentVersion, f.MinVersion), f.Label));
    }

    [Fact]
    public void Mindestversion_haengt_vom_Auftrag_ab()
    {
        Assert.Null(AgentFeatures.MinVersionFor(AgentActions.Restart, NoArgs));
        Assert.Equal("0.46.0", AgentFeatures.MinVersionFor(AgentActions.TerminalSessions, NoArgs));
        Assert.Equal("0.18.0", AgentFeatures.MinVersionFor(AgentActions.ServiceControl, new Dictionary<string, string> { ["op"] = "restart" }));
        Assert.Equal("0.46.0", AgentFeatures.MinVersionFor(AgentActions.ServiceControl, new Dictionary<string, string> { ["op"] = "starttype" }));
    }

    [Theory]
    [InlineData("windows", "Server", "0.45.1", "Starttyp von Diensten|Terminalserver|Gespeicherter Stand in allen Reitern|Herunterfahren ankündigen|SSH, RDP und VPN|Öffentliche IP selbst ermitteln|Virenschutz und BitLocker melden|BitLocker steuern|RustDesk einrichten|Abfrage und Meldung bei der Fernwartung|„Läuft“ bei jeder Inventarisierung|Neustart sicher vom Herunterfahren unterscheiden|Weitere Parameter für winget|Netzwerkscan|Netzwerkgeräte überwachen|Router über TR-064 steuern|Portbereiche am Router freigeben|Nach Neuinstallation wiedererkennen|Dateisuche, Aufräumen und schnelle Speicheranalyse|Firewall ansehen und ändern|Office, Store, BIOS und Treiber aktualisieren|Fehlgeschlagene Updates mit Grund melden|Registrierung je Benutzer|Paketquellen aus Erweiterungen|Chocolatey mit eigener Paketquelle|Autostart und geplante Aufgaben|Geplante Aufgaben anlegen und bearbeiten|Schwachstellen-Scan mit Programmen ohne Installation|Fortschritt beim Schwachstellen-Scan und Ordner auslassen|Wechselnde Admin-Kennwörter|Admin-Konto umbenennen, ausblenden und nur bei Bedarf einschalten|Weitere Quellen gesammelt aktualisieren, Programme dafür beenden und wieder starten|Mitglieder der lokalen Gruppen festlegen|Alle lokalen Gruppen anzeigen|Ordner beim Schwachstellen-Scan am Gerät auswählen|Konten in lokale Gruppen aufnehmen und entfernen|Nach der Fernwartung sperren und die Dauer zeigen|Ausführliches Agent-Log|Chat mit Benutzern|Dateien und „schreibt gerade“ im Chat|Nachricht an Benutzer mit Auswahl, Rückmeldung und Antwort|Hintergrundmodus|Tools im Hintergrundmodus aktualisieren|Speedtest|Speedtest abbrechen|Eigene Felder per Skript füllen|Deinstallation am Gerät melden|Namen aus dem Kundennetz im VPN|Fehlgeschlagene Dienste melden|Alle SNMP-Werte von Netzwerkgeräten lesen|Reiter „System“ und Inventar nur mit Änderungen")]
    [InlineData("windows", "Laptop", "0.46.0", "Herunterfahren ankündigen|SSH, RDP und VPN|Öffentliche IP selbst ermitteln|Eigenen PC für VPN selbst erkennen|Virenschutz und BitLocker melden|BitLocker steuern|RustDesk einrichten|Abfrage und Meldung bei der Fernwartung|„Läuft“ bei jeder Inventarisierung|Neustart sicher vom Herunterfahren unterscheiden|Weitere Parameter für winget|Netzwerkscan|Netzwerkgeräte überwachen|Router über TR-064 steuern|Portbereiche am Router freigeben|Nach Neuinstallation wiedererkennen|Dateisuche, Aufräumen und schnelle Speicheranalyse|Firewall ansehen und ändern|Office, Store, BIOS und Treiber aktualisieren|Fehlgeschlagene Updates mit Grund melden|Registrierung je Benutzer|Paketquellen aus Erweiterungen|Chocolatey mit eigener Paketquelle|Autostart und geplante Aufgaben|Geplante Aufgaben anlegen und bearbeiten|Schwachstellen-Scan mit Programmen ohne Installation|Fortschritt beim Schwachstellen-Scan und Ordner auslassen|Wechselnde Admin-Kennwörter|Admin-Konto umbenennen, ausblenden und nur bei Bedarf einschalten|Weitere Quellen gesammelt aktualisieren, Programme dafür beenden und wieder starten|Mitglieder der lokalen Gruppen festlegen|Alle lokalen Gruppen anzeigen|Ordner beim Schwachstellen-Scan am Gerät auswählen|Konten in lokale Gruppen aufnehmen und entfernen|Nach der Fernwartung sperren und die Dauer zeigen|Ausführliches Agent-Log|Chat mit Benutzern|Dateien und „schreibt gerade“ im Chat|Nachricht an Benutzer mit Auswahl, Rückmeldung und Antwort|Hintergrundmodus|Tools im Hintergrundmodus aktualisieren|Speedtest|Speedtest abbrechen|Eigene Felder per Skript füllen|Deinstallation am Gerät melden|Namen aus dem Kundennetz im VPN|Fehlgeschlagene Dienste melden|Alle SNMP-Werte von Netzwerkgeräten lesen|Reiter „System“ und Inventar nur mit Änderungen")]
    [InlineData("macos", "Laptop", "0.46.0", "SSH, RDP und VPN|Öffentliche IP selbst ermitteln|Agent-Fenster in der Menüleiste|Vollständige Übersicht auf dem Mac|Dienste und Software auf dem Mac|Herunterfahren am Mac ankündigen|RustDesk einrichten|Fernwartung|Abfrage und Meldung bei der Fernwartung|„Läuft“ bei jeder Inventarisierung|Neustart sicher vom Herunterfahren unterscheiden|Netzwerkscan|Netzwerkgeräte überwachen|Router über TR-064 steuern|Portbereiche am Router freigeben|Nach Neuinstallation wiedererkennen|Dateisuche, Aufräumen und schnelle Speicheranalyse|Firewall ansehen und ändern|macOS, Apps ohne Homebrew und Microsoft-Programme prüfen|Fehlgeschlagene Updates mit Grund melden|Autostart und geplante Aufgaben|Geplante Aufgaben anlegen und bearbeiten|Schwachstellen-Scan mit Programmen ohne Installation|Fortschritt beim Schwachstellen-Scan und Ordner auslassen|Wechselnde Admin-Kennwörter|Admin-Konto umbenennen, ausblenden und nur bei Bedarf einschalten|Weitere Quellen gesammelt aktualisieren, Programme dafür beenden und wieder starten|Alle lokalen Gruppen anzeigen|Ordner beim Schwachstellen-Scan am Gerät auswählen|Konten in lokale Gruppen aufnehmen und entfernen|Nach der Fernwartung sperren und die Dauer zeigen|Ausführliches Agent-Log|Chat mit Benutzern|Dateien und „schreibt gerade“ im Chat|Nachricht an Benutzer mit Auswahl, Rückmeldung und Antwort|Speedtest|Speedtest abbrechen|Eigene Felder per Skript füllen|Deinstallation am Gerät melden|Namen aus dem Kundennetz im VPN|Alle SNMP-Werte von Netzwerkgeräten lesen|Reiter „System“ und Inventar nur mit Änderungen")]
    [InlineData("linux", "Server", "0.47.0", "SSH, RDP und VPN|Öffentliche IP selbst ermitteln|RustDesk einrichten|Fernwartung und Agent-Fenster (nur mit Desktop)|„Läuft“ bei jeder Inventarisierung|Netzwerkscan|Netzwerkgeräte überwachen|Router über TR-064 steuern|Portbereiche am Router freigeben|Nach Neuinstallation wiedererkennen|Dateisuche, Aufräumen und schnelle Speicheranalyse|Firewall ansehen und ändern|Einzelheiten zu Containern und Proxmox-Gästen|Flatpak und Snap installieren, Pakete aus der Software-Liste entfernen|Snap, Flatpak, Docker-Images, Firmware und Dienste mit altem Stand prüfen|Fehlgeschlagene Updates mit Grund melden|Autostart und geplante Aufgaben|Geplante Aufgaben anlegen und bearbeiten|Schwachstellen-Scan mit Programmen ohne Installation|Fortschritt beim Schwachstellen-Scan und Ordner auslassen|Wechselnde Admin-Kennwörter|Admin-Konto umbenennen, ausblenden und nur bei Bedarf einschalten|Weitere Quellen gesammelt aktualisieren, Programme dafür beenden und wieder starten|Alle lokalen Gruppen anzeigen|Ordner beim Schwachstellen-Scan am Gerät auswählen|Konten in lokale Gruppen aufnehmen und entfernen|Ausführliches Agent-Log|Chat mit Benutzern|Dateien und „schreibt gerade“ im Chat|Nachricht an Benutzer mit Auswahl, Rückmeldung und Antwort|Speedtest|Speedtest abbrechen|Eigene Felder per Skript füllen|Deinstallation am Gerät melden|Namen aus dem Kundennetz im VPN|Fehlgeschlagene Dienste melden|Alle SNMP-Werte von Netzwerkgeräten lesen|Reiter „System“ und Inventar nur mit Änderungen")]
    [InlineData("windows", "Server", "", "")]
    public void Fehlende_Funktionen_je_Geraet(string os, string type, string version, string expected)
        => Assert.Equal(expected, string.Join('|', AgentFeatures.MissingFor(new AgentEntity { OsPlatform = os, DeviceType = type, AgentVersion = version }).Select(f => f.Label)));
}
