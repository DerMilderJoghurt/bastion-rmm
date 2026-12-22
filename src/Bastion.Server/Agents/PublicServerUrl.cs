using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

/// <summary>Adresse, unter der Agents den Server erreichen: BASTION_PUBLIC_URL oder, falls leer, die Adresse der Anfrage.</summary>
public static class PublicServerUrl
{
    public static (string Url, bool FromRequest) Resolve(IOptions<BastionOptions> options, HttpRequest request)
    {
        var configured = options.Value.PublicUrl.Trim().TrimEnd('/');
        return configured.Length > 0 ? (configured, false) : ($"{request.Scheme}://{request.Host}{request.PathBase}".TrimEnd('/'), true);
    }
}
