using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

/// <summary>Adresse, unter der Agents den Server erreichen: die Hauptadresse (Einstellungen oder BASTION_PUBLIC_URL) oder, falls leer, die Adresse der Anfrage.</summary>
public static class PublicServerUrl
{
    public static (string Url, bool FromRequest) Resolve(IOptions<BastionOptions> options, HttpRequest request)
    {
        var configured = options.Value.PublicUrl.Trim().TrimEnd('/');
        return configured.Length > 0 ? (configured, false) : ($"{request.Scheme}://{request.Host}{request.PathBase}".TrimEnd('/'), true);
    }

    /// <summary>
    /// Wie <see cref="Resolve"/>, aber wer über die zweite Adresse da ist, bekommt diese. Für alles, was der Benutzer in seinem Browser oder Programm weiter benutzt:
    /// Eine Anmeldung, die an der einen Adresse anfängt, darf nicht an der anderen enden.
    /// </summary>
    public static string Here(BastionOptions options, HttpRequest request)
        => options.SecondUrl.Length > 0 && ServerAddresses.HostOf(options.SecondUrl) == ServerAddresses.HostOf(request) ? options.SecondUrl
            : options.PublicUrl.Trim().TrimEnd('/') is { Length: > 0 } main ? main : $"{request.Scheme}://{request.Host}{request.PathBase}".TrimEnd('/');
}
