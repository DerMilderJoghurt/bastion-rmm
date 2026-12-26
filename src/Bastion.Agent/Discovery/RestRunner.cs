using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Discovery;

/// <summary>Ruft die REST-Schnittstelle eines Geräts ohne Agent auf (ab 0.87.0), etwa von RouterOS. Was die Antworten bedeuten, weiß nur der Server.</summary>
public sealed class RestRunner(ILogger<RestRunner> logger)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    /// <summary>Kürzer als die Wartezeit des Servers, damit der den Grund erfährt.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(225);
    private readonly SemaphoreSlim _slots = new(8);

    public async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        RestOrder? order;
        try { order = JsonSerializer.Deserialize<RestOrder>(args.GetValueOrDefault("order") ?? ""); }
        catch (JsonException) { order = null; }
        if (order is not { Host: not null, Access: { User.Length: > 0, Port: > 0 and <= 65535 }, Calls.Count: > 0 and <= RestCalls.MaxCalls } || order.Calls.Any(c => c is null || !Valid(c))) return new(false, "Ungültiger Auftrag.");
        using var limit = new CancellationTokenSource(Limit);
        RestAnswer answer;
        try
        {
            await _slots.WaitAsync(limit.Token);
            try { answer = await AnswerAsync(order, limit.Token); }
            finally { _slots.Release(); }
        }
        catch (OperationCanceledException) { answer = new(SshStates.Failed, "Das Gerät antwortet zu langsam, die Abfrage wurde nicht fertig.", null, null, []); }
        logger.LogTrace("REST: {State}, {Done} von {Count} Aufrufen", answer.State, answer.Results.Count, order.Calls.Count);
        return new(answer.State == SshStates.Ok, answer.Message, Zipped.Pack(answer));
    }

    /// <summary>Nur die REST-Schnittstelle, nicht andere Seiten des Geräts.</summary>
    internal static bool Valid(RestCall c) => c.Method is "GET" or "POST" or "PUT" or "PATCH" or "DELETE" && c.Path is not null && c.Path.StartsWith(RestCalls.Prefix, StringComparison.Ordinal)
        && !c.Path.Contains("..", StringComparison.Ordinal) && !c.Path.Any(ch => ch <= ' ' || ch is '#' or '\\' or (char)127);

    internal static async Task<RestAnswer> AnswerAsync(RestOrder order, CancellationToken ct)
    {
        if (await NetworkDevices.ResolveAsync(order.Host, ct) is not { } ip) return new(SshStates.Unresolved, "Der Name lässt sich im Netz des überwachenden Geräts nicht auflösen.", null, null, []);
        var access = order.Access;
        var results = new List<RestResult>();
        string? seen = null;
        RestAnswer Done(string state, string message) => new(state, message, ip.ToString(), seen, results);
        // Router weisen sich mit einem selbst ausgestellten Zertifikat aus. Es zählt darum, dass es dasselbe bleibt.
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = ConnectTimeout, MaxConnectionsPerServer = 1,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    certificate is not null && (seen = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()))) is var key && (access.Certificate is not { Length: > 0 } known || known == key),
            },
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri($"{(access.Tls ? "https" : "http")}://{ip}:{access.Port}"), Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{access.User}:{access.Password}")));
        var left = RestCalls.MaxTotal;
        foreach (var call in order.Calls)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(call.Seconds, 1, RestCalls.MaxSeconds)));
            try
            {
                using var request = new HttpRequestMessage(new HttpMethod(call.Method), call.Path);
                if (call.Body is not null) request.Content = new StringContent(call.Body, Encoding.UTF8, "application/json");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                if (response.StatusCode == HttpStatusCode.Unauthorized) return Done(SshStates.Login, "Benutzer oder Kennwort stimmt nicht, oder dem Benutzer fehlt das Recht „rest-api“.");
                var (body, cut) = await ReadAsync(response, Math.Min(Math.Clamp(call.MaxBytes, 1, RestCalls.MaxBytes), left), limit.Token);
                results.Add(new((int)response.StatusCode, body, null, cut));
                left -= Encoding.UTF8.GetByteCount(body);
                if (left <= 0) return Done(SshStates.Failed, "Das Gerät hat zu viel auf einmal geantwortet.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                results.Add(new(0, "", call.MayDrop ? null : $"Nach {Math.Clamp(call.Seconds, 1, RestCalls.MaxSeconds)} Sekunden abgebrochen."));
                if (results.Count == 1 && !call.MayDrop) return Done(SshStates.Unreachable, $"Port {access.Port} antwortet nicht rechtzeitig.");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                if (access.Certificate is { Length: > 0 } known && seen is not null && seen != known) return Done(SshStates.HostKey, "Das Gerät zeigt ein anderes Zertifikat als bisher. Bastion hat sich nicht angemeldet.");
                if (call.MayDrop && results.Count > 0) { results.Add(new(0, "")); break; }
                if (results.Count > 0) return Done(SshStates.Failed, "Die Verbindung ist abgerissen.");
                return ex switch
                {
                    { InnerException: SocketException { SocketErrorCode: SocketError.ConnectionRefused } } => Done(SshStates.Unreachable, $"An Port {access.Port} nimmt das Gerät keine Verbindung an. Ist der Dienst dort eingeschaltet?"),
                    { InnerException: AuthenticationException } => Done(SshStates.Methods, access.Tls ? "Die verschlüsselte Verbindung kam nicht zustande. Hat der Dienst „www-ssl“ ein Zertifikat?" : "Die Verbindung kam nicht zustande."),
                    { InnerException: SocketException or OperationCanceledException or TimeoutException } => Done(SshStates.Unreachable, "Das Gerät ist über REST nicht erreichbar."),
                    _ => Done(SshStates.Failed, access.Tls ? "Das Gerät hat die verschlüsselte Verbindung beendet. Hat der Dienst „www-ssl“ ein Zertifikat?" : "Das Gerät hat die Verbindung beendet."),
                };
            }
        }
        return Done(SshStates.Ok, "");
    }

    private static async Task<(string Text, bool Cut)> ReadAsync(HttpResponseMessage response, int max, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var all = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = await stream.ReadAsync(buffer, ct)) > 0;)
        {
            if (all.Length + n > max) { all.Write(buffer, 0, (int)(max - all.Length)); return (Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length), true); }
            all.Write(buffer, 0, n);
        }
        return (Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length), false);
    }
}
