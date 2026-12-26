using System.Text;
using System.Text.Json;

namespace Bastion.Sensors.Hardware;

/// <summary>Liest eine Fernwartungskarte über Redfish (HTTPS). Geschrieben wird nur die eigene Anmeldung und am Ende ihre Abmeldung.</summary>
internal sealed class RedfishClient(CardHttp card, int port, string user, string password)
{
    private const string Root = "/redfish/v1/", Sessions = "/redfish/v1/SessionService/Sessions";
    private const int MostBytes = 6 * 1024 * 1024, MostHops = 2;
    /// <summary>Alte Karten brauchen für manche Seiten sehr lange.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(40);

    private readonly HttpClient _http = card.Client;
    private string? _token;
    private bool _basic;

    public async Task<Machine> ReadAsync(CancellationToken ct)
    {
        var (status, root) = await FirstAsync(ct);
        if (status != 200 || root is not { ValueKind: JsonValueKind.Object }) throw new CardException($"An Port {port} antwortet kein Redfish", other: true);
        var session = await LoginAsync(ct);
        try
        {
            var machine = await new RedfishReader(GetAsync).ReadAsync(root.Value, ct);
            (machine.Way, machine.Certificate) = ("Redfish", card.Seen);
            return machine;
        }
        finally { await LogoutAsync(session); }
    }

    /// <summary>Die Startseite gibt es ohne Anmeldung.</summary>
    private async Task<(int Status, JsonElement? Body)> FirstAsync(CancellationToken ct)
    {
        try { return await GetAsync(Root, ct); }
        catch (Exception ex) when (CardHttp.Broken(ex, ct)) { throw card.Explain(ex); }
    }

    /// <summary>Eine Anmeldung für alle Abfragen. Sonst stünde jede einzelne im Protokoll der Karte.</summary>
    private async Task<string?> LoginAsync(CancellationToken ct)
    {
        foreach (var path in new[] { Sessions, Sessions + "/", "/redfish/v1/Sessions/" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            request.Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, string> { ["UserName"] = user, ["Password"] = password }), Encoding.UTF8, "application/json");
            using var limit = Limited(ct);
            try
            {
                using var response = await _http.SendAsync(request, limit.Token);
                var status = (int)response.StatusCode;
                if (status is 200 or 201 && response.Headers.TryGetValues("X-Auth-Token", out var tokens) && tokens.FirstOrDefault() is { Length: > 0 } token)
                {
                    _token = token;
                    return Local(response.Headers.Location);
                }
                var text = await response.Content.ReadAsStringAsync(limit.Token);
                if (status is 401 or 403 || status == 400 && text.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase)) throw Refused();
                // Weitergeleitet oder nicht gefunden: Manche Karten bestehen auf dem Schrägstrich am Ende, andere kennen nur die alte Adresse.
                if (status is not (301 or 302 or 307 or 308 or 404 or 405)) break;
            }
            catch (Exception ex) when (CardHttp.Broken(ex, ct)) { break; }
        }
        // Keine Sitzungen oder alle vergeben.
        _basic = true;
        return null;
    }

    private static CardException Refused() => new("Die Karte lehnt die Anmeldung ab. Stimmen Benutzer und Kennwort, und darf der Benutzer sich über Redfish anmelden?");

    private async Task LogoutAsync(string? session)
    {
        if (session is null) return;
        // Auch nach einem Abbruch, sonst sind irgendwann alle Sitzungen der Karte belegt.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            using var request = Request(HttpMethod.Delete, session);
            using var response = await _http.SendAsync(request, limit.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { }
    }

    private static CancellationTokenSource Limited(CancellationToken ct)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        return limit;
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("OData-Version", "4.0");
        if (_token is not null) request.Headers.TryAddWithoutValidation("X-Auth-Token", _token);
        else if (_basic) request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
        return request;
    }

    /// <summary>Pfad auf derselben Karte, sonst null. Die Anmeldung geht nie an eine andere Adresse.</summary>
    internal static string? Local(Uri? to)
    {
        if (to is null) return null;
        var path = to.IsAbsoluteUri && to.Scheme is "http" or "https" ? to.PathAndQuery : to.OriginalString;
        return path.StartsWith("/redfish/", StringComparison.Ordinal) && !path.Contains("..", StringComparison.Ordinal) ? path : null;
    }

    /// <summary>Status 0 = gar keine Antwort auf diese Seite.</summary>
    private async Task<(int Status, JsonElement? Body)> GetAsync(string path, CancellationToken ct)
    {
        for (var hop = 0; ; hop++)
        {
            using var limit = Limited(ct);
            using var request = Request(HttpMethod.Get, path);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 307 or 308 && hop < MostHops && Local(response.Headers.Location) is { } next) { path = next; continue; }
            // Ohne Sitzung merkt man ein falsches Kennwort erst hier.
            if (status == 401 && _basic) throw Refused();
            if (status != 200) return (status, null);
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            using var all = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = await stream.ReadAsync(buffer, limit.Token)) > 0; all.Write(buffer, 0, n)) if (all.Length > MostBytes) return (0, null);
            try
            {
                using var document = JsonDocument.Parse(all.GetBuffer().AsMemory(0, (int)all.Length));
                return (status, document.RootElement.Clone());
            }
            catch (JsonException) { return (0, null); }
        }
    }
}
