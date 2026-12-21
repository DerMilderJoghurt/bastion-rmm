using System.Net;

namespace Bastion.Server;

public static class ReverseProxy
{
    /// <summary>
    /// Liest Bastion:TrustedProxies, z. B. "192.168.1.1" oder "192.168.1.0/24, fd00::/8".
    /// "*" vertraut jeder Adresse (nur verwenden, wenn der Server-Port von außen nicht erreichbar ist).
    /// </summary>
    public static IReadOnlyList<IPNetwork> ParseTrustedProxies(string? value)
    {
        var result = new List<IPNetwork>();
        foreach (var entry in (value ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (entry == "*")
            {
                result.Add(IPNetwork.Parse("0.0.0.0/0"));
                result.Add(IPNetwork.Parse("::/0"));
                continue;
            }

            if (IPNetwork.TryParse(entry, out var network))
                result.Add(network);
            else if (IPAddress.TryParse(entry, out var ip))
                result.Add(new IPNetwork(ip, ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128));
            else
                throw new InvalidOperationException($"Bastion:TrustedProxies: '{entry}' ist keine gültige IP-Adresse oder kein Netz.");

            // Docker liefert IPv4-Clients teils als IPv4-gemappte IPv6-Adresse (::ffff:a.b.c.d).
            var last = result[^1];
            if (last.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                result.Add(new IPNetwork(last.BaseAddress.MapToIPv6(), 96 + last.PrefixLength));
        }
        return result;
    }
}
