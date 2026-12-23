namespace Bastion.Shared.Contracts;

/// <summary>Paketquellen für dieses Gerät (ab Agent 0.70.0). Kommt nach jedem Inventar und bei jeder Änderung, eine leere Liste räumt auf.</summary>
/// <param name="Chocolatey">In dieser Reihenfolge: Hat eine Quelle das Paket, zählen die folgenden dafür nicht.</param>
public sealed record PackageSetupDto(IReadOnlyList<PackageRepositoryDto> Chocolatey);

/// <param name="Id">Kennung aus Bastion, nur Kleinbuchstaben und Ziffern.</param>
/// <param name="Address">Adresse des Feeds oder ein Ordner. Bei einer Erweiterung leer, die Adresse steht dann in deren signierter Datei.</param>
/// <param name="Extension">Kurzname der Erweiterung, aus der die Quelle kommt.</param>
public sealed record PackageRepositoryDto(string Id, string Name, string? Address, string? User = null, string? Password = null, string? Extension = null)
{
    /// <summary>Ohne Anmeldung, damit sie nicht versehentlich in ein Protokoll gerät.</summary>
    public override string ToString() => $"{Name} ({Id})";
}

/// <summary>Stand der Paketverwaltung auf dem Gerät.</summary>
/// <param name="Version">null = nicht installiert.</param>
/// <param name="Repositories">Kennungen der Paketquellen, die der Agent nutzt.</param>
/// <param name="Error">Was beim Einrichten der Paketquellen nicht geklappt hat.</param>
public sealed record PackageToolDto(string Id, string? Version, IReadOnlyList<string> Repositories, string? Error = null, DateTimeOffset? SelfUpdatedUtc = null, string? SelfUpdatedFrom = null);

/// <summary>Welche Adressen als eigene Paketquelle gehen. Server und Agent prüfen beide.</summary>
public static class PackageAddress
{
    public const string TermsUrl = "https://chocolatey.org/terms";

    /// <summary>
    /// Das öffentliche Verzeichnis darf nach den Bedingungen von Chocolatey nicht direkt genutzt werden, um Geräte zu verwalten. Bastion
    /// fragt es deshalb nicht ab. „licensedpackages“ ist der Feed für Kunden von Chocolatey und davon nicht betroffen.
    /// </summary>
    public static bool IsPublic(Uri address)
        => address.IdnHost.TrimEnd('.') is var host && (host.Equals("chocolatey.org", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".chocolatey.org", StringComparison.OrdinalIgnoreCase))
            && !host.Equals("licensedpackages.chocolatey.org", StringComparison.OrdinalIgnoreCase);

    public static bool IsFolder(string address) => address.StartsWith(@"\\", StringComparison.Ordinal) || address.Length > 2 && char.IsAsciiLetter(address[0]) && address[1] == ':' && address[2] == '\\';

    /// <summary>Gibt zurück, warum die Adresse nicht geht, oder null.</summary>
    public static string? Problem(string? address)
    {
        const string hint = "Bitte eine Adresse mit https:// oder http:// angeben oder einen Ordner wie \\\\server\\pakete.";
        if (string.IsNullOrWhiteSpace(address) || address.Length > 500 || address.Any(c => char.IsControl(c) || c is '"' or '\'' or ';' or '|' or '<' or '>')) return hint;
        if (IsFolder(address)) return address.Contains('/') || address.Split('\\').Contains("..") ? hint : null;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp || uri.Host.Length == 0) return hint;
        if (uri.UserInfo.Length > 0) return "Benutzer und Kennwort gehören in die eigenen Felder, nicht in die Adresse.";
        return IsPublic(uri) ? "Das öffentliche Verzeichnis von Chocolatey lässt sich nicht als eigene Paketquelle eintragen. Nach den Bedingungen von Chocolatey darf es nicht direkt genutzt werden, um Geräte zu verwalten." : null;
    }
}
