using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Bastion.Server.OwnPackages.Storage;

/// <summary>Gemeinsames für S3 und WebDAV: eine Verbindung über HTTP mit verständlichen Fehlern.</summary>
public abstract class HttpStorage : PackageStorage
{
    private readonly HttpClient _http;
    private string? _refused;

    protected HttpStorage(StoreSettings settings, StoreSecret secret) : base(settings, secret)
        => _http = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = ConnectTimeout, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None,
            SslOptions = { RemoteCertificateValidationCallback = (_, certificate, _, errors) => Trusted(certificate, errors, f => _refused = f) },
        }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Wartet höchstens zwei Minuten auf die Antwort. Das Übertragen großer Dateien zählt nicht dazu.</summary>
    protected async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Bastion", null));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (request.Content is null) limit.CancelAfter(TimeSpan.FromMinutes(2));
        try { return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token); }
        catch (HttpRequestException ex) when (_refused is { } fingerprint) { throw Untrusted(fingerprint, ex); }
        catch (HttpRequestException ex) { throw Network(ex) ?? new("Die Verbindung zum Speicherort klappt nicht.", "Prüfe Adresse und Port.", ex); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new StoreException("Der Server antwortet nicht.", "Versuch es später noch einmal.", ex); }
    }

    protected static async Task CopyAsync(HttpResponseMessage response, Stream into, CancellationToken ct)
    {
        try { await response.Content.CopyToAsync(into, ct); }
        catch (Exception ex) when (ex is HttpRequestException or IOException && !ct.IsCancellationRequested) { throw new StoreException("Die Übertragung vom Speicherort ist abgebrochen.", "Versuch es noch einmal.", ex); }
    }

    /// <summary>Antwort als XML, null = es ist keins oder viel zu groß.</summary>
    protected static async Task<XDocument?> XmlAsync(HttpResponseMessage response, CancellationToken ct, int max = 16 * 1024 * 1024)
    {
        if (response.Content.Headers.ContentLength > max) return null;
        try
        {
            using var reader = XmlReader.Create(await response.Content.ReadAsStreamAsync(ct), new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = max });
            return await XDocument.LoadAsync(reader, LoadOptions.None, ct);
        }
        catch (Exception ex) when (ex is XmlException or IOException or HttpRequestException) { return null; }
    }

    protected static HttpContent Body(Stream content, long size)
    {
        var body = new StreamContent(content, 1024 * 128);
        body.Headers.ContentLength = size;
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return body;
    }

    public override void Dispose() { _http.Dispose(); base.Dispose(); }
}

/// <summary>S3 und kompatible Dienste. Unterschreibt jede Anfrage selbst (Signature Version 4), der Secret-Key verlässt Bastion nie.</summary>
public sealed class S3Storage(StoreSettings settings, StoreSecret secret) : HttpStorage(settings, secret)
{
    private const string Unsigned = "UNSIGNED-PAYLOAD", Empty = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
    private string Region => string.IsNullOrWhiteSpace(Settings.Region) ? "us-east-1" : Settings.Region;

    /// <summary>Bei AWS steht der Bucket im Namen des Servers, bei eigenen Adressen im Pfad. Das verstehen alle Dienste.</summary>
    /// <param name="name">null = der Bucket selbst.</param>
    private (Uri Base, string Path) Place(string? name)
    {
        var key = name is null ? "" : string.Join('/', Path(name).Split('/').Select(Encode));
        return string.IsNullOrWhiteSpace(Settings.Address) && !Settings.Share!.Contains('.')
            ? (new Uri($"https://{Settings.Share}.s3.{Region}.amazonaws.com"), "/" + key)
            : (new Uri(string.IsNullOrWhiteSpace(Settings.Address) ? $"https://s3.{Region}.amazonaws.com" : new Uri(Settings.Address).GetLeftPart(UriPartial.Authority)), name is null ? $"/{Encode(Settings.Share!)}" : $"/{Encode(Settings.Share!)}/{key}");
    }

    public override async Task PutAsync(string name, Stream content, long size, CancellationToken ct)
    {
        using var response = await SendAsync(Signed(HttpMethod.Put, name, Unsigned, Body(content, size)), ct);
        await CheckAsync(response, ct);
    }

    public override async Task GetAsync(string name, Stream into, CancellationToken ct)
    {
        using var response = await SendAsync(Signed(HttpMethod.Get, name, Empty), ct);
        await CheckAsync(response, ct);
        await CopyAsync(response, into, ct);
    }

    public override async Task DeleteAsync(string name, CancellationToken ct)
    {
        using var response = await SendAsync(Signed(HttpMethod.Delete, name, Empty), ct);
        if (response.StatusCode != HttpStatusCode.NotFound) await CheckAsync(response, ct);
    }

    public override async Task<long?> SizeAsync(string name, CancellationToken ct)
    {
        using var response = await SendAsync(Signed(HttpMethod.Head, name, Empty), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await CheckAsync(response, ct);
        return response.Content.Headers.ContentLength;
    }

    public override async Task<IReadOnlyList<StoredFile>> ListAsync(string ending, CancellationToken ct)
    {
        var prefix = Path("");
        List<StoredFile> found = [];
        for (string? next = null; ;)
        {
            // Die Angaben müssen nach Namen sortiert sein, sonst stimmt die Unterschrift nicht.
            var query = $"{(next is null ? "" : $"continuation-token={Encode(next)}&")}delimiter=%2F&list-type=2&prefix={Encode(prefix)}";
            using var response = await SendAsync(Signed(HttpMethod.Get, null, Empty, query: query), ct);
            await CheckAsync(response, ct);
            var page = await XmlAsync(response, ct) ?? throw new StoreException("Der Speicher antwortet anders als erwartet.", "Prüfe die Adresse und den Bucket.");
            string? Of(XElement e, string name) => e.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value;
            foreach (var file in page.Root!.Elements().Where(e => e.Name.LocalName == "Contents"))
                if (Of(file, "Key") is { } key && key.StartsWith(prefix, StringComparison.Ordinal) && key.EndsWith(ending, StringComparison.Ordinal) && long.TryParse(Of(file, "Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size)) found.Add(new(key[prefix.Length..], size));
            if (Of(page.Root, "IsTruncated") != "true" || Of(page.Root, "NextContinuationToken") is not { Length: > 0 } more || more == next || found.Count >= MaxListed) return found;
            next = more;
        }
    }

    private static async Task CheckAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        // S3 nennt den Grund als XML. Bastion nimmt daraus nur das Kürzel.
        var text = "";
        try { text = await response.Content.ReadAsStringAsync(ct); } catch (Exception ex) when (ex is HttpRequestException or IOException) { }
        var code = text.IndexOf("<Code>", StringComparison.Ordinal) is >= 0 and var at && text.IndexOf("</Code>", at, StringComparison.Ordinal) is > 0 and var end && end - at < 80 ? text[(at + 6)..end] : "";
        throw (code, (int)response.StatusCode) switch
        {
            ("NoSuchBucket", _) => new StoreException("Diesen Bucket gibt es nicht.", "Leg ihn beim Anbieter an oder prüfe den Namen."),
            ("NoSuchKey", _) or ("", 404) => FolderStorage.NotThere(),
            ("InvalidAccessKeyId", _) => new StoreException("Den Access-Key kennt der Speicher nicht.", "Prüfe den Access-Key."),
            ("SignatureDoesNotMatch", _) => new StoreException("Der Secret-Key passt nicht zum Access-Key.", "Gib den Secret-Key noch einmal ein."),
            ("RequestTimeTooSkewed", _) => new StoreException("Die Uhr des Bastion-Servers geht falsch.", "Stell die Uhrzeit auf dem Host richtig ein."),
            ("AuthorizationHeaderMalformed" or "PermanentRedirect" or "IllegalLocationConstraintException", _) or (_, 301 or 307) => new StoreException("Der Bucket liegt in einer anderen Region.", "Prüfe die Region und die Adresse."),
            ("QuotaExceeded" or "XMinioStorageFull", _) or (_, 507) => new StoreException("Am Speicherort ist kein Platz mehr frei.", "Mach dort Platz oder nimm einen anderen Speicherort."),
            ("EntityTooLarge", _) or (_, 413) => new StoreException("Die Datei ist dem Speicher zu groß.", "Viele Anbieter nehmen auf einmal höchstens 5 GB an. Nimm für so große Dateien einen anderen Speicherort."),
            (_, 401 or 403) => new StoreException("Der Speicher verweigert den Zugriff.", "Der Access-Key braucht für diesen Bucket das Recht zum Lesen, Schreiben und Löschen."),
            var (c, status) => new StoreException($"Der Speicher meldet einen Fehler ({(c.Length > 0 ? c : status)}).", "Versuch es später noch einmal."),
        };
    }

    public override string DirectUrl(string name, TimeSpan lifetime, DateTimeOffset now)
    {
        var (server, path) = Place(name);
        var (stamp, scope) = Stamp(now);
        var query = $"X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Credential={Encode($"{Settings.User}/{scope}")}&X-Amz-Date={stamp}&X-Amz-Expires={(int)lifetime.TotalSeconds}&X-Amz-SignedHeaders=host";
        var signature = Sign($"GET\n{path}\n{query}\nhost:{server.Authority}\n\nhost\n{Unsigned}", stamp, scope);
        return $"{server.GetLeftPart(UriPartial.Authority)}{path}?{query}&X-Amz-Signature={signature}";
    }

    private HttpRequestMessage Signed(HttpMethod method, string? name, string payload, HttpContent? content = null, string query = "")
    {
        var (server, path) = Place(name);
        var (stamp, scope) = Stamp(DateTimeOffset.UtcNow);
        const string Names = "host;x-amz-content-sha256;x-amz-date";
        var signature = Sign($"{method}\n{path}\n{query}\nhost:{server.Authority}\nx-amz-content-sha256:{payload}\nx-amz-date:{stamp}\n\n{Names}\n{payload}", stamp, scope);
        var request = new HttpRequestMessage(method, new Uri(server.GetLeftPart(UriPartial.Authority) + path + (query.Length > 0 ? "?" + query : ""), new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true })) { Content = content };
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payload);
        request.Headers.TryAddWithoutValidation("x-amz-date", stamp);
        request.Headers.TryAddWithoutValidation("Authorization", $"AWS4-HMAC-SHA256 Credential={Settings.User}/{scope}, SignedHeaders={Names}, Signature={signature}");
        return request;
    }

    private (string Stamp, string Scope) Stamp(DateTimeOffset now)
    {
        var stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        return (stamp, $"{stamp[..8]}/{Region}/s3/aws4_request");
    }

    private string Sign(string request, string stamp, string scope)
    {
        var text = $"AWS4-HMAC-SHA256\n{stamp}\n{scope}\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request)))}";
        var key = Encoding.UTF8.GetBytes("AWS4" + Secret.Password);
        foreach (var part in scope.Split('/')) key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>S3 verlangt genau diese Schreibweise, sonst stimmt die Unterschrift nicht.</summary>
    private static string Encode(string text) => Uri.EscapeDataString(text);
}
