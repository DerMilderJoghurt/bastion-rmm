using System.Net;
using System.Net.Sockets;

namespace Bastion.Shared.Contracts;

/// <summary>
/// Weitere Netze, die ein Gerät erreicht, ohne selbst darin zu hängen (ab 0.80.0). Server und Agent prüfen mit demselben Code: Nur private
/// Adressbereiche und kein Netz größer als /16, sonst ließe sich über ein VPN der ganze Verkehr eines PCs umleiten.
/// </summary>
public static class ExtraNetworks
{
    /// <summary>Höchstens so viele an einem Gerät, mit denen vom Kunden und Standort zusammen.</summary>
    public const int Max = 32;
    public const int MinBits = 16, MaxDescription = 100;

    private static readonly NetPrefix[] Private = [new(0x0A000000, 8), new(0xAC100000, 12), new(0xC0A80000, 16), new(0x64400000, 10)];

    public readonly record struct Entry(NetPrefix Net, string Description);

    /// <summary>Liest „10.20.0.0/24“. null, wenn es kein Netz ist oder keines, das Bastion einbindet.</summary>
    public static NetPrefix? Read(string? text) => One(text ?? "").Net;

    /// <summary>
    /// Eingabe des Benutzers: eins je Zeile oder durch Komma getrennt, dahinter darf eine Beschreibung stehen. Ein Komma in der Beschreibung bleibt.
    /// </summary>
    /// <returns>Fehler ist ein Text für den Benutzer oder null.</returns>
    public static (IReadOnlyList<Entry> Entries, string? Error) Parse(string? text)
    {
        var entries = new List<Entry>();
        foreach (var line in (text ?? "").Split(['\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fresh = false;
            foreach (var part in line.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (fresh && !char.IsAsciiDigit(part[0])) { entries[^1] = entries[^1] with { Description = $"{entries[^1].Description}, {part}".TrimStart(',', ' ') }; continue; }
                var space = part.IndexOfAny([' ', '\t']);
                var (net, problem) = One(space < 0 ? part : part[..space]);
                if (net is not { } found) return ([], problem);
                if (entries.Any(e => e.Net == found)) return ([], $"{found} steht doppelt in der Eingabe.");
                entries.Add(new(found, space < 0 ? "" : part[space..].Trim(' ', '\t', '–', '-', ':')));
                fresh = true;
            }
        }
        if (entries.Count > Max) return ([], $"Höchstens {Max} Netze auf einmal.");
        return (entries.Select(e => e with { Description = e.Description.Length > MaxDescription ? e.Description[..MaxDescription] : e.Description }).ToList(), null);
    }

    private static (NetPrefix? Net, string? Problem) One(string text)
    {
        var shown = text.Length > 40 ? text[..40] + "…" : text;
        if (text.Split('/') is not [var address, var length]) return (null, $"„{shown}“ ist kein Netz. Gib es mit seiner Länge an, zum Beispiel 10.20.0.0/24, ein einzelnes Gerät mit /32.");
        // Nur vollständige Adressen: „10.20.1“ würde sonst als 10.20.0.1 gelesen.
        if (address.Count(c => c == '.') != 3 || !IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork || !byte.TryParse(length, out var bits) || bits > 32)
            return (null, $"„{shown}“ ist kein Netz. Richtig wäre zum Beispiel 10.20.0.0/24.");
        if (bits < MinBits) return (null, $"{shown} ist zu groß. Das größte mögliche Netz ist /{MinBits}.");
        var net = NetPrefix.Of(ip, bits);
        return Private.Any(p => p.Contains(net)) ? (net, null) : (null, $"{net} ist kein privates Netz. Möglich sind Netze in 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16 und 100.64.0.0/10.");
    }

    /// <summary>Lässt weg, was schon in einem anderen Netz steckt. Sonst bekäme der PC zwei Wege zum selben Ziel. Die Reihenfolge bleibt.</summary>
    public static IReadOnlyList<NetPrefix> Combine(IEnumerable<NetPrefix> networks)
    {
        var all = networks.Distinct().ToList();
        return all.Where(n => !all.Any(o => o != n && o.Contains(n))).ToList();
    }
}

/// <summary>Antwort auf <see cref="AgentActions.NetCheck"/>.</summary>
/// <param name="Own">Netze, in denen das Gerät selbst hängt.</param>
/// <param name="Routes">Weitere private Netze aus seiner Routing-Tabelle, als Vorschlag.</param>
public sealed record NetCheckDto(IReadOnlyList<string> Own, IReadOnlyList<NetCheckResult> Results, IReadOnlyList<NetCheckRoute> Routes);

/// <param name="State">ok, unreachable (sicher nicht erreichbar) oder unknown (niemand hat geantwortet).</param>
/// <param name="Reason">Warum, als Satz für den Benutzer.</param>
public sealed record NetCheckResult(string Net, string State, string Reason);

public sealed record NetCheckRoute(string Net, string? Gateway, string? Interface);
