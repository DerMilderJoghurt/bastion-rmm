using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions.Chocolatey;

/// <summary>Eine Paketquelle, wie der Agent sie nutzt.</summary>
/// <param name="Signed">Aus einer signierten Erweiterung statt von Hand eingetragen.</param>
public sealed record ChocoRepository(string Id, string Name, string Address, string? User, string? Password, bool Signed)
{
    public const string Prefix = "bastion-";
    /// <summary>Name in der Konfiguration von Chocolatey. Daran erkennt der Agent seine eigenen Einträge.</summary>
    public string Source => Prefix + Id;
    public override string ToString() => $"{Name} ({Id})";
}

/// <summary>
/// Liest einen NuGet-Feed direkt, ohne choco: um eine Quelle zu testen und um Chocolatey selbst daraus einzurichten. Kennt v2 (OData),
/// v3 (index.json) und Ordner.
/// </summary>
internal sealed partial class ChocoFeed(ChocoRepository repository, HttpClient http)
{
    private const string Tool = "chocolatey";
    private const long MaxPackage = 100 * 1024 * 1024;

    [GeneratedRegex(@"^chocolatey\.(\d+(\.\d+){1,3})\.nupkg\z", RegexOptions.IgnoreCase)] private static partial Regex PackageFile();
    [GeneratedRegex(@"^\d+(\.\d+){1,3}\z")] private static partial Regex Stable();

    /// <summary>Text für den Benutzer. <see cref="Ok"/> = false, wenn die Quelle nicht nutzbar ist.</summary>
    internal sealed record Outcome(bool Ok, string Message);

    public static HttpClient Client() => new(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = TimeSpan.FromMinutes(5) };

    private bool IsFolder => PackageAddress.IsFolder(repository.Address);
    private bool IsV3 => repository.Address.EndsWith("index.json", StringComparison.OrdinalIgnoreCase);

    public async Task<Outcome> TestAsync(CancellationToken ct)
    {
        try
        {
            if (IsFolder)
            {
                if (!Directory.Exists(repository.Address)) return new(false, "Der Ordner ist von diesem Gerät aus nicht erreichbar. Der Agent greift mit dem Computerkonto zu, die Freigabe muss es also zulassen.");
            }
            else
            {
                using var response = await GetAsync(new Uri(IsV3 ? repository.Address : Base + "Packages()?$top=1"), ct);
                var text = await response.Content.ReadAsStringAsync(ct);
                if (IsV3 ? !text.Contains("\"resources\"", StringComparison.Ordinal) : !text.Contains("<feed", StringComparison.Ordinal))
                    return new(false, "Unter der Adresse antwortet etwas, aber keine Paketquelle. Bei NuGet v2 endet sie meist auf /api/v2/ oder auf einen Schrägstrich, bei v3 auf index.json.");
            }
            var signedIn = repository.User is null || IsFolder ? "" : " Die Anmeldung klappt.";
            return new(true, $"Erreichbar.{signedIn} " + (await FindAsync(ct) is { } found ? $"Chocolatey {found.Version} liegt dort, lässt sich also auch einrichten."
                : "Das Paket „chocolatey“ liegt dort nicht. Auf Geräten, die Chocolatey schon haben, ist das egal, einrichten lässt es sich von hier nicht."));
        }
        catch (FeedException ex) { return new(false, ex.Message); }
        catch (Exception ex) when (IsNetwork(ex, ct)) { return new(false, Explain(ex)); }
    }

    /// <summary>Lädt das neueste Paket „chocolatey“. null, wenn die Quelle es nicht hat.</summary>
    public async Task<(string Version, byte[] Package)?> DownloadToolAsync(CancellationToken ct)
    {
        if (await FindAsync(ct) is not { } found) return null;
        if (IsFolder) return (found.Version, await File.ReadAllBytesAsync(found.Location, ct));
        using var response = await GetAsync(new Uri(found.Location), ct);
        if (response.Content.Headers.ContentLength > MaxPackage) throw new FeedException("Das Paket „chocolatey“ ist unerwartet groß.");
        return (found.Version, await response.Content.ReadAsByteArrayAsync(ct));
    }

    internal static bool IsNetwork(Exception ex, CancellationToken ct) => ex is HttpRequestException or IOException or UnauthorizedAccessException or JsonException or XmlException or UriFormatException
        || ex is OperationCanceledException && !ct.IsCancellationRequested;

    internal static string Explain(Exception ex) => ex is OperationCanceledException ? "Keine Antwort innerhalb der Zeit."
        : ex.InnerException is System.Security.Authentication.AuthenticationException ? "Das Gerät vertraut dem Zertifikat der Paketquelle nicht." : $"Nicht erreichbar: {ex.Message}";

    // ---------- Suche nach „chocolatey“ ----------

    private string Base => repository.Address.EndsWith('/') ? repository.Address : repository.Address + "/";

    private async Task<(string Version, string Location)?> FindAsync(CancellationToken ct)
    {
        if (IsFolder)
            return Newest(Directory.EnumerateFiles(repository.Address, Tool + ".*.nupkg", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                .Select(f => (PackageFile().Match(Path.GetFileName(f)).Groups[1].Value, f)));
        if (IsV3)
        {
            using var index = JsonDocument.Parse(await TextAsync(new Uri(repository.Address), ct));
            var content = index.RootElement.GetProperty("resources").EnumerateArray()
                .Where(r => r.GetProperty("@type").ToString().StartsWith("PackageBaseAddress", StringComparison.Ordinal)).Select(r => r.GetProperty("@id").GetString()).FirstOrDefault();
            if (content is null) return null;
            if (!content.EndsWith('/')) content += "/";
            using var response = await GetAsync(new Uri(new Uri(repository.Address), $"{content}{Tool}/index.json"), ct, missing: true);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            using var versions = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return Newest(versions.RootElement.GetProperty("versions").EnumerateArray().Select(v => v.GetString() ?? "").Select(v => (v, new Uri(new Uri(repository.Address), $"{content}{Tool}/{v}/{Tool}.{v}.nupkg").ToString())));
        }
        // Dieselbe Abfrage wie im Installationsskript von Chocolatey, die kennen auch einfache Server.
        foreach (var query in new[] { "Packages()?$filter=((Id%20eq%20%27chocolatey%27)%20and%20(not%20IsPrerelease))%20and%20IsLatestVersion", "FindPackagesById()?id=%27chocolatey%27" })
        {
            using var response = await GetAsync(new Uri(Base + query), ct, missing: true);
            if (response.IsSuccessStatusCode && ParseV2(await response.Content.ReadAsStringAsync(ct), new Uri(Base)) is { } found) return found;
        }
        return null;
    }

    internal static (string Version, string Location)? ParseV2(string xml, Uri address)
    {
        XNamespace atom = "http://www.w3.org/2005/Atom";
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return Newest(XDocument.Load(reader).Descendants(atom + "entry")
            .Select(e => (e.Descendants().FirstOrDefault(p => p.Name.LocalName == "Version")?.Value ?? "", (string?)e.Element(atom + "content")?.Attribute("src") ?? ""))
            .Where(e => e.Item2.Length > 0).Select(e => (e.Item1, new Uri(address, e.Item2).ToString())));
    }

    private static (string Version, string Location)? Newest(IEnumerable<(string Version, string Location)> all)
    {
        (string Version, string Location)? best = null;
        foreach (var one in all.Where(a => Stable().IsMatch(a.Version))) if (best is null || LooseVersion.IsNewer(one.Version, best.Value.Version)) best = one;
        return best;
    }

    // ---------- HTTP ----------

    private async Task<string> TextAsync(Uri url, CancellationToken ct)
    {
        using var response = await GetAsync(url, ct);
        return await response.Content.ReadAsStringAsync(ct);
    }

    /// <summary>Die Anmeldung geht nur an den Server der Paketquelle, nicht an das Ziel einer Weiterleitung auf einen anderen.</summary>
    private async Task<HttpResponseMessage> GetAsync(Uri url, CancellationToken ct, bool missing = false)
    {
        var home = new Uri(repository.Address);
        for (var hop = 0; hop < 5; hop++)
        {
            if (!repository.Signed && PackageAddress.IsPublic(url)) throw new FeedException("Die Paketquelle leitet auf das öffentliche Verzeichnis von Chocolatey weiter. Das nutzt Bastion nicht.");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Bastion-Agent");
            if (repository.User is not null && url.Scheme == home.Scheme && url.Authority == home.Authority)
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{repository.User}:{repository.Password}")));
            var response = await http.SendAsync(request, ct);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                var next = new Uri(url, location);
                response.Dispose();
                if (next.Scheme != Uri.UriSchemeHttps && next.Scheme != url.Scheme) throw new FeedException("Die Paketquelle leitet auf eine unsichere Adresse weiter.");
                url = next;
                continue;
            }
            if (response.IsSuccessStatusCode || missing && response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) return response;
            var code = response.StatusCode;
            response.Dispose();
            throw new FeedException(code switch
            {
                HttpStatusCode.Unauthorized => repository.User is null ? "Die Paketquelle verlangt eine Anmeldung." : "Die Paketquelle lehnt die Anmeldung ab. Benutzer oder Kennwort stimmen nicht.",
                HttpStatusCode.Forbidden => "Die Paketquelle verweigert den Zugriff.",
                HttpStatusCode.NotFound => "Unter der Adresse gibt es keine Paketquelle (404).",
                _ => $"Die Paketquelle meldet Fehler {(int)code}.",
            });
        }
        throw new FeedException("Die Paketquelle leitet zu oft weiter.");
    }

    internal sealed class FeedException(string message) : Exception(message);

    /// <summary>Entpackt das Paket in einen neuen Ordner. ZipFile lässt keine Pfade nach außen zu.</summary>
    public static void Unpack(byte[] package, string directory)
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
        Directory.CreateDirectory(directory);
        using var archive = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        archive.ExtractToDirectory(directory);
    }
}
