using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace Bastion.Server.OwnPackages.Storage;

/// <summary>WebDAV, zum Beispiel Nextcloud. Das Kennwort geht nur verschlüsselt hinaus, deshalb nur mit https://.</summary>
public sealed class WebDavStorage(StoreSettings settings, StoreSecret secret) : HttpStorage(settings, secret)
{
    private static readonly HttpMethod MkCol = new("MKCOL"), Move = new("MOVE"), PropFind = new("PROPFIND");
    private static readonly XNamespace Dav = "DAV:";

    private Uri At(string path) => new(Settings.Address!.TrimEnd('/') + "/" + string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString)));

    private Task<HttpResponseMessage> CallAsync(HttpMethod method, string path, CancellationToken ct, HttpContent? content = null, params (string, string)[] headers)
    {
        var request = new HttpRequestMessage(method, At(path)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Settings.User}:{Secret.Password}")));
        foreach (var (key, value) in headers) request.Headers.TryAddWithoutValidation(key, value);
        return SendAsync(request, ct);
    }

    public override async Task PutAsync(string name, Stream content, long size, CancellationToken ct)
    {
        // Der Ordner entsteht Stück für Stück. 405 heißt, es gibt ihn schon.
        var folder = "";
        foreach (var part in (Settings.Folder ?? "").Split('/', '\\').Where(p => p.Length > 0))
        {
            using var made = await CallAsync(MkCol, folder += "/" + part, ct);
            if (made.StatusCode is not (HttpStatusCode.MethodNotAllowed or HttpStatusCode.Conflict)) Check(made);
        }
        var temporary = Path(name) + ".teil";
        using (var put = await CallAsync(HttpMethod.Put, temporary, ct, Body(content, size))) Check(put);
        using var moved = await CallAsync(Move, temporary, ct, null, ("Destination", At(Path(name)).AbsoluteUri), ("Overwrite", "T"));
        Check(moved);
    }

    public override async Task GetAsync(string name, Stream into, CancellationToken ct)
    {
        using var response = await CallAsync(HttpMethod.Get, Path(name), ct);
        Check(response);
        await CopyAsync(response, into, ct);
    }

    public override async Task DeleteAsync(string name, CancellationToken ct)
    {
        foreach (var path in new[] { Path(name), Path(name) + ".teil" })
        {
            using var response = await CallAsync(HttpMethod.Delete, path, ct);
            if (response.StatusCode != HttpStatusCode.NotFound) Check(response);
        }
    }

    public override async Task<long?> SizeAsync(string name, CancellationToken ct)
    {
        using var response = await CallAsync(HttpMethod.Head, Path(name), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        Check(response);
        return response.Content.Headers.ContentLength;
    }

    public override async Task<long?> FreeAsync(CancellationToken ct)
    {
        const string Ask = """<?xml version="1.0"?><d:propfind xmlns:d="DAV:"><d:prop><d:quota-available-bytes/></d:prop></d:propfind>""";
        using var response = await CallAsync(PropFind, Settings.Folder ?? "", ct, new StringContent(Ask, Encoding.UTF8, "application/xml"), ("Depth", "0"));
        if (response.StatusCode != HttpStatusCode.MultiStatus) return null;
        var value = (await XmlAsync(response, ct, 1024 * 1024))?.Descendants(Dav + "quota-available-bytes").FirstOrDefault()?.Value;
        // Negative Werte heißen bei Nextcloud „unbegrenzt“ oder „unbekannt“.
        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var free) && free >= 0 ? free : null;
    }

    public override async Task<IReadOnlyList<StoredFile>> ListAsync(string ending, CancellationToken ct)
    {
        const string Ask = """<?xml version="1.0"?><d:propfind xmlns:d="DAV:"><d:prop><d:getcontentlength/><d:resourcetype/></d:prop></d:propfind>""";
        using var response = await CallAsync(PropFind, Settings.Folder ?? "", ct, new StringContent(Ask, Encoding.UTF8, "application/xml"), ("Depth", "1"));
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        Check(response);
        if (response.StatusCode != HttpStatusCode.MultiStatus || await XmlAsync(response, ct) is not { } answer) throw new StoreException("Diese Adresse ist kein WebDAV.", "Bei Nextcloud endet sie auf /remote.php/dav/files/ und den Namen des Benutzers.");
        return [.. answer.Descendants(Dav + "response").Where(r => !r.Descendants(Dav + "collection").Any())
            // Manche Server nennen die ganze Adresse, andere nur den Pfad. Der Name steht immer hinten.
            .Select(r => (Name: Uri.UnescapeDataString((r.Element(Dav + "href")?.Value ?? "").Trim().Split('/')[^1]), Size: long.TryParse(r.Descendants(Dav + "getcontentlength").FirstOrDefault()?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1))
            .Where(f => f.Size >= 0 && f.Name.EndsWith(ending, StringComparison.Ordinal)).Take(MaxListed).Select(f => new StoredFile(f.Name, f.Size))];
    }

    private static void Check(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        throw (int)response.StatusCode switch
        {
            401 => new StoreException("Die Anmeldung wurde abgelehnt.", "Prüfe Benutzer und Kennwort. Nextcloud braucht hier ein App-Passwort."),
            403 => new StoreException("Der Server verweigert den Zugriff.", "Der Benutzer braucht in diesem Ordner das Recht zum Lesen, Schreiben und Löschen."),
            404 => FolderStorage.NotThere(),
            405 or 501 => new StoreException("Diese Adresse ist kein WebDAV.", "Bei Nextcloud endet sie auf /remote.php/dav/files/ und den Namen des Benutzers."),
            409 => new StoreException("Den Ordner gibt es auf dem Server nicht.", "Prüfe die Adresse und den Ordner."),
            413 => new StoreException("Die Datei ist dem Server zu groß.", "Erhöhe dort die größte erlaubte Dateigröße."),
            423 => new StoreException("Die Datei ist auf dem Server gesperrt.", "Versuch es später noch einmal."),
            507 => new StoreException("Am Speicherort ist kein Platz mehr frei.", "Mach dort Platz oder nimm einen anderen Speicherort."),
            >= 300 and < 400 => new StoreException("Der Server leitet auf eine andere Adresse um.", "Trag die endgültige Adresse ein."),
            var status => new StoreException($"Der Server meldet einen Fehler ({status}).", "Versuch es später noch einmal."),
        };
    }
}
