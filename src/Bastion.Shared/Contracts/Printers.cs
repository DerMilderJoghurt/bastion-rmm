using System.Net;

namespace Bastion.Shared.Contracts;

/// <summary>Was sich an einem Drucker ändern lässt (ab 0.79.0).</summary>
/// <param name="Drivers">Auf dem Gerät vorhandene Treiber, leer = lässt sich hier nicht wählen.</param>
/// <param name="CanRename">CUPS kann Drucker nicht umbenennen.</param>
/// <param name="Address">Adresse im Netz, null = der Drucker hängt nicht an einem Anschluss mit IP-Adresse.</param>
/// <param name="OtherOnPort">Andere Drucker am selben Anschluss.</param>
public sealed record PrinterDetailDto(PrinterDto Printer, IReadOnlyList<string> Drivers, bool CanRename, bool CanShare, string? Address, IReadOnlyList<string> OtherOnPort, string? Hint = null);

/// <summary>Drucker ändern (ab 0.79.0).</summary>
/// <param name="Port">Bisheriger Anschluss: Hat er sich geändert, tut der Agent nichts.</param>
/// <param name="Address">Neue Adresse im Netz, null = Anschluss bleibt.</param>
public sealed record PrinterOrder(string Old, string Name, string? Port, bool Shared, string? ShareName, string? Address, string? Driver, string? Location, string? Comment);

public static class PrinterRules
{
    public const int MaxName = 220, MaxShare = 80, MaxText = 255;

    public static string? Error(PrinterOrder o)
    {
        if (o.Old is not { Length: > 0 and <= 300 }) return "Der Drucker fehlt.";
        if (o.Name.Length == 0) return "Der Name fehlt.";
        if (o.Name.Length > MaxName || o.Name.Any(c => char.IsControl(c) || c is '\\' or ',' or '!')) return "Der Name darf höchstens 220 Zeichen haben und keines dieser Zeichen enthalten: \\ , !";
        if (o.Shared && o.ShareName is { } share && ShareRules.NameError("windows", share) is { } bad) return "Freigabename: " + bad;
        foreach (var text in new[] { o.Location, o.Comment }) if (text is not null && (text.Length > MaxText || text.Any(c => char.IsControl(c) && c is not ('\n' or '\r')))) return "Standort oder Kommentar sind zu lang oder enthalten Steuerzeichen.";
        if (o.Address is { } address && !IsHost(address)) return "Das ist keine gültige IP-Adresse und kein gültiger Name.";
        return null;
    }

    /// <summary>IP-Adresse oder DNS-Name, ohne Anschluss und ohne Pfad.</summary>
    public static bool IsHost(string host)
        => IPAddress.TryParse(host, out var ip) ? host.Contains(':') || host.Count(c => c == '.') == 3 && ip.ToString() == host
            : host.Length is > 0 and < 254 && !host.All(c => char.IsAsciiDigit(c) || c == '.') && host.Split('.').All(p => p.Length is > 0 and < 64 && p.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && p[0] != '-' && p[^1] != '-');
}
