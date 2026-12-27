namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Mitgelieferte Vorlagen. Ihr Schlüssel bleibt für immer gleich, daran hängt, was jemand daran geändert hat.</summary>
public static class RosSamples
{
    public sealed record Sample(string Key, string Name, string Description, string Script);

    public static readonly IReadOnlyList<Sample> All =
    [
        new("services", "Unsichere Dienste ausschalten", "Telnet, FTP, die Weboberfläche ohne Verschlüsselung und die alte API",
            """
            /ip service set telnet disabled=yes
            /ip service set ftp disabled=yes
            /ip service set www disabled=yes
            /ip service set api disabled=yes
            /tool bandwidth-server set enabled=no
            /ip proxy set enabled=no
            /ip socks set enabled=no
            """),
        new("clock", "Zeitserver und Zeitzone", "Ohne richtige Uhrzeit stimmen Protokoll und Zertifikate nicht",
            """
            /system clock set time-zone-autodetect=no time-zone-name="{{Zeitzone}}"
            :if ([:pick [/system resource get version] 0 1] = "7") do={
              :do {/system ntp client servers add address="{{Zeitserver}}"} on-error={}
              /system ntp client set enabled=yes
            } else={
              /system ntp client set enabled=yes server-dns-names="{{Zeitserver}}"
            }
            """),
        new("firewall", "Grundschutz der Firewall", "Router und Netz von außen dicht, von innen offen. Legt nichts doppelt an.",
            """
            :local wan "{{Internet-Anschluss}}"
            :if ([:len [/ip firewall filter find where comment~"^Grundschutz"]] = 0) do={
              /ip firewall filter
              add chain=input action=accept connection-state=established,related,untracked comment="Grundschutz: bestehende Verbindungen"
              add chain=input action=drop connection-state=invalid comment="Grundschutz: Ungueltiges"
              add chain=input action=accept protocol=icmp comment="Grundschutz: Ping"
              add chain=input action=drop in-interface=$wan comment="Grundschutz: Router von aussen"
              add chain=forward action=accept connection-state=established,related,untracked comment="Grundschutz: bestehende Verbindungen"
              add chain=forward action=drop connection-state=invalid comment="Grundschutz: Ungueltiges"
              add chain=forward action=drop in-interface=$wan connection-state=new connection-nat-state=!dstnat comment="Grundschutz: Netz von aussen"
            }
            """),
        new("guests", "Gäste-Portal", "Eigenes Netz für Gäste mit Anmeldung über Gutscheine. Der Anschluss darf noch keine Adresse haben.",
            """
            :local port "{{Anschluss}}"
            /ip address add address="{{Adresse des Portals}}/24" interface=$port comment="Gäste"
            :local id [/ip address find where interface=$port comment="Gäste"]
            :local own [/ip address get [:pick $id 0] address]
            :local ip [:pick $own 0 [:find $own "/"]]
            :local net [/ip address get [:pick $id 0] network]
            /ip pool add name=gaeste ranges=(([:toip $net] + 10) . "-" . ([:toip $net] + 250))
            /ip dhcp-server add name=gaeste interface=$port address-pool=gaeste lease-time=1h disabled=no
            /ip dhcp-server network add address=($net . "/24") gateway=$ip dns-server=$ip comment="Gäste"
            /ip hotspot profile add name=gaeste hotspot-address=$ip login-by=http-chap,cookie dns-name="{{Name des Portals}}"
            /ip hotspot add name=gaeste interface=$port address-pool=gaeste profile=gaeste disabled=no
            /ip firewall nat add chain=srcnat src-address=($net . "/24") action=masquerade comment="Gäste"
            /ip firewall filter add chain=forward src-address=($net . "/24") dst-address-list=eigene-netze action=drop comment="Gäste nicht ins eigene Netz"
            :foreach a in={"10.0.0.0/8";"172.16.0.0/12";"192.168.0.0/16"} do={:do {/ip firewall address-list add list=eigene-netze address=$a} on-error={}}
            """),
        new("syslog", "Protokoll an einen Syslog-Server", "Schickt Warnungen, Fehler und Anmeldungen weiter",
            """
            :if ([:len [/system logging action find where name="zentral"]] = 0) do={/system logging action add name=zentral target=remote remote="{{Syslog-Server}}"}
            /system logging action set [find name="zentral"] remote="{{Syslog-Server}}"
            :foreach t in={"warning";"error";"critical";"account"} do={
              :if ([:len [/system logging find where action="zentral" topics=$t]] = 0) do={/system logging add topics=$t action=zentral}
            }
            """),
    ];

    public static readonly IReadOnlyList<ShippedTemplate> Shipped = [.. All.Select(s => new ShippedTemplate(ShippedTemplate.IdOf("mikrotik", s.Key), s.Name, s.Description, s.Script.ReplaceLineEndings("\n")))];
}
