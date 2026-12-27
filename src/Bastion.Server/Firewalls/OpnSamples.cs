using System.Text.Json;
using Bastion.Server.NetworkDevices;

namespace Bastion.Server.Firewalls;

/// <summary>Mitgelieferte Vorlagen. Ihr Schlüssel bleibt für immer gleich, daran hängt, was jemand daran geändert hat.</summary>
public static class OpnSamples
{
    public sealed record Sample(string Key, string Name, string Description, IReadOnlyList<OpnItem> Items);

    private static OpnItem Item(string area, params (string Key, string Value)[] values) => new(area, values.ToDictionary(v => v.Key, v => v.Value));

    public static readonly IReadOnlyList<Sample> All =
    [
        new("spamhaus", "Bekannte Angreifer sperren", "Liste „DROP“ von Spamhaus: Netze, die Kriminelle nutzen. Sperrt sie von außen und von innen.",
        [
            Item("aliases", ("name", "spamhaus_drop"), ("type", "urljson"), ("content", "https://www.spamhaus.org/drop/drop_v4.json"), ("path_expression", "cidr"), ("updatefreq", "1"), ("description", "Spamhaus DROP")),
            Item("rules", ("sequence", "1"), ("action", "block"), ("interface", "wan"), ("direction", "in"), ("source_net", "spamhaus_drop"), ("description", "Spamhaus DROP von außen")),
            Item("rules", ("sequence", "2"), ("action", "block"), ("interface", "lan"), ("direction", "in"), ("destination_net", "spamhaus_drop"), ("log", "1"), ("description", "Spamhaus DROP von innen")),
        ]),
        new("own-dns", "Nur den DNS-Server der Firewall erlauben", "Geräte im LAN können keine fremden DNS-Server fragen und so keine Sperrlisten umgehen",
        [
            Item("rules", ("sequence", "3"), ("action", "pass"), ("interface", "lan"), ("direction", "in"), ("protocol", "TCP/UDP"), ("source_net", "lan"), ("destination_net", "lanip"), ("destination_port", "53"), ("description", "DNS zur Firewall")),
            Item("rules", ("sequence", "4"), ("action", "reject"), ("interface", "lan"), ("direction", "in"), ("protocol", "TCP/UDP"), ("destination_net", "any"), ("destination_port", "53"), ("description", "Fremde DNS-Server sperren")),
            Item("rules", ("sequence", "5"), ("action", "reject"), ("interface", "lan"), ("direction", "in"), ("protocol", "TCP/UDP"), ("destination_net", "any"), ("destination_port", "853"), ("description", "Fremdes DNS über TLS sperren")),
        ]),
        new("dns-tls", "DNS verschlüsselt abfragen", "Unbound fragt Quad9 über TLS. Quad9 sperrt bekannte Schadseiten.",
        [
            Item("dns-dots", ("type", "dot"), ("server", "9.9.9.9"), ("port", "853"), ("verify", "dns.quad9.net"), ("description", "Quad9 1")),
            Item("dns-dots", ("type", "dot"), ("server", "149.112.112.112"), ("port", "853"), ("verify", "dns.quad9.net"), ("description", "Quad9 2")),
        ]),
        new("private-nets", "Private Netze als Alias", "Alle privaten Adressbereiche unter einem Namen, für Regeln zwischen Netzen",
            [Item("aliases", ("name", "private_netze"), ("type", "network"), ("content", "10.0.0.0/8\n172.16.0.0/12\n192.168.0.0/16"), ("description", "Private Netze (RFC 1918)"))]),
        new("port-forward", "Portfreigabe", "Leitet einen Port von außen an ein Gerät im Netz, ab OPNsense 26.1",
            [Item("dnat", ("interface", "wan"), ("ipprotocol", "inet"), ("protocol", "tcp"), ("destination.network", "wanip"), ("destination.port", "{{Port}}"), ("target", "{{Gerät im Netz}}"), ("local-port", "{{Port}}"), ("pass", "rule"), ("descr", "{{Name der Freigabe}}"))]),
    ];

    public static readonly IReadOnlyList<ShippedTemplate> Shipped = [.. All.Select(s => new ShippedTemplate(ShippedTemplate.IdOf("opnsense", s.Key), s.Name, s.Description, JsonSerializer.Serialize(s.Items, OpnState.Json)))];
}
