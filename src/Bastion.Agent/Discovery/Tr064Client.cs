using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Discovery;

/// <summary>
/// Liest einen Router über TR-064 aus (ab 0.62.0) und steuert ihn (ab 0.63.0, Tr064Client.Control.cs). Welche Dienste und Aktionen er anbietet, steht
/// in seiner eigenen Beschreibung, darum geht es mit jedem Router, der den Standard kennt. Die FRITZ!Box bringt eigene Erweiterungen (X_AVM-DE) mit.
/// Benutzer und Passwort gehen per Digest an das Gerät, also nie im Klartext.
/// </summary>
internal sealed partial class Tr064Client : IDisposable
{
    internal const int MaxHosts = 1024, MaxForwards = 256, MaxPlugs = 64, MaxWlans = 8;
    private const int Port = 49000, MaxContent = 8 * 1024 * 1024;
    /// <summary>Den Benutzernamen schreibt TR-064 für Router vor, die nur ein Kennwort kennen.</summary>
    private const string DefaultUser = "dslf-config";
    private const string RootDevice = "urn:dslforum-org:device:InternetGatewayDevice:1";
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(4), ReadTimeout = TimeSpan.FromSeconds(25);

    /// <param name="Type">Zum Beispiel urn:dslforum-org:service:DeviceInfo:1.</param>
    /// <param name="Scpd">Beschreibung der Aktionen dieses Dienstes.</param>
    internal sealed record Service(string Type, string Url, string Scpd)
    {
        public bool Is(string name) => Type.EndsWith(":service:" + name, StringComparison.Ordinal) || Type.Contains(":service:" + name + ":", StringComparison.Ordinal);
    }

    /// <summary>Der Router hat die Aktion mit einem Fehler aus seiner Dokumentation abgelehnt.</summary>
    private sealed class Tr064Failure(int code) : Exception($"TR-064-Fehler {code}") { public int Code => code; }

    private readonly HttpClient _http;
    /// <summary>Adresse, unter der die Beschreibung lag. Alles andere muss auf demselben Gerät liegen.</summary>
    private readonly Uri _base;
    private readonly Uri _control;
    private readonly IReadOnlyList<Service> _services;
    private Tr064Dto _found;
    private string? _token;

    private Tr064Client(Router router, Tr064Access access, int? securePort = null)
    {
        (_base, _services, _found) = (router.Address, router.Services, router.Info);
        _control = securePort is { } port ? new UriBuilder("https", _base.Host, port).Uri : _base;
        _http = Http(string.IsNullOrEmpty(access.Password) ? null : new CredentialCache { { _control, "Digest", new NetworkCredential(string.IsNullOrEmpty(access.User) ? DefaultUser : access.User, access.Password) } });
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Direkt ins lokale Netz, nicht über einen Proxy, und nur zu dem Gerät, das gemeint ist.</summary>
    private static HttpClient Http(ICredentials? login = null)
    {
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, Credentials = login, PreAuthenticate = true };
        // Router haben im lokalen Netz nur ein selbst ausgestelltes Zertifikat. Verschlüsselt ist es trotzdem, und das Kennwort geht auch hier nur per Digest hinaus.
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return new(handler) { MaxResponseContentBufferSize = MaxContent };
    }

    // ---- Finden ----

    /// <summary>Beschreibung des Routers und wo sie liegt.</summary>
    private sealed record Router(Uri Address, Tr064Dto Info, IReadOnlyList<Service> Services);

    /// <summary>Üblich ist Port 49000. Liegt die Beschreibung woanders, verrät der Router es auf Nachfrage (SSDP).</summary>
    private static async Task<(Router?, string?)> FindAsync(IPAddress ip, int port, CancellationToken ct)
    {
        using var http = Http();
        var (router, answered) = await DescribeAsync(http, new Uri($"http://{ip}:{port}/tr64desc.xml"), ct);
        if (router is null && await SearchAsync(ip, ct) is { } location)
        {
            var (other, replied) = await DescribeAsync(http, location, ct);
            (router, answered) = (other, answered || replied);
        }
        return router is not null ? (router, null) : (null, answered ? "Das Gerät antwortet, aber nicht mit TR-064."
            : "Keine Antwort über TR-064. Bei einer FRITZ!Box muss unter Heimnetz, Netzwerk der Zugriff für Anwendungen eingeschaltet sein, bei anderen Routern TR-064 selbst.");
    }

    private static async Task<(Router?, bool Answered)> DescribeAsync(HttpClient http, Uri url, CancellationToken ct)
    {
        using var limit = Limit(CheckTimeout, ct);
        try
        {
            var root = Parse(await http.GetStringAsync(url, limit.Token));
            return (root is not null && Describe(root) is { } info && Services(root) is { Count: > 0 } services ? new(new(url, "/"), info, services) : null, true);
        }
        catch (HttpRequestException ex) { return (null, ex.StatusCode is not null); }
        catch (OperationCanceledException) { return (null, false); }
    }

    /// <summary>Fragt nur dieses eine Gerät, nicht das ganze Netz.</summary>
    private static async Task<Uri?> SearchAsync(IPAddress ip, CancellationToken ct)
    {
        using var limit = Limit(TimeSpan.FromSeconds(2), ct);
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var question = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: {ip}:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: {RootDevice}\r\n\r\n");
            await udp.SendAsync(question, new IPEndPoint(ip, 1900), limit.Token);
            while (true)
            {
                var reply = await udp.ReceiveAsync(limit.Token);
                if (reply.RemoteEndPoint.Address.Equals(ip) && Location(Encoding.ASCII.GetString(reply.Buffer), ip) is { } url) return url;
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return null; }
    }

    /// <summary>Adresse der Beschreibung aus einer SSDP-Antwort, aber nur auf dem gefragten Gerät.</summary>
    internal static Uri? Location(string reply, IPAddress ip)
    {
        var lines = reply.Split('\n').Select(l => l.Trim()).ToList();
        string? Header(string name) => lines.FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..].Trim();
        return Header("ST")?.StartsWith("urn:dslforum-org:", StringComparison.OrdinalIgnoreCase) == true && Uri.TryCreate(Header("LOCATION"), UriKind.Absolute, out var url)
            && url.Scheme == Uri.UriSchemeHttp && IPAddress.TryParse(url.Host, out var host) && host.Equals(ip) ? url : null;
    }

    // ---- Lesen ----

    public static async Task<(Tr064Dto?, string?)> ReadAsync(IPAddress ip, Tr064Access access, bool full, CancellationToken ct, int port = Port)
    {
        var (router, error) = await FindAsync(ip, port, ct);
        if (router is null) return (null, error);
        if (!full || string.IsNullOrEmpty(access.Password)) return (router.Info, null);
        using var client = new Tr064Client(router, access);
        using var time = Limit(ReadTimeout, ct);
        try { await client.DetailsAsync(time.Token); }
        catch (OperationCanceledException) { client._found = client._found with { Notice = "Das Gerät antwortet zu langsam, darum sind nicht alle Angaben da." }; }
        return (client._found, null);
    }

    private static CancellationTokenSource Limit(TimeSpan time, CancellationToken ct)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(time);
        return limit;
    }

    private async Task DetailsAsync(CancellationToken ct)
    {
        Dictionary<string, string> info;
        try { info = await CallAsync("DeviceInfo:1", "GetInfo", ct) ?? []; }
        catch (UnauthorizedAccessException) { _found = _found with { Notice = "Benutzer oder Kennwort stimmt nicht, oder dem Benutzer fehlt das Recht für die Einstellungen." }; return; }
        _found = _found with
        {
            Model = Text(info, "NewModelName") ?? _found.Model, Firmware = Text(info, "NewSoftwareVersion") ?? _found.Firmware,
            Serial = Text(info, "NewSerialNumber"), UptimeSeconds = Number(info, "NewUpTime"),
        };
        // Jeder Teil für sich: Fehlt dem Benutzer ein Recht, etwa für Smart Home, soll der Rest trotzdem da sein.
        var denied = false;
        async Task Part(Func<Task> read) { try { await read(); } catch (UnauthorizedAccessException) { denied = true; } }
        await Part(async () =>
        {
            var line = await CallAsync("WANCommonInterfaceConfig:1", "GetCommonLinkProperties", ct) ?? [];
            _found = _found with { Down = Number(line, "NewLayer1DownstreamMaxBitRate"), Up = Number(line, "NewLayer1UpstreamMaxBitRate") };
        });
        await Part(async () =>
        {
            var wan = (await WanAsync(ct)).State;
            var connected = Text(wan, "NewConnectionStatus") is { } status ? status == "Connected" : (bool?)null;
            _found = _found with
            {
                Connected = connected, ConnectedSeconds = connected == true ? Number(wan, "NewUptime") : null,
                ExternalIp = connected == true && IPAddress.TryParse(Text(wan, "NewExternalIPAddress"), out var ip) && !ip.Equals(IPAddress.Any) ? ip.ToString() : null,
            };
        });
        await Part(async () => _found = _found with { Hosts = await HostsAsync(ct) });
        await FeaturesAsync(Part, ct);
        if (denied) _found = _found with { Notice = "Dem Benutzer fehlen Rechte, darum sind nicht alle Angaben da." };
    }

    /// <summary>Je nach Anschluss meldet sich die Einwahl (DSL) oder die IP-Verbindung (Kabel, Glasfaser, hinter einem Modem).</summary>
    private async Task<(Service? Service, Dictionary<string, string>? State)> WanAsync(CancellationToken ct)
    {
        (Service?, Dictionary<string, string>?) best = default;
        foreach (var service in All("WANPPPConnection").Concat(All("WANIPConnection")).Take(8))
        {
            if (await CallAsync(service, "GetInfo", ct) is not { } state) continue;
            if (Text(state, "NewConnectionStatus") == "Connected") return (service, state);
            if (best.Item2 is null) best = (service, state);
        }
        return best;
    }

    /// <summary>Bekannte Geräte. Die FRITZ!Box gibt die ganze Liste auf einmal heraus, andere Router nur einzeln.</summary>
    private async Task<IReadOnlyList<Tr064HostDto>?> HostsAsync(CancellationToken ct)
    {
        var path = Text(await CallAsync("Hosts:1", "X_AVM-DE_GetHostListPath", ct), "NewX_AVM-DE_HostListPath");
        // Nur ein Pfad auf demselben Gerät, nie eine fremde Adresse.
        if (path is not null && path.StartsWith('/') && Address(path) is { } url)
        {
            try { return ParseHosts(Parse(await _http.GetStringAsync(url, ct))); }
            catch (HttpRequestException) { }
        }
        var count = Number(await CallAsync("Hosts:1", "GetHostNumberOfEntries", ct), "NewHostNumberOfEntries");
        if (count is null) return null;
        var hosts = new List<Tr064HostDto>();
        for (var i = 0; i < Math.Min(count.Value, 128); i++)
            if (await CallAsync("Hosts:1", "GetGenericHostEntry", ct, ("NewIndex", i.ToString())) is { } h)
                hosts.Add(new(Text(h, "NewHostName"), Text(h, "NewIPAddress"), Text(h, "NewMACAddress"), Flag(h, "NewActive"), Text(h, "NewInterfaceType")));
        return hosts;
    }

    // ---- Aufrufe ----

    private IEnumerable<Service> All(string name) => _services.Where(s => s.Is(name));

    /// <summary>Adresse auf dem Router, für die Anmeldung verschlüsselt, wenn er das kann. null = sie zeigt auf ein anderes Gerät.</summary>
    private Uri? Address(string path)
        => Uri.TryCreate(_base, path, out var url) && url.Authority == _base.Authority && url.Scheme == _base.Scheme ? new(_control, url.PathAndQuery) : null;

    /// <summary>null = diesen Dienst oder diese Abfrage gibt es an dem Gerät nicht.</summary>
    private Task<Dictionary<string, string>?> CallAsync(string service, string action, CancellationToken ct, params (string Name, string Value)[] args)
        => CallAsync(_services.FirstOrDefault(s => s.Is(service)), action, ct, args);

    private async Task<Dictionary<string, string>?> CallAsync(Service? service, string action, CancellationToken ct, params (string Name, string Value)[] args)
    {
        if (service is null) return null;
        try { return await InvokeAsync(service, action, ct, args); }
        catch (Exception ex) when (ex is Tr064Failure or HttpRequestException) { return null; }
    }

    /// <summary>Wie <see cref="CallAsync(Service, string, CancellationToken, ValueTuple{string, string}[])"/>, meldet aber, woran es lag.</summary>
    private async Task<Dictionary<string, string>> InvokeAsync(Service service, string action, CancellationToken ct, params (string Name, string Value)[] args)
    {
        var url = Address(service.Url) ?? throw new Tr064Failure(401);
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(Envelope(service.Type, action, _token, args), Encoding.UTF8, "text/xml") };
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{service.Type}#{action}\"");
        using var reply = await _http.SendAsync(request, ct);
        if (reply.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new UnauthorizedAccessException();
        var root = Parse(await reply.Content.ReadAsStringAsync(ct));
        if (!reply.IsSuccessStatusCode) throw new Tr064Failure(ErrorCode(root));
        var answer = root?.Descendants().FirstOrDefault(e => e.Name.LocalName == action + "Response") ?? throw new Tr064Failure(0);
        return answer.Elements().GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.First().Value.Trim());
    }

    /// <param name="token">Nachweis der Bestätigung an der FRITZ!Box (X_AVM-DE_Auth).</param>
    internal static string Envelope(string type, string action, string? token, params (string Name, string Value)[] args)
        => $"""<?xml version="1.0" encoding="utf-8"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">{(token is null ? "" : $"""<s:Header><avm:token xmlns:avm="avm.de" s:mustUnderstand="1">{SecurityElement.Escape(token)}</avm:token></s:Header>""")}<s:Body><u:{action} xmlns:u="{SecurityElement.Escape(type)}">{string.Concat(args.Select(a => $"<{a.Name}>{SecurityElement.Escape(a.Value)}</{a.Name}>"))}</u:{action}></s:Body></s:Envelope>""";

    /// <summary>Fehlernummer aus einer SOAP-Antwort, 0 = keine angegeben.</summary>
    internal static int ErrorCode(XElement? root) => int.TryParse(root?.Descendants().FirstOrDefault(e => e.Name.LocalName == "errorCode")?.Value.Trim(), out var code) ? code : 0;

    internal static XElement? Parse(string text)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader).Root;
        }
        catch (XmlException) { return null; }
    }

    internal static Tr064Dto? Describe(XElement? root)
    {
        string? Value(string name) => Clip(root?.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value);
        var found = new Tr064Dto(Value("friendlyName"), Value("manufacturer"), Value("modelName"), Value("Display"));
        return found.Name is null && found.Model is null ? null : found;
    }

    internal static IReadOnlyList<Service> Services(XElement root)
    {
        static string Child(XElement e, string name) => e.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value.Trim() ?? "";
        return root.Descendants().Where(e => e.Name.LocalName == "service").Select(e => new Service(Child(e, "serviceType"), Child(e, "controlURL"), Child(e, "SCPDURL"))).Where(s => s.Type.Length > 0 && s.Url.Length > 0).ToList();
    }

    internal static IReadOnlyList<Tr064HostDto>? ParseHosts(XElement? root)
    {
        if (root is null) return null;
        return root.Descendants().Where(e => e.Name.LocalName == "Item").Take(MaxHosts).Select(e =>
        {
            string? Value(string name) => Clip(e.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value);
            // Der Name, den der Besitzer in der FRITZ!Box vergeben hat, ist der bessere.
            return new Tr064HostDto(Value("X_AVM-DE_FriendlyName") ?? Value("HostName"), Value("IPAddress"), Value("MACAddress"), Value("Active") == "1", Value("InterfaceType"),
                Value("X_AVM-DE_Disallow") is { } blocked ? blocked == "1" : null);
        }).ToList();
    }

    private static string? Clip(string? text) => text?.Trim() is { Length: > 0 } t ? t.Length > 200 ? t[..200] : t : null;
    private static string? Text(Dictionary<string, string>? values, string name) => Clip(values?.GetValueOrDefault(name));
    private static long? Number(Dictionary<string, string>? values, string name) => long.TryParse(Text(values, name), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    private static bool Flag(Dictionary<string, string>? values, string name) => Text(values, name) is "1" or "true" or "True";
}
